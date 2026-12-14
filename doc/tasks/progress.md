# Stage 4：全局任務進度追蹤（`doc/tasks/progress.md`）

- **目標分支**：`llm`（基線 `9240232de075c81caa8bacd32b38277121b87c24`）
- **對應設計**：`doc/proposal.md`、`doc/high-level-design.md`、`doc/detailed-design.md`
- **執行順序**：M1 → M2 → M3 → M4 → M5 → M6 → M7（嚴禁跳步或合併未驗證模組）

| 模組 | 任務清單檔案 | 狀態 | 依賴 | 驗收門檻 |
|---|---|---|---|---|
| **M1** | [01-arbitration-and-input-guard.md](01-arbitration-and-input-guard.md) | `[x]` 完成（2026-12-13） | 無 | `CoPilotArbitrator`、`HumanInputMonitor`、`WindowsInputSender` 魔數與可中斷實作完成，`dotnet build` 0 Warning |
| **M2** | [02-resource-targets-and-footprint.md](02-resource-targets-and-footprint.md) | `[x]` 完成（2026-12-13） | 無 | `IResourceTargetProvider`、`BuildFootprintScanner`、`SelectionPanelDiff` 完成，`dotnet build` 0 Warning |
| **M3** | [03-runtime-maintenance-and-procedures.md](03-runtime-maintenance-and-procedures.md) | `[x]` 完成（2026-12-13） | M2 | `RuntimeMaintenancePlanner`、`GameActionRegistry` 補齊 `Gather*`/`AdvanceAge` 與 `MinimapRightClick`，`dotnet build` 0 Warning |
| **M4** | [04-controller-ledger-integration.md](04-controller-ledger-integration.md) | `[x]` 完成（2026-12-13） | M1, M2, M3 | `AutomationController` 整合仲裁 + ADR 0020/0021 + 動態綠框建屋，既有 29 項測試全數通過 |
| **M5** | [05-claude-style-overlay-ux.md](05-claude-style-overlay-ux.md) | `[x]` 完成（2026-12-13） | M1, M4 | `ControlFrameWindow`、`StatusPillWindow`、`WindowCaptureExclusion`、`DashboardWindow` 設定 UI 完成，`dotnet build` 0 Warning |
| **M6** | [06-hud-profiles-and-capture.md](06-hud-profiles-and-capture.md) | `[x]` 完成（2026-12-13） | 無 | `HudProfile` 選用欄位、`1920x1080` 設定檔、`WindowsGdiFrameCapture` GDI 重用完成 |
| **M7** | [07-verification-and-tests.md](07-verification-and-tests.md) | `[x]` 完成（2026-12-13） | M1–M6 | 新增 8 項測試全數納入 `AgePilot.Tests`（總計 37/37 PASS），`dotnet build` 0 Warning |

## 全局檢核紀錄
- [x] 所有模組完成且 `dotnet build AgePilot.sln` 通過（0 Error, 0 Warning）
- [x] `dotnet run --project tests/AgePilot.Tests/AgePilot.Tests.csproj` 全數通過（37/37）
- [x] 確認未破壞 `llm` 既有功能（`StrategyEngine`、`LlamaServerPlanner`、`ActionOutcomeVerifier`、`aoe2de-tom.json`、`KEYEVENTF_SCANCODE`）
- [x] 確認未實作任何 Out of Scope 項目（TC 集結點、房屋以外建築、軍事微操、記憶體讀取）
