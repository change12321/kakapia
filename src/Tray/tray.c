#define _UNICODE
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <shellapi.h>
#include <shlobj.h>
#include <stdio.h>
#include <wchar.h>

enum Command {
    Capture = 1, Translate, TranslateSelection, TranslateReplace,
    OpenDashboard, OpenFolder, ExitTray, Library
};
enum {
    TrayEvent = WM_APP + 40,
    TrayCommand = WM_APP + 41,
    WorkerCommand = WM_APP + 42
};

static const wchar_t tray_class[] = L"kakapia.Resident.Tray";
static wchar_t worker_path[32768];
static wchar_t bindings_path[MAX_PATH];
static wchar_t settings_path[MAX_PATH];
static HWND tray_window;
static HANDLE worker;
static DWORD worker_pid;
static enum Command pending;
static BOOL closing;
static BOOL hotkeys[4];
static UINT taskbar_created;
static NOTIFYICONDATAW icon;

static void unregister_hotkeys(void)
{
    for (int i = 0; i < 4; i++) {
        if (hotkeys[i])
            UnregisterHotKey(tray_window, Capture + i);
        hotkeys[i] = FALSE;
    }
}

static FILE *open_bindings(void)
{
    FILE *config = _wfopen(bindings_path, L"r");
    if (config) {
        unsigned format;
        if (fscanf(config, "%u", &format) == 1 && format == 2)
            return config;
        fclose(config);
    }
    return NULL;
}

static BOOL starts_minimized(void)
{
    // Older caches lack a startup preference. Let the worker refresh those.
    WIN32_FILE_ATTRIBUTE_DATA settings, cache;
    if (!GetFileAttributesExW(settings_path, GetFileExInfoStandard, &settings) ||
        !GetFileAttributesExW(bindings_path, GetFileExInfoStandard, &cache) ||
        CompareFileTime(&settings.ftLastWriteTime, &cache.ftLastWriteTime) > 0)
        return FALSE;
    FILE *config = open_bindings();
    if (!config)
        return FALSE;
    unsigned show = 1;
    int fields = fscanf(config, "%*u %*u %*u %*u %*u %*u %*u %*u %u", &show);
    fclose(config);
    return fields == 1 && show == 0;
}

static BOOL keep_ready(void)
{
    FILE *config = open_bindings();
    if (!config) return TRUE;
    unsigned mode = 2;
    int ok = fscanf(config, "%*u %*u %*u %*u %*u %*u %*u %*u %*u %u", &mode);
    fclose(config);
    return ok != 1 || mode > 1;
}

static void register_hotkeys(void)
{
    UINT modifiers[4] = {MOD_CONTROL | MOD_ALT, MOD_ALT, MOD_ALT, MOD_ALT};
    UINT keys[4] = {'A', 'Q', 'W', 'E'};
    FILE *config = open_bindings();
    if (config) {
        for (int i = 0; i < 4; i++) {
            UINT modifier, key;
            if (fscanf(config, "%u %u", &modifier, &key) != 2)
                break;
            if (modifier <= 7 && key <= 255) {
                modifiers[i] = modifier;
                keys[i] = key;
            }
        }
        fclose(config);
    }
    for (int i = 0; i < 4; i++)
        hotkeys[i] = keys[i] && RegisterHotKey(tray_window, Capture + i, modifiers[i] | MOD_NOREPEAT, keys[i]);

    wcscpy(icon.szTip, !keys[0] || hotkeys[0] ? L"kakapia" : L"kakapia - 截图热键不可用");
    Shell_NotifyIconW(NIM_MODIFY, &icon);
}

static BOOL create_worker(const wchar_t *arguments, PROCESS_INFORMATION *process)
{
    wchar_t command[32768];
    int length = swprintf(command, ARRAYSIZE(command), L"\"%ls\" %ls", worker_path, arguments);
    if (length < 0 || length >= (int)ARRAYSIZE(command))
        return FALSE;

    STARTUPINFOW startup = {0};
    startup.cb = sizeof(startup);
    if (!CreateProcessW(worker_path, command, NULL, NULL, FALSE, 0, NULL, NULL, &startup, process))
        return FALSE;
    CloseHandle(process->hThread);
    AllowSetForegroundWindow(process->dwProcessId);
    return TRUE;
}

static void start_worker(const wchar_t *argument)
{
    unregister_hotkeys();
    PROCESS_INFORMATION process;
    if (!create_worker(argument, &process)) {
        register_hotkeys();
        MessageBoxW(NULL, L"无法启动 kakapia-worker.exe。请完整解压便携包。", L"kakapia", MB_OK | MB_ICONERROR);
        return;
    }
    worker = process.hProcess;
    worker_pid = process.dwProcessId;
}

static BOOL send_worker(enum Command command)
{
    wchar_t title[64];
    swprintf(title, ARRAYSIZE(title), L"kakapia.Worker.%lu", (unsigned long)worker_pid);
    HWND endpoint = FindWindowExW(HWND_MESSAGE, NULL, NULL, title);
    if (endpoint && (command == Translate || command == TranslateSelection))
        AllowSetForegroundWindow(worker_pid);
    return endpoint && PostMessageW(endpoint, WorkerCommand, command, 0);
}

static void run_command(enum Command command);

static void check_worker(void)
{
    if (!worker)
        return;
    if (WaitForSingleObject(worker, 0) == WAIT_OBJECT_0) {
        CloseHandle(worker);
        worker = NULL;
        worker_pid = 0;
        if (closing) {
            DestroyWindow(tray_window);
            return;
        }
        enum Command next = pending;
        pending = 0;
        if (next)
            run_command(next);
        else
            register_hotkeys();
    } else if (pending && send_worker(pending)) {
        pending = 0;
    }
}

static void run_command(enum Command command)
{
    if (closing || command < Capture || command > Library)
        return;
    if (command == ExitTray) {
        if (worker) {
            closing = TRUE;
            pending = send_worker(command) ? 0 : command;
        } else {
            DestroyWindow(tray_window);
        }
        return;
    }
    if (worker) {
        if (!send_worker(command))
            pending = command;
        return;
    }

    wchar_t arguments[32];
    swprintf(arguments, ARRAYSIZE(arguments), L"--hosted %d", command);
    start_worker(arguments);
}

static void shortcut_label(wchar_t *out, const wchar_t *title, UINT mods, UINT key)
{
    wchar_t label[48] = {0};
    if (!key) { wcscpy(out, title); return; }
    if (!GetKeyNameTextW((LONG)(MapVirtualKeyW(key, MAPVK_VK_TO_VSC) << 16), label, 48))
        swprintf(label, 48, L"VK%u", key);
    swprintf(out, 128, L"%ls\t%ls%ls%ls%ls", title, (mods & MOD_CONTROL) ? L"Ctrl+" : L"",
        (mods & MOD_ALT) ? L"Alt+" : L"", (mods & MOD_SHIFT) ? L"Shift+" : L"", label);
}

static void tray_menu(HWND window)
{
    HMENU menu = CreatePopupMenu();
    if (!menu)
        return;
    UINT mods=3, key='A', tm=1, tk='Q', mode=2;
    FILE *cfg=open_bindings();
    if(cfg){
        if(fscanf(cfg,"%u %u %u %u %*u %*u %*u %*u %*u %u",&mods,&key,&tm,&tk,&mode)<4)
            mode=2;
        fclose(cfg);
    }
    wchar_t cap[128], trans[128];
    shortcut_label(cap,L"▣   开始截图",mods,key);
    shortcut_label(trans,L"文   打开翻译",tm,tk);
    AppendMenuW(menu, MF_STRING, OpenDashboard, mode==0?L"kakapia  ·  节能":mode==1?L"kakapia  ·  均衡":L"kakapia  ·  极速");
    SetMenuDefaultItem(menu, OpenDashboard, FALSE);
    AppendMenuW(menu, MF_SEPARATOR, 0, NULL);
    AppendMenuW(menu, MF_STRING, Capture, cap);
    AppendMenuW(menu, MF_STRING, OpenFolder, L"↗   打开保存目录");
    AppendMenuW(menu, MF_SEPARATOR, 0, NULL);
    AppendMenuW(menu, MF_STRING, Translate, trans);
    AppendMenuW(menu, MF_STRING, Library, L"▤   素材库");
    AppendMenuW(menu, MF_SEPARATOR, 0, NULL);
    AppendMenuW(menu, MF_STRING, ExitTray, L"×   退出");
    POINT point;
    GetCursorPos(&point);
    // Anchor the hidden owner on the taskbar monitor so USER32 uses its menu DPI.
    SetWindowPos(window, NULL, point.x, point.y, 0, 0, SWP_NOACTIVATE | SWP_NOSIZE | SWP_NOZORDER);
    SetForegroundWindow(window);
    UINT command = TrackPopupMenu(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_NONOTIFY,
        point.x, point.y, 0, window, NULL);
    DestroyMenu(menu);
    PostMessageW(window, WM_NULL, 0, 0);
    if (command)
        run_command((enum Command)command);
}

static LRESULT CALLBACK window_proc(HWND window, UINT message, WPARAM value, LPARAM parameter)
{
    if (taskbar_created && message == taskbar_created) {
        Shell_NotifyIconW(NIM_ADD, &icon);
        return 0;
    }
    switch (message) {
    case WM_HOTKEY:
    case TrayCommand:
        run_command((enum Command)value);
        return 0;
    case TrayEvent:
        if (parameter == WM_LBUTTONDBLCLK)
            run_command(OpenDashboard);
        else if (parameter == WM_RBUTTONUP || parameter == WM_CONTEXTMENU)
            tray_menu(window);
        return 0;
    case WM_CLOSE:
        run_command(ExitTray);
        return 0;
    case WM_DESTROY:
        unregister_hotkeys();
        Shell_NotifyIconW(NIM_DELETE, &icon);
        PostQuitMessage(0);
        return 0;
    }
    return DefWindowProcW(window, message, value, parameter);
}

static BOOL prepare_paths(void)
{
    DWORD length = GetModuleFileNameW(NULL, worker_path, ARRAYSIZE(worker_path));
    if (!length || length >= ARRAYSIZE(worker_path))
        return FALSE;
    wchar_t *filename = wcsrchr(worker_path, L'\\');
    if (!filename || (size_t)(filename - worker_path) + 24 >= ARRAYSIZE(worker_path))
        return FALSE;
    wcscpy(filename + 1, L"kakapia-worker.exe");

    wchar_t local[MAX_PATH];
    if (SUCCEEDED(SHGetFolderPathW(NULL, CSIDL_LOCAL_APPDATA, NULL, SHGFP_TYPE_CURRENT, local))) {
        swprintf(bindings_path, ARRAYSIZE(bindings_path), L"%ls\\kakapia\\tray-hotkeys.txt", local);
        swprintf(settings_path, ARRAYSIZE(settings_path), L"%ls\\kakapia\\desktop.json", local);
    }
    return TRUE;
}

int WINAPI wWinMain(HINSTANCE instance, HINSTANCE previous, wchar_t *parameters, int show)
{
    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    (void)previous;
    (void)show;
    if (!prepare_paths())
        return 1;

    int count = 0;
    wchar_t **argv = CommandLineToArgvW(GetCommandLineW(), &count);
    const wchar_t *option = count > 1 ? argv[1] : L"";
    BOOL from_tray = wcscmp(option, L"--tray") == 0;
    BOOL from_login = wcscmp(option, L"--startup") == 0;
    enum Command request = OpenDashboard;
    if (wcscmp(option, L"--capture") == 0)
        request = Capture;
    else if (wcscmp(option, L"--exit") == 0)
        request = ExitTray;
    else if (*option && !from_tray && !from_login) {
        PROCESS_INFORMATION process;
        LocalFree(argv);
        if (!create_worker(parameters, &process))
            return 1;
        WaitForSingleObject(process.hProcess, INFINITE);
        DWORD result = 1;
        GetExitCodeProcess(process.hProcess, &result);
        CloseHandle(process.hProcess);
        return (int)result;
    }
    LocalFree(argv);

    HANDLE singleton = CreateMutexW(NULL, FALSE, L"Local\\kakapia.Resident.Tray");
    if (!singleton)
        return 1;
    if (GetLastError() == ERROR_ALREADY_EXISTS) {
        HWND existing = NULL;
        for (int attempt = 0; attempt < 40 && !existing; attempt++) {
            existing = FindWindowW(tray_class, NULL);
            if (!existing)
                Sleep(25);
        }
        if (existing && !from_tray) {
            DWORD pid = 0;
            GetWindowThreadProcessId(existing, &pid);
            AllowSetForegroundWindow(pid);
            PostMessageW(existing, TrayCommand, request, 0);
        }
        CloseHandle(singleton);
        return existing ? 0 : 1;
    }
    if (request == ExitTray) {
        CloseHandle(singleton);
        return 0;
    }
    HANDLE existing_worker = OpenMutexW(SYNCHRONIZE, FALSE, L"Local\\CaptureDesk.Desktop");
    if (existing_worker) {
        CloseHandle(existing_worker);
        CloseHandle(singleton);
        MessageBoxW(NULL, L"请先从托盘退出正在运行的 kakapia，再打开这个版本。", L"kakapia", MB_OK | MB_ICONINFORMATION);
        return 1;
    }

    WNDCLASSW settings = {0};
    settings.lpfnWndProc = window_proc;
    settings.hInstance = instance;
    settings.lpszClassName = tray_class;
    if (!RegisterClassW(&settings)) {
        CloseHandle(singleton);
        return 1;
    }
    tray_window = CreateWindowExW(WS_EX_TOOLWINDOW, tray_class, L"kakapia", WS_POPUP,
        0, 0, 0, 0, NULL, NULL, instance, NULL);
    if (!tray_window) {
        CloseHandle(singleton);
        return 1;
    }

    taskbar_created = RegisterWindowMessageW(L"TaskbarCreated");
    icon.cbSize = sizeof(icon);
    icon.hWnd = tray_window;
    icon.uID = 1;
    icon.uFlags = NIF_ICON | NIF_MESSAGE | NIF_TIP;
    icon.uCallbackMessage = TrayEvent;
    icon.hIcon = (HICON)LoadImageW(GetModuleHandleW(NULL), MAKEINTRESOURCEW(1), IMAGE_ICON,
        GetSystemMetricsForDpi(SM_CXSMICON, GetDpiForSystem()), GetSystemMetricsForDpi(SM_CYSMICON, GetDpiForSystem()), LR_DEFAULTCOLOR);
    HICON owned_icon = icon.hIcon;
    if (!icon.hIcon)
        icon.hIcon = LoadIconW(NULL, IDI_APPLICATION);
    wcscpy(icon.szTip, L"kakapia");
    Shell_NotifyIconW(NIM_ADD, &icon);

    if (request == Capture || from_login)
        run_command(request);
    else if (from_tray && keep_ready()) start_worker(L"--hosted warm");
    else if (from_tray) {
        // Never load WPF just to rebuild a missing cache at sign-in.
        if (GetFileAttributesW(bindings_path) == INVALID_FILE_ATTRIBUTES &&
            GetFileAttributesW(settings_path) == INVALID_FILE_ATTRIBUTES) {
            wchar_t local[MAX_PATH];
            if (SUCCEEDED(SHGetFolderPathW(NULL, CSIDL_LOCAL_APPDATA, NULL, SHGFP_TYPE_CURRENT, local)))
                swprintf(bindings_path, ARRAYSIZE(bindings_path), L"%ls\\CaptureDesk\\tray-hotkeys.txt", local);
        }
        register_hotkeys();
        // The worker will write the current cache after the first interactive command.
        prepare_paths();
    } else if (starts_minimized()) {
        if (keep_ready()) start_worker(L"--hosted warm");
        else register_hotkeys();
    } else {
        start_worker(L"--hosted start");
    }

    MSG message;
    int status = 0;
    for (;;) {
        // Wait for either process exit or input. Retry only while the worker
        // is starting and its message window is not ready for a command.
        DWORD count_handles = worker ? 1 : 0;
        DWORD result = MsgWaitForMultipleObjectsEx(count_handles, &worker,
            pending ? 50 : INFINITE, QS_ALLINPUT, MWMO_INPUTAVAILABLE);
        if (result == WAIT_FAILED) {
            status = -1;
            break;
        }
        if (result == WAIT_TIMEOUT || (worker && result == WAIT_OBJECT_0))
            check_worker();
        if (PeekMessageW(&message, NULL, 0, 0, PM_REMOVE)) {
            if (message.message == WM_QUIT)
                break;
            TranslateMessage(&message);
            DispatchMessageW(&message);
        }
    }
    if (owned_icon)
        DestroyIcon(owned_icon);
    CloseHandle(singleton);
    return status < 0 ? 1 : 0;
}
