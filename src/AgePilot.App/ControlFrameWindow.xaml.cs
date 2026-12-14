using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using AgePilot.Core.Automation;
using AgePilot.Vision.Capture;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;

namespace AgePilot.App;

/// <summary>
/// 全螢幕發光邊框（ADR 0019）。視窗本身點擊穿透並排除於畫面擷取之外，
/// 只負責把 <see cref="CoPilotArbitrator"/> 的狀態視覺化，以及在點擊前 120ms
/// 於目標座標顯示縮放預覽圈。
/// </summary>
public partial class ControlFrameWindow : Window
{
    private const int TargetPreviewDiameter = 32;
    private const int DefaultPreviewDurationMs = 120;
    private const int MinimumPreviewDurationMs = 1;
    private const int MaximumPreviewDurationMs = 2000;
    private const int BreathingHalfPeriodMs = 900;

    private readonly WindowsGameWindowLocator _locator = new();
    private readonly DoubleAnimation _breathing = new(0.45, 0.95,
        TimeSpan.FromMilliseconds(BreathingHalfPeriodMs))
    {
        AutoReverse = true,
        RepeatBehavior = RepeatBehavior.Forever,
    };

    private CoPilotState? _state;

    public ControlFrameWindow()
    {
        InitializeComponent();
        TargetPreview.RenderTransform = new ScaleTransform(1, 1)
        {
            CenterX = TargetPreviewDiameter / 2.0,
            CenterY = TargetPreviewDiameter / 2.0,
        };
        SourceInitialized += OnSourceInitialized;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        WindowCaptureExclusion.ApplyClickThrough(hwnd);
        _ = WindowCaptureExclusion.TryApply(hwnd);
    }

    /// <summary>
    /// 依仲裁器狀態切換視覺。同狀態重複呼叫直接返回，避免每個掃描 Tick 重新啟動呼吸動畫。
    /// </summary>
    public void SetState(CoPilotState state)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => SetState(state)));
            return;
        }

        if (_state == state) return;
        _state = state;

        switch (state)
        {
            case CoPilotState.Active:
                ShowInsideGameWindow();
                FrameBorder.BorderThickness = new Thickness(4);
                FrameBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(0xE8, 0x7B, 0x35));
                FrameBorder.BeginAnimation(OpacityProperty, null);
                FrameBorder.Opacity = 0.9;
                FrameBorder.BeginAnimation(OpacityProperty, _breathing);
                break;

            case CoPilotState.ArmedIdle:
                ShowInsideGameWindow();
                FrameBorder.BorderThickness = new Thickness(2);
                FrameBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0xE8, 0x7B, 0x35));
                FrameBorder.BeginAnimation(OpacityProperty, null);
                FrameBorder.Opacity = 1;
                break;

            case CoPilotState.Yielded:
                ShowInsideGameWindow();
                FrameBorder.BeginAnimation(OpacityProperty, null);
                HidePreview();
                // 使用者接管時 120ms 內淡出，畫面完全乾淨才不會有殘影干擾滑鼠操作。
                FrameBorder.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(120)));
                break;

            default:
                FrameBorder.BeginAnimation(OpacityProperty, null);
                HidePreview();
                Visibility = Visibility.Collapsed;
                break;
        }
    }

    private void ShowInsideGameWindow()
    {
        // 先對齊再顯示，避免視窗先閃在 (0,0) 才跳到遊戲邊界；沒有遊戲視窗就不顯示。
        if (!TryAlignToGameWindow())
        {
            Visibility = Visibility.Collapsed;
            return;
        }
        Visibility = Visibility.Visible;
    }

    /// <summary>
    /// 對齊目前鎖定的遊戲視窗邊界。找不到視窗時隱藏，但 HardStopped 已自行隱藏，
    /// 這裡不再重複處理。
    /// </summary>
    public bool TryAlignToGameWindow()
    {
        if (!Dispatcher.CheckAccess()) return false;

        var game = _locator.Find();
        if (game is null || !GetWindowRect(game.Handle, out var bounds))
        {
            if (_state is not CoPilotState.HardStopped) Visibility = Visibility.Collapsed;
            return false;
        }

        var dpi = VisualTreeHelper.GetDpi(this);
        var left = bounds.Left / dpi.DpiScaleX;
        var top = bounds.Top / dpi.DpiScaleY;
        var width = (bounds.Right - bounds.Left) / dpi.DpiScaleX;
        var height = (bounds.Bottom - bounds.Top) / dpi.DpiScaleY;
        if (width <= 0 || height <= 0) return false;

        if (Math.Abs(Left - left) < 0.5 && Math.Abs(Top - top) < 0.5 &&
            Math.Abs(Width - width) < 0.5 && Math.Abs(Height - height) < 0.5)
            return true;

        Left = left;
        Top = top;
        Width = width;
        Height = height;
        return true;
    }

    /// <summary>
    /// 點擊前 120ms 的目標預覽圈。取消時立即隱藏並讓呼叫端的點擊流程中止，
    /// 絕不在游標還停在使用者手上的位置送出點擊。
    /// </summary>
    public async Task ShowTargetPreviewAsync(int screenX, int screenY, int durationMs,
        CancellationToken cancellationToken)
    {
        var duration = durationMs <= 0
            ? DefaultPreviewDurationMs
            : Math.Clamp(durationMs, MinimumPreviewDurationMs, MaximumPreviewDurationMs);

        try
        {
            if (Dispatcher.CheckAccess())
            {
                ShowPreviewCore(screenX, screenY, duration);
            }
            else
            {
                await Dispatcher.InvokeAsync(() => ShowPreviewCore(screenX, screenY, duration));
            }
            await Task.Delay(duration, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 取消時仍要走 finally 立即隱藏預覽圈。
        }
        finally
        {
            if (!Dispatcher.HasShutdownStarted)
            {
                try
                {
                    if (Dispatcher.CheckAccess()) HidePreview();
                    else await Dispatcher.InvokeAsync(HidePreview);
                }
                catch (TaskCanceledException)
                {
                    // 視窗關閉中的 dispatcher 操作直接放棄。
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    private void ShowPreviewCore(int screenX, int screenY, int duration)
    {
        if (PresentationSource.FromVisual(this) is null) return;
        if (!TryAlignToGameWindow()) return;

        var point = PointFromScreen(new Point(screenX, screenY));
        Canvas.SetLeft(TargetPreview, point.X - TargetPreviewDiameter / 2.0);
        Canvas.SetTop(TargetPreview, point.Y - TargetPreviewDiameter / 2.0);
        TargetPreview.Visibility = Visibility.Visible;

        if (TargetPreview.RenderTransform is ScaleTransform scale)
        {
            var grow = new DoubleAnimation(1.4, 1, TimeSpan.FromMilliseconds(duration));
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        }
    }

    private void HidePreview() => TargetPreview.Visibility = Visibility.Collapsed;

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
