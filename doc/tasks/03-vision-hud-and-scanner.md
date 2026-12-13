# M3：Vision 緩衝重用、HUD 擴充、佇列偵測與綠框掃描器

**前置依賴**：M1、M2  
**規格依據**：`doc/detailed-design.md` §2.2–2.6

## 子任務清單

- [ ] **T3.1 修復 `src/AgePilot.Vision/Capture/WindowsGdiFrameCapture.cs` 緩衝區重用與視窗矩形**
  - 新增實例緩衝區 `private byte[]? _pixelBuffer;`，僅在 `width * height * 4` 變動時重新配置。
  - 在 `IGameWindowLocator.cs` 或 `CapturedFrame` 補充 `WindowBounds(int Left, int Top, int Width, int Height)` 讓 UI 層可直接貼齊 AOE2 視窗。

- [ ] **T3.2 擴充 `src/AgePilot.Vision/Profiles/HudProfile.cs`**
  - 新增可選屬性 `IdleVillagerRegion`、`GlobalQueueRegion`、`SelectionPanelRegion`（皆為 `NormalizedRect?`）。
  - 於 `Validate()` 呼叫 `?.Validate()`，確保舊 JSON Profile 無這三欄時仍可正常載入。

- [ ] **T3.3 實作 `src/AgePilot.Vision/Ocr/GlobalQueueVillagerDetector.cs`**
  - 實作 `IDisposable`；預設載入 `config/hud/templates/villager-queue.png`。
  - 檔案不存在時 `HasTemplate = false`、`IsVillagerQueued(...)` 回傳 `null`（不拋例外）。
  - 檔案存在時於 `queueRegion` 跑 `Cv2.MatchTemplate(..., TemplateMatchModes.CCoeffNormed)`，`maxVal >= 0.72` 回傳 `true`，否則 `false`。

- [ ] **T3.4 更新 `HudOcrAnalyzer.cs`、`AdaptiveHudOcrAnalyzer.cs`、`TemporalGameStateEstimator.cs`**
  - `HudOcrResult` 尾端新增可選參數 `OcrResult? IdleVillagerObservation = null, bool? IsVillagerQueued = null`。
  - `AdaptiveHudOcrAnalyzer` 支援可選注入 `GlobalQueueVillagerDetector?`；當 `profile.IdleVillagerRegion` 非空時納入 OCR 差異辨識；當 `profile.GlobalQueueRegion` 與偵測器可用時填入 `IsVillagerQueued`。
  - `TemporalGameStateEstimator.Update` 將 `IdleVillagerObservation`（`Confidence >= 0.65`）轉為 `ObservedValue<int>` 寫入 `GameState.IdleVillagers`，並傳遞 `IsVillagerQueued`。

- [ ] **T3.5 實作 `src/AgePilot.Vision/World/BuildFootprintScanner.cs`**
  - 實作 `IsGreenFootprint`（64×64、步長 2、`greenCount >= 60 && redCount < 15`）。
  - 實作 `GetCandidateScreenPoints`（固定 8 點螺旋偏移依 2560×1440 等比例縮放並 Clamp）。
  - 實作 `HasSelectionChanged`（`SelectionPanelRegion` 步長 4 的像素平均絕對差 `MAD >= 6.0`）。

## 完成檢查
- 確認 `AgePilot.Vision` 編譯 0 Warning：`dotnet build src/AgePilot.Vision/AgePilot.Vision.csproj`。
