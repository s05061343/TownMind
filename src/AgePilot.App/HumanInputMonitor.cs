using System.IO;
using System.Runtime.InteropServices;
using AgePilot.Core.Automation;
using AgePilot.Core.Configuration;

namespace AgePilot.App;

/// <summary>
/// 以低階 Hook（WH_MOUSE_LL / WH_KEYBOARD_LL）攔截實體輸入並通報 <see cref="CoPilotArbitrator"/>（ADR 0004）。
///
/// 判定是否為自家合成輸入只看 <c>dwExtraInfo == CoPilotArbitrator.SyntheticInputMagicTag</c>：
/// <c>LLMHF_INJECTED</c> / <c>LLKHF_INJECTED</c> 不足以區分遠端桌面、巨集鍵盤與本程式，
/// 依旗標判定會把合法的人類輸入誤當成合成輸入而錯過讓出時機。
/// </summary>
public sealed class HumanInputMonitor : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const int WhMouseLl = 14;

    private const int WmKeyDown = 0x0100;
    private const int WmSysKeyDown = 0x0104;
    private const int WmQuit = 0x0012;
    private const int WmMouseMove = 0x0200;
    private const int WmLButtonDown = 0x0201;
    private const int WmRButtonDown = 0x0204;
    private const int WmMButtonDown = 0x0207;
    private const int WmMouseWheel = 0x020A;

    private readonly CoPilotArbitrator _arbitrator;
    private readonly Action<TrackedResource, int, int>? _onResourceAnchorHotKey;
    private readonly LowLevelProc _mouseProc;
    private readonly LowLevelProc _keyboardProc;
    private readonly ManualResetEventSlim _installed = new(false);
    private readonly List<HotKeyBinding> _bindings = [];
    private Thread? _thread;
    private nint _mouseHook;
    private nint _keyboardHook;
    private volatile bool _running;
    private volatile string _status = "尚未啟動";
    private bool _disposed;

    public HumanInputMonitor(
        CoPilotArbitrator arbitrator,
        Action<TrackedResource, int, int>? onResourceAnchorHotKey = null)
    {
        _arbitrator = arbitrator ?? throw new ArgumentNullException(nameof(arbitrator));
        _onResourceAnchorHotKey = onResourceAnchorHotKey;
        // 委派必須以欄位保存，否則 GC 回收後 Hook 回呼會觸發 CallbackOnCollectedDelegate 崩潰。
        _mouseProc = MouseHookCallback;
        _keyboardProc = KeyboardHookCallback;
    }

    public bool IsRunning => _running;

    public string Status => _status;

    public bool Start(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_running) return true;

        if (!TryParseBindings(settings, out var reason))
        {
            _status = reason;
            return false;
        }

        _installed.Reset();
        _running = true;
        _thread = new Thread(HookThreadMain)
        {
            IsBackground = true,
            Name = "AgePilot.HumanInputMonitor",
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        if (!_installed.Wait(TimeSpan.FromSeconds(5)) || !_running)
        {
            _running = false;
            Stop();
            if (!_status.StartsWith("低階輸入 Hook", StringComparison.Ordinal))
                _status = "低階輸入 Hook 安裝逾時";
            return false;
        }

        return true;
    }

    public void Stop()
    {
        var thread = _thread;
        _running = false;
        if (thread is not null)
        {
            if (thread != Thread.CurrentThread)
            {
                _ = PostThreadMessage((uint)thread.ManagedThreadId, WmQuit, nint.Zero, nint.Zero);
                _ = thread.Join(TimeSpan.FromSeconds(2));
            }

            _thread = null;
        }

        UninstallHooks();
        _status = "已停止";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        _installed.Dispose();
    }

    private void HookThreadMain()
    {
        var module = GetModuleHandle(null);
        _mouseHook = SetWindowsHookEx(WhMouseLl, _mouseProc, module, 0);
        _keyboardHook = SetWindowsHookEx(WhKeyboardLl, _keyboardProc, module, 0);
        if (_mouseHook == nint.Zero || _keyboardHook == nint.Zero)
        {
            var error = Marshal.GetLastWin32Error();
            UninstallHooks();
            _running = false;
            _status = $"低階輸入 Hook 安裝失敗（Win32={error}）";
            _installed.Set();
            return;
        }

        _status = $"已攔截實體輸入；熱鍵：{string.Join("、", _bindings.Select(binding => binding.Gesture))}";
        _installed.Set();

        while (_running && GetMessage(out var message, nint.Zero, 0, 0) > 0)
        {
            _ = TranslateMessage(ref message);
            _ = DispatchMessage(ref message);
        }

        UninstallHooks();
    }

    private nint MouseHookCallback(int nCode, nint wParam, nint lParam)
    {
        if (nCode < 0) return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        try
        {
            var info = Marshal.PtrToStructure<MsllHookStruct>(lParam);
            if (info.DwExtraInfo != CoPilotArbitrator.SyntheticInputMagicTag)
            {
                switch (wParam.ToInt32())
                {
                    case WmMouseMove:
                        _arbitrator.NotifyHumanInput(HumanInputKind.MouseMove, info.Point.X, info.Point.Y);
                        break;
                    case WmLButtonDown:
                    case WmRButtonDown:
                    case WmMButtonDown:
                        _arbitrator.NotifyHumanInput(HumanInputKind.MouseClick, info.Point.X, info.Point.Y);
                        break;
                    case WmMouseWheel:
                        _arbitrator.NotifyHumanInput(HumanInputKind.MouseWheel, info.Point.X, info.Point.Y);
                        break;
                }
            }
        }
        catch (Exception)
        {
            // Hook 回呼例外絕不可跨越原生邊界；忽略單一事件比讓整個 Hook 鏈崩潰安全。
        }

        return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private nint KeyboardHookCallback(int nCode, nint wParam, nint lParam)
    {
        if (nCode < 0) return CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
        try
        {
            var message = wParam.ToInt32();
            if (message is WmKeyDown or WmSysKeyDown)
            {
                var info = Marshal.PtrToStructure<KbdllHookStruct>(lParam);
                if (info.DwExtraInfo != CoPilotArbitrator.SyntheticInputMagicTag)
                {
                    _arbitrator.NotifyHumanInput(HumanInputKind.Keyboard);
                    DispatchHotKey(info.VkCode);
                }
            }
        }
        catch (Exception)
        {
            // 同上：任何例外都必須吞掉並放行原始輸入。
        }

        return CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
    }

    /// <summary>回呼必須短於 1ms：熱鍵後的實際工作一律丟到執行緒池。</summary>
    private void DispatchHotKey(uint virtualKey)
    {
        foreach (var binding in _bindings)
        {
            if (binding.KeyCode != virtualKey || !AreModifiersDown(binding.Modifiers)) continue;

            if (binding.Resource is not { } resource)
            {
                ThreadPool.QueueUserWorkItem(_ => _arbitrator.HardStop("使用者按下停止熱鍵"));
                return;
            }

            if (_onResourceAnchorHotKey is not { } handler || !GetCursorPos(out var cursor)) return;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { handler(resource, cursor.X, cursor.Y); }
                catch (Exception) { /* 資源錨點回呼失敗不得影響輸入攔截。 */ }
            });
            return;
        }
    }

    private static bool AreModifiersDown(ushort[] modifiers)
    {
        foreach (var modifier in modifiers)
        {
            var pressed = modifier switch
            {
                0x11 => IsDown(0xA2) || IsDown(0xA3), // Ctrl
                0x10 => IsDown(0xA0) || IsDown(0xA1), // Shift
                0x12 => IsDown(0xA4) || IsDown(0xA5), // Alt
                _ => IsDown(modifier),
            };
            if (!pressed) return false;
        }

        return true;
    }

    private static bool IsDown(int virtualKey) => (GetAsyncKeyState(virtualKey) & 0x8000) != 0;

    private bool TryParseBindings(AppSettings settings, out string reason)
    {
        _bindings.Clear();
        try
        {
            _bindings.Add(CreateBinding(settings.AutomationStopHotKey, null));
            _bindings.Add(CreateBinding(settings.AnchorFoodHotKey, TrackedResource.Food));
            _bindings.Add(CreateBinding(settings.AnchorWoodHotKey, TrackedResource.Wood));
            _bindings.Add(CreateBinding(settings.AnchorGoldHotKey, TrackedResource.Gold));
            _bindings.Add(CreateBinding(settings.AnchorStoneHotKey, TrackedResource.Stone));
            reason = "";
            return true;
        }
        catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException)
        {
            _bindings.Clear();
            reason = $"熱鍵設定無法解析：{exception.Message}";
            return false;
        }
    }

    private static HotKeyBinding CreateBinding(string gesture, TrackedResource? resource)
    {
        var hotKey = GlobalHotKeyParser.Parse(gesture);
        var modifiers = new List<ushort>();
        ushort keyCode = 0;
        foreach (var name in hotKey.Keys)
        {
            if (GlobalHotKeyParser.IsModifier(name)) modifiers.Add(ToVirtualKey(name));
            else keyCode = ToVirtualKey(name);
        }

        if (keyCode == 0) throw new InvalidDataException($"熱鍵缺少主要按鍵：{gesture}");
        return new HotKeyBinding(resource, keyCode, [.. modifiers], gesture);
    }

    private static ushort ToVirtualKey(string name)
    {
        if (name.Length == 1)
        {
            var character = char.ToUpperInvariant(name[0]);
            if (character is >= 'A' and <= 'Z' or >= '0' and <= '9') return character;
            return character switch
            {
                '.' => 0xBE, '-' => 0xBD, '=' => 0xBB, _ => throw new InvalidDataException($"不支援的熱鍵按鍵：{name}"),
            };
        }

        var named = name.ToUpperInvariant() switch
        {
            "CTRL" => 0x11, "SHIFT" => 0x10, "ALT" => 0x12,
            "ENTER" => 0x0D, "ESCAPE" => 0x1B, "SPACE" => 0x20, "TAB" => 0x09,
            "UP" => 0x26, "DOWN" => 0x28, "LEFT" => 0x25, "RIGHT" => 0x27,
            "HOME" => 0x24, "END" => 0x23, "PAGEUP" => 0x21, "PAGEDOWN" => 0x22,
            _ => 0,
        };
        if (named != 0) return (ushort)named;
        if (name.Length is 2 or 3 && name[0] is 'F' or 'f' &&
            int.TryParse(name[1..], out var number) && number is >= 1 and <= 24)
            return (ushort)(0x70 + number - 1);
        throw new InvalidDataException($"不支援的熱鍵按鍵：{name}");
    }

    private void UninstallHooks()
    {
        if (_mouseHook != nint.Zero)
        {
            _ = UnhookWindowsHookEx(_mouseHook);
            _mouseHook = nint.Zero;
        }

        if (_keyboardHook != nint.Zero)
        {
            _ = UnhookWindowsHookEx(_keyboardHook);
            _keyboardHook = nint.Zero;
        }
    }

    private sealed record HotKeyBinding(TrackedResource? Resource, ushort KeyCode, ushort[] Modifiers, string Gesture);

    private delegate nint LowLevelProc(int nCode, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MsllHookStruct
    {
        public NativePoint Point;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public nuint DwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KbdllHookStruct
    {
        public uint VkCode;
        public uint ScanCode;
        public uint Flags;
        public uint Time;
        public nuint DwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMessage
    {
        public nint Hwnd;
        public uint Message;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public NativePoint Point;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetWindowsHookEx(int idHook, LowLevelProc callback, nint module, uint threadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(nint hook);

    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern int GetMessage(out NativeMessage message, nint window, uint filterMin, uint filterMax);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage(ref NativeMessage message);

    [DllImport("user32.dll")]
    private static extern nint DispatchMessage(ref NativeMessage message);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostThreadMessage(uint threadId, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint GetModuleHandle(string? moduleName);
}
