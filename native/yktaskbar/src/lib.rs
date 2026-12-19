//! yktaskbar.dll — Yunus Kurt Yönetim Paneli's taskbar painter for Windows 11.
//!
//! Follows the approach of TranslucentTB's ExplorerTAP (GPL-3.0, https://github.com/TranslucentTB/TranslucentTB):
//! the panel loads this DLL into Explorer with a window hook; inside Explorer it registers itself as a XAML
//! diagnostics "TAP" (InitializeXamlDiagnosticsEx), watches the taskbar's XAML tree for the rectangles named
//! "BackgroundFill" and "BackgroundStroke", and repaints them when the panel asks. Unlike ExplorerTAP it needs no
//! C++/WinRT: brushes are made and set through the diagnostics interface itself (IVisualTreeService2).
//!
//! The panel talks to it by posting to the message-only window "YKTaskbarTAP" in Explorer:
//!   WM_APP+1  wparam = taskbar HWND (0 = every taskbar), lparam = 0xAARRGGBB, or -1 for Windows' own look
//!   WM_APP+2  wparam = taskbar HWND (0 = every taskbar), lparam = 1 show / 0 hide the top border line
//!   WM_APP+3  wparam = the panel's process id: when it ends, every taskbar goes back to Windows' own look

#![allow(non_snake_case, clippy::missing_safety_doc)]

use std::collections::HashMap;
use std::ffi::c_void;
use std::sync::Mutex;
use std::sync::atomic::{AtomicIsize, Ordering};

use windows::Win32::Foundation::*;
use windows::Win32::System::Com::*;
use windows::Win32::System::LibraryLoader::*;
use windows::Win32::System::Ole::*;
use windows::Win32::System::SystemServices::DLL_PROCESS_ATTACH;
use windows::Win32::System::Threading::*;
use windows::Win32::System::SystemInformation::GetTickCount;
use windows::Win32::UI::WindowsAndMessaging::*;
use windows::core::*;

// ------------------------------------------------------------------ XAML diagnostics (xamlOM.h)
type InstanceHandle = u64;

#[repr(C)]
pub struct SourceInfo { FileName: *mut u16, LineNumber: u32, ColumnNumber: u32, CharPosition: u32, Hash: *mut u16 }
#[repr(C)]
pub struct VisualElement { Handle: InstanceHandle, SrcInfo: SourceInfo, Type: *mut u16, Name: *mut u16, NumChildren: u32 }
#[repr(C)]
pub struct PropertyChainSource { Handle: InstanceHandle, TargetType: *mut u16, Name: *mut u16, Source: i32, SrcInfo: SourceInfo }
#[repr(C)]
pub struct PropertyChainValue {
    Index: u32, Type: *mut u16, DeclaringType: *mut u16, ValueType: *mut u16, ItemType: *mut u16, Value: *mut u16,
    Overridden: i32, MetadataBits: i64, PropertyName: *mut u16, PropertyChainIndex: u32,
}
const IS_VALUE_HANDLE: i64 = 0x1;
#[repr(C)]
pub struct ParentChildRelation { Parent: InstanceHandle, Child: InstanceHandle, ChildIndex: u32 }

#[interface("18C9E2B6-3F43-4116-9F2B-FF935D7770D2")]
unsafe trait IXamlDiagnostics: IUnknown {
    fn GetDispatcher(&self, out: *mut *mut c_void) -> HRESULT;
    fn GetUiLayer(&self, out: *mut *mut c_void) -> HRESULT;
    fn GetApplication(&self, out: *mut *mut c_void) -> HRESULT;
    fn GetIInspectableFromHandle(&self, handle: InstanceHandle, out: *mut *mut c_void) -> HRESULT;
    fn GetHandleFromIInspectable(&self, object: *mut c_void, out: *mut InstanceHandle) -> HRESULT;
}

#[interface("A593B11A-D17F-48BB-8F66-83910731C8A5")]
unsafe trait IVisualTreeService: IUnknown {
    fn AdviseVisualTreeChange(&self, callback: *mut c_void) -> HRESULT;
    fn UnadviseVisualTreeChange(&self, callback: *mut c_void) -> HRESULT;
    fn GetEnums(&self, count: *mut u32, enums: *mut *mut c_void) -> HRESULT;
    fn CreateInstance(&self, type_name: *mut u16, value: *mut u16, out: *mut InstanceHandle) -> HRESULT;
    fn GetPropertyValuesChain(&self, h: InstanceHandle, sc: *mut u32, s: *mut *mut c_void, pc: *mut u32, p: *mut *mut c_void) -> HRESULT;
    fn SetProperty(&self, h: InstanceHandle, value: InstanceHandle, index: u32) -> HRESULT;
    fn ClearProperty(&self, h: InstanceHandle, index: u32) -> HRESULT;
    fn GetCollectionCount(&self, h: InstanceHandle, count: *mut u32) -> HRESULT;
    fn GetCollectionElements(&self, h: InstanceHandle, start: u32, count: *mut u32, out: *mut *mut c_void) -> HRESULT;
    fn AddChild(&self, parent: InstanceHandle, child: InstanceHandle, index: u32) -> HRESULT;
    fn RemoveChild(&self, parent: InstanceHandle, index: u32) -> HRESULT;
    fn ClearChildren(&self, parent: InstanceHandle) -> HRESULT;
}

#[interface("130F5136-EC43-4F61-89C7-9801A36D2E95")]
unsafe trait IVisualTreeService2: IVisualTreeService {
    fn GetPropertyIndex(&self, object: InstanceHandle, name: PCWSTR, index: *mut u32) -> HRESULT;
    fn GetProperty(&self, object: InstanceHandle, index: u32, value: *mut InstanceHandle) -> HRESULT;
}

#[interface("AA7A8931-80E4-4FEC-8F3B-553F87B4966E")]
unsafe trait IVisualTreeServiceCallback: IUnknown {
    fn OnVisualTreeChange(&self, relation: ParentChildRelation, element: VisualElement, mutation: i32) -> HRESULT;
}

#[interface("BAD9EB88-AE77-4397-B948-5FA2DB0A19EA")]
unsafe trait IVisualTreeServiceCallback2: IVisualTreeServiceCallback {
    fn OnElementStateChanged(&self, element: InstanceHandle, state: i32, context: PCWSTR) -> HRESULT;
}

#[interface("3cbcf1bf-2f76-4e9c-96ab-e84b37972554")]
unsafe trait IDesktopWindowXamlSourceNative: IUnknown {
    fn AttachToWindow(&self, parent: HWND) -> HRESULT;
    fn get_WindowHandle(&self, out: *mut HWND) -> HRESULT;
}

// ------------------------------------------------------------------ state
const CLSID_TAP: GUID = GUID::from_u128(0x4b1f6d2a_9c3e_4f7a_8b5d_59544b544150);   // "YKTAP"
const READY_EVENT: PCWSTR = w!("Local\\YKTaskbarReady");
const WINDOW_CLASS: PCWSTR = w!("YKTaskbarTAP");
const WM_PAINT_TASKBAR: u32 = WM_APP + 1;
const WM_BORDER: u32 = WM_APP + 2;
const WM_WATCH: u32 = WM_APP + 3;
const WM_RESTORE_ALL: u32 = WM_APP + 4;
const DEFAULT: isize = -1;

static MODULE: AtomicIsize = AtomicIsize::new(0);
static WINDOW: AtomicIsize = AtomicIsize::new(0);

#[derive(Default)]
struct Rect {
    fill: bool,            // BackgroundFill (true) or BackgroundStroke (false)
    original: Option<InstanceHandle>,
    taskbar: Option<isize>,
    /// The DesktopWindowXamlSource reported just before it: the tree reports each taskbar's source, then its content.
    source: InstanceHandle,
}

#[derive(Default)]
struct State {
    service: Option<IVisualTreeService2>,
    diagnostics: Option<IXamlDiagnostics>,
    parents: HashMap<InstanceHandle, InstanceHandle>,
    names: HashMap<InstanceHandle, String>,
    sources: Vec<InstanceHandle>,
    last_source: InstanceHandle,
    rects: HashMap<InstanceHandle, Rect>,
    brushes: HashMap<u32, InstanceHandle>,
    fill_index: Option<u32>,
    /// What the panel last asked for, per taskbar (0 = all), so new taskbars get it too.
    wanted: HashMap<isize, isize>,
    border: HashMap<isize, bool>,
}
// COM pointers are only used on Explorer's taskbar thread
unsafe impl Send for State {}

static STATE: Mutex<Option<State>> = Mutex::new(None);

fn with<R>(f: impl FnOnce(&mut State) -> R) -> R {
    let mut guard = STATE.lock().unwrap_or_else(|e| e.into_inner());
    f(guard.get_or_insert_with(State::default))
}

fn log(text: &str) {
    // only while developing: when C:\Users\Public\YKCheck\tap.debug exists
    if std::path::Path::new("C:\\Users\\Public\\YKCheck\\tap.debug").exists() {
        use std::io::Write;
        if let Ok(mut f) = std::fs::OpenOptions::new().create(true).append(true).open("C:\\Users\\Public\\YKCheck\\tap.log") {
            let _ = writeln!(f, "{text}");
        }
    }
}

// ------------------------------------------------------------------ DLL entry points
#[unsafe(no_mangle)]
pub extern "system" fn DllMain(module: HINSTANCE, reason: u32, _: *mut c_void) -> BOOL {
    if reason == DLL_PROCESS_ATTACH {
        MODULE.store(module.0 as isize, Ordering::Relaxed);
        if in_explorer() {
            unsafe {
                let _ = CreateThread(None, 0, Some(install), None, THREAD_CREATION_FLAGS(0), None);
            }
        }
    }
    TRUE
}

fn in_explorer() -> bool {
    let mut buf = [0u16; 260];
    let n = unsafe { GetModuleFileNameW(None, &mut buf) } as usize;
    String::from_utf16_lossy(&buf[..n]).to_lowercase().ends_with("\\explorer.exe")
}

/// The hook only brings the DLL into Explorer; DllMain does the rest.
#[unsafe(no_mangle)]
pub extern "system" fn CallWndProc(code: i32, wparam: WPARAM, lparam: LPARAM) -> LRESULT {
    unsafe { CallNextHookEx(None, code, wparam, lparam) }
}

/// Called by the panel, in the panel's process: loads this DLL into the Explorer that owns `taskbar` and waits,
/// 35 s at most, until it watches the taskbar. 0 = ready.
#[unsafe(no_mangle)]
pub extern "system" fn yk_inject(taskbar: HWND) -> i32 {
    unsafe {
        if !FindWindowExW(Some(HWND_MESSAGE), None, WINDOW_CLASS, PCWSTR::null()).unwrap_or_default().is_invalid() {
            return 0;   // already there
        }
        let Ok(event) = CreateEventW(None, true, false, READY_EVENT) else { return -1 };
        let _ = ResetEvent(event);
        let mut pid = 0;
        let tid = GetWindowThreadProcessId(taskbar, Some(&mut pid));
        let module = HINSTANCE(MODULE.load(Ordering::Relaxed) as *mut c_void);
        let Ok(hook) = SetWindowsHookExW(WH_CALLWNDPROC, Some(CallWndProc), Some(module), tid) else {
            let _ = CloseHandle(event);
            return -2;
        };
        let _ = SendNotifyMessageW(taskbar, WM_NULL, WPARAM(0), LPARAM(0));
        let waited = WaitForSingleObject(event, 35_000);
        let _ = UnhookWindowsHookEx(hook);   // the DLL stays: XAML diagnostics pinned it
        let _ = CloseHandle(event);
        if waited == WAIT_OBJECT_0 { 0 } else { -3 }
    }
}

type InitXamlDiag = unsafe extern "system" fn(PCWSTR, u32, PCWSTR, PCWSTR, GUID, PCWSTR) -> HRESULT;

unsafe extern "system" fn install(_: *mut c_void) -> u32 {
    let ready = || unsafe {
        if let Ok(e) = CreateEventW(None, true, false, READY_EVENT) {
            let _ = SetEvent(e);
            let _ = CloseHandle(e);
        }
    };
    let mut path = [0u16; 1024];
    let module = HMODULE(MODULE.load(Ordering::Relaxed) as *mut c_void);
    let n = unsafe { GetModuleFileNameW(Some(module), &mut path) } as usize;
    let path: Vec<u16> = path[..n].iter().copied().chain([0]).collect();
    let Ok(xaml) = (unsafe { LoadLibraryExW(w!("Windows.UI.Xaml.dll"), None, LOAD_LIBRARY_SEARCH_SYSTEM32) }) else {
        ready();
        return 1;
    };
    let Some(proc) = (unsafe { GetProcAddress(xaml, s!("InitializeXamlDiagnosticsEx")) }) else {
        ready();
        return 2;
    };
    let init: InitXamlDiag = unsafe { std::mem::transmute(proc) };
    let pid = unsafe { GetCurrentProcessId() };
    for attempt in 1..=60u32 {
        // diagnostics can only start once per thread: each attempt gets its own
        let name: Vec<u16> = format!("VisualDiagConnection{attempt}").encode_utf16().chain([0]).collect();
        let path = path.clone();
        let hr = std::thread::spawn(move || unsafe {
            init(PCWSTR(name.as_ptr()), pid, PCWSTR::null(), PCWSTR(path.as_ptr()), CLSID_TAP, PCWSTR::null())
        })
        .join()
        .unwrap_or(E_FAIL);
        log(&format!("InitializeXamlDiagnosticsEx #{attempt}: {hr:?}"));
        if hr.is_ok() {
            return 0;
        }
        std::thread::sleep(std::time::Duration::from_millis(500));
    }
    ready();
    3
}

#[unsafe(no_mangle)]
pub unsafe extern "system" fn DllGetClassObject(clsid: *const GUID, iid: *const GUID, out: *mut *mut c_void) -> HRESULT {
    unsafe {
        *out = std::ptr::null_mut();
        if *clsid != CLSID_TAP {
            return CLASS_E_CLASSNOTAVAILABLE;
        }
        let factory: IClassFactory = Factory.into();
        factory.query(iid, out)
    }
}

#[unsafe(no_mangle)]
pub extern "system" fn DllCanUnloadNow() -> HRESULT {
    S_FALSE
}

// ------------------------------------------------------------------ COM objects
#[implement(IClassFactory)]
struct Factory;

impl IClassFactory_Impl for Factory_Impl {
    fn CreateInstance(&self, outer: Ref<IUnknown>, iid: *const GUID, out: *mut *mut c_void) -> Result<()> {
        if outer.is_some() {
            return Err(CLASS_E_NOAGGREGATION.into());
        }
        log("CreateInstance");
        let site: IObjectWithSite = Site { site: Mutex::new(None) }.into();
        unsafe { site.query(iid, out).ok() }
    }
    fn LockServer(&self, _: BOOL) -> Result<()> {
        Ok(())
    }
}

#[implement(IObjectWithSite, Agile = false)]
struct Site {
    site: Mutex<Option<IUnknown>>,
}

impl IObjectWithSite_Impl for Site_Impl {
    fn SetSite(&self, site: Ref<IUnknown>) -> Result<()> {
        log("SetSite enter");
        let site: Option<IUnknown> = site.cloned();
        log("cloned");
        *self.site.lock().unwrap() = site.clone();
        log("stored");
        let Some(site) = site else { return Ok(()) };
        log("casting");
        let diagnostics: IXamlDiagnostics = match site.cast() { Ok(d) => d, Err(e) => { log(&format!("no IXamlDiagnostics: {e:?}")); return Err(e) } };
        log("got diagnostics");
        let service: IVisualTreeService2 = match site.cast() { Ok(d) => d, Err(e) => { log(&format!("no IVisualTreeService2: {e:?}")); return Err(e) } };
        log("got service");
        with(|s| {
            s.diagnostics = Some(diagnostics);
            s.service = Some(service.clone());
        });
        log("SetSite: diagnostics ready");
        // AdviseVisualTreeChange from another thread (as ExplorerTAP does: it avoids hangs); the callbacks
        // still arrive on the XAML thread
        // the watcher is made here, on the XAML thread; AdviseVisualTreeChange is called from another thread
        // (as ExplorerTAP does: it avoids hangs) and still calls back on the XAML thread
        let callback: IVisualTreeServiceCallback2 = Watcher.into();
        struct Raw(IVisualTreeService2, IVisualTreeServiceCallback2);
        unsafe impl Send for Raw {}
        let raw = Raw(service, callback);
        std::thread::spawn(move || {
            let raw = raw;
            unsafe {
                let _ = CoInitializeEx(None, COINIT_MULTITHREADED);
            }
            let hr = unsafe { raw.0.AdviseVisualTreeChange(raw.1.as_raw()) };
            log(&format!("AdviseVisualTreeChange: {hr:?}"));
            std::mem::forget(raw);   // the service holds the watcher for as long as Explorer runs
            unsafe {
                if let Ok(e) = CreateEventW(None, true, false, READY_EVENT) {
                    let _ = SetEvent(e);
                    let _ = CloseHandle(e);
                }
            }
        });
        Ok(())
    }

    fn GetSite(&self, iid: *const GUID, out: *mut *mut c_void) -> Result<()> {
        match &*self.site.lock().unwrap() {
            Some(site) => unsafe { site.query(iid, out).ok() },
            None => Err(E_FAIL.into()),
        }
    }
}

#[implement(IVisualTreeServiceCallback2, IVisualTreeServiceCallback, Agile = false)]
struct Watcher;

fn take(bstr: *mut u16) -> String {
    if bstr.is_null() {
        return String::new();
    }
    let owned = unsafe { BSTR::from_raw(bstr) };   // ownership is the callee's: dropping frees it
    owned.to_string()
}

impl IVisualTreeServiceCallback_Impl for Watcher_Impl {
    unsafe fn OnVisualTreeChange(&self, relation: ParentChildRelation, element: VisualElement, mutation: i32) -> HRESULT {
        let _ = take(element.SrcInfo.FileName);
        let _ = take(element.SrcInfo.Hash);
        let name = take(element.Name);
        let kind = take(element.Type);
        let result = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| changed(&relation, element.Handle, mutation, &name, &kind)));
        if result.is_err() {
            log("panic in OnVisualTreeChange");
        }
        S_OK
    }
}

impl IVisualTreeServiceCallback2_Impl for Watcher_Impl {
    unsafe fn OnElementStateChanged(&self, _: InstanceHandle, _: i32, _: PCWSTR) -> HRESULT {
        S_OK
    }
}

const ADD: i32 = 0;

fn changed(relation: &ParentChildRelation, handle: InstanceHandle, mutation: i32, name: &str, kind: &str) {
    ensure_window();
    if name.contains("Background") || kind.contains("Taskbar") || kind.contains("DesktopWindowXamlSource") {
        log(&format!("{} {kind} '{name}' {handle} <- {}", if mutation == ADD { "+" } else { "-" }, relation.Parent));
    }
    if mutation != ADD {
        with(|s| {
            s.parents.remove(&handle);
            s.names.remove(&handle);
            s.sources.retain(|&h| h != handle);
            s.rects.remove(&handle);
        });
        return;
    }
    let new_rect = with(|s| {
        if relation.Parent != 0 {
            s.parents.insert(handle, relation.Parent);
        }
        if !name.is_empty() {
            s.names.insert(handle, name.to_string());
        }
        if kind == "Windows.UI.Xaml.Hosting.DesktopWindowXamlSource" {
            s.sources.push(handle);
            s.last_source = handle;
            log(&format!("source {handle}"));
        }
        if kind == "Windows.UI.Xaml.Shapes.Rectangle" && (name == "BackgroundFill" || name == "BackgroundStroke") {
            // only the taskbar's own, inside a TaskbarFrame
            let mut p = relation.Parent;
            let mut inside = false;
            for _ in 0..64 {
                if s.names.get(&p).is_some_and(|n| n == "TaskbarFrame") {
                    inside = true;
                    break;
                }
                match s.parents.get(&p) {
                    Some(&q) => p = q,
                    None => break,
                }
            }
            log(&format!("rect {name} {handle} in frame: {inside}"));
            if inside {
                let source = s.last_source;
                s.rects.insert(handle, Rect { fill: name == "BackgroundFill", source, ..Default::default() });
                return true;
            }
        }
        false
    });
    if new_rect {
        // a new or rebuilt taskbar: give it what the panel asked for
        reapply();
    }
}

// ------------------------------------------------------------------ painting (XAML thread)
fn ensure_window() {
    if WINDOW.load(Ordering::Relaxed) != 0 {
        return;
    }
    unsafe {
        let module = HINSTANCE(MODULE.load(Ordering::Relaxed) as *mut c_void);
        let class = WNDCLASSW { lpfnWndProc: Some(procedure), hInstance: module, lpszClassName: WINDOW_CLASS, ..Default::default() };
        RegisterClassW(&class);
        if let Ok(w) = CreateWindowExW(WINDOW_EX_STYLE(0), WINDOW_CLASS, w!("YKTaskbarTAP"), WINDOW_STYLE(0), 0, 0, 0, 0, Some(HWND_MESSAGE), None, Some(module), None) {
            WINDOW.store(w.0 as isize, Ordering::Relaxed);
            log("window created");
        }
    }
}

unsafe extern "system" fn procedure(window: HWND, message: u32, wparam: WPARAM, lparam: LPARAM) -> LRESULT {
    if (WM_APP..WM_APP + 8).contains(&message) {
        log(&format!("message {:#x} w={:#x} l={:#x}", message, wparam.0, lparam.0));
    }
    let r = std::panic::catch_unwind(|| match message {
        WM_PAINT_TASKBAR => {
            with(|s| {
                if wparam.0 == 0 {
                    s.wanted.clear();
                }
                s.wanted.insert(wparam.0 as isize, lparam.0);
            });
            paint(wparam.0 as isize, lparam.0);
            Some(LRESULT(0))
        }
        WM_BORDER => {
            with(|s| {
                if wparam.0 == 0 {
                    s.border.clear();
                }
                s.border.insert(wparam.0 as isize, lparam.0 != 0);
            });
            border(wparam.0 as isize, lparam.0 != 0);
            Some(LRESULT(0))
        }
        WM_WATCH => {
            watch(wparam.0 as u32);
            Some(LRESULT(0))
        }
        WM_RESTORE_ALL => {
            with(|s| {
                s.wanted.clear();
                s.border.clear();
            });
            paint(0, DEFAULT);
            border(0, true);
            Some(LRESULT(0))
        }
        _ => None,
    });
    match r {
        Ok(Some(result)) => result,
        _ => unsafe { DefWindowProcW(window, message, wparam, lparam) },
    }
}

fn reapply() {
    let (wanted, borders) = with(|s| (s.wanted.clone(), s.border.clone()));
    if let Some(&c) = wanted.get(&0) {
        paint(0, c);
    }
    for (&t, &c) in wanted.iter().filter(|(t, _)| **t != 0) {
        paint(t, c);
    }
    if let Some(&b) = borders.get(&0) {
        border(0, b);
    }
    for (&t, &b) in borders.iter().filter(|(t, _)| **t != 0) {
        border(t, b);
    }
}

/// The taskbar window (Shell_TrayWnd / Shell_SecondaryTrayWnd) whose XAML holds `rect`.
/// No lock is held during the XAML calls: they may call back into OnVisualTreeChange on this same thread.
fn taskbar_of(rect: InstanceHandle) -> Option<isize> {
    let (known, source, diagnostics) = with(|s| {
        let r = s.rects.get(&rect);
        (r.and_then(|r| r.taskbar), r.map(|r| r.source).unwrap_or(0), s.diagnostics.clone())
    });
    if known.is_some() {
        return known;
    }
    if source == 0 {
        return None;
    }
    let diagnostics = diagnostics?;
    unsafe {
        let mut object = std::ptr::null_mut();
        if diagnostics.GetIInspectableFromHandle(source, &mut object).is_err() || object.is_null() {
            log(&format!("source {source}: no object"));
            return None;
        }
        let unknown = IUnknown::from_raw(object);
        let native = unknown.cast::<IDesktopWindowXamlSourceNative>().ok()?;
        let mut island = HWND::default();
        if native.get_WindowHandle(&mut island).is_err() || island.is_invalid() {
            log(&format!("source {source}: no window"));
            return None;
        }
        let t = GetAncestor(island, GA_PARENT).0 as isize;
        with(|s| {
            if let Some(r) = s.rects.get_mut(&rect) {
                r.taskbar = Some(t);
            }
        });
        log(&format!("rect {rect} -> taskbar {t:#x}"));
        Some(t)
    }
}

fn brush(service: &IVisualTreeService2, argb: u32) -> Option<InstanceHandle> {
    if let Some(b) = with(|s| s.brushes.get(&argb).copied()) {
        return Some(b);
    }
    let kind = BSTR::from("Windows.UI.Xaml.Media.SolidColorBrush");
    let value = BSTR::from(format!("#{argb:08X}"));
    let mut handle = 0;
    let hr = unsafe { service.CreateInstance(kind.as_ptr() as *mut u16, value.as_ptr() as *mut u16, &mut handle) };
    log(&format!("brush #{argb:08X}: {hr:?} {handle}"));
    if hr.is_err() {
        return None;
    }
    with(|s| s.brushes.insert(argb, handle));
    Some(handle)
}

fn set_fill(rect: InstanceHandle, value: Option<u32>) {
    let (service, index, original) = with(|s| (s.service.clone(), s.fill_index, s.rects.get(&rect).and_then(|r| r.original)));
    let Some(service) = service else { log("set_fill: no service"); return };
    let index = match index {
        Some(i) => i,
        None => {
            let Some((i, effective)) = property(&service, rect, "Fill") else {
                log("no Fill property");
                return;
            };
            log(&format!("Fill index {i}, current {effective:?}"));
            if effective.is_some() {
                with(|s| {
                    if let Some(r) = s.rects.get_mut(&rect) {
                        r.original = r.original.or(effective);
                    }
                });
            }
            with(|s| s.fill_index = Some(i));
            i
        }
    };
    // remember the system's own brush before the first change
    let original = match original {
        Some(o) => Some(o),
        None => {
            let mut o = 0;
            if unsafe { service.GetProperty(rect, index, &mut o) }.is_ok() && o != 0 {
                with(|s| {
                    if let Some(r) = s.rects.get_mut(&rect) {
                        r.original = Some(o);
                    }
                });
                Some(o)
            } else {
                None
            }
        }
    };
    let target = match value {
        Some(argb) => brush(&service, argb),
        None => original,
    };
    let mut hr = match target {
        Some(b) => unsafe { service.SetProperty(rect, b, index) },
        None => unsafe { service.ClearProperty(rect, index) },
    };
    // A brush nothing used any more (the taskbar was clear for a while) is let go by XAML and its handle goes stale
    // (ERROR_NOT_FOUND): make it again and retry once.
    if hr == HRESULT(0x80070490u32 as i32) {
        if let Some(argb) = value {
            with(|s| s.brushes.remove(&argb));
            if let Some(b) = brush(&service, argb) {
                hr = unsafe { service.SetProperty(rect, b, index) };
            }
        } else {
            hr = unsafe { service.ClearProperty(rect, index) };   // the system's own brush is gone too: let it style itself
        }
    }
    log(&format!("set fill {rect} -> {value:?}: {hr:?}"));
}

/// A property's index and, when it holds an object, the handle of its effective value — read from the
/// property chain (GetPropertyIndex refuses the Shape properties).
fn property(service: &IVisualTreeService2, object: InstanceHandle, name: &str) -> Option<(u32, Option<InstanceHandle>)> {
    let (mut sc, mut sources, mut pc, mut values) = (0u32, std::ptr::null_mut(), 0u32, std::ptr::null_mut());
    let hr = unsafe { service.GetPropertyValuesChain(object, &mut sc, &mut sources, &mut pc, &mut values) };
    if hr.is_err() {
        log(&format!("GetPropertyValuesChain: {hr:?}"));
        return None;
    }
    let mut found: Option<(u32, Option<InstanceHandle>)> = None;
    unsafe {
        let sources = std::slice::from_raw_parts_mut(sources as *mut PropertyChainSource, sc as usize);
        for s in sources.iter() {
            let _ = take(s.TargetType);
            let _ = take(s.Name);
            let _ = take(s.SrcInfo.FileName);
            let _ = take(s.SrcInfo.Hash);
        }
        let values = std::slice::from_raw_parts_mut(values as *mut PropertyChainValue, pc as usize);
        for v in values.iter() {
            let pname = take(v.PropertyName);
            let value = take(v.Value);
            for b in [v.Type, v.DeclaringType, v.ValueType, v.ItemType] {
                let _ = take(b);
            }
            if pname == name && v.Overridden == 0 {
                let handle = if v.MetadataBits & IS_VALUE_HANDLE != 0 { value.parse().ok() } else { None };
                found = Some((v.Index, handle));
            } else if pname == name && found.is_none() {
                found = Some((v.Index, None));
            }
        }
        CoTaskMemFree(Some(sources.as_ptr() as *const c_void));
        CoTaskMemFree(Some(values.as_ptr() as *const c_void));
    }
    found
}

fn rects(fill: bool) -> Vec<InstanceHandle> {
    with(|s| s.rects.iter().filter(|(_, r)| r.fill == fill).map(|(&h, _)| h).collect())
}

fn paint(taskbar: isize, color: isize) {
    log(&format!("paint {taskbar:#x} {color:#x}: {} rects", rects(true).len()));
    for rect in rects(true) {
        if taskbar != 0 && taskbar_of(rect) != Some(taskbar) {
            continue;
        }
        set_fill(rect, if color == DEFAULT { None } else { Some(color as u32) });
    }
}

fn border(taskbar: isize, visible: bool) {
    for rect in rects(false) {
        if taskbar != 0 && taskbar_of(rect) != Some(taskbar) {
            continue;
        }
        set_fill(rect, if visible { None } else { Some(0) });
    }
}

/// When the panel's process ends (closed or crashed), give the taskbars back their own look.
fn watch(pid: u32) {
    unsafe {
        let Ok(process) = OpenProcess(PROCESS_SYNCHRONIZE, false, pid) else { return };
        let mut wait = HANDLE::default();
        let _ = RegisterWaitForSingleObject(&mut wait, process, Some(died), None, INFINITE, WT_EXECUTEONLYONCE);
    }
}

unsafe extern "system" fn died(_: *mut c_void, _: bool) {
    let w = WINDOW.load(Ordering::Relaxed);
    if w != 0 {
        unsafe {
            let _ = PostMessageW(Some(HWND(w as *mut c_void)), WM_RESTORE_ALL, WPARAM(0), LPARAM(0));
        }
    }
}
