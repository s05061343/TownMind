using System.Runtime.InteropServices;
using AgePilot.Core.Planning;
using AgePilot.Core.Automation;
using AgePilot.Vision.Capture;
using AgePilot.Vision.Geometry;

namespace AgePilot.App;

internal sealed class WindowsInputSender : IMouseProbeBackend
{
    private const uint MouseEventLeftDown = 0x0002;  // MOUSEEVENTF_LEFTDOWN
    private const uint MouseEventLeftUp = 0x0004;    // MOUSEEVENTF_LEFTUP
    private const uint MouseEventRightDown = 0x0008; // MOUSEEVENTF_RIGHTDOWN
    private const uint MouseEventRightUp = 0x0010;   // MOUSEEVENTF_RIGHTUP
    private const uint KeyEventExtended = 0x0001;
    private const uint KeyEventKeyUp = 0x0002;
    private const uint KeyEventScanCode = 0x0008;
    private const int ClickSettleMs = 30;
    private const int DragSettleMs = 60;
    private readonly WindowsGameWindowLocator _locator = new();

    public nint CurrentGameWindowHandle => _locator.Find()?.Handle ?? nint.Zero;

    /// <summary>
    /// 點擊前的目標預覽回呼（Claude-in-Chrome 風格 120ms 縮放圈）。
    /// 由 <c>ControlFrameWindow</c> 提供並支援 <see cref="CancellationToken"/> 立即中止。
    /// </summary>
    public Func<int, int, CancellationToken, ValueTask>? BeforeMouseClickAsync { get; set; }

    /// <summary>每次程式移動游標後回報實際座標，讓仲裁器同步死區基準點。</summary>
    public Action<int, int>? OnSyntheticCursorMoved { get; set; }

    public bool TryGetCursor(out MousePoint point, out string status)
    {
        if (!GetCursorPos(out var native)) { point = default; status = $"無法讀取游標位置，Win32={Marshal.GetLastWin32Error()}"; return false; }
        point = new(native.X, native.Y); status = "已讀取游標位置"; return true;
    }

    public bool TryPrepareProbe(MousePoint original, out nint windowHandle, out MousePoint target, out string status)
    {
        var game = _locator.Find();
        if (game is null) { windowHandle = nint.Zero; target = default; status = "滑鼠測試失敗：找不到 AOE2 視窗"; return false; }
        windowHandle = game.Handle;
        if (GetForegroundWindow() != game.Handle)
        {
            _ = SetForegroundWindow(game.Handle);
            Thread.Sleep(80);
        }
        if (GetForegroundWindow() != game.Handle) { target = default; status = "滑鼠測試失敗：無法將 AOE2 切到前景"; return false; }
        if (!GetWindowRect(game.Handle, out var bounds))
        { target = default; status = $"滑鼠測試失敗：無法讀取 AOE2 視窗範圍，Win32={Marshal.GetLastWin32Error()}"; return false; }
        var baseX = Math.Clamp(original.X, bounds.Left + 32, bounds.Right - 32);
        var baseY = Math.Clamp(original.Y, bounds.Top + 2, bounds.Bottom - 2);
        var targetX = baseX + 30 <= bounds.Right - 2 ? baseX + 30 : baseX - 30;
        target = new(targetX, baseY);
        status = "滑鼠測試目標已準備";
        return true;
    }

    public bool TrySetCursor(MousePoint point, out string status)
    {
        if (!SetCursorPos(point.X, point.Y)) { status = $"無法移動游標，Win32={Marshal.GetLastWin32Error()}"; return false; }
        OnSyntheticCursorMoved?.Invoke(point.X, point.Y);
        status = $"游標已移至 {point.X},{point.Y}"; return true;
    }

    public bool TryExecute(VisualToolAction action, NormalizedRect minimap, NormalizedRect commandGrid,
        int gridRows, int gridColumns, out string status)
    {
        if (!MouseCoordinateMapper.TryResolve(action, minimap, commandGrid, gridRows, gridColumns, out var startX, out var startY, out status))
            return false;
        if (action.Tool == VisualToolKind.Drag)
        {
            if (!MouseCoordinateMapper.TryResolve(action with { X = action.EndX, Y = action.EndY }, minimap, commandGrid,
                    gridRows, gridColumns, out var endX, out var endY, out status)) return false;
            return TryDrag(startX, startY, endX, endY, CancellationToken.None, out status);
        }
        return TryClick(startX, startY, action.Tool == VisualToolKind.RightClick, CancellationToken.None, out status);
    }

    /// <summary>
    /// 依序執行具名動作的程序步驟（ADR 0015）。任一步失敗即中止並回報，不繼續送出後續步驟——
    /// 半套序列（例如選了城鎮中心卻沒點到按鈕）會讓遊戲停在未預期狀態。
    /// 每個步驟前都檢查取消，讓使用者的實體輸入可以在數十毫秒內真正中止輸入。
    /// </summary>
    public bool TryExecuteProcedure(GameActionProcedure procedure, NormalizedRect minimap, NormalizedRect commandGrid,
        int gridRows, int gridColumns, out string status, CancellationToken cancellationToken = default,
        Action<string, object?>? reportStep = null)
    {
        var performed = new List<string>();
        foreach (var step in procedure.Steps)
        {
            if (cancellationToken.IsCancellationRequested) { status = "程序已由使用者停止"; return false; }
            reportStep?.Invoke("started", new { kind = step.Kind.ToString(), keys = step.Keys?.Select(key => key.ToString()), step.X, step.Y, step.DelayMs });
            switch (step.Kind)
            {
                case ProcedureStepKind.GameKey:
                    if (step.Keys is null || step.Keys.Count == 0)
                    { status = "程序步驟缺少按鍵"; return false; }
                    if (!TrySendKeys(step.Keys, cancellationToken, out status)) return false;
                    performed.Add(status);
                    reportStep?.Invoke("completed", new { kind = step.Kind.ToString(), status });
                    break;

                case ProcedureStepKind.CommandGridClick:
                    var click = new VisualToolAction(VisualToolKind.LeftClick, VisualCoordinateSpace.CommandGrid,
                        procedure.Description, Row: step.Row, Column: step.Column);
                    if (!MouseCoordinateMapper.TryResolve(click, minimap, commandGrid, gridRows, gridColumns,
                            out var x, out var y, out status)) return false;
                    if (!TryClick(x, y, rightClick: false, cancellationToken, out status)) return false;
                    performed.Add(status);
                    reportStep?.Invoke("completed", new { kind = step.Kind.ToString(), status });
                    break;

                case ProcedureStepKind.WorldClick:
                    if (!TryClick(step.X, step.Y, rightClick: false, cancellationToken, out status)) return false;
                    performed.Add(status);
                    reportStep?.Invoke("completed", new { kind = step.Kind.ToString(), status });
                    break;

                case ProcedureStepKind.MinimapRightClick:
                    // step.X / step.Y 是「小地圖內」的正規化座標，需換算成整個遊戲視窗的正規化座標。
                    var minimapX = minimap.X + Math.Clamp(step.X, 0, 1) * minimap.Width;
                    var minimapY = minimap.Y + Math.Clamp(step.Y, 0, 1) * minimap.Height;
                    if (!TryClick(minimapX, minimapY, rightClick: true, cancellationToken, out status)) return false;
                    performed.Add(status);
                    reportStep?.Invoke("completed", new { kind = step.Kind.ToString(), status });
                    break;

                case ProcedureStepKind.Delay:
                    if (!WaitInterruptible(Math.Clamp(step.DelayMs, 0, 2000), cancellationToken))
                    { status = "程序已由使用者停止"; return false; }
                    reportStep?.Invoke("completed", new { kind = step.Kind.ToString(), step.DelayMs });
                    break;

                default:
                    status = $"未知的程序步驟：{step.Kind}";
                    return false;
            }
        }
        status = performed.Count == 0 ? "程序無需送出輸入" : string.Join("；", performed);
        return true;
    }

    /// <summary>
    /// 送出遊戲按鍵。使用 KEYEVENTF_SCANCODE 而非虛擬鍵碼——許多 DirectInput 遊戲會忽略
    /// 以虛擬鍵碼送出的 SendInput 事件。送出前只檢查前景，不主動搶焦點（ADR 0004）。
    /// </summary>
    public bool TrySendKeys(IReadOnlyList<GameKeyChord> chords, out string status) =>
        TrySendKeys(chords, CancellationToken.None, out status);

    /// <summary>可中斷的按鍵送出，供動態建屋等需要在步驟之間檢查取消的流程使用。</summary>
    public bool TrySendKeys(IReadOnlyList<GameKeyChord> chords, CancellationToken cancellationToken, out string status)
    {
        if (!TryRequireForegroundGame(out _, out status)) return false;
        foreach (var chord in chords)
        {
            if (cancellationToken.IsCancellationRequested) { status = "程序已由使用者停止"; return false; }
            if (!TryBuildChordInputs(chord, out var inputs, out status)) return false;
            var sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
            if (sent != inputs.Length)
            { status = $"按鍵 {chord} 送出失敗：{sent}/{inputs.Length}，Win32={Marshal.GetLastWin32Error()}"; return false; }
            if (!WaitInterruptible(ClickSettleMs, cancellationToken)) { status = "程序已由使用者停止"; return false; }
        }
        status = $"已送出按鍵 {string.Join(" ", chords)}";
        return true;
    }

    /// <summary>修飾鍵 down → 主鍵 down → 主鍵 up → 修飾鍵反序 up。</summary>
    private static bool TryBuildChordInputs(GameKeyChord chord, out Input[] inputs, out string status)
    {
        inputs = [];
        var modifierScanCodes = new List<ushort>();
        foreach (var modifier in chord.Modifiers)
        {
            if (!TryResolveVirtualKey(modifier, out var modifierKey) || !TryScanCode(modifierKey, out var modifierScan))
            { status = $"無法解析修飾鍵：{modifier}"; return false; }
            modifierScanCodes.Add(modifierScan);
        }
        if (!TryResolveVirtualKey(chord.Key, out var virtualKey))
        { status = $"不支援的遊戲按鍵：{chord.Key}"; return false; }
        if (!TryScanCode(virtualKey, out var scanCode))
        { status = $"無法取得按鍵掃描碼：{chord.Key}"; return false; }

        var extended = IsExtendedKey(virtualKey) ? KeyEventExtended : 0;
        var sequence = new List<Input>();
        foreach (var modifierScan in modifierScanCodes)
            sequence.Add(KeyboardInput(modifierScan, KeyEventScanCode));
        sequence.Add(KeyboardInput(scanCode, KeyEventScanCode | extended));
        sequence.Add(KeyboardInput(scanCode, KeyEventScanCode | KeyEventKeyUp | extended));
        for (var index = modifierScanCodes.Count - 1; index >= 0; index--)
            sequence.Add(KeyboardInput(modifierScanCodes[index], KeyEventScanCode | KeyEventKeyUp));

        inputs = sequence.ToArray();
        status = "";
        return true;
    }

    private static bool TryScanCode(ushort virtualKey, out ushort scanCode)
    {
        scanCode = (ushort)MapVirtualKey(virtualKey, 0);
        return scanCode != 0;
    }

    private static bool TryResolveVirtualKey(string key, out ushort virtualKey)
    {
        virtualKey = 0;
        if (key.Length == 1)
        {
            var character = char.ToUpperInvariant(key[0]);
            if (character is >= 'A' and <= 'Z' or >= '0' and <= '9') { virtualKey = character; return true; }
            virtualKey = character switch
            {
                '.' => 0xBE, ',' => 0xBC, '-' => 0xBD, '=' => 0xBB, '[' => 0xDB, ']' => 0xDD,
                ';' => 0xBA, '/' => 0xBF, '\'' => 0xDE, '\\' => 0xDC, _ => 0,
            };
            return virtualKey != 0;
        }
        virtualKey = key.ToUpperInvariant() switch
        {
            "CTRL" => 0x11, "SHIFT" => 0x10, "ALT" => 0x12,
            "ENTER" => 0x0D, "ESCAPE" => 0x1B, "SPACE" => 0x20, "TAB" => 0x09, "DELETE" => 0x2E,
            "BACKSPACE" => 0x08,
            "UP" => 0x26, "DOWN" => 0x28, "LEFT" => 0x25, "RIGHT" => 0x27,
            "HOME" => 0x24, "END" => 0x23, "PAGEUP" => 0x21, "PAGEDOWN" => 0x22,
            _ => 0,
        };
        if (virtualKey != 0) return true;
        if (key.Length is 2 or 3 && key[0] is 'F' or 'f' &&
            int.TryParse(key[1..], out var number) && number is >= 1 and <= 24)
        { virtualKey = (ushort)(0x70 + number - 1); return true; }
        return false;
    }

    private static bool IsExtendedKey(ushort virtualKey) =>
        virtualKey is 0x2E or 0x26 or 0x28 or 0x25 or 0x27 or 0x24 or 0x23 or 0x21 or 0x22;

    /// <summary>把游標移到相對遊戲視窗的正規化座標；移動前後皆檢查取消與前景。</summary>
    public bool TryMoveCursorTo(double normalizedX, double normalizedY,
        CancellationToken cancellationToken, out string status)
    {
        if (cancellationToken.IsCancellationRequested) { status = "程序已由使用者停止"; return false; }
        if (!TryRequireForegroundGame(out var game, out status)) return false;
        return TryMoveCursor(game, normalizedX, normalizedY, out status);
    }

    /// <summary>先顯示目標預覽圈再點擊指定正規化座標；預覽期間被取消就完全不送出按鍵。</summary>
    public bool TryClickAt(double normalizedX, double normalizedY, bool rightClick,
        CancellationToken cancellationToken, out string status) =>
        TryClick(normalizedX, normalizedY, rightClick, cancellationToken, out status);

    /// <summary>先顯示 120ms 目標預覽圈再點擊；預覽期間被取消就完全不送出按鍵。</summary>
    private bool TryClick(double normalizedX, double normalizedY, bool rightClick,
        CancellationToken cancellationToken, out string status)
    {
        if (!TryRequireForegroundGame(out _, out status)) return false;
        if (!TryResolveScreenPoint(normalizedX, normalizedY, out var game, out var screenX, out var screenY, out status)) return false;
        if (!TryShowClickPreview(screenX, screenY, cancellationToken, out status)) return false;
        if (!TryMoveCursor(game, normalizedX, normalizedY, out status)) return false;
        if (cancellationToken.IsCancellationRequested) { status = "程序已由使用者停止"; return false; }

        var flags = rightClick ? new[] { MouseEventRightDown, MouseEventRightUp } : new[] { MouseEventLeftDown, MouseEventLeftUp };
        var inputs = flags.Select(flag => MouseInput(flag)).ToArray();
        var sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
        if (sent != inputs.Length)
        { status = $"滑鼠點擊失敗：{sent}/{inputs.Length}，Win32={Marshal.GetLastWin32Error()}"; return false; }
        status = $"已送出滑鼠{(rightClick ? "右" : "左")}鍵點擊至 {normalizedX:P1},{normalizedY:P1}（視窗={game.Handle}）";
        return true;
    }

    private bool TryDrag(double startX, double startY, double endX, double endY,
        CancellationToken cancellationToken, out string status)
    {
        if (!TryRequireForegroundGame(out _, out status)) return false;
        if (!TryResolveScreenPoint(startX, startY, out var game, out _, out _, out status)) return false;
        if (!TryMoveCursor(game, startX, startY, out status)) return false;
        if (SendInput(1, [MouseInput(MouseEventLeftDown)], Marshal.SizeOf<Input>()) != 1)
        { status = $"拖曳按下失敗，Win32={Marshal.GetLastWin32Error()}"; return false; }
        if (!WaitInterruptible(DragSettleMs, cancellationToken))
        { _ = SendInput(1, [MouseInput(MouseEventLeftUp)], Marshal.SizeOf<Input>()); status = "程序已由使用者停止"; return false; }
        if (!TryMoveCursor(game, endX, endY, out status))
        { _ = SendInput(1, [MouseInput(MouseEventLeftUp)], Marshal.SizeOf<Input>()); return false; }
        if (SendInput(1, [MouseInput(MouseEventLeftUp)], Marshal.SizeOf<Input>()) != 1)
        { status = $"拖曳放開失敗，Win32={Marshal.GetLastWin32Error()}"; return false; }
        status = $"已送出拖曳 {startX:P1},{startY:P1} → {endX:P1},{endY:P1}";
        return true;
    }

    /// <summary>
    /// 取得 AOE2 視窗並確認它已在前景。刻意不呼叫 SetForegroundWindow：
    /// 助手不得在使用者切到其他視窗時搶回焦點，只能中止輸入並回報（ADR 0004）。
    /// </summary>
    private bool TryRequireForegroundGame(out GameWindow game, out string status)
    {
        var found = _locator.Find();
        if (found is null) { game = null!; status = "找不到 AOE2 視窗"; return false; }
        game = found;
        if (GetForegroundWindow() != game.Handle)
        { status = "遊戲視窗已不在前景，中止輸入"; return false; }
        status = "AOE2 已在前景";
        return true;
    }

    private bool TryResolveScreenPoint(double normalizedX, double normalizedY,
        out GameWindow game, out int screenX, out int screenY, out string status)
    {
        screenX = 0;
        screenY = 0;
        var found = _locator.Find();
        if (found is null) { game = null!; status = "找不到 AOE2 視窗"; return false; }
        game = found;
        if (!GetWindowRect(game.Handle, out var bounds))
        {
            status = $"無法讀取 AOE2 視窗範圍，Win32={Marshal.GetLastWin32Error()}";
            return false;
        }
        screenX = bounds.Left + (int)Math.Round((bounds.Right - bounds.Left) * normalizedX);
        screenY = bounds.Top + (int)Math.Round((bounds.Bottom - bounds.Top) * normalizedY);
        status = $"目標螢幕座標 {screenX},{screenY}";
        return true;
    }

    private bool TryMoveCursor(GameWindow game, double normalizedX, double normalizedY, out string status)
    {
        if (!GetWindowRect(game.Handle, out var bounds))
        { status = $"無法讀取 AOE2 視窗範圍，Win32={Marshal.GetLastWin32Error()}"; return false; }
        var x = bounds.Left + (int)Math.Round((bounds.Right - bounds.Left) * normalizedX);
        var y = bounds.Top + (int)Math.Round((bounds.Bottom - bounds.Top) * normalizedY);
        if (!SetCursorPos(x, y)) { status = $"無法移動滑鼠，Win32={Marshal.GetLastWin32Error()}"; return false; }
        if (!GetCursorPos(out var actual) || Math.Abs(actual.X - x) > 2 || Math.Abs(actual.Y - y) > 2)
        { status = $"游標位置讀回不符：目標 {x},{y}，實際 {actual.X},{actual.Y}"; return false; }
        OnSyntheticCursorMoved?.Invoke(x, y);
        status = $"游標已移至 {x},{y}";
        return true;
    }

    private bool TryShowClickPreview(int screenX, int screenY, CancellationToken cancellationToken, out string status)
    {
        status = "";
        if (cancellationToken.IsCancellationRequested) { status = "程序已由使用者停止"; return false; }
        if (BeforeMouseClickAsync is not { } preview) return true;
        try
        {
            preview(screenX, screenY, cancellationToken).AsTask().GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            status = "程序已由使用者停止";
            return false;
        }

        if (cancellationToken.IsCancellationRequested) { status = "程序已由使用者停止"; return false; }
        return true;
    }

    /// <summary>可立即中斷的延遲：取消時回傳 false，呼叫端必須停止後續輸入。</summary>
    private static bool WaitInterruptible(int milliseconds, CancellationToken cancellationToken)
    {
        if (milliseconds <= 0) return !cancellationToken.IsCancellationRequested;
        return !cancellationToken.WaitHandle.WaitOne(milliseconds);
    }

    /// <summary>所有合成輸入都帶上魔數，讓低階 Hook 能區分自家輸入與實體輸入。</summary>
    private static Input MouseInput(uint flags) => new()
    {
        Type = 0,
        Data = new InputUnion
        {
            Mouse = new MouseInputData { Flags = flags, ExtraInfo = CoPilotArbitrator.SyntheticInputMagicTag },
        },
    };

    private static Input KeyboardInput(ushort scanCode, uint flags) => new()
    {
        Type = 1,
        Data = new InputUnion
        {
            Keyboard = new KeyboardInputData
            {
                ScanCode = scanCode,
                Flags = flags,
                ExtraInfo = CoPilotArbitrator.SyntheticInputMagicTag,
            },
        },
    };

    [StructLayout(LayoutKind.Sequential)] private struct Input { public uint Type; public InputUnion Data; }
    [StructLayout(LayoutKind.Explicit, Size = 32)] private struct InputUnion
    {
        [FieldOffset(0)] public MouseInputData Mouse;
        [FieldOffset(0)] public KeyboardInputData Keyboard;
    }
    [StructLayout(LayoutKind.Sequential)] private struct MouseInputData { public int X; public int Y; public uint MouseData; public uint Flags; public uint Time; public nuint ExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] private struct KeyboardInputData { public ushort VirtualKey; public ushort ScanCode; public uint Flags; public uint Time; public nuint ExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] private struct WindowRect { public int Left; public int Top; public int Right; public int Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct CursorPoint { public int X; public int Y; }

    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint inputCount, Input[] inputs, int inputSize);
    [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint code, uint mapType);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(nint window, out WindowRect bounds);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetCursorPos(out CursorPoint point);
}
