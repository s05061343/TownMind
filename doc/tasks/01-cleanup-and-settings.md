# M1：清理死碼、擴充設定與新增 1080p Profile

**前置依賴**：無  
**規格依據**：`doc/detailed-design.md` §1.1–1.3、§2.1、§2.3

## 子任務清單

- [ ] **T1.1 刪除過時自動化與假世界辨識檔案**
  - 刪除 `src/AgePilot.Vision/World/GenericWorldAnalyzer.cs`
  - 刪除 `src/AgePilot.Core/Automation/AutomationPolicy.cs`
  - 刪除 `src/AgePilot.Core/Automation/GenericEconomicPlanner.cs`
  - 刪除 `src/AgePilot.Core/Automation/WorldObservation.cs`

- [ ] **T1.2 擴充 `src/AgePilot.Core/GameState.cs`**
  - 新增可選屬性（預設 `null`）：
    - `public ObservedValue<int>? IdleVillagers { get; init; }`
    - `public bool? IsVillagerQueued { get; init; }`

- [ ] **T1.3 重構 `src/AgePilot.Core/Configuration/AppSettings.cs`**
  - 移除：`EnableMilitaryAutomation`、`BarracksProductionSequence`、`ArcheryRangeProductionSequence`、`StableProductionSequence`、`MilitaryActionIntervalMilliseconds`、`MarketBuildSequence`、`BlacksmithBuildSequence`、`StrategicActionIntervalMilliseconds`。
  - 修改預設值：
    - `VillagerProductionSequence = "Ctrl+Shift+H,Q"`
    - `FeudalUpgradeSequence = "Ctrl+Shift+H,Z"`
    - `CastleUpgradeSequence = "Ctrl+Shift+H,X"`
    - `EconomyActionIntervalMilliseconds = 1000`
  - 新增屬性與預設值（見 `doc/detailed-design.md` §1.3）：
    - `Aoe2InstallationPath`, `MarkFoodAnchorHotKey` (`Alt+1`), `MarkWoodAnchorHotKey` (`Alt+2`), `MarkGoldAnchorHotKey` (`Alt+3`), `MarkStoneAnchorHotKey` (`Alt+4`)
    - `KeyboardResumeDelayMs` (`1500`), `MouseResumeDelayMs` (`3000`), `MouseInterruptDeadzonePx` (`15`), `VillagerQueueFallbackCooldownMs` (`14500`)
    - `EnableMouseEconomicActions` (`true`), `EnableAutoAgeUp` (`false`), `TargetFeudalPopulation` (`21`), `TargetFoodMin` (`400`), `TargetWoodMin` (`250`), `TargetGoldMin` (`200`)
  - 完整實作 `Validate()`：驗證所有 6 組全域熱鍵格式且互不重複（忽略大小寫）、5 組遊戲內序列格式、所有數值區間。

- [ ] **T1.4 更新 1440p Profile 與新增 1080p Profile**
  - 更新 `config/hud/aoe2de-zh-tw-2560x1440-50.json`，補上 `idleVillagerRegion`、`globalQueueRegion`、`selectionPanelRegion`（依 `doc/detailed-design.md` §2.3 精確數值）。
  - 新增 `config/hud/aoe2de-zh-tw-1920x1080-50.json`（`id = "aoe2de-zh-tw-1920x1080-50"`、`calibrationWidth = 1920`、`calibrationHeight = 1080`、`hudScalePercent = 50`，沿用相同標準化座標）。

## 完成檢查
- 確認 `AgePilot.Core` 編譯 0 Warning：`dotnet build src/AgePilot.Core/AgePilot.Core.csproj`。
