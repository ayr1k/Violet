//! Real-mode one-page guest. No host files or physical devices are exposed.
use anyhow::{Result, ensure};
use std::ptr::null_mut;
use windows_sys::Win32::System::{Hypervisor::*, Memory::*};
fn check(hr: i32, op: &str) -> Result<()> {
    ensure!(hr >= 0, "{op}: HRESULT 0x{hr:08X}");
    Ok(())
}
pub fn available() -> bool {
    let mut present = 0u32;
    unsafe {
        WHvGetCapability(
            WHvCapabilityCodeHypervisorPresent,
            (&raw mut present).cast(),
            4,
            null_mut(),
        ) >= 0
            && present != 0
    }
}
struct Partition(WHV_PARTITION_HANDLE);
impl Drop for Partition {
    fn drop(&mut self) {
        unsafe {
            WHvDeletePartition(self.0);
        }
    }
}
struct Page(*mut std::ffi::c_void);
impl Drop for Page {
    fn drop(&mut self) {
        unsafe {
            VirtualFree(self.0, 0, MEM_RELEASE);
        }
    }
}
pub fn run() -> Result<u16> {
    ensure!(available(), "Windows Hypervisor Platform unavailable");
    // All buffers outlive their WHP mappings. Drop the partition before freeing RAM.
    unsafe {
        let page = Page(VirtualAlloc(
            null_mut(),
            4096,
            MEM_RESERVE | MEM_COMMIT,
            PAGE_READWRITE,
        ));
        ensure!(!page.0.is_null(), "RAM allocation failed");
        // mov ax, 0x5600 ; add ax, 0x49 ; hlt
        let code = [0xb8u8, 0x00, 0x56, 0x05, 0x49, 0x00, 0xf4];
        std::ptr::copy_nonoverlapping(code.as_ptr(), page.0.cast(), code.len());
        let mut h = 0;
        check(WHvCreatePartition(&mut h), "create partition")?;
        let _partition = Partition(h);
        let count = 1u32;
        check(
            WHvSetPartitionProperty(
                h,
                WHvPartitionPropertyCodeProcessorCount,
                (&raw const count).cast(),
                4,
            ),
            "cpu count",
        )?;
        check(WHvSetupPartition(h), "setup")?;
        check(
            WHvMapGpaRange(
                h,
                page.0,
                0,
                4096,
                WHvMapGpaRangeFlagRead | WHvMapGpaRangeFlagWrite | WHvMapGpaRangeFlagExecute,
            ),
            "map",
        )?;
        check(WHvCreateVirtualProcessor(h, 0, 0), "vCPU")?;
        let names = [WHvX64RegisterCs, WHvX64RegisterRip, WHvX64RegisterRflags];
        let mut values = [WHV_REGISTER_VALUE::default(); 3];
        check(
            WHvGetVirtualProcessorRegisters(h, 0, names.as_ptr(), 3, values.as_mut_ptr()),
            "get reset state",
        )?;
        values[0].Segment.Base = 0;
        values[0].Segment.Selector = 0;
        values[1].Reg64 = 0;
        values[2].Reg64 = 2;
        check(
            WHvSetVirtualProcessorRegisters(h, 0, names.as_ptr(), 3, values.as_ptr()),
            "set state",
        )?;
        let mut exit = WHV_RUN_VP_EXIT_CONTEXT::default();
        check(
            WHvRunVirtualProcessor(h, 0, (&raw mut exit).cast(), size_of_val(&exit) as u32),
            "run",
        )?;
        ensure!(
            exit.ExitReason == WHvRunVpExitReasonX64Halt,
            "unexpected exit {}",
            exit.ExitReason
        );
        let mut ax = WHV_REGISTER_VALUE::default();
        check(
            WHvGetVirtualProcessorRegisters(h, 0, &WHvX64RegisterRax, 1, &mut ax),
            "read AX",
        )?;
        ensure!(ax.Reg16 == 0x5649, "wrong AX");
        Ok(ax.Reg16)
    }
}
