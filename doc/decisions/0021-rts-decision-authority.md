# ADR 0021：RTS 決策權、Immediate Action 與受授權 Maintenance Runtime

## 狀態

Accepted — 2026-08-16。

本決策修訂 ADR 0015 與 ADR 0019 中「LLM 是唯一 action decision maker」的條款。具名動作註冊表、封閉 action enum、`AllowedActions`、使用者授權、安全 Gate、程式化驗證與 fail-closed 邊界全部保留。

## 背景

ADR 0015 將 LLM 從滑鼠座標生成者提升為具名遊戲動作的唯一選擇者；ADR 0019 以 Compact GamePlan v2 壓縮該決策 contract。這解決了座標幻覺與輸出冗長，但仍讓每一個低階維護動作依賴一次 LLM/VLM 規劃。

RTS 經濟管理同時存在兩種不同時間尺度：

- 策略、意圖、資源優先級與限制適合低頻、事件驅動的 LLM/VLM 判斷。
- 維持生產、避免人口阻塞、恢復已確認的 idle worker 等重複工作，只有在可靠觀測與安全 Gate 成立後，才適合由 deterministic runtime 持續處理。

若 LLM 的 `action` 與 Runtime Manager 都能無條件決定下一個輸入，就會形成兩個互相競爭的 action decision maker。若 Runtime 沒有 capability、授權與 freshness 邊界，則只會把偶發錯誤放大成高頻持續錯誤。

最高層 invariant：

> **No autonomous dispatch from unverified capability. A deterministic controller may only act on observations, actors, targets, and policies whose required capability gates are currently satisfied.**

## 決策

### 三種決策權

#### 1. LLM/VLM：Strategy／Intent／Policy／Constraints

LLM/VLM 可以：

- 選擇 Major／Medium／Minor intent。
- 建立版本化 `StrategyPolicy`。
- 宣告允許的 maintenance capabilities 與 actions。
- 設定 worker allocation policy、production policy、population headroom 與 resource reservations。
- 設定優先級、限制、期限與 replan 條件。
- 在 contract 允許時提出一筆 Immediate Action。

LLM/VLM 不可以：

- 輸出像素或 normalized click 座標。
- 跳過 `AllowedActions`、Registry、capability Gate 或使用者授權。
- 將未知 actor、target 或 observation 當成已確認事實。
- 直接取得 actuator ownership。

#### 2. Runtime Maintenance：受 Policy 約束的 deterministic action

Runtime 只能在目前 `StrategyPolicy` 明確授權的決策空間內產生 maintenance candidate。每一類 maintenance capability 必須有封閉識別碼、前置 Gate、資源限制及可執行 action allowlist。

例如 Policy 可授權：

```text
MaintainVillagerProduction
MaintainPopulationHeadroom
RecoverConfirmedIdleWorkers
ConvergeWorkerAllocation
```

Runtime 才能在相應 Gate 通過後產生：

```text
QueueVillager
BuildHouse
AssignIdleWorkerToWood
```

Runtime 不得僅依一般策略文字自行擴張權限。例如 `GrowEconomy` 不自動授權：

```text
ResearchWheelbarrow
BuildBarracks
AdvanceAge
AttackEnemy
```

這些動作必須由明確 capability／policy 條款或 Immediate Action 授權，而且仍須通過所有 deterministic Gate。

#### 3. Immediate Action：過渡相容的一次性 command candidate

CompactGamePlan 的 `action` 暫時保留，定義為 **transitional compatibility mechanism**：一筆由 LLM 提出的、一次性、可過期的 Immediate Action candidate。它是 command intent，不是直接輸入，也不是繞過 Runtime 的旁路。

Immediate Action 必須：

- 經過 schema、scope merge、semantic validator 與 `AllowedActions`。
- 經過 Registry resolution、capability Gate、observation freshness、idempotency、資源與衝突檢查。
- 經過 Preview／Armed、前景視窗、停止狀態與 actuator single-flight。
- 綁定 `StrategyRevision`、`ObservationRevision`、TTL 與一次性 idempotency key。
- 失效、被拒或執行一次後不得由同一計畫重送。

未來可用新的 contract revision 移除 CompactGamePlan `action`，但本 ADR 不直接變更 wire contract。

### 同時存在時的優先級

候選優先順序固定為：

```text
Safety stop / user intervention / capability loss
    > 已取得 actuator ownership 的短期輸入程序
    > valid Immediate Action
    > Runtime Maintenance candidate
    > Observe / Wait
```

具體規則：

- Safety stop、使用者停止、失去前景視窗、資料過期或 capability Gate 失效，可取消所有尚未送出的候選並中止可安全中止的輸入程序。
- 已取得 actuator ownership 的程序不被新的 Immediate Action 或 maintenance candidate 插隊；先完成、失敗或安全中止後再仲裁。
- valid Immediate Action 可取消尚未 dispatch、與其衝突的 maintenance candidate。
- Immediate Action 不得把已 Accepted 的世界工作假裝取消；只有 Registry 定義並驗證過的 cancel procedure 才能取消遊戲內工作。
- Runtime Maintenance 不得取消 Immediate Action，不得改寫 StrategyPolicy，也不得自行提高 capability。
- 新 `StrategyRevision` 可使舊 revision 尚未 dispatch 的 Immediate Action、maintenance candidate、reservation 與 idempotency lease 失效；已 Issued／Accepted 工作依 Task Ledger 繼續觀察，除非有明確安全取消程序。
- 使用者明確停止或縮小授權範圍高於所有 LLM 與 Runtime 決策。

### Runtime Maintenance 的授權交集

一筆 maintenance action 只有在下列交集全部成立時才可進入 dispatch：

```text
UserAuthorization
∩ StrategyPolicyCapability
∩ ContractAllowedActions
∩ RuntimeCapabilityGates
∩ FreshObservation
∩ RegistryPreconditions
∩ ConflictAndResourceChecks
∩ ActuatorAvailability
```

任一集合不包含該 action 時一律 fail closed。不得用 prompt 指示代替程式化 Gate。

### 使用者授權邊界

- Preview 模式不送出任何輸入。
- Armed 只授權使用者明確開啟的 action／capability 範圍，不代表授權所有 Runtime maintenance。
- 新增 autonomous maintenance capability 時，必須有可見設定、預設關閉或沿用已明確涵蓋該能力的既有授權。
- 使用者輸入、停止熱鍵、前景視窗改變、遊戲非 Active、camera lease 遺失或觀測不可靠時，Runtime 必須停止新 dispatch。
- World task 可以並行；鍵盤與滑鼠 actuator 仍維持 single-flight。

## 與既有 ADR 的關係

### ADR 0015

被本 ADR 取代：

- 「LLM 仍是唯一決定現在該做哪件事的來源」。
- 「註冊表不會在 LLM 未選擇時自行發動動作」若被解讀為禁止受 Policy 授權的 Runtime Maintenance。

仍有效：

- LLM 不輸出座標。
- 具名 action、Registry procedure、封閉參數與 fail-closed resolution。
- `AllowedActions`、程式化結果驗證、輸入安全 Gate、快捷鍵驗證及 live trace 驗收。
- Registry 本身仍不具有策略決策權；maintenance candidate 由受 Policy 約束的 Runtime Manager 產生，Registry 只回答如何安全執行。

### ADR 0019

被本 ADR 取代：

- 「LLM 仍是唯一選擇 action 與 intent 的決策者」中的 action 唯一性。

仍有效：

- LLM 仍是 Strategy／Intent／Policy／Constraints 的唯一模型決策來源。
- Compact v2 的版本化 wire contract、封閉 enum、scope merge、token budget、Promotion Gate、deterministic formatter 與 fail-closed parsing。
- `action` 暫依本 ADR 定義為 transitional Immediate Action；不得直接等同 actuator command。

### ADR 0020

- 非阻塞 Task Ledger 與 Accepted 後釋放 scheduler 的方向保留。
- 「非阻塞」只適用世界工作；actuator single-flight 與 acceptance window 保留。
- 全域 resource delta 不足以支援高並行歸因；新的 maintenance action 必須依 capability Gate 提供足夠的 local／actor evidence。

## 後果

- LLM 不必為每個維護動作重新推論，但仍控制 Runtime 可做什麼。
- Runtime 取得有限且可撤銷的 maintenance decision authority，不取得一般策略權。
- CompactGamePlan `action` 有明確過渡語意，不再與 Runtime candidate 形成未定義競爭。
- 權限縮小、capability loss、觀測過期或使用者介入都會停止 autonomous dispatch。
- 本 ADR 只建立權責基準，不代表任何 Runtime capability 已通過實作或實機驗收。

