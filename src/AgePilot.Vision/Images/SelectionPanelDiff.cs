using AgePilot.Vision.Geometry;

namespace AgePilot.Vision.Images;

/// <summary>
/// 選取面板（<c>HudProfile.CommandPanelRegion</c>）前後差異偵測。
///
/// 場上沒有閒置村民時，送出「選取閒置村民」不會改變任何面板內容；若仍繼續按 <c>Q &gt; Q</c>
/// 或小地圖右鍵，就會把命令送到錯誤的上下文物件。因此先確認面板確實變了再繼續。
/// </summary>
public static class SelectionPanelDiff
{
    public const double DefaultChangeThreshold = 6.5;

    /// <summary>計算兩幀在指定 <see cref="PixelRect"/> 內步長 <paramref name="stride"/> 的灰階平均絕對差（0..255）。</summary>
    public static double ComputeMeanAbsoluteDiff(
        ReadOnlySpan<byte> beforeBgra,
        ReadOnlySpan<byte> afterBgra,
        int width,
        int height,
        PixelRect region,
        int stride = 4)
    {
        if (stride <= 0) throw new ArgumentOutOfRangeException(nameof(stride));
        if (width <= 0 || height <= 0) return 0;
        var required = (long)width * height * 4;
        if (beforeBgra.Length < required || afterBgra.Length < required) return 0;

        var left = Math.Clamp(region.X, 0, width - 1);
        var top = Math.Clamp(region.Y, 0, height - 1);
        var right = Math.Clamp((int)Math.Min((long)region.X + region.Width, width), left + 1, width);
        var bottom = Math.Clamp((int)Math.Min((long)region.Y + region.Height, height), top + 1, height);

        long sum = 0;
        var count = 0;
        for (var y = top; y < bottom; y += stride)
        for (var x = left; x < right; x += stride)
        {
            var offset = (y * width + x) * 4;
            var before = Gray(beforeBgra[offset], beforeBgra[offset + 1], beforeBgra[offset + 2]);
            var after = Gray(afterBgra[offset], afterBgra[offset + 1], afterBgra[offset + 2]);
            sum += Math.Abs(after - before);
            count++;
        }

        return count == 0 ? 0 : (double)sum / count;
    }

    public static bool HasSelectionChanged(
        ReadOnlySpan<byte> beforeBgra,
        ReadOnlySpan<byte> afterBgra,
        int width,
        int height,
        PixelRect region,
        double threshold = DefaultChangeThreshold) =>
        ComputeMeanAbsoluteDiff(beforeBgra, afterBgra, width, height, region) >= threshold;

    private static int Gray(byte blue, byte green, byte red) =>
        (red * 299 + green * 587 + blue * 114 + 500) / 1000;
}
