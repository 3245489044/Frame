@{
    # ===== AssemblyClosure 门禁基线（单源；守卫 = Operation\DSL\Meta\Check-AssemblyClosure.ps1）=====
    # 语义：装载组「声明 ⇔ 清单 ⇔ 磁盘」三段闭包；判据载体 = 声明 ∪ deps.json ∪ 文件系统。
    Schema = 'gate-baseline-v1'
    Gate   = 'AssemblyClosure'

    # 正对照：装配组数下限（防声明面坍缩 ⇒ 假绿）
    MinGroups = @{ Value = 7; Origin = 'Derived'; DueWhen = '' }

    # 正对照：已存在根数下限（产物面坍缩保底；实测 filedriven/core/agent ≥3）
    MinRoots = @{ Value = 3; Origin = 'Derived'; DueWhen = '' }

    # A3：函数库程序集归属必须唯一（0 = 缺，>1 = 多源）
    RequireSingleOwnership = @{ Value = $true; Origin = 'Verdict'; DueWhen = '函数库程序集归属改由构建声明派生后重裁' }

    # A5 正对照：跨组同名程序集样本数下限（扫描面坍缩 ⇒ 恒 0 ⇒ 假绿）
    MinSharedAssemblies = @{ Value = 20; Origin = 'Derived'; DueWhen = '' }

    # A5 判据载体（不是存在性）：长度不同 ⇒ 零读取判红；长度相同 ⇒ MVID（PE metadata 的 Module GUID，
    #   确定性构建下由内容派生，只读 KB 级）；该组任一副本读不到 CLR metadata ⇒ 整组回退 SHA256。
    #   等价性复算 = Test-AssemblyFingerprintSelfTest（226 组上 MVID 判定与 SHA256 判定 0 分歧）。
    # A5 产物指纹快照：BuildOutput\.build-gate\artifact-fingerprint.json（schema=artifact-fingerprint-v1）。
    #   构建收尾写一次（此刻产物在 OS 缓存里）；门禁读它免去逐份打开 PE（实测冷读 626 份 ≈10s → 命中 ≈0.4s）。
    #   条目须 length + mtimeTicks 与磁盘一致才被采信；过期项回退实时读取，命中率打印在门禁汇总行。
    # A5 棘轮（许可账）：既定漂移条目数上限（只降不升；销账 = 删 AcceptedDrift 条目 + 同步降本值）
    DriftCeiling = @{ Value = 9; Origin = 'Derived'; DueWhen = '' }

    # 阈值导出（D3）：true ⇒ DriftCeiling 取 AcceptedDrift.Count（删条目即降阈值，禁手写常量漂移）。
    DriftCeilingDerived = @{ Value = $true; Origin = 'Derived'; DueWhen = '' }

    # A6 三面一致（D3）：false = shadow（输出差异表，不改退出码）；翻 true 前置 = attestation-v2 在位且三面差异为 0。
    ThreeFaceRequired = @{ Value = $false; Origin = 'Derived'; DueWhen = 'attestation-v2 在位且 A6 差异为 0 后翻 true' }

    # A7 许可账结构完备：false = shadow；翻 true 前置 = 全条目补齐 Owner/DueWhen（到期机制的事实前提）。
    DebtOwnerRequired = @{ Value = $false; Origin = 'Derived'; DueWhen = 'AcceptedDrift 全条目补齐 Owner/DueWhen 后翻 true' }

    # A5 棘轮（未在册）：未获许可的跨组漂移数上限（0 = 不允许未在册漂移，新增即红）
    # 口径分离的原因：许可账条目本身就是「漂移」，用漂移总数比阈值会把在册项重复计入 ⇒ 恒红。
    UnregisteredDriftCeiling = @{ Value = 0; Origin = 'Derived'; DueWhen = '' }

    # A5 许可账：既定差异（每条须写 Reason 与 DueWhen；销账 = 删条目 + 降 DriftCeiling）
    AcceptedDrift = @(
        @{ Assembly = 'Microsoft.Extensions.Caching.Abstractions'; Reason = '第三方包图差异（filedriven 05-20 / agent+callcenter 06-26 各自还原）'; DueWhen = '统一 NuGet 版本后销账' }
        @{ Assembly = 'Microsoft.Extensions.Configuration.Abstractions'; Reason = '同上（28496B vs 28456B）'; DueWhen = '统一 NuGet 版本后销账' }
        @{ Assembly = 'Microsoft.Extensions.DependencyInjection.Abstractions'; Reason = '同上（65872B vs 65832B）'; DueWhen = '统一 NuGet 版本后销账' }
        @{ Assembly = 'Microsoft.Extensions.Diagnostics.Abstractions'; Reason = 'filedriven 04-17 版 vs agent/callcenter 06-26 版'; DueWhen = '统一 NuGet 版本后销账' }
        @{ Assembly = 'Microsoft.Extensions.FileProviders.Abstractions'; Reason = '同上'; DueWhen = '统一 NuGet 版本后销账' }
        @{ Assembly = 'Microsoft.Extensions.Logging.Abstractions'; Reason = '同上'; DueWhen = '统一 NuGet 版本后销账' }
        @{ Assembly = 'Microsoft.Extensions.Options'; Reason = '同上'; DueWhen = '统一 NuGet 版本后销账' }
        @{ Assembly = 'Microsoft.Extensions.Primitives'; Reason = '同上'; DueWhen = '统一 NuGet 版本后销账' }
        @{ Assembly = 'Card.Surface'; Reason = 'produce 组 48640B（13:27）vs core/engine 35840B（14:27）：produce 侧为独立构建档，非同一消费链'; DueWhen = 'produce 改走统一 Card 发布面后销账' }
    )
}
