using System.Runtime.InteropServices;

namespace AgePilot.App;

/// <summary>
/// Claude-in-Chrome 風格控制 UI 的視窗隔離工具（ADR 0019）。
///
/// 控制邊框與狀態膠囊都必須「看得到、但拍不到」：以
/// <c>SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE)</c> 讓 PrintWindow 與其他
/// 螢幕擷取看不到它們，否則助手自己的 UI 會被 OCR/VLM 當成遊戲畫面的一部分。
/// </summary>
public static class WindowCaptureExclusion
{
    /// <summary><c>WDA_EXCLUDEFROMCAPTURE</c>；Windows 10 2004 以後才支援。</summary>
    public const uint WdaExcludeFromCapture = 0x00000011;

    private const int ExtendedStyleIndex = -20;
    private const long ExtendedStyleTransparent = 0x00000020; // WS_EX_TRANSPARENT
    private const long ExtendedStyleToolWindow = 0x00000080;  // WS_EX_TOOLWINDOW
    private const long ExtendedStyleLayered = 0x00080000;     // WS_EX_LAYERED
    private const long ExtendedStyleNoActivate = 0x08000000;  // WS_EX_NOACTIVATE

    /// <summary>
    /// 套用 <c>SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE)</c>，防止被
    /// PrintWindow / 畫面擷取拍到。失敗時回傳 <c>false</c>，呼叫端應記錄原因而不是假裝成功。
    /// </summary>
    public static bool TryApply(nint hwnd)
    {
        if (hwnd == nint.Zero) return false;
        return SetWindowDisplayAffinity(hwnd, WdaExcludeFromCapture);
    }

    /// <summary>設定 <c>WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE</c> 達成全螢幕點擊穿透。</summary>
    public static void ApplyClickThrough(nint hwnd) => AddExtendedStyles(hwnd,
        ExtendedStyleTransparent | ExtendedStyleLayered | ExtendedStyleToolWindow | ExtendedStyleNoActivate);

    /// <summary>設定 <c>WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW</c> 達成可點擊但不搶奪遊戲焦點。</summary>
    public static void ApplyNoActivate(nint hwnd) =>
        AddExtendedStyles(hwnd, ExtendedStyleNoActivate | ExtendedStyleToolWindow);

    private static void AddExtendedStyles(nint hwnd, long styles)
    {
        if (hwnd == nint.Zero) return;
        var current = GetWindowLongPtr(hwnd, ExtendedStyleIndex).ToInt64();
        _ = SetWindowLongPtr(hwnd, ExtendedStyleIndex, new nint(current | styles));
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowDisplayAffinity(nint hwnd, uint affinity);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(nint hwnd, int index, nint newValue);
}
