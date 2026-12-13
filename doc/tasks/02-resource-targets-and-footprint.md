# M2：資源目標抽象與動態建屋偵測（`02-resource-targets-and-footprint.md`）

- **目標專案**：`AgePilot.Core`、`AgePilot.Vision`
- **前置依賴**：無
- **對應規格**：`doc/detailed-design.md` §2.1、§2.2、§2.3

## 子任務清單

- [ ] **T2.1 實作 `IResourceTargetProvider` 與 `UserAnchoredMinimapTargetProvider`**
  - 新增：`src/AgePilot.Core/Automation/ResourceTargets.cs`
  - 定義 `ResourceTargetSource`、`ResourceTarget`、`IResourceTargetProvider` 與 `UserAnchoredMinimapTargetProvider`。
  - 實作 JSON 持久化讀寫（`ResourceAnchorsPath`，損毀或不存在時安全回退空集合，不拋未處理例外）。
  - 實作 `TryConvertScreenPointToMinimapNormalized` 靜態輔助函式，嚴格驗證游標落於小地圖矩形內。

- [ ] **T2.2 實作 `BuildFootprintScanner`**
  - 新增：`src/AgePilot.Vision/World/BuildFootprintScanner.cs`
  - 實作 `EvaluatePoint`（BGRA 綠色條件 `G >= 145 && (G - R) >= 45 && (G - B) >= 35`、紅色條件 `R >= 150 && (R - G) >= 50 && (R - B) >= 40`、有效門檻 `GreenRatio >= 0.08 && RedRatio <= 0.025 && GreenRatio > RedRatio * 3.0`）。
  - 實作 `GenerateSpiralCandidates(NormalizedRect battlefieldRegion)` 產生 12 點由內而外螺旋候選點並夾限於戰場安全內縮範圍。

- [ ] **T2.3 實作 `SelectionPanelDiff`**
  - 新增：`src/AgePilot.Vision/Images/SelectionPanelDiff.cs`
  - 實作 `ComputeMeanAbsoluteDiff`（步長 `stride = 4` 灰階 MAD）與 `HasSelectionChanged`（預設門檻 `6.5`），直接複用 `HudProfile.CommandPanelRegion`。

## 模組驗收
- [ ] `dotnet build AgePilot.sln` 通過（0 Error, 0 Warning）
- [ ] `dotnet run --project tests/AgePilot.Tests/AgePilot.Tests.csproj` 原有 29 項全數 PASS
