using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using AgePilot.Core.Automation;
using AgePilot.Vision.Capture;
using Color = System.Windows.Media.Color;

namespace AgePilot.App;

/// <summary>
/// 遊戲視窗頂部的浮動狀態膠囊（ADR 0019）。視窗套用 <c>WS_EX_NOACTIVATE</c> 並在
/// <c>WM_MOUSEACTIVATE</c> 回傳 <c>MA_NOACTIVATE</c>，因此「停止」按鈕絕不會把焦點
/// 從遊戲搶走，也不會觸發任何確認視窗。
/// </summary>
public partial class StatusPillWindow : Window
{
    private const int WmMouseActivate = 0x0021;
    private const int MaNoActivate = 3;
    private const int TopOffsetPx = 12;

    private static readonly System.Windows.Media.Brush ActiveBrush = new SolidColorBrush(Color.FromRgb(0xE8, 0x7B, 0x35));
    private static readonly System.Windows.Media.Brush YieldedBrush = new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B));
    private static readonly System.Windows.Media.Brush IdleBrush = new SolidColorBrush(Color.FromRgb(0x9C, 0xA3, 0xAF));
    private static readonly System.Windows.Media.Brush StoppedBrush = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));

    private readonly CoPilotArbitrator _arbitrator;
    private readonly WindowsGameWindowLocator _locator = new();

    /// <summary>使用者在 HardStopped 按下「啟動」後觸發；由 Overlay 負責啟用控制器。</summary>
    public event Action? StartRequested;

    public StatusPillWindow(CoPilotArbitrator arbitrator)
    {
        _arbitrator = arbitrator ?? throw new ArgumentNullException(nameof(arbitrator));
        InitializeComponent();
        SourceInitialized += OnSourceInitialized;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        WindowCaptureExclusion.ApplyNoActivate(hwnd);
        _ = WindowCaptureExclusion.TryApply(hwnd);
        HwndSource.FromHwnd(hwnd)?.AddHook(OnWindowMessage);
    }

    private nint OnWindowMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != WmMouseActivate) return nint.Zero;
        // 點擊（含「停止」按鈕）只送到本視窗，永遠不啟用、不搶遊戲焦點。
        handled = true;
        return new nint(MaNoActivate);
    }

    private void OnActionClick(object sender, RoutedEventArgs e)
    {
        if (_arbitrator.State == CoPilotState.HardStopped)
        {
            _arbitrator.Arm("膠囊按鈕啟動");
            StartRequested?.Invoke();
            return;
        }

        // 一鍵停止：直接 HardStop，設計明文禁止跳出任何確認視窗。
        _arbitrator.HardStop("膠囊按鈕停止");
    }

    /// <summary>更新狀態圓點、文字與按鈕；倒數在每次掃描 Tick 重新計算。</summary>
    public void UpdateSnapshot(CoPilotArbitrationSnapshot snapshot, string lastStatus)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => UpdateSnapshot(snapshot, lastStatus)));
            return;
        }

        switch (snapshot.State)
        {
            case CoPilotState.Active:
                StatusDot.Fill = ActiveBrush;
                PillText.Text = $"經濟助手｜{lastStatus}";
                ActionButton.Content = "停止";
                break;

            case CoPilotState.Yielded:
                StatusDot.Fill = YieldedBrush;
                var seconds = (snapshot.ResumeRemaining ?? TimeSpan.Zero).TotalSeconds;
                PillText.Text = $"你正在操作｜{seconds.ToString("0.0", CultureInfo.CurrentCulture)}s 後接手";
                ActionButton.Content = "停止";
                break;

            case CoPilotState.ArmedIdle:
                StatusDot.Fill = IdleBrush;
                PillText.Text = $"經濟助手待命｜{snapshot.Reason}";
                ActionButton.Content = "停止";
                break;

            default:
                StatusDot.Fill = StoppedBrush;
                PillText.Text = "已停止（Ctrl+F10 啟動）";
                ActionButton.Content = "啟動";
                break;
        }
    }

    /// <summary>對齊遊戲視窗頂部水平置中、距頂緣 12px；找不到遊戲視窗時隱藏。</summary>
    public bool TryAlignToGameWindow()
    {
        if (!Dispatcher.CheckAccess()) return false;

        var game = _locator.Find();
        if (game is null || !GetWindowRect(game.Handle, out var bounds))
        {
            Visibility = Visibility.Collapsed;
            return false;
        }

        var dpi = VisualTreeHelper.GetDpi(this);
        var centerX = bounds.Left + (bounds.Right - bounds.Left) / 2.0;
        var left = centerX / dpi.DpiScaleX - Width / 2.0;
        var top = bounds.Top / dpi.DpiScaleY + TopOffsetPx / dpi.DpiScaleY;

        if (Math.Abs(Left - left) < 0.5 && Math.Abs(Top - top) < 0.5)
        {
            if (Visibility != Visibility.Visible) Visibility = Visibility.Visible;
            return true;
        }

        Left = left;
        Top = top;
        Visibility = Visibility.Visible;
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out NativeRect bounds);
}
