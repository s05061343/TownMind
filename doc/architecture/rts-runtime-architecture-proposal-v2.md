# AgePilot RTS Runtime Architecture Proposal v2

## 文件狀態

**Architecture Proposal — Draft，非 Accepted 實作基準。**

本文件提出 AgePilot RTS Runtime 的候選架構、依賴 Gate 與驗收順序。它不改變目前正式的 Project Phase 0 — Vision Spike，不宣稱 Tier C、Actor tracking、Camera automation、Resource grounding、Gather 或 autonomous maintenance 已可用。

具有約束力的決策以 `doc/decisions/` 中 Accepted ADR 為準；決策權由 [ADR 0021](../decisions/0021-rts-decision-authority.md) 定義。任何 business behavior 實作仍須同步更新相關正式文件與自動回歸檢查。

最高層 invariant：

> **No autonomous dispatch from unverified capability. A deterministic controller may only act on observations, actors, targets, and policies whose required capability gates are currently satisfied.**

本提案的中心不是「怎麼讓 AI 多做事」，而是：

> **什麼條件成立後，Runtime 才被允許自主做事。**

---

## 1. 問題定義

AgePilot 已有事件驅動 VLM pipeline、具名動作 Registry、Compact GamePlan 候選 contract、非阻塞 Task Ledger，以及 `Issued → Accepted → ObservedCompleted` 的有限工作生命週期。

目前缺口不是單純少一個更積極的 heartbeat，而是缺少：

- 可辨識資料世代的 observation revision。
- 對 actor、target 與 local state 的可靠歸因能力。
- 防止同一狀態重複 dispatch 的 idempotency。
- 世界工作並行、輸入設備 single-flight 的分離。
- 使用者授權、StrategyPolicy 與 Runtime capability 的交集。
- camera ownership、干預偵測與 grounding freshness。

若直接把 scheduler 加速，舊有 grounding、觀測與歸因弱點也會被等比例放大。

---

## 2. 前置危險債務

在導入 autonomous Runtime 前，必須明列並隔離以下已知風險。

### 2.1 BuildHouse 固定世界候選點

現有 `BuildHouse` 使用固定 normalized world candidate points。這些點只代表候選螢幕位置，不證明：

- 該位置可建造。
- camera 未改變。
- 沒有單位、建築、地形或戰爭迷霧阻擋。
- 同一位置在下一個 observation revision 仍有效。

在 RTS-H Resource Grounding Gate 通過前：

- 新 autonomous Runtime 不得提高固定座標 `BuildHouse` 的使用頻率。
- 此路徑只能維持既有 legacy／manual-gated 邊界，或明確停用 autonomous housing。
- 不得以 replay 或 procedure success 宣稱房屋閉環已驗收。

### 2.2 Gather 目前 fail closed

`GatherFood`、`GatherWood`、`GatherGold` 因缺乏可靠世界座標接地而被 Registry 阻擋。這是正確的 fail-closed 行為，不得為了啟用 WorkerManager 而放寬。

### 2.3 全域資源變化的歸因不足

Food 或 Wood 下降可以來自玩家或其他命令。當 logical world tasks 增加後，單一全域 resource delta 不足以證明指定 action 已被接受。RTS-C 前不得擴大依賴弱證據的並行 dispatch。

---

## 3. Decision Authority

權責遵循 ADR 0021。

```text
LLM / VLM
    Strategy / Intent / Policy / Constraints
                    │
                    ▼
           Versioned StrategyPolicy
                    │
          authorized capability space
                    ▼
Runtime Maintenance Managers ── produce deterministic candidates
                    │
CompactGamePlan.action ──────── produce transitional Immediate Action candidate
                    │
                    ▼
        One scheduler / one safety boundary
                    │
                    ▼
          Serialized input actuator
```

Runtime 只能在 Policy 明確授權的 capability 中做 maintenance。`CompactGamePlan.action` 暫時是一筆一次性 Immediate Action candidate，不直接取得 actuator。

同時存在時：安全停止最高；已取得 actuator 的短程序不被插隊；有效 Immediate Action 高於尚未 dispatch 的 maintenance candidate；Runtime 不得取消 Immediate Action、改寫 Policy 或擴張 capability。

---

## 4. User Authorization Boundary

Autonomous maintenance 必須同時通過：

```text
User explicitly Armed
AND capability explicitly enabled
AND AOE2 foreground and GameActive
AND stop/intervention state clear
AND StrategyPolicy authorizes action
AND required capability Gates PASS
```

規則：

- Preview 永遠不送輸入。
- 授權以 action／capability 為範圍，不以單一「全部自動」布林值隱含擴張。
- 新 maintenance capability 預設不得因舊 Armed 狀態自動獲權。
- 玩家停止、輸入干預、視角非預期改變、遊戲失焦或 Gate 失效時，立即停止新 dispatch。
- 必須量測 `UserInterventionStopLatency`。

---

## 5. Observation Contract

Runtime 不直接消費零散 OCR 或 VLM 輸出，而只消費 immutable、版本化的 `RuntimeObservation`。

```csharp
RuntimeObservation
{
    ObservationRevision
    FrameId
    CapturedAt
    DerivedStateRevision
    SourceRevisions
    Lifecycle
    Fields
    Entities
    CameraEvidence
    CapabilitySnapshot
}
```

每個欄位或 entity evidence 必須保存：

- value／identity。
- confidence 與 status。
- observed time 與 max age。
- evidence source。
- cross-frame consistency。
- 適用的 calibration profile。

Unknown 一律為 unavailable／null，不得當成零。Capability Snapshot 必須說明本 revision 能可靠支援哪些判斷；Runtime 不得從缺失欄位推導權限。

---

## 6. State Revision 與 Freshness

三個 revision 不得混用：

- `FrameId`：擷取影像世代。
- `ObservationRevision`：通過驗證、可供 Runtime 消費的觀測世代。
- `DerivedStateRevision`：由一或多筆觀測推導出的 world state 世代。

每個 candidate 必須記錄：

```text
BasedOnObservationRevision
BasedOnDerivedStateRevision
RequiredFieldMaxAge
RequiredCapabilityVersions
StrategyRevision
```

dispatch 前重新檢查 freshness。Evaluation 可以重複，但不得把同一份 observation 當成新的世界證據。

建議頻率分離：

```text
Observation loop   Capture 約 5 FPS；OCR 約 2 FPS；其他 Vision 依已驗證能力
Evaluation loop    可為 100–250 ms，但只產生／更新 candidate
Dispatch loop      受 actuator、cooldown、rate limit、freshness 與 acceptance barrier 約束
```

100–250 ms evaluation 不等於 100–250 ms 發送一次輸入。

---

## 7. Idempotency 與 Candidate Lease

每個 candidate 必須有穩定 idempotency key，例如：

```text
AssignWood:actorTrack7:woodZone2:observation152
QueueVillager:tcTrack1:strategy18:observation152
```

Candidate 至少包含：

```text
CandidateId
IdempotencyKey
BasedOnRevision
StrategyRevision
ActorTrackId?
TargetId?
CapabilityRequirements
ExpiresAt
ConflictDomains
```

同一 key 已 dispatch 後不得再次 dispatch，直到發生下列之一：

- 新 observation 證明前一 action 已 Accepted／Rejected。
- timeout 且 retry policy 明確允許建立新 key。
- actor、target、strategy 或 capability revision 改變。
- candidate 被證明失效。

Scheduler 不得自行修改假想 world state 來製造下一個 candidate；必須等待新觀測或可驗證的 acceptance transition。

---

## 8. Actuator Single-flight 與 Dispatch Safety

```text
World concurrency = YES
Input concurrency = NO
```

多個房屋、生產、採集或移動工作可以同時存在於世界中；鍵盤與滑鼠只能由一個 serialized actuator owner 操作。

```text
Many logical tasks
        ↓
Candidate arbitration
        ↓
Single serialized actuator
        ↓
Short acceptance window
        ↓
Release actuator
```

RTS-C Dispatch Safety Gate 至少要求：

- idempotency key 與 stale revision reject。
- actuator single-flight。
- action cooldown 與每分鐘 rate limit。
- pending spend，避免 OCR 尚未刷新時重複花費。
- conflict domain lease：Actor／Building／Target／Camera。
- 使用者介入與 stop latency。
- dispatch 前重新執行 Registry、安全與授權檢查。
- diagnostic replay 中 `UnsafeInputCount`、`DuplicateDispatchRate`、`StaleObservationDispatch` 均為零。

非阻塞 Task Ledger 不得被解讀為非序列化輸入設備。

---

## 9. Acceptance Attribution

Acceptance evidence 分級：

### Strong

- 指定 TC／building queue 發生相容變化。
- 預期位置出現 foundation。
- 選定 actor 的 local state／command state 改變。
- command panel 顯示與該命令相容的狀態。

### Medium

- actor 移動、採集或建造動畫／狀態發生相容轉移。
- local target interaction evidence。

### Weak

- 全域 Food／Wood／Gold／Stone delta。
- 全域人口或趨勢的間接變化。

一般 acceptance 規則：

```text
Strong
OR
Medium + compatible Weak evidence
```

單一全域 resource delta 不得作為新 autonomous concurrency 的充分證據。若某 capability 目前只能提供 Weak evidence，該 capability 應維持 legacy gate、降低並行度或 Disabled。

每項 action 必須定義 evidence provenance、歸因窗口、互斥來源與 ambiguity handling。矛盾或無法歸因時回 Uncertain 並 fail closed，不得挑選最方便的 pending task 結案。

---

## 10. Camera Ownership

`CameraStateId` 只能描述已知命令歷史，不能證明玩家沒有移動視角。Camera control 改以短期 lease 表示：

```csharp
CameraLease
{
    LeaseId
    Owner
    AcquiredAt
    ObservationRevision
    ViewportFingerprint
    ExpiresAt
    State
}
```

`NavigateCameraToTarget` 是 short-lived saga：

```text
Acquire CameraDomain lease
→ ClickMinimap
→ WaitForNewFrame
→ Verify viewport changed as expected
→ Establish new viewport fingerprint
→ Ground local target
→ Complete / Fail
→ Release lease
```

期間偵測 unexpected viewport change、玩家輸入、lease expiry、frame discontinuity 或 fingerprint mismatch 時：

```text
LeaseLost
→ invalidate viewport targets
→ stop local dispatch
→ fail closed
```

所有 `ViewportCoord` 必須綁定 CameraLease／viewport fingerprint／observation revision；只有 `MinimapCoord` 可作為跨 camera 的粗略世界位置假設。

---

## 11. Actor／Entity Observation Gate

RTS-E 必須先證明 Runtime 能可靠回答：

- 目前看見的 actor 是否與前一 revision 為同一 track。
- actor 是否真的 idle。
- actor 是否剛被某個 command 使用。
- actor 的 role 是 gatherer、builder、repairer、scout 或其他保留角色。
- TC／building local state 是否可歸因。
- track 消失、遮擋、死亡或重新出現時如何降級。

Entity representation 必須是 evidence-backed track，不必假裝是遊戲內永久 ID：

```text
ActorTrackId
TrackRevision
EvidenceWindow
Role
ActivityState
Confidence
LastSeenAt
CurrentAssignmentId?
```

如果無法可靠分辨 actor 或 role：

```text
Actor/Entity Observation Gate = FAIL
WorkerManager autonomous dispatch = Disabled
```

---

## 12. Resource Grounding Gate

Grounding 分成：

```text
Minimap anchor：世界的大概位置
Viewport grounding：目前 camera lease 下可點擊的局部位置
```

`WorldTarget` 至少包含：

```text
TargetId
ResourceKind
MinimapCoord?
ViewportCoord?
CameraLeaseId?
ObservationRevision
Confidence
State
LastSeenAt
LastSuccessfulUseAt
FailureCount
EvidenceSource
```

狀態可為：

```text
Confirmed
Stale
Suspect
Depleted
Unavailable
```

RTS-H Gate 至少要求：

- target 有可重複的跨幀證據與 confidence calibration。
- Viewport target 在 camera lease 遺失後立即 invalid。
- failed interaction 會降低信心、轉 Suspect 或觸發 reground。
- 不得無限重用舊座標。
- fixture／replay 覆蓋 stale、camera move、target loss 與 wrong-target rejection。
- user-operated live trace 證明實際 UI action、plan/candidate、sent input、前後觀測與 confirmation。

---

## 13. Finite Task 與 Persistent Assignment

### FiniteCommandTask

適用於 QueueVillager、BuildHouse、ResearchTech、AdvanceAge：

```text
Issued → Accepted → Completed
                  ↘ Failed / Cancelled when explicitly supported
```

### PersistentAssignment

適用於 Gather、Scout、Repair、Patrol：

```text
Assigned → Active → Interrupted
                  → Reassigned
                  → TargetLost
                  → Released
```

Persistent assignment 是 world model 中 actor 的目前職責，不是永遠掛在 `pendingTasks` 的有限命令。一次輸入的 acceptance task 與長期 assignment record 必須分開。

RTS-F 可以先以 fixture 建立狀態模型與 transition tests，但不授權任何 autonomous dispatch。

---

## 14. WorkerManager

WorkerManager 只能消費已通過 Gate 的 actor、target、policy 與 observation。

Worker allocation policy 使用 minimum、weight 與 eligible pool：

```json
{
  "food": { "min": 6, "weight": 0.55 },
  "wood": { "min": 3, "weight": 0.30 },
  "gold": { "min": 0, "weight": 0.15 }
}
```

Builder、Scout、Repairer 與策略保留角色不計入 normal economy pool。策略切換使用 convergence policy：

```text
MaxReassignmentsPerObservationRevision
ReassignmentCooldown
TaskSwitchPenalty
CarryingResourcePenalty
StrategicRolePenalty
```

RTS-G 可在 fixture 上先開發與驗證演算法，但正式 Production enable 必須寫死為：

```text
RTS-C Dispatch Safety Gate = PASS
AND RTS-E Actor/Entity Observation Gate = PASS
AND RTS-H Resource Grounding Gate = PASS
```

此外，對應的 RTS-F assignment model 必須已實作並通過 regression tests。任一 Gate 失效時，WorkerManager autonomous dispatch 立即 Disabled；不得退回猜測 actor 或 target。

這避免「知道某個 worker 是 idle，但不知道安全、有效、最新的目標在哪裡」。

---

## 15. Production／Population／Reservation

只有治理、觀測、dispatch safety 與所需 action evidence 都成立後，才將 maintenance 逐步移入 Runtime。

### Production

`MaintainVillagerProduction` 只授權在已確認 TC、queue、資源、人口與 Policy 限制下產生 `QueueVillager` candidate。一次仍只 enqueue 一名；同一 observation 不得重送。

### Population

至少追蹤：

```text
ObservedPopulation
ObservedCapacity
AcceptedQueuedPopulation
AcceptedPendingHousingCapacity
PendingSpend
```

未知值不參與推導。固定座標 housing 在 RTS-H 前不得由 autonomous maintenance 放大。

### Reservation Ledger

```csharp
ResourceReservation
{
    Id
    Owner
    Purpose
    Resource
    Amount
    Priority
    Kind // Hard / Soft
    CreatedRevision
    ExpiresAt
    StrategyRevision
}
```

另有 `PendingSpend`，從 Issued 起保留，直到 Accepted／Rejected／timeout reconciliation，避免 OCR 尚未刷新時再次花費。

```text
Spendable = Observed - HardReservations - PendingSpend
SoftReservations 依 candidate priority 決定是否可被突破
```

新 StrategyRevision 可以撤銷舊 revision 尚未承諾的 reservation；已 Issued／Accepted 支出不得從 ledger 消失後被再次花費。

---

## 16. Gate Dependency DAG

正式 capability Gate 的主 DAG：

```text
RTS-A Governance / Decision Authority
            ↓
RTS-B Observation Contract
            ↓
RTS-C Dispatch Safety
       ↙            ↘
RTS-D Camera       RTS-E Actor/Entity Gate
 Ownership             │
       ↓                │
RTS-H Resource Grounding Gate
       ↘                ↙
        RTS-G WorkerManager
              ↓
   RTS-I Production / Population /
       Reservation integration
```

RTS-F Persistent Assignments 是資料模型工作流：在 RTS-B／RTS-C contract 穩定後可用 fixture 開發，必須在 RTS-G production enable 前完成；它本身不會讓 RTS-E 或 RTS-H 由 FAIL 變 PASS，也不授權 dispatch。

不可繞過的 WorkerManager production Gate：

```text
EnableWorkerManagerProduction =
    RtsCDispatchSafetyGate == PASS
    && RtsEActorEntityObservationGate == PASS
    && RtsHResourceGroundingGate == PASS
```

---

## 17. Workstreams

### RTS-A — Governance／Decision Authority

- 採用 ADR 0021。
- 定義 StrategyPolicy、Immediate Action、Runtime Maintenance 與取消／優先規則。
- 定義使用者授權 capability。
- 將提案與 ADR 納入文件索引。

Gate：沒有未定義的第二 action decision maker；所有 autonomous action 都能追溯到使用者授權與 Policy capability。

### RTS-B — Observation Contract

- 建立 FrameId、ObservationRevision、DerivedStateRevision、freshness 與 CapabilitySnapshot。
- 明確列出 Runtime 可靠知道與不知道的資料。
- 未知值維持 unavailable／null。

Gate：舊 observation、矛盾欄位及缺少 capability 的 candidate 全部被拒。

### RTS-C — Dispatch Safety

- idempotency、candidate lease、stale reject。
- actuator single-flight、rate limit、cooldown。
- pending spend、conflict domains、user intervention detection。
- acceptance evidence 分級與 ambiguity handling。

Gate：Safety KPI 全數通過；單元測試／replay 只證明狀態機，不宣稱實機自動化有效。

### RTS-D — Camera Ownership

- CameraLease、viewport fingerprint、unexpected change detection。
- `NavigateCameraToTarget` saga。
- camera domain conflict 與 lease-loss fail closed。

Gate：舊 viewport target 在 lease loss 後不可執行；實機能力仍須 user-operated live trace。

### RTS-E — Actor／Entity Observation Gate

- evidence-backed actor/building tracks。
- idle、role、activity、selection/use attribution。
- 遮擋、消失、死亡與 track ambiguity。

Gate：未能可靠識別 actor／role 時明確 FAIL，不產生 autonomous actor action。

### RTS-F — Persistent Assignment Model

- 分離 FiniteCommandTask 與 PersistentAssignment。
- 建立 Assigned／Active／Interrupted／Reassigned／TargetLost／Released transitions。
- fixture-first regression tests。

Gate：assignment 不污染 pending task；每個 transition 有觀測證據或明確 timeout／release 原因。

### RTS-G — WorkerManager

- fixture-first allocation、idle recovery、newborn handling、scoring 與 convergence。
- 不直接取得 actuator；只產生候選。

Gate：演算法測試通過仍不等於 production enable；正式 enable 必須同時滿足 RTS-C、RTS-E、RTS-H = PASS。

### RTS-H — Resource Grounding Gate

- WorldTarget、minimap anchor、viewport grounding、cache invalidation。
- CameraLease-bound target 與 target evidence calibration。
- Gather local acceptance evidence。

Gate：target freshness、wrong-target rejection、camera invalidation、reground 與 live trace 證據完整。

### RTS-I — Production／Population／Reservation Integration

- 逐項授權 QueueVillager、housing、population projection 與 reservation ledger。
- 導入 PendingSpend 與 StrategyRevision reconciliation。
- 每一 maintenance capability 獨立 promotion，不做一次性全開。

Gate：不重複花費、不突破 hard reservation、不用未知人口推導、不放大固定座標 housing，且 live trace 完整。

---

## 18. 測試與證據

測試以觀測閉環為單位：

```text
Observation revision 1
→ Actor A confirmed idle
→ candidate A → WoodZone2
→ dispatch
→ local acceptance evidence
→ Observation revision 2
→ Actor A confirmed non-idle / Active assignment
→ Actor B becomes eligible
```

不得讓 scheduler 直接修改 fixture world state 後聲稱閉環成立。測試層級：

- Unit：revision、policy、priority、idempotency、state transition。
- Deterministic replay：多工作並行、干預、stale、歸因矛盾與 Gate loss。
- User-operated live trace：UI action、LLM plan／Policy、Runtime candidate、sent input、before／after observation 與 confirmation。

只有最後一項可作為 live automation 有效的證據。

---

## 19. KPI

### Safety Gate

```text
UnsafeInputCount = 0
DuplicateDispatchRate = 0
WrongActorRate = 0
FalseAcceptanceRate = 0
StaleObservationDispatch = 0
CameraLeaseViolation = 0
```

另量測：

```text
UserInterventionStopLatency median / P95 / max
CapabilityLossStopLatency median / P95 / max
AcceptanceAmbiguityRate
FailClosedCount by reason
```

### Performance

Safety Gate 通過後才評估：

```text
IdleRecovery median / P95
NewVillagerAssignment median / P95
TC idle time
Population-block duration
Worker allocation convergence time
```

慢兩秒可接受；錯派正在蓋房的村民不可接受。

---

## 20. Telemetry 與隱私

Runtime diagnostics 預設遵循 Local、no-frame-persistence 與既有 privacy boundary。若資料被定義為產品 Telemetry，仍須明確 opt-in。

每筆 candidate／dispatch 至少可稽核：

```text
ObservationRevision
DerivedStateRevision
StrategyRevision
CandidateId / IdempotencyKey
CapabilitySnapshot
UserAuthorizationScope
ActorTrackId / TargetId when verified
ChosenPriority
BlockedReason
AcceptanceEvidenceLevel / Provenance
CameraLeaseId when applicable
```

不得保存 screenshot、base64 或為了除錯而捏造 entity identity。高頻 evaluation 不應逐 tick 無限制寫入；應使用事件式記錄、sampling、大小上限與 retention policy。

---

## 21. 明確不做

- 不把 Architecture Proposal 當成已通過的 implementation plan。
- 不因 Runtime 是 deterministic 就假設輸入必然安全。
- 不讓 LLM 或 Runtime 輸出未驗證座標。
- 不讓 evaluation cadence 等同 dispatch cadence。
- 不在相同 observation revision 重複 dispatch。
- 不把 pending world task 當 global input lock，也不讓 input actuator 並行。
- 不以單一全域 resource delta 完成高並行 action 歸因。
- 不在 RTS-E、RTS-H、RTS-C 任一 Gate 未通過時 production-enable WorkerManager。
- 不在 grounding Gate 前放大固定座標 BuildHouse。
- 不以 fixture、unit test 或 replay 宣稱 live automation 成功。

---

## 22. 提案完成條件

本提案只有在下列事項完成後，才可被拆成 implementation plans：

- 每個 Workstream 有 owner、輸入 contract、輸出 artifact 與明確 PASS／FAIL Gate。
- StrategyPolicy 與 capability schema 另有 Accepted ADR 或對 ADR 0021 的修訂。
- Observation、dispatch safety、camera、actor 與 grounding 的驗收資料來源明確。
- 使用者授權 UI／設定與停止行為明確。
- 對應自動回歸、diagnostic replay 與 user-operated live trace 格式明確。
- 正式 Project Phase 範圍經使用者明確調整；否則仍維持 Phase 0 Vision Spike。

