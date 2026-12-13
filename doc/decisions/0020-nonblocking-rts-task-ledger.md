# ADR 0020：非阻塞 RTS Task Ledger 與持續重新規劃

## 狀態

Accepted — 2026-08-16。

本決策修訂 ADR 0009、0010、0011、0015 中「前一動作最終結果確認前不得送出新輸入」的同步限制。安全 Gate、一次只送一個輸入程序、前景視窗檢查、使用者授權與 fail-closed 邊界不變。

## 背景

既有 `AutomationController` 只有一個 `_pending`。`BuildHouse` 送出後會等待人口上限增加，`QueueVillager` 送出後會等待結果驗證；`StrategyEngine` 又不在 `visual_action_sent` 後要求新計畫。這使整個系統把遊戲內耗時工作當成 dispatch barrier，行為接近回合制，而不是 RTS。

輸入程序完成、遊戲接受命令、遊戲世界目標完成是三個不同事件，不能共用一個 `Completed` 語意。

## 決策

### 三段生命週期

原子動作採以下生命週期：

1. `Issued`：輸入程序已送出。
2. `Accepted`：短期 HUD 後果證明遊戲接受命令。此時立即釋放 scheduler 並觸發 Minor 重新規劃。
3. `ObservedCompleted`：後續觀測證明遊戲世界結果完成。

接受失敗或最終結果逾時則進入 `Failed`。長時間 completion 由背景 ledger 核對，不得阻止另一個已通過 Gate 的原子輸入。

### Registry completion policy

`GameActionProcedure` 明確宣告 `DispatchPolicy`、acceptance postcondition／timeout 與 completion postcondition／timeout：

| 動作 | Accepted | ObservedCompleted | Dispatch policy |
|---|---|---|---|
| `QueueVillager` | 食物扣除 | 人口增加 | `ReturnAfterCommandAccepted` |
| `BuildHouse` | 木材扣除（地基成立） | 人口上限增加 | `ReturnAfterCommandAccepted` |
| `Observe`／`Wait` | 重新觀察時間到 | 不適用 | `WaitForRecheck` |

一次 planner action 仍只 enqueue 一名村民；不引入 quantity／batch contract。下一輪若最新資源、投影人口空間與 allowlist 仍允許，可以再次 enqueue。

### Pending task context

`StrategyEngine` 保存 active `PendingGameTask`，並把 `pendingTasks` 與 `recentlyAcceptedActions` 放入 `SituationContext`／LLM prompt。Planner 問題改為「現在最值得下達的下一個 atomic command」，而不是等待上一個世界結果。

已接受但尚未出生的村民會扣除投影人口空間。進行中的 `BuildHouse` 會從 allowlist 排除第二個 `BuildHouse`，避免同一人口缺口重複派工。Registry 也做相同 fail-closed 檢查，不能只依賴 prompt。

多筆村民生產以可靠人口增量依時間順序結案；一次人口增加只完成一筆最舊工作，避免同一個出生事件錯誤完成整條 queue。

## 限制與驗收

- Phase 0 尚無穩定的村民／建築 entity id；ledger 的 `Actor`／`Target` 可為 null 或只記錄已驗證的選取方式，不得捏造 `Villager42`、`TC1`。
- Ledger 目前是單次程序記憶體狀態，程式重啟不恢復。
- OCR 無法證明 Accepted 時仍不得釋放並繼續送輸入；這是短期安全 barrier，不是等待世界結果。
- 自動化有效性仍只能由使用者操作的 live trace 驗收；單元測試與 replay 只證明狀態機及回歸條件。
