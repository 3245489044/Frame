# BaseMaintenance — 通用维护框架内核（Modules / L1）

> 面向“按域批量清理/重建/归档/回收”的通用维护内核。
> 纯模型与纯逻辑：零 LLM、零 IO；数据库/文件操作由宿主（Agent）通过端口实现。

## 能力分区

| 目录 | 内容 | 说明 |
|---|---|---|
| `Model/` | `MaintenanceDomainDescriptor` / `MaintenanceAssessment` / `MaintenanceBatchContext` / `MaintenanceBatchResult` / `MaintenanceBatchOutcome` / `MaintenanceDomainProgress` / `MaintenanceVerificationResult` / `MaintenanceRunReport` / `MaintenanceRunOptions` / `MaintenanceRetentionPolicy` / `MaintenanceArchiveRef` | 维护运行、批次、验证、策略、归档引用与报告模型 |
| `Ports/` | `IMaintenanceDomain` / `IMaintenanceStore` / `IMaintenanceSnapshotStore` / `IMaintenanceLock` / `IMaintenanceWriterFence` / `IMaintenanceArchiveStore` / `IMaintenanceClock` | 存储无关的域插件、账本、快照、维护锁、写入围栏、内容寻址归档端口 |
| `Runtime/` | `MaintenanceRunner` / `InMemoryMaintenanceStore` / `InMemoryMaintenanceSnapshotStore` / `InMemoryMaintenanceLock` / `InMemoryMaintenanceWriterFence` / `InMemoryMaintenanceArchiveStore` | 可续跑执行器与内存语义基准 |

## 执行生命周期

```
TryAcquire 维护锁
  → TryAcquire 写入围栏（若注入）
  → 解析域有效策略（DomainPolicies 覆盖全局 Policy，未声明域回落全局）
  → 校验有效策略摘要/续跑策略一致
  → 创建一致性快照（非 DryRun 且域声明 RequiresSnapshot）
  → 按 Descriptor.Order 排序执行域：
      Assess → ExecuteBatch（游标推进，直到 HasMore=false）→ Verify
      归档型域（Compact/Retire）在删除前写归档并校验摘要；批次结果携带 Archives
  → 任一批次/验证失败：写出失败账本、停止后续域（标记 Skipped）；失败不覆盖原运行报告
  → RestoreSnapshotOnFailure 可选恢复；否则保留 SnapshotId 供人工调用 RestoreSnapshot
  → 成功后按 DiscardSnapshotOnSuccess 回收快照
  → 保存 MaintenanceRunReport（含 PolicyDigest / 归档字节 / 净回收）
```

## 铁律

1. **零 IO**：不读写数据库/文件；真实实现由宿主注入。
2. **失败可见**：批次异常、结果非法、游标未推进、归档校验失败、验证失败都进入账本与报告；后续域标记 `Skipped`，不静默继续。
3. **集合式批量**：域按批次+游标处理，不要求逐行对象；`HasMore=true` 时 `NextCursor` 必须非空且必须推进。
4. **DryRun 无变更**：`DryRun=true` 不创建快照、不写归档、不删行；域必须不产生存储变更。
5. **可续跑**：同一 `RunId` + `Resume=true` 从账本读取域进度、批次与游标继续；已完成的批次不重复执行；策略摘要变化拒绝续跑且不覆盖原报告。
6. **归档先行**：`Compact`/`Retire` 必须 `ArchiveRequired=true`（或显式允许无归档）；批次有变更时必须附带已校验的 `ArchiveRef`，Runner 再次验证归档摘要。
7. **快照可恢复**：非 DryRun 运行生成快照 ID；失败可调用 `RestoreSnapshot` 或开启 `RestoreSnapshotOnFailure`；成功可按 `DiscardSnapshotOnSuccess` 回收。
8. **净回收口径**：报告同时给出热库逻辑缩减 `BytesReclaimed`、归档压缩字节 `ArchiveBytesWritten` 与 `NetBytesReclaimed`，避免只看热库变小。
9. **按域策略**：`MaintenanceRunOptions.DomainPolicies` 可按域覆盖全局 `Policy`；`PolicyDigest` 覆盖全局与全部按域有效策略，续跑策略变化拒绝执行；`PolicyProfile` 仅作报告审计元数据。
10. **跳过与指标**：批次结果可携带 `Skipped` 与有界 `Metrics`（跳过原因计数等），报告按域/运行汇总 `Skipped`，不得携带正文或密钥。

## 宿主接线（Agent）

- `Agent.Operation.Maintenance` 实现 `IMaintenanceStore`（SQLite 账本）、`IMaintenanceSnapshotStore`（SQLite/文件快照）与 `IMaintenanceLock`。
- 清理域（派生重建、storage 去重、usage 重算、bootstrap、GC/Vacuum）实现 `IMaintenanceDomain` 并注册到 `MaintenanceRunner`。
- 所有清理命令（health/plan/run/verify/restore）走框架执行器，不直接写一次性 SQL 脚本。
