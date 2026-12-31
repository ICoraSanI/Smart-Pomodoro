use anyhow::{Context, Result, ensure};
use eframe::egui;
use std::{
    ffi::OsStr,
    fs::{self, File},
    hash::{DefaultHasher, Hash, Hasher},
    mem::size_of,
    os::windows::ffi::OsStrExt,
    path::Path,
    ptr::{null, null_mut},
    sync::mpsc::Sender,
};
use windows_sys::Win32::{
    Foundation::*,
    System::{LibraryLoader::GetModuleHandleW, SystemInformation::GetTickCount},
    UI::{
        Input::KeyboardAndMouse::{GetLastInputInfo, LASTINPUTINFO},
        Shell::*,
        WindowsAndMessaging::*,
    },
};

pub fn wide(s: impl AsRef<OsStr>) -> Vec<u16> {
    s.as_ref().encode_wide().chain([0]).collect()
}

pub fn idle_ms() -> Option<u64> {
    let mut info = LASTINPUTINFO {
        cbSize: size_of::<LASTINPUTINFO>() as u32,
        dwTime: 0,
    };
    unsafe {
        (GetLastInputInfo(&mut info) != 0)
            .then(|| u64::from(GetTickCount().wrapping_sub(info.dwTime)))
    }
}

pub fn active_app() -> Option<String> {
    let mut buffer = [0; 512];
    let len = unsafe {
        GetWindowTextW(
            GetForegroundWindow(),
            buffer.as_mut_ptr(),
            buffer.len() as i32,
        )
    };
    if len <= 0 {
        return None;
    }
    let text = String::from_utf16_lossy(&buffer[..len as usize]);
    let name = text
        .rsplit(" - ")
        .next()?
        .trim()
        .chars()
        .take(80)
        .collect::<String>();
    (!name.is_empty()).then_some(name)
}

const CLASS: &str = "SmartPomodoro.NotificationWindow";
const ACTIVATE: u32 = WM_APP + 20;
const TRAY_EVENT: u32 = WM_APP + 21;

pub struct Instance {
    _file: File,
    pub title: String,
}

impl Instance {
    pub fn acquire(dir: &Path, activate: bool) -> Result<Option<Self>> {
        fs::create_dir_all(dir)?;
        let mut hash = DefaultHasher::new();
        dir.canonicalize()?
            .to_string_lossy()
            .to_lowercase()
            .hash(&mut hash);
        let title = format!("SmartPomodoro-{:016x}", hash.finish());
        let file = File::options()
            .create(true)
            .truncate(false)
            .read(true)
            .write(true)
            .open(dir.join("smart-pomodoro.lock"))?;
        match file.try_lock() {
            Ok(()) => Ok(Some(Self { _file: file, title })),
            Err(std::fs::TryLockError::WouldBlock) if activate => {
                let hwnd = unsafe { FindWindowW(wide(CLASS).as_ptr(), wide(&title).as_ptr()) };
                if !hwnd.is_null() {
                    unsafe {
                        PostMessageW(hwnd, ACTIVATE, 0, 0);
                    }
                }
                Ok(None)
            }
            Err(e) => Err(anyhow::anyhow!(
                "Open the data folder exclusively. Close other copies of Smart Pomodoro and retry. {e}"
            )),
        }
    }
}

pub enum TrayAction {
    Toggle,
    Show,
}
struct Handler {
    tx: Sender<TrayAction>,
    ctx: egui::Context,
    taskbar_created: u32,
}
pub struct Tray {
    window: HWND,
    _handler: Box<Handler>,
}

#[derive(Clone, Copy)]
pub struct TrayIcon(usize);

impl TrayIcon {
    fn data(self) -> NOTIFYICONDATAW {
        NOTIFYICONDATAW {
            cbSize: size_of::<NOTIFYICONDATAW>() as u32,
            hWnd: self.0 as HWND,
            uID: 1,
            ..Default::default()
        }
    }

    fn add(self) {
        let mut data = self.data();
        data.uFlags = NIF_MESSAGE | NIF_TIP | NIF_ICON;
        data.uCallbackMessage = TRAY_EVENT;
        // The build script embeds the application icon as Windows resource 1.
        data.hIcon =
            unsafe { LoadIconW(GetModuleHandleW(null()), std::ptr::without_provenance(1)) };
        set_text(&mut data.szTip, "Smart Pomodoro");
        unsafe {
            Shell_NotifyIconW(NIM_ADD, &data);
        }
    }

    pub fn tooltip(self, text: &str) {
        let mut data = self.data();
        data.uFlags = NIF_TIP;
        set_text(&mut data.szTip, text);
        unsafe {
            Shell_NotifyIconW(NIM_MODIFY, &data);
        }
    }

    pub fn notify(self, title: &str, text: &str) {
        let mut data = self.data();
        data.uFlags = NIF_INFO;
        data.dwInfoFlags = NIIF_INFO | NIIF_NOSOUND | NIIF_RESPECT_QUIET_TIME;
        set_text(&mut data.szInfoTitle, title);
        set_text(&mut data.szInfo, text);
        unsafe {
            Shell_NotifyIconW(NIM_MODIFY, &data);
        }
    }
}

fn set_text(buffer: &mut [u16], text: &str) {
    let count = buffer.len().saturating_sub(1);
    for (out, ch) in buffer[..count].iter_mut().zip(text.encode_utf16()) {
        *out = ch;
    }
}

impl Tray {
    pub fn new(ctx: &egui::Context, tx: Sender<TrayAction>, title: &str) -> Result<Self> {
        let class = wide(CLASS);
        let instance = unsafe { GetModuleHandleW(null()) };
        let wc = WNDCLASSW {
            hInstance: instance,
            lpszClassName: class.as_ptr(),
            lpfnWndProc: Some(window_proc),
            ..Default::default()
        };
        unsafe {
            RegisterClassW(&wc);
        }
        let window = unsafe {
            CreateWindowExW(
                0,
                class.as_ptr(),
                wide(title).as_ptr(),
                0,
                0,
                0,
                0,
                0,
                null_mut(),
                null_mut(),
                instance,
                null(),
            )
        };
        ensure!(!window.is_null(), "Create the notification area window");
        let mut handler = Box::new(Handler {
            tx,
            ctx: ctx.clone(),
            taskbar_created: unsafe { RegisterWindowMessageW(wide("TaskbarCreated").as_ptr()) },
        });
        // The box stays at a stable address until after the window is destroyed.
        unsafe {
            SetWindowLongPtrW(
                window,
                GWLP_USERDATA,
                (&mut *handler as *mut Handler) as isize,
            );
        }
        let tray = Self {
            window,
            _handler: handler,
        };
        tray.icon().add();
        Ok(tray)
    }
    pub fn icon(&self) -> TrayIcon {
        TrayIcon(self.window as usize)
    }
}

impl Drop for Tray {
    fn drop(&mut self) {
        unsafe {
            Shell_NotifyIconW(NIM_DELETE, &self.icon().data());
            SetWindowLongPtrW(self.window, GWLP_USERDATA, 0);
            DestroyWindow(self.window);
        }
    }
}

unsafe extern "system" fn window_proc(hwnd: HWND, msg: u32, w: WPARAM, l: LPARAM) -> LRESULT {
    unsafe {
        let ptr = GetWindowLongPtrW(hwnd, GWLP_USERDATA) as *const Handler;
        if let Some(h) = ptr.as_ref() {
            if msg == h.taskbar_created {
                TrayIcon(hwnd as usize).add();
                return 0;
            }
            let choice = match (msg, l as u32) {
                (ACTIVATE, _) | (TRAY_EVENT, WM_LBUTTONDBLCLK) => 1,
                (TRAY_EVENT, WM_RBUTTONUP) => menu(hwnd),
                _ => 0,
            };
            match choice {
                1 => {
                    h.ctx
                        .send_viewport_cmd(egui::ViewportCommand::Minimized(false));
                    h.ctx.send_viewport_cmd(egui::ViewportCommand::Focus);
                    let _ = h.tx.send(TrayAction::Show);
                    h.ctx.request_repaint();
                    return 0;
                }
                2 => {
                    let _ = h.tx.send(TrayAction::Toggle);
                    h.ctx.request_repaint();
                    return 0;
                }
                3 => {
                    h.ctx.send_viewport_cmd(egui::ViewportCommand::Close);
                    return 0;
                }
                _ => {}
            }
        }
        DefWindowProcW(hwnd, msg, w, l)
    }
}

unsafe fn menu(hwnd: HWND) -> i32 {
    unsafe {
        let popup = CreatePopupMenu();
        if popup.is_null() {
            return 0;
        }
        AppendMenuW(popup, MF_STRING, 1, wide("Open Smart Pomodoro").as_ptr());
        AppendMenuW(popup, MF_STRING, 2, wide("Start / pause timer").as_ptr());
        AppendMenuW(popup, MF_SEPARATOR, 0, null());
        AppendMenuW(popup, MF_STRING, 3, wide("Quit").as_ptr());
        let mut at = POINT::default();
        GetCursorPos(&mut at);
        SetForegroundWindow(hwnd);
        let result = TrackPopupMenu(
            popup,
            TPM_RETURNCMD | TPM_RIGHTBUTTON,
            at.x,
            at.y,
            0,
            hwnd,
            null(),
        );
        DestroyMenu(popup);
        PostMessageW(hwnd, WM_NULL, 0, 0);
        result
    }
}

pub fn telegram(token: &str, chat: &str, message: &str) -> Result<()> {
    use std::ffi::c_void;
    use windows_sys::Win32::Networking::WinHttp::*;
    struct Handle(*mut c_void);
    impl Handle {
        fn from(ptr: *mut c_void) -> Result<Self> {
            ensure!(!ptr.is_null(), "Windows could not connect to Telegram.");
            Ok(Self(ptr))
        }
    }
    impl Drop for Handle {
        fn drop(&mut self) {
            unsafe {
                WinHttpCloseHandle(self.0);
            }
        }
    }
    let token = token.trim();
    ensure!(
        !token.is_empty()
            && token
                .bytes()
                .all(|c| c.is_ascii_alphanumeric() || b":_-".contains(&c))
            && !chat.trim().is_empty(),
        "Enter a valid bot token and chat ID."
    );
    let body = serde_json::to_vec(&serde_json::json!({"chat_id":chat.trim(),"text":message}))?;
    unsafe {
        let session = Handle::from(WinHttpOpen(
            wide("Smart Pomodoro").as_ptr(),
            WINHTTP_ACCESS_TYPE_AUTOMATIC_PROXY,
            null(),
            null(),
            0,
        ))?;
        WinHttpSetTimeouts(session.0, 5000, 5000, 5000, 5000);
        let connection = Handle::from(WinHttpConnect(
            session.0,
            wide("api.telegram.org").as_ptr(),
            443,
            0,
        ))?;
        let path = wide(format!("/bot{token}/sendMessage"));
        let request = Handle::from(WinHttpOpenRequest(
            connection.0,
            wide("POST").as_ptr(),
            path.as_ptr(),
            null(),
            null(),
            null(),
            WINHTTP_FLAG_SECURE,
        ))?;
        let headers = wide("Content-Type: application/json\r\n");
        ensure!(
            WinHttpSendRequest(
                request.0,
                headers.as_ptr(),
                u32::MAX,
                body.as_ptr().cast(),
                body.len() as u32,
                body.len() as u32,
                0
            ) != 0
                && WinHttpReceiveResponse(request.0, null_mut()) != 0,
            "Telegram did not respond."
        );
        let mut code = 0u32;
        let mut len = 4;
        ensure!(
            WinHttpQueryHeaders(
                request.0,
                WINHTTP_QUERY_STATUS_CODE | WINHTTP_QUERY_FLAG_NUMBER,
                null(),
                (&mut code as *mut u32).cast(),
                &mut len,
                null_mut()
            ) != 0
                && code == 200,
            "Telegram returned HTTP {code}. Check the bot token and chat ID."
        );
    }
    Ok(())
}

pub fn load_schedule(path: &Path) -> Result<egui::ColorImage> {
    let mut reader = image::ImageReader::open(path)?.with_guessed_format()?;
    let mut limits = image::Limits::default();
    limits.max_image_width = Some(12_000);
    limits.max_image_height = Some(12_000);
    limits.max_alloc = Some(256 * 1024 * 1024);
    reader.limits(limits);
    let im = reader
        .decode()
        .context("Read the schedule image")?
        .thumbnail(1800, 1800)
        .into_rgba8();
    Ok(egui::ColorImage::from_rgba_unmultiplied(
        [im.width() as usize, im.height() as usize],
        im.as_raw(),
    ))
}
