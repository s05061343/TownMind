using System.IO;
using System.Text.Json;

namespace AgePilot.Core.Automation;

public enum ResourceTargetSource
{
    UserMinimapAnchor = 0,
    LocalVisionDetector = 1, // 預留未來 ONNX / 視覺偵測器實作
}

public sealed record ResourceTarget(
    TrackedResource Resource,
    double MinimapNormalizedX,
    double MinimapNormalizedY,
    ResourceTargetSource Source,
    DateTimeOffset UpdatedAt,
    double Confidence = 1.0);

public interface IResourceTargetProvider
{
    bool TryGetTarget(TrackedResource resource, out ResourceTarget target);
    IReadOnlyDictionary<TrackedResource, ResourceTarget> GetAllTargets();
    void SetUserAnchor(TrackedResource resource, double minimapNormalizedX, double minimapNormalizedY, DateTimeOffset updatedAt);
    bool ClearAnchor(TrackedResource resource);
}

/// <summary>
/// 使用者以小地圖熱鍵（預設 <c>Alt+1~4</c>）標記的資源點（ADR 0021 Runtime Maintenance）。
///
/// 這是唯一的資源目標來源：在視覺偵測器落地以前，沒有錨點就不派遣採集，
/// 絕不以「畫面中央」或任何猜測座標代替使用者標記。
/// </summary>
public sealed class UserAnchoredMinimapTargetProvider : IResourceTargetProvider
{
    private const double MinNormalized = 0.02;
    private const double MaxNormalized = 0.98;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly object _gate = new();
    private readonly Dictionary<TrackedResource, ResourceTarget> _targets = [];
    private readonly string? _persistencePath;

    public UserAnchoredMinimapTargetProvider(string? persistencePath = null)
    {
        _persistencePath = string.IsNullOrWhiteSpace(persistencePath) ? null : persistencePath;
        Load();
    }

    /// <summary>最近一次磁碟讀寫失敗的原因。錨點 I/O 失敗不得讓主程式崩潰，但必須留下可診斷的痕跡。</summary>
    public string? LastPersistenceError { get; private set; }

    public bool TryGetTarget(TrackedResource resource, out ResourceTarget target)
    {
        lock (_gate)
        {
            if (_targets.TryGetValue(resource, out var found))
            {
                target = found;
                return true;
            }
        }

        target = null!;
        return false;
    }

    public IReadOnlyDictionary<TrackedResource, ResourceTarget> GetAllTargets()
    {
        lock (_gate) return new Dictionary<TrackedResource, ResourceTarget>(_targets);
    }

    public void SetUserAnchor(TrackedResource resource, double minimapNormalizedX, double minimapNormalizedY,
        DateTimeOffset updatedAt)
    {
        if (!IsInRange(minimapNormalizedX))
            throw new ArgumentOutOfRangeException(nameof(minimapNormalizedX),
                $"小地圖正規化 X 必須介於 {MinNormalized} 與 {MaxNormalized}。");
        if (!IsInRange(minimapNormalizedY))
            throw new ArgumentOutOfRangeException(nameof(minimapNormalizedY),
                $"小地圖正規化 Y 必須介於 {MinNormalized} 與 {MaxNormalized}。");

        lock (_gate)
        {
            _targets[resource] = new ResourceTarget(resource, minimapNormalizedX, minimapNormalizedY,
                ResourceTargetSource.UserMinimapAnchor, updatedAt);
            PersistLocked();
        }
    }

    public bool ClearAnchor(TrackedResource resource)
    {
        lock (_gate)
        {
            if (!_targets.Remove(resource)) return false;
            PersistLocked();
            return true;
        }
    }

    /// <summary>
    /// 把螢幕座標換算成「小地圖內」的正規化座標。<paramref name="minimapNormX"/> 等參數是
    /// <c>HudProfile.MinimapRegion</c> 的四個分量；游標不在小地圖矩形內時回傳 <c>false</c>，
    /// 呼叫端應提示使用者先將游標移到資源點上。
    /// </summary>
    public static bool TryConvertScreenPointToMinimapNormalized(
        int screenX, int screenY,
        int windowLeft, int windowTop, int windowWidth, int windowHeight,
        double minimapNormX, double minimapNormY, double minimapNormW, double minimapNormH,
        out double minimapX, out double minimapY)
    {
        minimapX = 0;
        minimapY = 0;
        if (windowWidth <= 0 || windowHeight <= 0 || minimapNormW <= 0 || minimapNormH <= 0) return false;

        var left = windowLeft + minimapNormX * windowWidth;
        var top = windowTop + minimapNormY * windowHeight;
        var right = left + minimapNormW * windowWidth;
        var bottom = top + minimapNormH * windowHeight;
        if (screenX < left || screenX > right || screenY < top || screenY > bottom) return false;

        minimapX = Math.Clamp((screenX - left) / (right - left), 0, 1);
        minimapY = Math.Clamp((screenY - top) / (bottom - top), 0, 1);
        return true;
    }

    private static bool IsInRange(double value) =>
        !double.IsNaN(value) && value is >= MinNormalized and <= MaxNormalized;

    private void Load()
    {
        if (_persistencePath is null) return;
        try
        {
            if (!File.Exists(_persistencePath)) return;
            var json = File.ReadAllText(_persistencePath);
            var anchors = JsonSerializer.Deserialize<Dictionary<string, AnchorRecord>>(json, JsonOptions);
            if (anchors is null) return;
            foreach (var (key, record) in anchors)
            {
                if (record is null) continue;
                if (!Enum.TryParse<TrackedResource>(key, ignoreCase: true, out var resource)) continue;
                if (!Enum.IsDefined(resource)) continue;
                if (!IsInRange(record.X) || !IsInRange(record.Y)) continue;
                _targets[resource] = new ResourceTarget(resource, record.X, record.Y,
                    ResourceTargetSource.UserMinimapAnchor, record.UpdatedAt);
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException or NotSupportedException
                or ArgumentException)
        {
            // 檔案損毀時安全回退為空集合，只留下診斷訊息。
            _targets.Clear();
            LastPersistenceError = $"資源錨點檔載入失敗：{exception.Message}";
        }
    }

    private void PersistLocked()
    {
        if (_persistencePath is null) return;
        try
        {
            var directory = Path.GetDirectoryName(_persistencePath);
            if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
            var payload = _targets.ToDictionary(
                pair => pair.Key.ToString(),
                pair => new AnchorRecord(pair.Value.MinimapNormalizedX, pair.Value.MinimapNormalizedY,
                    pair.Value.UpdatedAt));
            File.WriteAllText(_persistencePath, JsonSerializer.Serialize(payload, JsonOptions));
            LastPersistenceError = null;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            LastPersistenceError = $"資源錨點檔寫入失敗：{exception.Message}";
        }
    }

    private sealed record AnchorRecord(double X, double Y, DateTimeOffset UpdatedAt);
}
