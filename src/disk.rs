use anyhow::{Context, Result, ensure};
use std::{
    fs::{File, OpenOptions},
    os::windows::{ffi::OsStrExt, io::AsRawHandle},
    path::Path,
    ptr::null_mut,
};
use windows_sys::Win32::{
    Storage::FileSystem::GetCompressedFileSizeW,
    System::{IO::DeviceIoControl, Ioctl::FSCTL_SET_SPARSE},
};
pub const GIB: u64 = 1 << 30;
pub const LIMIT: u64 = 65536;
pub fn size(installed: u64, min: u64) -> Result<u64> {
    ensure!(
        (1..=LIMIT).contains(&installed) && min <= LIMIT,
        "invalid installed/minimum size"
    );
    let n = (installed * 3).div_ceil(2).max(min);
    ensure!(n <= LIMIT, "exceeds 64 TiB");
    Ok(n)
}
pub fn create(path: &Path, n: u64) -> Result<()> {
    ensure!((1..=LIMIT).contains(&n), "size_gib must be 1..65536");
    let f = OpenOptions::new().write(true).create_new(true).open(path)?;
    if let Err(e) = sparse(&f, n) {
        drop(f);
        let _ = std::fs::remove_file(path);
        return Err(e);
    }
    Ok(())
}
fn sparse(file: &File, n: u64) -> Result<()> {
    let mut returned = 0;
    // Never fall back to a fully allocated disk on unsupported filesystems.
    let ok = unsafe {
        DeviceIoControl(
            file.as_raw_handle(),
            FSCTL_SET_SPARSE,
            null_mut(),
            0,
            null_mut(),
            0,
            &mut returned,
            null_mut(),
        )
    };
    if ok == 0 {
        return Err(std::io::Error::last_os_error()).context("sparse disk unavailable");
    }
    file.set_len(n * GIB)?;
    file.sync_all()?;
    Ok(())
}
pub fn allocated(p: &Path) -> Option<u64> {
    let path = p.as_os_str().encode_wide().chain([0]).collect::<Vec<_>>();
    let mut hi = 0;
    let lo = unsafe { GetCompressedFileSizeW(path.as_ptr(), &mut hi) };
    if lo == u32::MAX {
        None
    } else {
        Some((hi as u64) << 32 | lo as u64)
    }
}

/// Copy only allocated extents. The read-only share mode excludes concurrent writers.
pub fn copy_sparse(from: &Path, to: &Path, gib: u64) -> Result<()> {
    use std::{
        io::{Read, Seek, SeekFrom},
        os::windows::fs::OpenOptionsExt,
    };
    let mut src = OpenOptions::new().read(true).share_mode(1).open(from)?;
    let len = src.metadata()?.len();
    ensure!(len == gib * GIB, "disk changed before copy");
    let mut dst = OpenOptions::new().write(true).create_new(true).open(to)?;
    let result = (|| -> Result<()> {
        sparse(&dst, gib)?;
        extents(&mut src, len, |src, offset, size| {
            src.seek(SeekFrom::Start(offset))?;
            dst.seek(SeekFrom::Start(offset))?;
            ensure!(
                std::io::copy(&mut src.take(size), &mut dst)? == size,
                "short disk copy"
            );
            Ok(())
        })?;
        dst.sync_all()?;
        Ok(())
    })();
    drop(dst);
    if result.is_err() {
        let _ = std::fs::remove_file(to);
    }
    result
}

pub fn stamp(p: &Path, id: &str) -> Result<()> {
    use std::io::Write;
    let mut file = OpenOptions::new().write(true).open(p)?;
    write!(file, "VIOLET:{id}")?;
    file.sync_all()?;
    Ok(())
}

/// Stream the allocated ranges of an exclusively read-locked sparse disk.
pub fn extents(
    src: &mut File,
    len: u64,
    mut visit: impl FnMut(&mut File, u64, u64) -> Result<()>,
) -> Result<()> {
    walk(src, 0, len, |f, p, n| {
        visit(f, p, n)?;
        Ok(true)
    })
}
fn walk(
    src: &mut File,
    start: u64,
    len: u64,
    mut visit: impl FnMut(&mut File, u64, u64) -> Result<bool>,
) -> Result<()> {
    use windows_sys::Win32::{
        Foundation::ERROR_MORE_DATA,
        System::Ioctl::{FILE_ALLOCATED_RANGE_BUFFER as Extent, FSCTL_QUERY_ALLOCATED_RANGES},
    };
    let mut cursor = start as i64;
    let mut extents = [Extent::default(); 256];
    while cursor < len as i64 {
        let input = Extent {
            FileOffset: cursor,
            Length: len as i64 - cursor,
        };
        let mut bytes = 0;
        let ok = unsafe {
            DeviceIoControl(
                src.as_raw_handle(),
                FSCTL_QUERY_ALLOCATED_RANGES,
                (&input as *const Extent).cast(),
                size_of::<Extent>() as u32,
                extents.as_mut_ptr().cast(),
                size_of_val(&extents) as u32,
                &mut bytes,
                null_mut(),
            )
        };
        if ok == 0 {
            let err = std::io::Error::last_os_error();
            if err.raw_os_error() != Some(ERROR_MORE_DATA as i32) {
                return Err(err).context("query sparse extents");
            }
        }
        let count = bytes as usize / size_of::<Extent>();
        ensure!(
            count <= extents.len() && (ok != 0 || count > 0),
            "invalid extent count"
        );
        for range in &extents[..count] {
            let offset = range.FileOffset;
            let next = offset
                .checked_add(range.Length)
                .context("invalid extent")?
                .min(len as i64);
            ensure!(offset >= cursor && next > offset, "invalid sparse extent");
            if !visit(src, offset as u64, (next - offset) as u64)? {
                return Ok(());
            }
            cursor = next;
        }
        if ok != 0 {
            break;
        }
    }
    Ok(())
}

// Only punch clusters we have just read and verified byte-for-byte under exclusive
// file access. Neither filesystem metadata nor a guest-supplied free map is trusted.
const BLOCK: u64 = 65536;
fn hole(f: &File, start: u64, end: u64) -> Result<()> {
    use windows_sys::Win32::System::Ioctl::{
        FILE_ZERO_DATA_INFORMATION as Zero, FSCTL_SET_ZERO_DATA,
    };
    let range = Zero {
        FileOffset: start as i64,
        BeyondFinalZero: end as i64,
    };
    let mut returned = 0;
    let ok = unsafe {
        DeviceIoControl(
            f.as_raw_handle(),
            FSCTL_SET_ZERO_DATA,
            (&range as *const Zero).cast(),
            size_of::<Zero>() as u32,
            null_mut(),
            0,
            &mut returned,
            null_mut(),
        )
    };
    if ok == 0 {
        return Err(std::io::Error::last_os_error()).context("NTFS sparse deallocation");
    }
    Ok(())
}
pub fn compact(path: &Path, gib: u64, start: u64, apply: bool) -> Result<serde_json::Value> {
    use std::io::{Read, Seek, SeekFrom};
    use std::os::windows::fs::{MetadataExt, OpenOptionsExt};
    use windows_sys::Win32::Storage::FileSystem::{
        FILE_ATTRIBUTE_REPARSE_POINT, FILE_ATTRIBUTE_SPARSE_FILE, FILE_FLAG_OPEN_REPARSE_POINT,
    };
    let len = gib.checked_mul(GIB).context("invalid volume length")?;
    ensure!(start < len && start.is_multiple_of(BLOCK), "invalid cursor");
    let before = allocated(path).context("cannot query allocated bytes")?;
    let mut f = OpenOptions::new()
        .read(true)
        .write(apply)
        .share_mode(0)
        .custom_flags(FILE_FLAG_OPEN_REPARSE_POINT)
        .open(path)
        .context("disk in use or inaccessible")?;
    let meta = f.metadata()?;
    ensure!(
        meta.len() == len
            && meta.file_attributes() & (FILE_ATTRIBUTE_REPARSE_POINT | FILE_ATTRIBUTE_SPARSE_FILE)
                == FILE_ATTRIBUTE_SPARSE_FILE,
        "only regular sparse disks can be compacted"
    );
    let mut bytes = vec![0u8; 1024 * 1024];
    let mut scanned = 0;
    let mut zeros = 0;
    let mut cursor = None;
    walk(&mut f, start, len, |f, pos, size| {
        let end = (pos + size) / BLOCK * BLOCK;
        let mut at = pos.next_multiple_of(BLOCK);
        if at >= end {
            return Ok(true);
        }
        f.seek(SeekFrom::Start(at))?;
        while at < end {
            if scanned >= 512 * 1024 * 1024 {
                cursor = Some(at);
                return Ok(false);
            }
            let chunk = bytes.len().min((end - at) as usize);
            f.read_exact(&mut bytes[..chunk])?;
            let mut run = None;
            for page in bytes[..chunk].as_chunks::<{ BLOCK as usize }>().0 {
                if page.iter().all(|b| *b == 0) {
                    zeros += BLOCK;
                    run.get_or_insert(at);
                } else if let Some(first) = run.take()
                    && apply
                {
                    hole(f, first, at)?;
                }
                at += BLOCK;
            }
            if let Some(first) = run
                && apply
            {
                hole(f, first, at)?;
            }
            scanned += chunk;
        }
        Ok(true)
    })?;
    if apply && zeros != 0 {
        f.sync_all()?
    }
    drop(f);
    let after = allocated(path).context("cannot query final allocation")?;
    Ok(
        serde_json::json!({"scanned_bytes":scanned,"zero_bytes":zeros,"released_bytes":before.saturating_sub(after),"allocated_bytes":after,"next_cursor":cursor,"applied":apply}),
    )
}
