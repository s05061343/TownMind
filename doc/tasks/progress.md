# 任務拆解全局進度（Stage 4 — Progress）

**依據**：`doc/proposal.md`、`doc/high-level-design.md`、`doc/detailed-design.md`  
**派工規則**：嚴格遵守依賴順序；同批次無相依模組（例如 M3 與 M4）可平行派工，但 M6 必須等 M1～M5 全數完成後才可啟動。

---

## 模組執行總表

| 順序 | 模組 ID | 任務檔案 | 所屬專案 | 前置依賴 | 狀態 |
|---|---|---|---|---|---|
| 1 | M1 | `doc/tasks/01-cleanup-and-settings.md` | `Core`, `Vision`, `config` | 無 | `[ ] Pending` |
| 2 | M2 | `doc/tasks/02-core-arbitration-planner.md` | `AgePilot.Core` | M1 | `[ ] Pending` |
| 3 | M3 | `doc/tasks/03-vision-hud-and-scanner.md` | `AgePilot.Vision` | M1, M2 | `[ ] Pending` |
| 4 | M4 | `doc/tasks/04-win32-input-and-monitor.md` | `AgePilot.App` | M1, M2 | `[ ] Pending` |
| 5 | M5 | `doc/tasks/05-visual-control-layer.md` | `AgePilot.App` | M2 | `[ ] Pending` |
| 6 | M6 | `doc/tasks/06-controller-and-ui-wiring.md` | `AgePilot.App` | M1～M5 | `[ ] Pending` |
| 7 | M7 | `doc/tasks/07-docs-and-verification.md` | `doc`, `AgePilot.Tests` | M6 | `[ ] Pending` |

---

## 依賴圖（DAG）

```text
M1 (清理與設定)
 └──▶ M2 (Core 仲裁器與規劃器)
       ├──▶ M3 (Vision HUD 與綠框掃描) ──┐
       ├──▶ M4 (Win32 Hook 與可中斷輸入) ─┼──▶ M6 (背景控制器與 UI 接線) ──▶ M7 (文件同步與測試驗收)
       └──▶ M5 (Claude 式發光邊框與膠囊) ─┘
```

---

## 驗證閘門（每個模組完成必跑）
- M1～M5：各自對應專案編譯通過（M1 後暫時允許 `AgePilot.App` 與 `AgePilot.Tests` 尚未接線，或直接於 M6 完成後全方案 0 Warning）。
- M6：`dotnet build AgePilot.sln` 必須 0 Warning、0 Error。
- M7：`dotnet build AgePilot.sln` + `dotnet run --project tests/AgePilot.Tests` 全部通過。
