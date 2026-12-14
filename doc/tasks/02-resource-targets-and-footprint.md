# M2：資源目標抽象與動態建屋偵測（`02-resource-targets-and-footprint.md`）

- **目標專案**：`AgePilot.Core`、`AgePilot.Vision`
- **前置依賴**：無
- **對應規格**：`doc/detailed-design.md` §2.1、§2.2、§2.3
- **狀態**：`[x]` 完成（2026-12-13）

## 子任務清單

- [x] **T2.1 實作 `IResourceTargetProvider` 與 `UserAnchoredMinimapTargetProvider`**
  - 新增：`src/AgePilot.Core/Automation/ResourceTargets.cs`
  - 定義 `ResourceTargetSource`、`ResourceTarget`、`IResourceTargetProvider` 與 `UserAnchoredMinimapTargetProvider`。
  - 實作 JSON 持久化讀寫（`ResourceAnchorsPath`，損毀或不存在時安全回退空集合，不拋未處理例外）。
  - 實作 `TryConvertScreenPointToMinimapNormalized` 靜態輔助函式，嚴格驗證游標落於小地圖矩形內。

- [x] **T2.2 實作 `BuildFootprintScanner`**
  - 新增：`src/AgePilot.Vision/World/BuildFootprintScanner.cs`
  - 實作 `EvaluatePoint`（BGRA 綠色條件 `G >= 145 && (G - R) >= 45 && (G - B) >= 35`、紅色條件 `R >= 150 && (R - G) >= 50 && (R - B) >= 40`、有效門檻 `GreenRatio >= 0.08 && RedRatio <= 0.025 && GreenRatio > RedRatio * 3.0`）。
  - 實作 `GenerateSpiralCandidates(NormalizedRect battlefieldRegion)` 產生 12 點由內而外螺旋候選點並夾限於戰場安全內縮範圍。

- [x] **T2.3 實作 `SelectionPanelDiff`**
  - 新增：`src/AgePilot.Vision/Images/SelectionPanelDiff.cs`
  - 實作 `ComputeMeanAbsoluteDiff`（步長 `stride = 4` 灰階 MAD）與 `HasSelectionChanged`（預設門檻 `6.5`），直接複用 `HudProfile.CommandPanelRegion`。

## 模組驗收
- [x] `dotnet build AgePilot.sln` 通過（0 Error, 0 Warning）
- [x] `dotnet run --project tests/AgePilot.Tests/AgePilot.Tests.csproj` 原有 29 項全數 PASS

## 完成紀錄

- 建置：`dotnet build AgePilot.sln -t:Rebuild` → 0 Error / 0 Warning。
- 測試：`29/29 tests passed`。
- 一次性行為驗證（暫存程式，未進 repo）：20 項檢查全過——錨點寫入／讀回／清除、
  越界拒絕、損毀檔回退空集合並留下 `LastPersistenceError`、螢幕點換算（內外各一）、
  螺旋候選 12 點且全在安全內縮範圍、綠／紅／灰 patch 判定、面板 MAD=0 與變更偵測。
- 持久化失敗不拋例外：`UserAnchoredMinimapTargetProvider.LastPersistenceError` 保留診斷訊息。
- `BuildFootprintScanner.EvaluatePoint` 於影像長度或尺寸不符時 fail closed（`IsValid == false`）。
