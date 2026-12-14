using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Runtime.InteropServices;
using AgePilot.Core;
using AgePilot.Core.Persistence;
using AgePilot.Infrastructure.Diagnostics;
using AgePilot.Core.Configuration;
using System.Windows.Media;
using AgePilot.Core.Automation;
using AgePilot.Core.Planning;
using AgePilot.Infrastructure.Planning;

namespace AgePilot.App;

public partial class OverlayWindow : Window
{
    public event EventHandler<LiveCoachUpdate>? CoachUpdated;
    private const int HotKeyToggleVisibility = 0xA901;
    private const int HotKeyToggleClickThrough = 0xA902;
    private const int HotKeyAutomationStart = 0xA903;
    private const int HotKeyAutomationStop = 0xA904;
    private const int WindowMessageHotKey = 0x0312;
    private const int ExtendedStyleIndex = -20;
    private const int ExtendedStyleTransparent = 0x20;
    private const int ExtendedStyleNoActivate = 0x08000000;
    private const uint ModifierControl = 0x0002;
    private const uint ModifierShift = 0x0004;
    private const uint VirtualKeyA = 0x41;
    private const uint VirtualKeyC = 0x43;

    private readonly CancellationTokenSource _cancellation = new();
    private readonly LiveCoachService _coach;
    private readonly AutomationController _automation;
    private readonly CoPilotArbitrator _arbitrator;
    private readonly HumanInputMonitor _humanInput;
    private readonly UserAnchoredMinimapTargetProvider _resourceTargets;
    private readonly ControlFrameWindow? _controlFrame;
    private readonly StatusPillWindow? _statusPill;
    private readonly AppSettings _settings;
    private readonly LocalJsonLineLogger? _logger;
    private Task? _monitorTask;
    private nint _windowHandle;
    private bool _isClickThrough;
    private string? _currentRecommendationId;
    private bool _stopHotKeyRegistered;
    private double _expandedHeight;

    public OverlayWindow(
        string profilePath,
        AppSettings settings,
        MouseCapabilitySession mouseCapability,
        ISessionRepository? sessionRepository = null,
        LocalJsonLineLogger? logger = null,
        LlamaServerPlanner? sharedPlanner = null,
        UserAnchoredMinimapTargetProvider? resourceTargets = null)
    {
        InitializeComponent();
        _settings = settings;
        _logger = logger;
        _coach = new LiveCoachService(profilePath, settings, settings.ScanIntervalMilliseconds, sessionRepository, logger, sharedPlanner);
        _arbitrator = new CoPilotArbitrator(CoPilotArbitratorOptions.FromSettings(settings));
        _resourceTargets = resourceTargets ?? new UserAnchoredMinimapTargetProvider(settings.ResourceAnchorsPath);
        _controlFrame = settings.EnableControlFrameOverlay ? new ControlFrameWindow() : null;
        _statusPill = settings.EnableStatusPillOverlay ? new StatusPillWindow(_arbitrator) : null;

        // 把 ControlFrameWindow 的 120ms 預覽圈接進輸入層：沒有邊框視窗時維持控制器的
        // 「純等待」節奏，有邊框時由實際的縮放圈取代。
        var controlFrame = _controlFrame;
        var previewDuration = settings.TargetPreviewDurationMs;
        Func<int, int, CancellationToken, ValueTask>? previewClickAsync = controlFrame is null
            ? null
            : (screenX, screenY, cancellationToken) =>
                new ValueTask(controlFrame.ShowTargetPreviewAsync(screenX, screenY, previewDuration, cancellationToken));

        _automation = new AutomationController(settings, mouseCapability, _arbitrator, _resourceTargets,
            captureFrameAsync: _coach.CaptureFrameAsync, previewClickAsync: previewClickAsync, logger: logger);
        _humanInput = new HumanInputMonitor(_arbitrator, OnResourceAnchorHotKey);
        _arbitrator.StateChanged += OnArbitratorStateChanged;
        Loaded += OnLoaded;
        SourceInitialized += OnSourceInitialized;
        Closed += OnClosed;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _expandedHeight = Height;
        if (_statusPill is not null)
        {
            _statusPill.StartRequested += OnPillStartRequested;
            _statusPill.Show();
            _statusPill.UpdateSnapshot(_arbitrator.Snapshot, _automation.LastStatus);
        }
        if (_controlFrame is not null)
        {
            _controlFrame.Show();
            _controlFrame.SetState(_arbitrator.State);
        }
        UpdateCoPilotVisuals();
        // 低階 Hook 安裝最多等待 5 秒，不可卡住 UI 執行緒。
        _ = Task.Run(() =>
        {
            try
            {
                var started = _humanInput.Start(_settings);
                _logger?.Write(started ? "input_monitor.started" : "input_monitor.unavailable",
                    new { status = _humanInput.Status });
            }
            catch (Exception exception)
            {
                _logger?.WriteException("input_monitor.failed", exception);
            }
        });
        _monitorTask = Task.Run(async () =>
        {
            try
            {
                await _coach.RunAsync(UpdateUiAsync, _cancellation.Token);
            }
            catch (OperationCanceledException) when (_cancellation.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                _logger?.WriteException("exception.overlay_monitor", exception, new { source = "LiveCoachService.RunAsync" });
                await Dispatcher.InvokeAsync(() =>
                {
                    _automation.Disable($"監測工作失敗：{exception.Message}");
                    UpdateAutomationUi();
                });
            }
        });
    }

    private Task UpdateUiAsync(LiveCoachUpdate update) => Dispatcher.InvokeAsync(() =>
    {
        CoachUpdated?.Invoke(this, update);
        _automation.Handle(update, DateTimeOffset.UtcNow);
        while (_automation.ConsumePlanningEvent() is { } executionEvent) _coach.ReportExecutionEvent(executionEvent);
        UpdatePlanningUi(update.LlmStatus);
        UpdateCoPilotVisuals();
        WorldStateText.Text = update.Map?.IsUsable == true
            ? $"小地圖：{update.Map.Archetype} · {update.Map.Confidence:P0}"
            : "小地圖：等待可靠地形";
        StatusText.Text = _isClickThrough ? "滑鼠穿透中（Ctrl+Shift+C 解除）" : update.Status;
        UpdateResources(update.State);

        var advice = update.Recommendations.FirstOrDefault();
        _currentRecommendationId = advice?.Id;
        AdviceTitle.Text = update.Plan?.MinorDecision?.Objective ?? advice?.Title ?? update.Plan?.CurrentGoal ?? (update.IsConnected ? "規劃暫時不可用" : "等待遊戲連線");
        AdviceDescription.Text = update.Plan?.MinorDecision?.Reason ?? advice?.Description ?? update.Plan?.Reason ??
            (update.IsConnected ? "沒有需要立即提醒的事項。" : "啟動 AOE2 並進入對局後會自動開始。 ");
        DismissButton.Visibility = advice is null ? Visibility.Collapsed : Visibility.Visible;
        OtherAdviceText.Text = update.Plan is not null
            ? update.Plan.VisualDecision is { } visual && update.Plan.MajorDecision is { } major &&
                update.Plan.MediumDecision is { } medium && update.Plan.MinorDecision is { } minor
                ? $"長期：穩定發展經濟 → {_settings.TargetAge}\n大判斷：{major.Objective}\n中判斷：{medium.Objective}\n小判斷：{minor.Objective}\n操作：{Describe(visual.Action)} · 信心 {visual.Confidence:P0}\n預期：{visual.ExpectedResult}"
                : update.Plan.VisualDecision is { } fallbackVisual
                    ? $"VLM：{fallbackVisual.Assessment}\n操作：{Describe(fallbackVisual.Action)} · 信心 {fallbackVisual.Confidence:P0}\n預期：{fallbackVisual.ExpectedResult}"
                : $"策略：{update.Plan.Strategy} · 目標：{update.Plan.CurrentGoal}{(update.Plan.ReusedAfterPlanningFailure ? "（沿用上一份有效計畫）" : string.Empty)}"
            : update.Recommendations.Count > 1
                ? "其他：" + string.Join("、", update.Recommendations.Skip(1).Select(item => item.Title))
                : string.Empty;
    }).Task;

    private void UpdateResources(GameState? state)
    {
        WoodText.Text = $"W {Format(state?.Wood?.Value)}";
        FoodText.Text = $"F {Format(state?.Food?.Value)}";
        GoldText.Text = $"G {Format(state?.Gold?.Value)}";
        StoneText.Text = $"S {Format(state?.Stone?.Value)}";
        PopulationText.Text = state?.Population?.Value is { } population && state.PopulationCap?.Value is { } cap
            ? $"P {population}/{cap}"
            : "P …";
    }

    private static string Format(int? value) => value?.ToString() ?? "—";

    private static string Describe(GameAction action) => AutomationController.Describe(action);

    private void OnDragWindow(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private void OnDismissAdvice(object sender, RoutedEventArgs e)
    {
        if (_currentRecommendationId is { } id)
        {
            _coach.DismissRecommendation(id);
            _currentRecommendationId = null;
            AdviceTitle.Text = "已略過這項建議";
            AdviceDescription.Text = "條件解除後若再次發生，AgePilot 仍會提醒。";
            DismissButton.Visibility = Visibility.Collapsed;
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _windowHandle = new WindowInteropHelper(this).Handle;
        if (!WindowCaptureExclusion.TryApply(_windowHandle))
            _logger?.Write("overlay.capture_exclusion_failed", new { hwnd = _windowHandle });
        var source = HwndSource.FromHwnd(_windowHandle);
        source?.AddHook(WindowMessageHook);
        var style = GetWindowLongPtr(_windowHandle, ExtendedStyleIndex).ToInt64();
        _ = SetWindowLongPtr(_windowHandle, ExtendedStyleIndex, new nint(style | ExtendedStyleNoActivate));
        _ = RegisterHotKey(_windowHandle, HotKeyToggleVisibility, ModifierControl | ModifierShift, VirtualKeyA);
        _ = RegisterHotKey(_windowHandle, HotKeyToggleClickThrough, ModifierControl | ModifierShift, VirtualKeyC);
        _stopHotKeyRegistered = RegisterAutomationHotKeys();
        AutomationToggleButton.IsEnabled = true;
        UpdateAutomationUi();
    }

    private nint WindowMessageHook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != WindowMessageHotKey)
        {
            return nint.Zero;
        }

        switch (wParam.ToInt32())
        {
            case HotKeyToggleVisibility:
                Visibility = Visibility == Visibility.Visible ? Visibility.Hidden : Visibility.Visible;
                handled = true;
                break;
            case HotKeyToggleClickThrough:
                ToggleClickThrough();
                handled = true;
                break;
            case HotKeyAutomationStart:
                if (!_stopHotKeyRegistered) _automation.Disable("緊急停止熱鍵註冊失敗，禁止啟用");
                else _automation.Enable();
                if (_automation.IsEnabled)
                {
                    FocusGameWindow();
                    SetCompactMode(true);
                }
                UpdateAutomationUi();
                handled = true;
                break;
            case HotKeyAutomationStop:
                _automation.Disable("Ctrl+F12 緊急停止");
                SetCompactMode(false);
                UpdateAutomationUi();
                handled = true;
                break;
        }

        return nint.Zero;
    }

    private void OnToggleClickThrough(object sender, RoutedEventArgs e) => ToggleClickThrough();

    private void OnToggleAutomation(object sender, RoutedEventArgs e)
    {
        if (!_automation.IsEnabled && !_stopHotKeyRegistered)
        { _automation.Disable("緊急停止熱鍵註冊失敗，禁止啟用"); UpdateAutomationUi(); return; }
        _automation.Toggle(requireDashboardPermission: false);
        SetCompactMode(_automation.IsEnabled);
        if (_automation.IsEnabled)
        {
            FocusGameWindow();
        }
        UpdateAutomationUi();
    }

    private void SetCompactMode(bool compact)
    {
        Height = _expandedHeight;
        AdviceTitle.Visibility = Visibility.Visible;
        AdviceDescription.Visibility = Visibility.Visible;
        OtherAdviceText.Visibility = Visibility.Visible;
    }

    private void UpdateAutomationUi()
    {
        AutomationStateText.Text = _automation.IsEnabled ? "自動發展已啟用" : "LLM 規劃預演";
        AutomationStateText.Foreground = new SolidColorBrush(_automation.IsEnabled
            ? System.Windows.Media.Color.FromRgb(127, 166, 106)
            : System.Windows.Media.Color.FromRgb(211, 162, 76));
        AutomationToggleButton.Content = _automation.IsEnabled ? "停止" : "啟用";
        AutomationDetailText.Text = _automation.LastStatus;
        MilitaryStateText.Text = "發展建築／經濟科技：依 GamePlan；軍隊與戰鬥未啟用";
    }

    /// <summary>
    /// 仲裁器事件可能來自低階 Hook 執行緒：只做執行緒切換，實際 UI 更新一律在 Dispatcher 上。
    /// 立即處理可讓 Yielded 的 120ms 淡出與 HardStopped 的隱藏不必等下一個掃描 Tick。
    /// </summary>
    private void OnArbitratorStateChanged(CoPilotArbitrationSnapshot snapshot)
    {
        try
        {
            if (Dispatcher.HasShutdownStarted) return;
            _ = Dispatcher.BeginInvoke(new Action(UpdateCoPilotVisuals));
        }
        catch (InvalidOperationException)
        {
            // 視窗關閉過程中 Dispatcher 已停止接受工作，直接放棄這次視覺更新。
        }
    }

    private void UpdateCoPilotVisuals()
    {
        if (Dispatcher.HasShutdownStarted) return;
        var snapshot = _arbitrator.Snapshot;
        _controlFrame?.TryAlignToGameWindow();
        _controlFrame?.SetState(snapshot.State);
        _statusPill?.TryAlignToGameWindow();
        _statusPill?.UpdateSnapshot(snapshot, _automation.LastStatus);
    }

    /// <summary>膠囊按鈕在 HardStopped 時按「啟動」：重新武裝並直接授權本局輸入。</summary>
    private void OnPillStartRequested()
    {
        if (_automation.IsEnabled) return;
        _automation.Enable(requireDashboardPermission: false);
        UpdateAutomationUi();
        UpdateCoPilotVisuals();
    }

    private void UpdatePlanningUi(AgePilot.Core.Planning.PlannerRuntimeStatus? status)
    {
        UpdateAutomationUi();
        if (status is null) return;
        if (_automation.IsEnabled)
        {
            AutomationDetailText.Text = $"{_automation.LastStatus} · {status.Message}";
            return;
        }
        AutomationStateText.Text = status.Phase == AgePilot.Core.Planning.PlannerRuntimePhase.Ready
            ? "LLM 已就緒"
            : status.Phase == AgePilot.Core.Planning.PlannerRuntimePhase.Planning
                ? "LLM 規劃中"
                : "LLM 規劃預覽";
        AutomationStateText.Foreground = new SolidColorBrush(status.Phase == AgePilot.Core.Planning.PlannerRuntimePhase.Ready
            ? System.Windows.Media.Color.FromRgb(127, 166, 106)
            : status.Phase == AgePilot.Core.Planning.PlannerRuntimePhase.Error
                ? System.Windows.Media.Color.FromRgb(190, 82, 72)
                : System.Windows.Media.Color.FromRgb(211, 162, 76));
        AutomationDetailText.Text = status.Message;
    }

    private void ToggleClickThrough()
    {
        if (_windowHandle == nint.Zero)
        {
            return;
        }

        var style = GetWindowLongPtr(_windowHandle, ExtendedStyleIndex).ToInt64();
        _isClickThrough = !_isClickThrough;
        var updatedStyle = _isClickThrough
            ? style | ExtendedStyleTransparent
            : style & ~ExtendedStyleTransparent;
        _ = SetWindowLongPtr(_windowHandle, ExtendedStyleIndex, new nint(updatedStyle));
        ClickThroughButton.Content = _isClickThrough ? "●" : "◎";
        StatusText.Text = _isClickThrough ? "滑鼠穿透中（Ctrl+Shift+C 解除）" : "監測中";
    }

    /// <summary>
    /// Alt+1~4 資源錨點：把游標所在螢幕座標換算成「小地圖內」的正規化座標（ADR 0021）。
    /// 游標不在小地圖內就拒絕設定，避免把猜測座標當成使用者標記。
    /// </summary>
    private void OnResourceAnchorHotKey(TrackedResource resource, int screenX, int screenY)
    {
        try
        {
            if (_automation.MinimapRegion is not { } minimap)
            {
                _logger?.Write("resource.anchor_rejected", new
                {
                    resource = resource.ToString(),
                    reason = "HUD profile 缺少小地圖區域",
                });
                return;
            }

            var game = new AgePilot.Vision.Capture.WindowsGameWindowLocator().Find();
            if (game is null)
            {
                _logger?.Write("resource.anchor_rejected", new { resource = resource.ToString(), reason = "找不到 AOE2 視窗" });
                return;
            }

            if (!GetWindowRect(game.Handle, out var bounds))
            {
                _logger?.Write("resource.anchor_rejected", new
                {
                    resource = resource.ToString(),
                    reason = $"無法讀取 AOE2 視窗範圍，Win32={Marshal.GetLastWin32Error()}",
                });
                return;
            }

            var width = bounds.Right - bounds.Left;
            var height = bounds.Bottom - bounds.Top;
            if (!UserAnchoredMinimapTargetProvider.TryConvertScreenPointToMinimapNormalized(
                    screenX, screenY, bounds.Left, bounds.Top, width, height,
                    minimap.X, minimap.Y, minimap.Width, minimap.Height,
                    out var normalizedX, out var normalizedY))
            {
                _logger?.Write("resource.anchor_rejected", new
                {
                    resource = resource.ToString(),
                    reason = "游標不在小地圖內",
                    screenX,
                    screenY,
                });
                return;
            }

            _resourceTargets.SetUserAnchor(resource, normalizedX, normalizedY, DateTimeOffset.UtcNow);
            _logger?.Write("resource.anchor_set", new
            {
                resource = resource.ToString(),
                x = normalizedX,
                y = normalizedY,
                persistenceError = _resourceTargets.LastPersistenceError,
            });
        }
        catch (Exception exception)
        {
            _logger?.WriteException("resource.anchor_failed", exception, new { resource = resource.ToString() });
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _automation.Disable("Overlay 已關閉");
        _arbitrator.StateChanged -= OnArbitratorStateChanged;
        if (_statusPill is not null)
        {
            _statusPill.StartRequested -= OnPillStartRequested;
            _statusPill.Close();
        }
        _controlFrame?.Close();
        if (_windowHandle != nint.Zero)
        {
            _ = UnregisterHotKey(_windowHandle, HotKeyToggleVisibility);
            _ = UnregisterHotKey(_windowHandle, HotKeyToggleClickThrough);
            _ = UnregisterHotKey(_windowHandle, HotKeyAutomationStart);
            _ = UnregisterHotKey(_windowHandle, HotKeyAutomationStop);
        }

        _cancellation.Cancel();
        _ = (_monitorTask ?? Task.CompletedTask).ContinueWith(
            _ =>
            {
                _humanInput.Dispose();
                _coach.Dispose();
                _cancellation.Dispose();
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private bool RegisterAutomationHotKeys()
    {
        _ = RegisterConfiguredHotKey(HotKeyAutomationStart, _settings.AutomationStartHotKey);
        return RegisterConfiguredHotKey(HotKeyAutomationStop, _settings.AutomationStopHotKey);
    }

    private bool RegisterConfiguredHotKey(int id, string gesture)
    {
        var chord = GlobalHotKeyParser.Parse(gesture);
        uint modifiers = 0;
        foreach (var key in chord.Keys.Take(chord.Keys.Count - 1))
        {
            if (key.Equals("Ctrl", StringComparison.OrdinalIgnoreCase)) modifiers |= 0x0002;
            if (key.Equals("Shift", StringComparison.OrdinalIgnoreCase)) modifiers |= 0x0004;
            if (key.Equals("Alt", StringComparison.OrdinalIgnoreCase)) modifiers |= 0x0001;
        }
        var primary = chord.Keys[^1];
        uint virtualKey = primary.StartsWith("F", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(primary[1..], out var functionNumber)
            ? (uint)(0x70 + functionNumber - 1)
            : char.ToUpperInvariant(primary[0]);
        return RegisterHotKey(_windowHandle, id, modifiers, virtualKey);
    }

    private static void FocusGameWindow()
    {
        var game = new AgePilot.Vision.Capture.WindowsGameWindowLocator().Find();
        if (game is not null) _ = SetForegroundWindow(game.Handle);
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

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint virtualKey);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(nint window, int id);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(nint window, int index, nint newValue);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint window);
}
