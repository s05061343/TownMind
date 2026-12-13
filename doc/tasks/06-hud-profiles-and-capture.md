# M6：HUD 設定檔（1080p）與 GDI 擷取優化（`06-hud-profiles-and-capture.md`）

- **目標專案**：`AgePilot.Vision`、`config/hud`
- **前置依賴**：無
- **對應規格**：`doc/detailed-design.md` §6.1、§6.2、§6.3

## 子任務清單

- [ ] **T6.1 擴充 `HudProfile` 可選欄位**
  - 修改：`src/AgePilot.Vision/Profiles/HudProfile.cs`
  - 於 record 尾端新增可選參數 `NormalizedRect? IdleVillagerRegion = null` 與 `NormalizedRect? GlobalQueueRegion = null`，並於 `Validate()` 中對非 `null` 值進行驗證。
  - 確認既有 `aoe2de-zh-tw-2560x1440-50.json` 與所有 29 項測試零修改即通過。

- [ ] **T6.2 新增 1920×1080 繁體中文 HUD 50% 設定檔**
  - 新增：`config/hud/aoe2de-zh-tw-1920x1080-50.json`
  - 以 `config/hud/aoe2de-zh-tw-2560x1440-50.json` 為等比例基準，完整填入所有必填欄位（包含 `battlefieldRegion`、`commandPanelRegion`、`minimapRegion`、`commandGridRegion`、`commandGridRows`、`commandGridColumns`、`ageRegion`、`pauseMenuRegion`、`regions`），`name` 標記為等比例基準。

- [ ] **T6.3 `WindowsGdiFrameCapture` GDI 資源重用與釋放**
  - 修改：`src/AgePilot.Vision/Capture/WindowsGdiFrameCapture.cs`
  - 實作 `IDisposable`。
  - 當連續擷取尺寸未變時重用 `_memoryDc` 與 `_bitmap`，尺寸改變或 `Dispose()` 時正確釋放舊 GDI 物件。
  - 保留每次回傳獨立 `byte[]`（避免背景 VLM 讀取產生資料競爭）。

## 模組驗收
- [ ] `dotnet build AgePilot.sln` 通過（0 Error, 0 Warning）
- [ ] `dotnet run --project tests/AgePilot.Tests/AgePilot.Tests.csproj` 原有 29 項全數 PASS
