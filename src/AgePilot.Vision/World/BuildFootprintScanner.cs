using AgePilot.Vision.Geometry;

namespace AgePilot.Vision.World;

public sealed record FootprintScanCandidate(
    double NormalizedX,
    double NormalizedY,
    double GreenRatio,
    double RedRatio,
    bool IsValid);

public sealed record FootprintScanResult(
    bool FoundValidSpot,
    double BestNormalizedX,
    double BestNormalizedY,
    double BestGreenRatio,
    string Status);

/// <summary>
/// 動態掃描 AOE2 DE 進入放置模式後的綠／紅菱形預覽框，取代 <c>TryBuildHouse</c> 過去
/// 六個硬編碼點的盲點擊。綠框代表可建造、紅框代表阻擋；沒看到綠框就必須放棄，
/// 絕不「先點再說」——盲目放置會扣木材卻蓋不成房子。
/// </summary>
public static class BuildFootprintScanner
{
    private const int PatchWidth = 64;
    private const int PatchHeight = 48;
    private const int GreenMinLevel = 145;
    private const int GreenOverRed = 45;
    private const int GreenOverBlue = 35;
    private const int RedMinLevel = 150;
    private const int RedOverGreen = 50;
    private const int RedOverBlue = 40;
    private const double MinGreenRatio = 0.08;
    private const double MaxRedRatio = 0.025;
    private const double GreenOverRedFactor = 3.0;

    /// <summary>
    /// 評估 BGRA 影像中指定正規化點位周圍 patch（預設 64x48 像素）之綠色／紅色建築預覽框比例。
    /// 影像尺寸或長度不符時 fail closed（回傳 <c>IsValid == false</c>）。
    /// </summary>
    public static FootprintScanCandidate EvaluatePoint(
        ReadOnlySpan<byte> bgraPixels,
        int frameWidth,
        int frameHeight,
        double normalizedX,
        double normalizedY,
        int patchWidth = PatchWidth,
        int patchHeight = PatchHeight)
    {
        var invalid = new FootprintScanCandidate(normalizedX, normalizedY, 0, 0, false);
        if (frameWidth <= 0 || frameHeight <= 0 || patchWidth <= 0 || patchHeight <= 0) return invalid;
        if (bgraPixels.Length < (long)frameWidth * frameHeight * 4) return invalid;
        if (double.IsNaN(normalizedX) || double.IsNaN(normalizedY)) return invalid;

        var centerX = (int)Math.Round(Math.Clamp(normalizedX, 0, 1) * frameWidth);
        var centerY = (int)Math.Round(Math.Clamp(normalizedY, 0, 1) * frameHeight);
        var left = Math.Clamp(centerX - patchWidth / 2, 0, frameWidth - 1);
        var top = Math.Clamp(centerY - patchHeight / 2, 0, frameHeight - 1);
        var right = Math.Clamp(left + patchWidth, left + 1, frameWidth);
        var bottom = Math.Clamp(top + patchHeight, top + 1, frameHeight);

        var green = 0;
        var red = 0;
        var sampled = 0;
        for (var y = top; y < bottom; y++)
        for (var x = left; x < right; x++)
        {
            var offset = (y * frameWidth + x) * 4;
            int blue = bgraPixels[offset];
            int greenChannel = bgraPixels[offset + 1];
            int redChannel = bgraPixels[offset + 2];
            sampled++;
            if (IsGreen(greenChannel, redChannel, blue)) green++;
            else if (IsRed(redChannel, greenChannel, blue)) red++;
        }

        if (sampled == 0) return invalid;
        var greenRatio = (double)green / sampled;
        var redRatio = (double)red / sampled;
        var valid = greenRatio >= MinGreenRatio &&
                    redRatio <= MaxRedRatio &&
                    greenRatio > redRatio * GreenOverRedFactor;
        return new FootprintScanCandidate(normalizedX, normalizedY, greenRatio, redRatio, valid);
    }

    /// <summary>
    /// 產生戰場區域（BattlefieldRegion）內由中心向外螺旋展開的 12 個候選點，
    /// 避開畫面正中央 TC 位置與 HUD 邊緣。
    /// </summary>
    public static IReadOnlyList<(double X, double Y)> GenerateSpiralCandidates(NormalizedRect battlefieldRegion)
    {
        battlefieldRegion.Validate();
        var centerX = battlefieldRegion.X + battlefieldRegion.Width / 2;
        var centerY = battlefieldRegion.Y + battlefieldRegion.Height / 2;
        var innerX = 0.14 * battlefieldRegion.Width;
        var innerY = 0.14 * battlefieldRegion.Height;
        var outerX = 0.24 * battlefieldRegion.Width;
        var outerY = 0.22 * battlefieldRegion.Height;

        var points = new List<(double X, double Y)>(12)
        {
            // 內圈：4 個對角點。
            (centerX + innerX, centerY + innerY),
            (centerX - innerX, centerY + innerY),
            (centerX + innerX, centerY - innerY),
            (centerX - innerX, centerY - innerY),
            // 內圈：4 個正交點。
            (centerX + innerX, centerY),
            (centerX - innerX, centerY),
            (centerX, centerY + innerY),
            (centerX, centerY - innerY),
            // 外圈：4 個對角點。
            (centerX + outerX, centerY + outerY),
            (centerX - outerX, centerY + outerY),
            (centerX + outerX, centerY - outerY),
            (centerX - outerX, centerY - outerY),
        };

        var margin = 0.04;
        var minX = battlefieldRegion.X + margin;
        var maxX = battlefieldRegion.X + battlefieldRegion.Width - margin;
        var minY = battlefieldRegion.Y + margin;
        var maxY = battlefieldRegion.Y + battlefieldRegion.Height - margin;
        if (maxX < minX) minX = maxX = centerX;
        if (maxY < minY) minY = maxY = centerY;

        for (var index = 0; index < points.Count; index++)
        {
            points[index] = (Math.Clamp(points[index].X, minX, maxX), Math.Clamp(points[index].Y, minY, maxY));
        }

        return points;
    }

    private static bool IsGreen(int green, int red, int blue) =>
        green >= GreenMinLevel && green - red >= GreenOverRed && green - blue >= GreenOverBlue;

    private static bool IsRed(int red, int green, int blue) =>
        red >= RedMinLevel && red - green >= RedOverGreen && red - blue >= RedOverBlue;
}
