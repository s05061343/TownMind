namespace AgePilot.Core.Automation;

public enum CoPilotState
{
    HardStopped = 0,
    ArmedIdle = 1,
    Active = 2,
    Yielded = 3,
}

public enum HumanInputKind
{
    Keyboard = 0,
    MouseMove = 1,
    MouseClick = 2,
    MouseWheel = 3,
}

public sealed record CoPilotArbitratorOptions(
    int KeyboardResumeDelayMs = 1500,
    int MouseResumeDelayMs = 3000,
    int MouseInterruptDeadzonePx = 15)
{
    public static CoPilotArbitratorOptions FromSettings(Configuration.AppSettings settings) => new(
        Math.Clamp(settings.KeyboardResumeDelayMs, 300, 15000),
        Math.Clamp(settings.MouseResumeDelayMs, 500, 30000),
        Math.Clamp(settings.MouseInterruptDeadzonePx, 3, 100));
}

public sealed record CoPilotArbitrationSnapshot(
    CoPilotState State,
    string Reason,
    TimeSpan? ResumeRemaining,
    HumanInputKind? LastInterruptKind,
    DateTimeOffset UpdatedAt);

/// <summary>
/// 人機輸入仲裁器（ADR 0004 / ADR 0021）。助手只在 <see cref="CoPilotState.Active"/> 時送出輸入；
/// 任何未帶 <see cref="SyntheticInputMagicTag"/> 的實體鍵盤或滑鼠輸入都會讓助手立刻讓出，
/// 靜默期滿後才自動接手。<see cref="CoPilotState.HardStopped"/> 只能由 <see cref="Arm"/> 解除，
/// 一般輸入或 <see cref="Refresh"/> 永不自動恢復。
/// </summary>
public sealed class CoPilotArbitrator
{
    /// <summary>合成輸入標記（ASCII "APIL"）。低階 Hook 以此放行自家 SendInput。</summary>
    public const nuint SyntheticInputMagicTag = 0x4150494C;

    private const string ActiveReason = "經濟助手執行中";
    private const string InitialReason = "尚未啟動（Ctrl+F10 啟動經濟助手）";
    private static readonly TimeSpan SnapshotRefreshThreshold = TimeSpan.FromMilliseconds(100);

    private readonly object _gate = new();
    private readonly CoPilotArbitratorOptions _options;
    private readonly TimeProvider _time;
    private CoPilotState _state = CoPilotState.HardStopped;
    private string _reason = InitialReason;
    private DateTimeOffset? _resumeAt;
    private HumanInputKind? _lastInterruptKind;
    private int? _lastMouseX;
    private int? _lastMouseY;
    private CoPilotArbitrationSnapshot _snapshot;

    public CoPilotArbitrator(CoPilotArbitratorOptions options, TimeProvider? timeProvider = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _time = timeProvider ?? TimeProvider.System;
        _snapshot = new(CoPilotState.HardStopped, InitialReason, null, null, _time.GetUtcNow());
    }

    public CoPilotState State
    {
        get { lock (_gate) return _state; }
    }

    public CoPilotArbitrationSnapshot Snapshot
    {
        get { lock (_gate) return _snapshot; }
    }

    /// <summary>狀態改變或倒數需刷新時觸發（呼叫端應確保非阻塞）。</summary>
    public event Action<CoPilotArbitrationSnapshot>? StateChanged;

    /// <summary>從 ArmedIdle/Active 進入 Yielded 或 HardStopped 時觸發，供 Controller 立即 Cancel 進行中輸入。</summary>
    public event Action<string>? AbortRequested;

    /// <summary>由 Ctrl+F10 或 UI 開關啟用助手：HardStopped -> ArmedIdle。</summary>
    public void Arm(string reason = "使用者啟動經濟助手")
    {
        CoPilotArbitrationSnapshot snapshot;
        lock (_gate)
        {
            _state = CoPilotState.ArmedIdle;
            _reason = reason;
            _resumeAt = null;
            _lastInterruptKind = null;
            snapshot = BuildSnapshotLocked();
        }

        StateChanged?.Invoke(snapshot);
    }

    /// <summary>由 Ctrl+F12 或 StatusPill「停止」觸發：任何狀態 -> HardStopped（無確認窗，永不自動恢復）。</summary>
    public void HardStop(string reason = "使用者緊急停止")
    {
        CoPilotArbitrationSnapshot snapshot;
        bool abort;
        lock (_gate)
        {
            abort = _state != CoPilotState.HardStopped;
            _state = CoPilotState.HardStopped;
            _reason = reason;
            _resumeAt = null;
            snapshot = BuildSnapshotLocked();
        }

        // 一律先釋放鎖再回呼，避免事件處理常式回頭呼叫仲裁器造成死結。
        StateChanged?.Invoke(snapshot);
        if (abort) AbortRequested?.Invoke(reason);
    }

    /// <summary>由 HumanInputMonitor 回報實體鍵盤或滑鼠輸入（僅限非 SyntheticInputMagicTag）。</summary>
    public void NotifyHumanInput(HumanInputKind kind, int? screenX = null, int? screenY = null)
    {
        CoPilotArbitrationSnapshot snapshot;
        string? abortReason;
        lock (_gate)
        {
            // HardStopped 不接受任何輸入喚醒：唯有 Arm() 可以解除。
            if (_state == CoPilotState.HardStopped) return;

            var now = _time.GetUtcNow();
            if (!TryAcceptInputLocked(kind, screenX, screenY)) return;

            var delay = TimeSpan.FromMilliseconds(kind == HumanInputKind.Keyboard
                ? _options.KeyboardResumeDelayMs
                : _options.MouseResumeDelayMs);
            var candidate = now + delay;
            var wasYielded = _state == CoPilotState.Yielded;
            // Max-Deadline：先動滑鼠（3s）再按鍵盤（1.5s）不得把倒數縮短。
            if (!wasYielded || _resumeAt is not { } resumeAt || candidate > resumeAt) _resumeAt = candidate;

            _state = CoPilotState.Yielded;
            _lastInterruptKind = kind;
            _reason = DescribeInterrupt(kind);
            snapshot = BuildSnapshotLocked();
            abortReason = wasYielded ? null : _reason;
        }

        StateChanged?.Invoke(snapshot);
        if (abortReason is not null) AbortRequested?.Invoke(abortReason);
    }

    /// <summary>由主迴圈每個 Tick 呼叫，推進靜默倒數與遊戲就緒狀態轉換。</summary>
    public CoPilotArbitrationSnapshot Refresh(bool isGameReady, string notReadyReason = "等待遊戲就緒")
    {
        CoPilotArbitrationSnapshot snapshot;
        string? abortReason = null;
        bool changed;
        lock (_gate)
        {
            var previous = _snapshot;
            var now = _time.GetUtcNow();
            switch (_state)
            {
                case CoPilotState.HardStopped:
                    break;

                case CoPilotState.Yielded:
                    if (_resumeAt is not { } resumeAt || now >= resumeAt)
                    {
                        _resumeAt = null;
                        _state = isGameReady ? CoPilotState.Active : CoPilotState.ArmedIdle;
                        _reason = isGameReady ? ActiveReason : notReadyReason;
                    }
                    break;

                case CoPilotState.ArmedIdle:
                    if (isGameReady)
                    {
                        _state = CoPilotState.Active;
                        _reason = ActiveReason;
                    }
                    break;

                case CoPilotState.Active:
                    if (!isGameReady)
                    {
                        _state = CoPilotState.ArmedIdle;
                        _reason = notReadyReason;
                        abortReason = notReadyReason;
                    }
                    break;
            }

            snapshot = BuildSnapshotLocked();
            changed = RequiresNotification(previous, snapshot);
        }

        if (changed) StateChanged?.Invoke(snapshot);
        if (abortReason is not null) AbortRequested?.Invoke(abortReason);
        return snapshot;
    }

    /// <summary>記錄目前已知滑鼠基準座標（用於移動距離死區計算，程式移動游標完成後呼叫）。</summary>
    public void SyncCursorBaseline(int screenX, int screenY)
    {
        lock (_gate)
        {
            _lastMouseX = screenX;
            _lastMouseY = screenY;
        }
    }

    /// <summary>滑鼠移動需累積超過死區才視為人類介入；基準點未建立時只記錄不中斷。</summary>
    private bool TryAcceptInputLocked(HumanInputKind kind, int? screenX, int? screenY)
    {
        if (kind == HumanInputKind.MouseMove && screenX is { } moveX && screenY is { } moveY)
        {
            if (_lastMouseX is not { } lastX || _lastMouseY is not { } lastY)
            {
                _lastMouseX = moveX;
                _lastMouseY = moveY;
                return false;
            }

            var dx = moveX - lastX;
            var dy = moveY - lastY;
            var deadzone = _options.MouseInterruptDeadzonePx;
            if ((long)dx * dx + (long)dy * dy < (long)deadzone * deadzone) return false;

            _lastMouseX = moveX;
            _lastMouseY = moveY;
            return true;
        }

        if (screenX is { } x && screenY is { } y)
        {
            _lastMouseX = x;
            _lastMouseY = y;
        }

        // 鍵盤、點擊與滾輪沒有死區：立即讓出。
        return true;
    }

    private static string DescribeInterrupt(HumanInputKind kind) => kind switch
    {
        HumanInputKind.Keyboard => "偵測到實體鍵盤輸入，助手讓出",
        HumanInputKind.MouseMove => "偵測到實體滑鼠移動，助手讓出",
        HumanInputKind.MouseClick => "偵測到實體滑鼠點擊，助手讓出",
        HumanInputKind.MouseWheel => "偵測到實體滑鼠滾輪，助手讓出",
        _ => "偵測到實體輸入，助手讓出",
    };

    private CoPilotArbitrationSnapshot BuildSnapshotLocked()
    {
        var now = _time.GetUtcNow();
        TimeSpan? remaining = _resumeAt is { } resumeAt && resumeAt > now ? resumeAt - now : null;
        _snapshot = new CoPilotArbitrationSnapshot(_state, _reason, remaining, _lastInterruptKind, now);
        return _snapshot;
    }

    /// <summary>只有狀態、原因或可見倒數變動時才回呼，避免每個 Tick 都刷新 UI。</summary>
    private static bool RequiresNotification(CoPilotArbitrationSnapshot previous, CoPilotArbitrationSnapshot current)
    {
        if (previous.State != current.State || !string.Equals(previous.Reason, current.Reason, StringComparison.Ordinal))
            return true;
        var before = previous.ResumeRemaining ?? TimeSpan.Zero;
        var after = current.ResumeRemaining ?? TimeSpan.Zero;
        return (before - after).Duration() >= SnapshotRefreshThreshold;
    }
}
