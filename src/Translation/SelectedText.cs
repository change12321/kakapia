using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;

namespace Kakapia;

internal static class SelectedText
{
    internal sealed class FocusChangedException()
        : InvalidOperationException("原窗口已失去焦点，请回到原应用选中文字后再按快捷键。");

    internal readonly record struct Target(IntPtr Window, IntPtr Focus, uint Process);

    internal static Target Foreground()
    {
        IntPtr window = GetForegroundWindow();
        uint thread = GetWindowThreadProcessId(window, out uint process);
        var info = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        IntPtr focus = thread != 0 && GetGUIThreadInfo(thread, ref info) ? info.Focus : IntPtr.Zero;
        return new Target(window, focus, process);
    }

    internal static async Task<(string Text, Target? Source)> ReadSelectionAsync()
    {
        var target = Foreground();
        await WaitForKeysAsync();
        // Allow a transient popup to close, but never copy from a different application.
        var current = Foreground();
        for (int i = 0; i < 12 && (current.Window == IntPtr.Zero ||
             target.Window != IntPtr.Zero && current.Window != target.Window); i++)
        {
            await Task.Delay(20);
            current = Foreground();
        }
        if (target.Window == IntPtr.Zero) target = current;
        if (target.Process == Environment.ProcessId && current.Window == target.Window)
        {
            var window = System.Windows.Interop.HwndSource.FromHwnd(current.Window)?.RootVisual as Window;
            if (window == null) throw new FocusChangedException();
            var focused = System.Windows.Input.FocusManager.GetFocusedElement(window)
                ?? System.Windows.Input.Keyboard.FocusedElement;
            string? selected = focused switch
            {
                System.Windows.Controls.TextBox box when Window.GetWindow(box) == window => box.SelectedText,
                System.Windows.Controls.RichTextBox rich when Window.GetWindow(rich) == window => rich.Selection.Text,
                _ => null
            };
            if (!string.IsNullOrWhiteSpace(selected)) return (selected, null);
            throw new FocusChangedException();
        }
        // Alt release and accessibility activation may change the focused child.
        // Recheck the new child before copying, never retry across windows or after sending keys.
        for (int attempt = 0; ; attempt++)
        {
            RequireTarget(target, false);
            var candidate = Foreground();
            if (candidate.Window != target.Window || candidate.Process != target.Process)
                throw new FocusChangedException();
            try
            {
                var text = await InspectAsync(candidate, readText: true);
                RequireTarget(candidate, true);
                if (!string.IsNullOrWhiteSpace(text)) return (text, candidate);
            }
            catch (FocusChangedException) when (attempt < 3)
            {
                await Task.Delay(60);
                continue;
            }
            if (Elevated(candidate.Process) == true && Elevated((uint)Environment.ProcessId) == false)
                throw new InvalidOperationException("管理员窗口未提供选中文字，请手动复制并打开翻译。");
            return (await CopyAfterReleaseAsync(candidate, strictFocus: false), candidate);
        }
    }

    // A slow provider must not block every later request. Bound outstanding native calls.
    private static readonly System.Threading.SemaphoreSlim inspections = new(2, 2);

    private sealed class ProtectedInputException()
        : InvalidOperationException("密码框不支持划词或替换翻译。");

    private static async Task<string?> InspectAsync(Target target, bool readText)
    {
        RequireTarget(target, true);
        if (!inspections.Wait(0))
            throw new InvalidOperationException("仍在检查原窗口，请稍后重试。");
        using var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromMilliseconds(readText ? 250 : 900));
        var stop = timeout.Token;
        var read = Task.Run(() =>
        {
            try { return ReadAccessibleSelection(target, readText, stop); }
            catch (ProtectedInputException) { throw; }
            catch (Exception ex) when (ex is COMException or System.Windows.Automation.ElementNotAvailableException)
            {
                throw new InvalidOperationException("无法确认输入框状态，请重新选择文字。", ex);
            }
            finally { inspections.Release(); }
        });
        try { return await read.WaitAsync(stop); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            _ = read.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
            // A slow TextPattern must not bypass the separate password / focus check.
            if (readText)
            {
                await InspectAsync(target, readText: false);
                RequireTarget(target);
                return null;
            }
            throw new InvalidOperationException("原应用响应超时，未执行复制，请重试。");
        }
    }

    private static string? ReadAccessibleSelection(Target target, bool readText, System.Threading.CancellationToken stop)
    {
        var element = System.Windows.Automation.AutomationElement.FocusedElement;
        if (element == null && readText && target.Focus != IntPtr.Zero)
        {
            RequireTarget(target);
            element = System.Windows.Automation.AutomationElement.FromHandle(target.Focus);
            if (element != null && element.Current.ProcessId != target.Process)
                throw new FocusChangedException();
        }
        if (element == null) throw new FocusChangedException();
        // Browsers often put focus on a child link while the document owns the selection.
        var walker = System.Windows.Automation.TreeWalker.RawViewWalker;
        string? selected = null;
        int depth = 0;
        for (var node = element; node != null && depth++ < 32; node = walker.GetParent(node))
        {
            stop.ThrowIfCancellationRequested();
            if (node.Current.IsPassword) throw new ProtectedInputException();
            if (readText && selected == null)
            {
                try
                {
                    if (!node.TryGetCurrentPattern(System.Windows.Automation.TextPattern.Pattern, out var pattern))
                    {
                        if (new IntPtr(node.Current.NativeWindowHandle) == target.Window) break;
                        continue;
                    }
                    var ranges = ((System.Windows.Automation.TextPattern)pattern).GetSelection();
                    if (ranges.Length is > 0 and <= 32)
                    {
                        var parts = new System.Collections.Generic.List<string>();
                        foreach (var range in ranges)
                        {
                            stop.ThrowIfCancellationRequested();
                            var value = range.GetText(-1);
                            if (!string.IsNullOrWhiteSpace(value)) parts.Add(value);
                        }
                        if (parts.Count > 0) selected = string.Join(Environment.NewLine, parts);
                    }
                }
                catch (Exception ex) when (ex is NotSupportedException or COMException)
                {
                    // Some documents advertise TextPattern but cannot return a selection.
                    // Continue checking ancestors for protected fields before copying.
                }
            }
            if (new IntPtr(node.Current.NativeWindowHandle) == target.Window)
                return node.Current.ProcessId == target.Process ? selected : null;
        }
        return null;
    }

    // A physical Ctrl+C can work even when Windows blocks synthetic input.
    private static bool? Elevated(uint pid)
    {
        using var process = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if (process.IsInvalid || !OpenProcessToken(process, 8, out var token)) return null;
        using (token)
            return GetTokenInformation(token, 20, out int elevation, sizeof(int), out _)
                ? elevation != 0 : null;
    }

    [DllImport("kernel32.dll")]
    private static extern Microsoft.Win32.SafeHandles.SafeProcessHandle OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("advapi32.dll")]
    private static extern bool OpenProcessToken(Microsoft.Win32.SafeHandles.SafeProcessHandle process, uint access,
        out Microsoft.Win32.SafeHandles.SafeAccessTokenHandle token);
    [DllImport("advapi32.dll")]
    private static extern bool GetTokenInformation(Microsoft.Win32.SafeHandles.SafeAccessTokenHandle token,
        int kind, out int value, int length, out int returned);

    internal static async Task<string> CopyAsync(Target target, bool strictFocus)
    {
        RequireTarget(target, strictFocus);
        if (strictFocus && Elevated(target.Process) == true && Elevated((uint)Environment.ProcessId) == false)
            throw new InvalidOperationException("目标窗口以管理员权限运行，无法自动替换。请手动复制到翻译窗口。");
        await WaitForKeysAsync();
        await InspectAsync(target, readText: false);
        return await CopyAfterReleaseAsync(target, strictFocus);
    }

    private static async Task<string> CopyAfterReleaseAsync(Target target, bool strictFocus)
    {
        RequireTarget(target, strictFocus);
        IDataObject? previous = null;
        for (int attempt = 0; ; attempt++)
        {
            try { previous = Clipboard.GetDataObject(); break; }
            catch (COMException) when (attempt < 3) { await Task.Delay(25); }
        }
        RequireTarget(target, true);
        uint baseline = GetClipboardSequenceNumber();
        SendChord('C');
        for (int i = 0; i < 55; i++)
        {
            await Task.Delay(i < 5 ? 10 : 20);
            uint changed = GetClipboardSequenceNumber();
            if (changed == baseline)
            {
                if (strictFocus) RequireTarget(target);
                if (i == 15)
                {
                    await WaitForKeysAsync();
                    await InspectAsync(target, readText: false);
                    RequireTarget(target, true);
                    if (GetClipboardSequenceNumber() == baseline) SendChord((char)0x2D); // Ctrl+Insert
                }
                continue;
            }
            IntPtr owner = GetClipboardOwner();
            GetWindowThreadProcessId(owner, out uint writer);
            if (writer != 0 && writer != target.Process)
                throw new InvalidOperationException("剪贴板由其他应用更新，已取消取词。");

            try
            {
                // Wait briefly for the source window to regain focus after a copy popup.
                if (!strictFocus && writer == target.Process)
                {
                    for (int retry = 0; retry < 10 && Foreground().Window != target.Window; retry++)
                        await Task.Delay(20);
                }
                RequireTarget(target, strictFocus);
                string text = "";
                for (int attempt = 0; attempt < 20; attempt++)
                {
                    if (GetClipboardOwner() != owner)
                        throw new InvalidOperationException("剪贴板内容已更新，已取消取词。");
                    uint before = GetClipboardSequenceNumber();
                    try { text = Clipboard.GetText(); }
                    catch (COMException) when (attempt < 19) { text = ""; }
                    uint after = GetClipboardSequenceNumber();
                    if (GetClipboardOwner() != owner || (after != changed && writer != target.Process))
                        throw new InvalidOperationException("剪贴板内容已更新，已取消取词。");
                    // Delayed rendering can advance the sequence while GetText is reading.
                    changed = after;
                    if (after == before && text.Length > 0)
                    {
                        if (!strictFocus) break;
                        await Task.Delay(25);
                        if (GetClipboardOwner() != owner)
                            throw new InvalidOperationException("剪贴板内容已更新，已取消取词。");
                        if (GetClipboardSequenceNumber() == after) break;
                    }
                    text = "";
                    await Task.Delay(25);
                }
                RequireTarget(target, strictFocus);
                if (string.IsNullOrWhiteSpace(text))
                    throw new InvalidOperationException("没有读到选中的文字。请先选择可复制的文本。");
                return text;
            }
            finally
            {
                if (GetClipboardOwner() == owner)
                    Restore(previous, changed);
            }
        }
        throw new InvalidOperationException("原应用未响应复制，请重新选中文字后再试。");
    }

    internal static async Task PasteAsync(Target target, string original, string result)
    {
        if (!string.Equals(await CopyAsync(target, strictFocus: true), original, StringComparison.Ordinal))
            throw new InvalidOperationException("所选文字已改变，已取消替换。");
        RequireTarget(target);
        var previous = Clipboard.GetDataObject();
        Clipboard.SetText(result);
        uint ownSequence = GetClipboardSequenceNumber();
        try
        {
            RequireTarget(target);
            SendChord('V');
            await Task.Delay(350);
        }
        finally { Restore(previous, ownSequence); }
    }

    private static void Restore(IDataObject? previous, uint unsafeSequence)
    {
        if (GetClipboardSequenceNumber() != unsafeSequence)
            return;
        try
        {
            if (previous == null) Clipboard.Clear();
            else Clipboard.SetDataObject(previous, true);
        }
        catch (ExternalException) { /* 其他应用可能正在使用剪贴板。 */ }
    }

    private static void RequireTarget(Target target, bool strictFocus = true)
    {
        var current = Foreground();
        if (target.Window == IntPtr.Zero || target.Process == Environment.ProcessId
            || current.Window != target.Window || current.Process != target.Process
            || (strictFocus && current.Focus != target.Focus))
            throw new FocusChangedException();
    }

    private static async Task WaitForKeysAsync()
    {
        for (int i = 0; i < 190; i++)
        {
            if ((GetAsyncKeyState(0x10) & 0x8000) == 0 && (GetAsyncKeyState(0x11) & 0x8000) == 0
                && (GetAsyncKeyState(0x12) & 0x8000) == 0)
                return;
            await Task.Delay(10);
        }
        throw new InvalidOperationException("请松开快捷键后重试。");
    }

    private static void SendChord(char key)
    {
        Input Key(ushort vk, uint flags = 0) =>
            new() { Type = 1, Data = new InputData { Keyboard = new KeyboardInput { Key = vk, Flags = flags } } };
        uint extended = key == 0x2D ? 1u : 0u;
        Input[] inputs = [Key(0x11), Key(key, extended), Key(key, extended | 2), Key(0x11, 2)];
        if (SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>()) != inputs.Length)
            throw new InvalidOperationException("目标应用没有接收键盘操作。");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        internal uint Size, Flags;
        internal IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        internal int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        internal uint Type;
        internal InputData Data;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputData
    {
        [FieldOffset(0)] internal KeyboardInput Keyboard;
        [FieldOffset(0)] internal MouseInput Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        internal ushort Key, Scan;
        internal uint Flags, Time;
        internal UIntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        internal int X, Y;
        internal uint Data, Flags, Time;
        internal UIntPtr ExtraInfo;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetClipboardOwner();
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] inputs, int size);
}
