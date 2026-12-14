using AgePilot.Vision.Geometry;

namespace AgePilot.Vision.Profiles;

public sealed class HudProfile
{
    public required string Id { get; init; }

    public required string Language { get; init; }

    public required string DisplayMode { get; init; }

    public required int CalibrationWidth { get; init; }

    public required int CalibrationHeight { get; init; }

    public required int HudScalePercent { get; init; }

    public required Dictionary<HudField, NormalizedRect> Regions { get; init; }

    public NormalizedRect? AgeRegion { get; init; }

    public NormalizedRect? PauseMenuRegion { get; init; }

    public NormalizedRect? MinimapRegion { get; init; }

    public NormalizedRect? CommandPanelRegion { get; init; }

    public NormalizedRect? BattlefieldRegion { get; init; }

    public NormalizedRect? CommandGridRegion { get; init; }

    /// <summary>可選的閒置村民選取區域；未校準前保持 <c>null</c>（不可臆測位置）。</summary>
    public NormalizedRect? IdleVillagerRegion { get; init; }

    /// <summary>可選的全域佇列列（全域生產佇列）區域；未校準前保持 <c>null</c>。</summary>
    public NormalizedRect? GlobalQueueRegion { get; init; }

    /// <summary>設定檔顯示名稱；未提供時以 <see cref="Id"/> 為準。</summary>
    public string? Name { get; init; }

    public int CommandGridRows { get; init; }

    public int CommandGridColumns { get; init; }

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Id))
        {
            throw new InvalidDataException("HUD profile id is required.");
        }

        if (CalibrationWidth <= 0 || CalibrationHeight <= 0)
        {
            throw new InvalidDataException("Calibration dimensions must be positive.");
        }

        if (HudScalePercent <= 0)
        {
            throw new InvalidDataException("HUD scale must be positive.");
        }

        foreach (var field in Enum.GetValues<HudField>())
        {
            if (!Regions.TryGetValue(field, out var region))
            {
                throw new InvalidDataException($"HUD profile is missing required field '{field}'.");
            }

            region.Validate();
        }

        AgeRegion?.Validate();
        PauseMenuRegion?.Validate();
        MinimapRegion?.Validate();
        CommandPanelRegion?.Validate();
        if (BattlefieldRegion is null)
            throw new InvalidDataException("HUD profile is missing required battlefield region.");
        BattlefieldRegion.Value.Validate();
        CommandGridRegion?.Validate();
        if (CommandGridRegion is not null && (CommandGridRows <= 0 || CommandGridColumns <= 0))
            throw new InvalidDataException("Command grid dimensions must be positive.");
        IdleVillagerRegion?.Validate();
        GlobalQueueRegion?.Validate();
        if (Name is { Length: 0 })
            throw new InvalidDataException("HUD profile name must not be empty.");
    }
}
