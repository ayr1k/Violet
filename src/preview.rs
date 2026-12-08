use super::*;
// Render only the hidden, disposable self-test window into an offscreen bitmap.
pub fn capture(h: HWND, path: &std::path::Path) -> Result<()> {
    unsafe {
        let mut r = RECT::default();
        GetClientRect(h, &mut r);
        let (w, n) = (r.right, r.bottom);
        let src = GetDC(h);
        let dc = CreateCompatibleDC(src);
        let bmp = CreateCompatibleBitmap(src, w, n);
        let old = SelectObject(dc, bmp);

        SendMessageW(h, WM_PRINTCLIENT, dc as usize, 0);
        for id in 1..=124 {
            let c = GetDlgItem(h, id);
            if c.is_null() {
                continue;
            }
            let mut rc = RECT::default();
            GetWindowRect(c, &mut rc);
            let mut pt = POINT {
                x: rc.left,
                y: rc.top,
            };
            ScreenToClient(h, &mut pt);
            let old_state = SaveDC(dc);
            SetViewportOrgEx(dc, pt.x, pt.y, null_mut());
            IntersectClipRect(dc, 0, 0, rc.right - rc.left, rc.bottom - rc.top);
            SendMessageW(
                c,
                WM_PRINT,
                dc as usize,
                (PRF_CLIENT | PRF_NONCLIENT | PRF_ERASEBKGND | PRF_CHILDREN) as isize,
            );
            if (50..=58).contains(&id) {
                SendMessageW(c, WM_PRINTCLIENT, dc as usize, PRF_CLIENT as isize);
            }
            RestoreDC(dc, old_state);
        }

        SelectObject(dc, old);
        let mut info = BITMAPINFO::default();
        let bi = &mut info.bmiHeader;
        bi.biSize = 40;
        bi.biWidth = w;
        bi.biHeight = n;
        bi.biPlanes = 1;
        bi.biBitCount = 32;
        let mut buf = vec![0u8; (w * n * 4 + 54) as usize];
        let rows = GetDIBits(
            dc,
            bmp,
            0,
            n as u32,
            buf[54..].as_mut_ptr().cast(),
            &mut info,
            DIB_RGB_COLORS,
        );
        DeleteObject(bmp);
        DeleteDC(dc);
        ReleaseDC(h, src);
        ensure!(rows == n, "offscreen render failed");
        let len = buf.len() as u32;
        buf[..2].copy_from_slice(b"BM");
        for (i, k) in [
            (2, len),
            (10, 54),
            (14, 40),
            (18, w as u32),
            (22, n as u32),
            (26, 0x00200001),
        ] {
            buf[i..i + 4].copy_from_slice(&k.to_le_bytes())
        }
        fs::write(path, buf)?;
        Ok(())
    }
}
