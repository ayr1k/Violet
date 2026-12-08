#![windows_subsystem = "windows"]
// All controls and the Store live on one UI thread. The window procedure only
// paints and queues actions: it never holds a Rust reference across re-entry.
use anyhow::{Context, Result, bail, ensure};
use serde_json::{Value, json};
use std::{fs, ptr::null_mut};
use violet::Store;
mod preview;
use windows_sys::Win32::{
    Foundation::*,
    Graphics::Gdi::*,
    System::LibraryLoader::GetModuleHandleW,
    UI::{
        Controls::{DRAWITEMSTRUCT, EM_SETLIMITTEXT, ODS_FOCUS, ODS_SELECTED},
        HiDpi::*,
        WindowsAndMessaging::*,
    },
};
const ACTION: u32 = WM_APP + 1;
const INK: u32 = 0x382720;
const PURPLE: u32 = 0xD54666;
const MUTED: u32 = 0x796D66;
const PALE: u32 = 0xF9F6F5;
fn wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain([0]).collect()
}
fn scale(x: i32) -> i32 {
    unsafe { (x * GetDpiForSystem() as i32 + 48) / 96 }
}
fn text(h: HWND) -> String {
    let mut buf = [0u16; 1024];
    let n = unsafe { GetWindowTextW(h, buf.as_mut_ptr(), 1024) };
    String::from_utf16_lossy(&buf[..n as usize])
}
fn brush(color: u32) -> HBRUSH {
    unsafe { CreateSolidBrush(color) }
}
fn fill(dc: HDC, r: &RECT, color: u32) {
    unsafe {
        let b = brush(color);
        FillRect(dc, r, b);
        DeleteObject(b);
    }
}
fn rect(x: i32, y: i32, w: i32, h: i32) -> RECT {
    RECT {
        left: scale(x),
        top: scale(y),
        right: scale(x + w),
        bottom: scale(y + h),
    }
}
unsafe extern "system" fn proc(h: HWND, msg: u32, w: WPARAM, l: LPARAM) -> LRESULT {
    unsafe {
        match msg {
            WM_CLOSE => {
                DestroyWindow(h);
                0
            }
            WM_DESTROY => {
                PostQuitMessage(0);
                0
            }
            WM_COMMAND => {
                let code = (w >> 16) & 0xffff;
                if code == 0 || code == 1 {
                    PostMessageW(h, ACTION, w & 0xffff, 0);
                }
                0
            }
            WM_CTLCOLORSTATIC => {
                let dc = w as HDC;
                let id = GetDlgCtrlID(l as HWND);
                let color = match id {
                    100 | 106 | 109 | 110 => PURPLE,
                    101 | 103 | 105 | 112 => INK,
                    _ => MUTED,
                };
                SetTextColor(dc, color);
                let bg = if (100..=104).contains(&id) || id == 110 || id == 111 {
                    PALE
                } else {
                    0xffffff
                };
                SetBkColor(dc, bg);
                SetDCBrushColor(dc, bg);
                GetStockObject(DC_BRUSH) as isize
            }
            WM_PAINT | WM_PRINTCLIENT => {
                let mut ps = PAINTSTRUCT::default();
                let dc = if msg == WM_PRINTCLIENT {
                    GetClientRect(h, &mut ps.rcPaint);
                    w as HDC
                } else {
                    BeginPaint(h, &mut ps)
                };
                fill(dc, &ps.rcPaint, PALE);
                for r in [rect(24, 83, 461, 498), rect(501, 83, 461, 498)] {
                    fill(dc, &r, 0xFFFFFF);
                    fill(
                        dc,
                        &RECT {
                            bottom: r.top + scale(3),
                            ..r
                        },
                        0xF7E6E7,
                    );
                }
                if msg == WM_PAINT {
                    EndPaint(h, &ps);
                }
                0
            }
            WM_DRAWITEM => {
                let d = &*(l as *const DRAWITEMSTRUCT);
                let main = matches!(d.CtlID, 20 | 30);
                let pressed = d.itemState & ODS_SELECTED != 0;
                let color = match (main, pressed) {
                    (true, false) => PURPLE,
                    (true, true) => 0x9C3147,
                    (false, false) => 0xFCF4F1,
                    _ => 0xEFDAD7,
                };
                let r = d.rcItem;
                let b = brush(color);
                let prior = SelectObject(d.hDC, b);
                let old_pen = SelectObject(d.hDC, GetStockObject(NULL_PEN));
                RoundRect(
                    d.hDC,
                    r.left,
                    r.top,
                    r.right,
                    r.bottom,
                    scale(11),
                    scale(11),
                );
                SelectObject(d.hDC, old_pen);
                SelectObject(d.hDC, prior);
                DeleteObject(b);
                let f = SendMessageW(d.hwndItem, WM_GETFONT, 0, 0) as HFONT;
                let old_font = SelectObject(d.hDC, f);
                SetBkMode(d.hDC, TRANSPARENT as i32);
                SetTextColor(
                    d.hDC,
                    if main {
                        0xffffff
                    } else if matches!(d.CtlID, 25 | 35) {
                        0x4D3AA2
                    } else {
                        0x963E54
                    },
                );
                let mut area = r;
                DrawTextW(
                    d.hDC,
                    wide(&text(d.hwndItem)).as_ptr(),
                    -1,
                    &mut area,
                    DT_CENTER | DT_VCENTER | DT_SINGLELINE,
                );
                SelectObject(d.hDC, old_font);
                if d.itemState & ODS_FOCUS != 0 {
                    InflateRect(&mut area, -3, -3);
                    DrawFocusRect(d.hDC, &area);
                }
                1
            }
            _ => DefWindowProcW(h, msg, w, l),
        }
    }
}
struct Ui {
    h: HWND,
    fonts: [HFONT; 4],
    store: Store,
    vm: Vec<String>,
    disks: Vec<String>,
    state: Value,
}
impl Drop for Ui {
    fn drop(&mut self) {
        unsafe {
            if IsWindow(self.h) != 0 {
                DestroyWindow(self.h);
            }
            for f in self.fonts {
                DeleteObject(f);
            }
        }
    }
}
impl Ui {
    fn new(store: Store) -> Result<Self> {
        unsafe {
            let module = GetModuleHandleW(null_mut());
            let class = wide("VioletNative01");
            let wc = WNDCLASSW {
                lpfnWndProc: Some(proc),
                hInstance: module,
                hCursor: LoadCursorW(null_mut(), IDC_ARROW),
                lpszClassName: class.as_ptr(),
                ..Default::default()
            };
            ensure!(RegisterClassW(&wc) != 0, "cannot register Violet window");
            let style = WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU | WS_MINIMIZEBOX | WS_CLIPCHILDREN;
            let mut r = rect(0, 0, 986, 648);
            AdjustWindowRect(&mut r, style, 0);
            let h = CreateWindowExW(
                0,
                class.as_ptr(),
                wide("Violet   ·   虚拟机管理器").as_ptr(),
                style,
                CW_USEDEFAULT,
                CW_USEDEFAULT,
                r.right - r.left,
                r.bottom - r.top,
                null_mut(),
                null_mut(),
                module,
                null_mut(),
            );
            ensure!(!h.is_null(), "window creation failed");
            let fonts = [(14, 400), (19, 650), (28, 750), (12, 400)].map(|(sz, weight)| {
                CreateFontW(
                    -scale(sz),
                    0,
                    0,
                    0,
                    weight,
                    0,
                    0,
                    0,
                    1,
                    0,
                    0,
                    5,
                    0,
                    wide("Microsoft YaHei UI").as_ptr(),
                )
            });
            let mut ui = Self {
                h,
                fonts,
                store,
                vm: vec![],
                disks: vec![],
                state: Value::Null,
            };
            ui.layout()?;
            ui.refresh()?;
            Ok(ui)
        }
    }
    fn get(&self, id: i32) -> HWND {
        unsafe { GetDlgItem(self.h, id) }
    }
    fn set(&self, id: i32, s: &str) {
        unsafe {
            SetWindowTextW(self.get(id), wide(s).as_ptr());
        }
    }
    fn value(&self, id: i32) -> String {
        text(self.get(id)).trim().to_owned()
    }
    fn num(&self, id: i32) -> Result<u64> {
        self.value(id).parse().context("请输入整数")
    }
    fn msg(&self, id: i32, m: u32, w: usize, l: isize) -> isize {
        unsafe { SendMessageW(self.get(id), m, w, l) }
    }
    fn ctrl(&self, id: i32, class: &str, label: &str, xywh: [i32; 4], font: usize) -> Result<()> {
        let [x, y, w, h] = xywh;
        let (ex, style) = match class {
            "BUTTON" => (0, BS_OWNERDRAW as u32 | WS_TABSTOP),
            "EDIT" => (WS_EX_CLIENTEDGE, WS_TABSTOP | ES_AUTOHSCROLL as u32),
            "LISTBOX" => (
                WS_EX_CLIENTEDGE,
                WS_TABSTOP | WS_VSCROLL | LBS_NOINTEGRALHEIGHT as u32 | LBS_NOTIFY as u32,
            ),
            "COMBOBOX" => (0, WS_TABSTOP | CBS_DROPDOWNLIST as u32 | WS_VSCROLL),
            _ => (0, 0x200 | 0x4000 | 0x80),
        };
        unsafe {
            let c = CreateWindowExW(
                ex,
                wide(class).as_ptr(),
                wide(label).as_ptr(),
                WS_CHILD | WS_VISIBLE | style,
                scale(x),
                scale(y),
                scale(w),
                scale(h),
                self.h,
                id as isize as HMENU,
                GetModuleHandleW(null_mut()),
                null_mut(),
            );
            ensure!(!c.is_null(), "control {id} failed");
            SendMessageW(c, WM_SETFONT, self.fonts[font] as usize, 1);
            if class == "EDIT" {
                SendMessageW(c, EM_SETLIMITTEXT, 180, 0);
            }
        }
        Ok(())
    }
    fn layout(&self) -> Result<()> {
        let label = |id, s, x, y, w, f| {
            self.ctrl(
                id,
                "STATIC",
                s,
                [
                    x,
                    y,
                    w,
                    if f == 2 {
                        46
                    } else if f == 1 {
                        31
                    } else {
                        23
                    },
                ],
                f,
            )
        };
        let btn = |id, s, x, y, w| self.ctrl(id, "BUTTON", s, [x, y, w, 34], 0);
        let edit = |id, s, x, y, w| self.ctrl(id, "EDIT", s, [x, y, w, 29], 0);
        let combo = |id, items: &[&str], x, y, w| -> Result<()> {
            self.ctrl(id, "COMBOBOX", "", [x, y, w, 180], 0)?;
            for item in items {
                self.msg(id, CB_ADDSTRING, 0, wide(item).as_ptr() as isize);
            }
            self.msg(id, CB_SETCURSEL, 0, 0);
            Ok(())
        };
        label(100, "Violet", 28, 17, 110, 2)?;
        label(101, "本机工作区", 149, 28, 105, 0)?;
        label(102, "", 270, 28, 446, 3)?;
        btn(40, "硬件自检", 730, 22, 108)?;
        btn(41, "刷新", 848, 22, 63)?;
        btn(42, "?", 919, 22, 43)?;
        label(105, "实例", 46, 104, 98, 1)?;
        label(106, "", 155, 108, 305, 3)?;
        label(112, "虚拟磁盘", 523, 104, 120, 1)?;
        label(109, "", 654, 108, 285, 3)?;
        self.ctrl(10, "LISTBOX", "", [46, 150, 417, 144], 0)?;
        self.ctrl(11, "LISTBOX", "", [523, 150, 417, 144], 0)?;
        label(107, "", 46, 299, 416, 3)?;
        label(108, "", 523, 299, 416, 3)?;
        btn(21, "启动", 46, 331, 84)?;
        btn(22, "关机", 138, 331, 84)?;
        btn(23, "更换介质", 230, 331, 113)?;
        btn(25, "移除", 351, 331, 112)?;
        btn(31, "挂载", 523, 331, 96)?;
        btn(32, "卸载", 627, 331, 96)?;
        btn(33, "扩容", 731, 331, 96)?;
        btn(35, "删除", 835, 331, 105)?;
        label(113, "新建实例", 46, 386, 110, 0)?;
        label(114, "名称 / 系统", 46, 413, 180, 3)?;
        label(115, "预计系统 GiB", 288, 413, 94, 3)?;
        label(116, "内存 MiB", 390, 413, 80, 3)?;
        edit(50, "", 46, 437, 123)?;
        combo(51, &["Linux", "Android"], 177, 437, 102)?;
        edit(52, "8", 288, 437, 92)?;
        edit(53, "2048", 390, 437, 73)?;
        label(
            117,
            "ISO 文件名或已有 AVD 名称 · Android Live 关机重置",
            46,
            476,
            395,
            3,
        )?;
        edit(54, "", 46, 500, 282)?;
        btn(20, "＋ 创建实例", 338, 498, 125)?;
        label(
            118,
            "Linux 系统盘按预计用量 × 1.5 分配，向上取整。",
            46,
            541,
            417,
            3,
        )?;
        label(119, "新建磁盘", 523, 386, 118, 0)?;
        label(120, "名称", 523, 413, 145, 3)?;
        label(121, "类型", 676, 413, 126, 3)?;
        label(122, "容量 GiB", 830, 413, 111, 3)?;
        edit(55, "", 523, 437, 144)?;
        combo(56, &["独立数据盘", "共享盘"], 676, 437, 145)?;
        edit(57, "32", 830, 437, 110)?;
        label(123, "挂载权限", 523, 476, 185, 3)?;
        combo(58, &["自动选择", "只读", "独占读写"], 523, 500, 178)?;
        btn(30, "＋ 创建磁盘", 712, 498, 228)?;
        label(
            124,
            "挂载时选中两侧的实例和磁盘。扩容使用上方容量值。",
            523,
            541,
            417,
            3,
        )?;
        label(110, "就绪", 27, 590, 932, 0)?;
        label(111, "", 27, 614, 932, 3)?;
        Ok(())
    }
    fn selected(&self, id: i32) -> Result<String> {
        let i = self.msg(id, LB_GETCURSEL, 0, 0) as usize;
        if id == 10 {
            self.vm.get(i).cloned().context("请先选择实例")
        } else {
            self.disks.get(i).cloned().context("请先选择虚拟磁盘")
        }
    }
    fn refresh(&mut self) -> Result<()> {
        let old = [self.selected(10).ok(), self.selected(11).ok()];
        self.state = self.store.call("inventory", json!({}))?;
        let s = &self.state;
        let avail = |v: bool| if v { "就绪" } else { "缺失" };
        self.set(
            102,
            &format!(
                "WHP {}    /    QEMU {}    /    AVD {}",
                avail(s["host"]["whp"] == true),
                avail(!s["host"]["qemu"].is_null()),
                avail(!s["host"]["emulator"].is_null())
            ),
        );
        self.set(
            111,
            &format!(
                "1.0.0      ·      ISO 目录    {}\\images",
                s["root"].as_str().unwrap()
            ),
        );
        self.vm = s["instances"]
            .as_object()
            .unwrap()
            .keys()
            .cloned()
            .collect();
        self.disks = s["volumes"].as_object().unwrap().keys().cloned().collect();
        let mut sum = 0;
        for (j, list) in [&self.vm, &self.disks].iter().enumerate() {
            let id = 10 + j as i32;
            self.msg(id, LB_RESETCONTENT, 0, 0);
            for n in list.iter() {
                let line = if j == 0 {
                    let i = &s["instances"][n];
                    format!(
                        "  {}   ·   {}   ·   {} MiB   ·   {}",
                        n,
                        if i["alpine"] == true {
                            "Alpine · 持久化"
                        } else if i["kind"] == "linux" {
                            "Linux"
                        } else if i["disks"].as_object().is_some_and(|d| !d.is_empty()) {
                            "Android · 持久化"
                        } else if i["iso"].is_string() {
                            "Android Live"
                        } else {
                            "Android"
                        },
                        i["memory_mib"],
                        if i["run"].is_null() {
                            "已停止"
                        } else {
                            "进程运行中"
                        }
                    )
                } else {
                    let v = &s["volumes"][n];
                    let t = match v["kind"].as_str() {
                        Some("system") => "系统",
                        Some("android") => "Android 专属",
                        Some("shared") => "共享",
                        _ => "数据",
                    };
                    sum += v["size_gib"].as_u64().unwrap_or(0);
                    format!("  {}   ·   {}   ·   {} GiB", n, t, v["size_gib"])
                };
                self.msg(id, LB_ADDSTRING, 0, wide(&line).as_ptr() as isize);
            }
            if !list.is_empty() {
                let pos = list
                    .iter()
                    .position(|k| Some(k) == old[j].as_ref())
                    .unwrap_or(0);
                self.msg(id, LB_SETCURSEL, pos, 0);
            }
        }
        self.set(106, &format!("{} 个实例", self.vm.len()));
        self.set(
            109,
            &format!("{} 块磁盘     /     {} GiB 虚拟容量", self.disks.len(), sum),
        );
        self.details();
        Ok(())
    }
    fn details(&self) {
        let vm = if let Ok(n) = self.selected(10) {
            let i = &self.state["instances"][&n];
            format!(
                "{} 核    ·    {}    ·    {} 块附加磁盘",
                i["cpu"],
                i["avd"]
                    .as_str()
                    .or(i["iso"].as_str())
                    .unwrap_or("未插入 ISO"),
                i["disks"].as_object().unwrap().len().saturating_sub(1)
            )
        } else {
            "在下方创建 Linux 或 Android 实例。".to_owned()
        };
        self.set(107, &vm);
        let vol = if let Ok(n) = self.selected(11) {
            let v = &self.state["volumes"][&n];
            let list = v["attachments"]
                .as_object()
                .unwrap()
                .iter()
                .map(|(k, m)| format!("{} ({})", k, m.as_str().unwrap()))
                .collect::<Vec<_>>()
                .join(", ");
            let used = v["allocated_bytes"]
                .as_u64()
                .map(|b| format!("{:.1} MiB", b as f64 / 1048576.))
                .unwrap_or("未知".into());
            format!(
                "已占用 {}   ·   {}",
                used,
                if list.is_empty() { "未挂载" } else { &list }
            )
        } else {
            "空盘按需分配，未写入前几乎不占空间。".to_owned()
        };
        self.set(108, &vol)
    }
    fn confirm(&self, msg: &str) -> bool {
        unsafe {
            MessageBoxW(
                self.h,
                wide(msg).as_ptr(),
                wide("Violet   ·   请确认").as_ptr(),
                MB_YESNO | MB_ICONWARNING | MB_DEFBUTTON2,
            ) == IDYES
        }
    }
    fn act(&mut self, id: i32) -> Result<()> {
        let mut note = "操作完成".to_owned();
        let (op, a) = match id {
            10 | 11 => {
                self.details();
                return Ok(());
            }
            20 => {
                let android = self.msg(51, CB_GETCURSEL, 0, 0) == 1;
                let mut a = json!({"name":self.value(50),"kind":if android{"android"}else{"linux"},"memory_mib":self.num(53)?});
                if android {
                    a[if self.value(54).to_ascii_lowercase().ends_with(".iso") {
                        "iso"
                    } else {
                        "avd"
                    }] = json!(self.value(54))
                } else {
                    a["installed_gib"] = json!(self.num(52)?);
                    if !self.value(54).is_empty() {
                        a["iso"] = json!(self.value(54))
                    }
                }
                note = "已保存实例。Linux 空白盘需安装系统，Android Live 关机后重置。".into();
                ("instance_create", a)
            }
            21 | 22 => {
                let selected = self.selected(10)?;
                let live = self.state["instances"][&selected]["kind"] == "android"
                    && self.state["instances"][&selected]["iso"].is_string()
                    && self.state["instances"][&selected]["disks"]
                        .as_object()
                        .is_some_and(|d| d.is_empty());
                if id == 22
                    && live
                    && !self.confirm("结束 Android Live？本次会话中的应用和数据将丢失。")
                {
                    return Ok(());
                }
                note = if id == 21 && live {
                    "Android Live 离线启动中。请选择 Quickstep，再点 JUST ONCE。关闭后重置。"
                } else if id == 22 && live {
                    "Android Live 已收到退出请求。"
                } else if id == 21 {
                    "引擎进程已启动，客户系统仍在引导中。"
                } else {
                    "已请求关机。若 Alpine Live 仍在运行，登录 root 后输入 poweroff。"
                }
                .into();
                (
                    if id == 21 {
                        "instance_start"
                    } else {
                        "instance_stop"
                    },
                    json!({"name":self.selected(10)?}),
                )
            }
            23 => {
                let iso = self.value(54);
                let n = self.selected(10)?;
                if !self.confirm(&format!(
                    "将 {n} 的 ISO 更改为 {}？可在下方介质框中输入文件名。",
                    if iso.is_empty() {
                        "空（弹出）"
                    } else {
                        &iso
                    }
                )) {
                    return Ok(());
                }
                ("instance_media", json!({"name":n,"iso":iso}))
            }
            25 => {
                let n = self.selected(10)?;
                if !self.confirm(&format!("移除 {n}？Linux 系统盘及其中的数据将永久删除。独立磁盘与原 Android AVD 会保留。")){return Ok(())}
                ("instance_remove", json!({"name":n,"confirm":n}))
            }
            30 => (
                "volume_create",
                json!({"volume":self.value(55),"size_gib":self.num(57)?,"kind":if self.msg(56,CB_GETCURSEL,0,0)==1{"shared"}else{"data"}}),
            ),
            31 | 32 => {
                let mut a = json!({"name":self.selected(10)?,"volume":self.selected(11)?});
                if id == 31 {
                    match self.msg(58, CB_GETCURSEL, 0, 0) {
                        1 => a["mode"] = json!("ro"),
                        2 => a["mode"] = json!("rw"),
                        _ => {}
                    }
                }
                (
                    if id == 31 {
                        "volume_attach"
                    } else {
                        "volume_detach"
                    },
                    a,
                )
            }
            33 => {
                let n = self.selected(11)?;
                let size = self.num(57)?;
                if !self.confirm(&format!(
                    "将 {n} 扩容到 {size} GiB？完成后仍需在系统内扩展分区和文件系统。"
                )) {
                    return Ok(());
                }
                ("volume_grow", json!({"volume":n,"size_gib":size}))
            }
            35 => {
                let n = self.selected(11)?;
                if !self.confirm(&format!("永久删除磁盘 {n} 及其中的全部数据？")) {
                    return Ok(());
                }
                ("volume_remove", json!({"volume":n,"confirm":n}))
            }
            40 => {
                note="WHP 自检通过    ·    1 个虚拟 CPU    /    4 KiB 内存    /    AX = 0x5649    /    HLT".into();
                ("host_probe", json!({}))
            }
            41 => {
                self.refresh()?;
                self.set(110, "已刷新");
                return Ok(());
            }
            42 => {
                unsafe {
                    MessageBoxW(self.h,wide("实例名和磁盘名使用英文字母、数字、短横线或下划线。\nLinux：把 ISO 放入下方目录，输入文件名并创建实例。使用 VIOLET_QEMU 指定 QEMU 程序。\nAndroid：填写已有 AVD 名称，或输入 Android-x86 ISO 文件名。Live 断网运行，关闭后重置。\n磁盘：选择左右目标后挂载，首次使用请在 Linux 内格式化。共享盘允许多个只读挂载，写入须独占。\nAI：执行 violet.exe mcp。更多信息见 README。").as_ptr(),wide("Violet   ·   快速上手").as_ptr(),MB_OK);
                }
                return Ok(());
            }
            _ => return Ok(()),
        };
        self.store.call(op, a)?;
        self.refresh()?;
        if matches!(id, 20 | 30) {
            let (id, field, list) = if id == 20 {
                (10, 50, &self.vm)
            } else {
                (11, 55, &self.disks)
            };
            if let Some(pos) = list
                .iter()
                .position(|n| *n == self.value(field).to_ascii_lowercase())
            {
                self.msg(id, LB_SETCURSEL, pos, 0);
                self.details();
            }
        }
        self.set(110, &note);
        Ok(())
    }
}
fn run(check: bool) -> Result<()> {
    unsafe {
        SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_SYSTEM_AWARE);
    }
    if check {
        let dir = std::env::temp_dir().join(format!("violet-ui-{}", uuid::Uuid::new_v4()));
        let mut ui = Ui::new(Store::open(dir.clone())?)?;
        ui.set(50, "test");
        ui.act(20)?;
        ui.set(55, "work");
        ui.act(30)?;
        ui.act(31)?;
        ensure!(
            ui.state["instances"]["test"]["disks"]["work"] == "rw",
            "mount check failed"
        );
        ui.act(32)?;
        ui.msg(51, CB_SETCURSEL, 1, 0);
        ui.set(50, "phone");
        ui.set(54, "Pixel_35");
        ui.act(20)?;
        ensure!(
            ui.vm.len() == 2
                && ui.disks.len() == 2
                && ui.state["instances"]["phone"]["avd"] == "Pixel_35",
            "inventory check failed"
        );
        if let Some(p) = std::env::var_os("VIOLET_CHECK_BMP") {
            preview::capture(ui.h, std::path::Path::new(&p))?;
        }
        drop(ui);
        fs::remove_dir_all(dir)?;
        return Ok(());
    }
    let mut ui = Ui::new(Store::local()?)?;
    unsafe {
        ShowWindow(ui.h, SW_SHOWNORMAL);
        UpdateWindow(ui.h);
        let mut msg = MSG::default();
        loop {
            match GetMessageW(&mut msg, null_mut(), 0, 0) {
                0 => return Ok(()),
                -1 => bail!("window message failed"),
                _ => {}
            }
            if msg.message == ACTION {
                if let Err(e) = ui.act(msg.wParam as i32) {
                    ui.set(110, &format!("操作未完成    ·    {e:#}"))
                }
            } else if IsDialogMessageW(ui.h, &msg) == 0 {
                TranslateMessage(&msg);
                DispatchMessageW(&msg);
            }
        }
    }
}
fn main() {
    let check = std::env::args().any(|s| s == "--ui-check");
    if let Err(e) = run(check) {
        if !check {
            unsafe {
                MessageBoxW(
                    null_mut(),
                    wide(&format!("{e:#}")).as_ptr(),
                    wide("Violet").as_ptr(),
                    MB_ICONERROR,
                );
            }
        }
        std::process::exit(1)
    }
}
