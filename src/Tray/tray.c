#define _UNICODE
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <shellapi.h>
#include <shlobj.h>
#include <stdio.h>
#include <wchar.h>

enum Command {
    Capture = 1, Translate, TranslateSelection, TranslateReplace,
    OpenDashboard, OpenFolder, ExitTray
};
enum {
    TrayEvent = WM_APP + 40,
    TrayCommand = WM_APP + 41,
    WorkerCommand = WM_APP + 42,
    WorkerPoll = 1
};

static const wchar_t tray_class[] = L"kakapia.Resident.Tray";
static wchar_t worker_path[32768];
static wchar_t bindings_path[MAX_PATH];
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
    SetTimer(tray_window, WorkerPoll, 50, NULL);
}

static BOOL send_worker(enum Command command)
{
    wchar_t title[64];
    swprintf(title, ARRAYSIZE(title), L"kakapia.Worker.%lu", (unsigned long)worker_pid);
    HWND endpoint = FindWindowExW(HWND_MESSAGE, NULL, NULL, title);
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
        KillTimer(tray_window, WorkerPoll);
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
    if (closing || command < Capture || command > ExitTray)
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

static void tray_menu(HWND window)
{
    HMENU menu = CreatePopupMenu();
    if (!menu)
        return;
    AppendMenuW(menu, MF_STRING, OpenDashboard, L"打开 kakapia");
    AppendMenuW(menu, MF_STRING, Capture, L"开始截图");
    AppendMenuW(menu, MF_STRING, Translate, L"打开翻译");
    AppendMenuW(menu, MF_STRING, OpenFolder, L"打开保存目录");
    AppendMenuW(menu, MF_SEPARATOR, 0, NULL);
    AppendMenuW(menu, MF_STRING, ExitTray, L"退出");
    POINT point;
    GetCursorPos(&point);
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
    case WM_TIMER:
        check_worker();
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
    if (SUCCEEDED(SHGetFolderPathW(NULL, CSIDL_LOCAL_APPDATA, NULL, SHGFP_TYPE_CURRENT, local)))
        swprintf(bindings_path, ARRAYSIZE(bindings_path), L"%ls\\CaptureDesk\\tray-hotkeys.txt", local);
    return TRUE;
}

int WINAPI wWinMain(HINSTANCE instance, HINSTANCE previous, wchar_t *parameters, int show)
{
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
    ExtractIconExW(worker_path, 0, NULL, &icon.hIcon, 1);
    HICON owned_icon = icon.hIcon;
    if (!icon.hIcon)
        icon.hIcon = LoadIconW(NULL, IDI_APPLICATION);
    wcscpy(icon.szTip, L"kakapia");
    Shell_NotifyIconW(NIM_ADD, &icon);

    if (request == Capture || from_login)
        run_command(request);
    else if (from_tray) {
        FILE *config = open_bindings();
        if (config) {
            fclose(config);
            register_hotkeys();
        } else {
            start_worker(L"--hosted 0");
        }
    } else {
        start_worker(L"--hosted start");
    }

    MSG message;
    int status;
    while ((status = GetMessageW(&message, NULL, 0, 0)) > 0) {
        TranslateMessage(&message);
        DispatchMessageW(&message);
    }
    if (owned_icon)
        DestroyIcon(owned_icon);
    CloseHandle(singleton);
    return status < 0 ? 1 : 0;
}
