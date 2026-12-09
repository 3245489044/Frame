using System.Collections.Generic;

namespace Usharp.Semantics;

/// <summary>
/// 静态契约规则目录（**数据**，不是代码）：每条规则 = 规则 id + 码 + 事实种类 + 谓词 + 参数。
/// <para>
/// P0 只落「无需实现面事实即可判定」的三类判据（对应 2026-12-09 运行失败的三个静态缺陷）：
/// ① 入参不在端口词表（<c>entity_type/entity_id</c> 类）；
/// ② 端口声明自相矛盾（<c>nullable/conditional/required</c> 越过端口集）；
/// ③ <c>[Node]</c> 重名静默首胜。
/// </para>
/// <para>
/// <b>未落地的两类</b>（须先补齐事实面，禁以「空规则」占位假装已覆盖）：
/// · 出参信封（<c>impl.branches ⊇ outports \ (nullable∪conditional)</c>）——需 P1 的
/// <c>functions.facts.json</c>（实现面事实）；
/// · <c>exists=tgt ⇒ 目标族有 /Endpoint 面</c>——需先声明「节点 → 族」的边
/// （当前 <c>[Domain]</c> 只声明位置与坐标，没有节点族归属，判据无坐标可读）。
/// </para>
/// </summary>
public static class StaticContractRules
{
    /// <summary>常驻规则集（与领域包无关的通用判据）。</summary>
    public static IReadOnlyList<StaticRuleSpec> Core { get; } = new[]
    {
        // ① 入参必须有来源（**多端点闭包**，不是词表闭包）：同流上游 outport / 端口词表 / 流程 input=。
        //    旧口径（targetKind=Port 单一终点）把「上游已产出」与「调用方传入」两类合法 inport 全判缺失：
        //    实测 92 条里 40 条属前者、52 条属后者 —— 且该码在启动期被当准入判据用，直接 fail-closed。
        //    判据与数据实际来源同粒度，红线才有意义。
        StaticRuleSpec.Of(
            "flow.inport.resolve",
            UsharpDiagnosticCatalog.PortVocabularyUndeclared,
            StaticFactKind.Node,
            StaticContractPredicates.Resolve,
            ("field", "inports"),
            ("nodeKind", "Node"),
            ("flowKind", "Flow"),
            ("stepKind", "Step"),
            ("portKind", "Port"),
            ("upstreamField", "outports"),
            ("inputField", "inputs"),
            ("outputField", "outputs"),
            ("exemptPrefix", "nodes.")),

        // ② 可空/条件产出必须是已声明的出参（否则是「豁免了不存在的端口」＝声明自相矛盾）。
        StaticRuleSpec.Of(
            "node.nullable.subset",
            UsharpDiagnosticCatalog.NodePortDeclConflict,
            StaticFactKind.Node,
            StaticContractPredicates.Subset,
            ("left", "nullable"),
            ("right", "outports")),

        StaticRuleSpec.Of(
            "node.conditional.subset",
            UsharpDiagnosticCatalog.NodePortDeclConflict,
            StaticFactKind.Node,
            StaticContractPredicates.Subset,
            ("left", "conditional"),
            ("right", "outports")),

        // ③ 必填入参必须是已声明的入参（缺 required= 的守则由该规则的反向用法兜住）。
        StaticRuleSpec.Of(
            "node.required.subset",
            UsharpDiagnosticCatalog.NodePortDeclConflict,
            StaticFactKind.Node,
            StaticContractPredicates.Subset,
            ("left", "required"),
            ("right", "inports")),

        // ④ [Node] 名唯一（**作用域 = 文件**）：一个文件 = 一个 [Flow]，节点名是流内命名空间，
        //    跨流同名合法（region 骨架与主链复用同名步骤是既有写法）；同文件内同名才是
        //    读取器静默首胜（步骤→执行体错配的根源）。缺 scope 参数 ⇒ 退化为全局唯一 ⇒ 36 条误报。
        StaticRuleSpec.Of(
            "node.name.unique",
            UsharpDiagnosticCatalog.NodeNameDuplicate,
            StaticFactKind.Node,
            StaticContractPredicates.Unique,
            ("scope", "file")),

        // ⑤ 出参必须被实现**每个分支**真产出（**声明 ↔ 实现**，P1 事实面；∀ 而非 ∃）：
        //    ∀ branch ∈ impl(fn): outports \ (nullable ∪ conditional) ⊆ keys(branch)。
        //    并集语义（∃ branch 有该键）会放过 entity_purge 这类「主分支有 status、早退分支没有」
        //    的真实缺陷 —— 引擎按实际走到的分支判 exec.port-missing，判据必须同粒度。
        //    guardKind=Impl ⇒ 该 fn 无实现事实时跳过（覆盖率不足不得放大成误报）。
        StaticRuleSpec.Of(
            "node.outport.realized",
            UsharpDiagnosticCatalog.NodeOutportUnrealized,
            StaticFactKind.Node,
            StaticContractPredicates.Each,
            ("field", "outports"),
            ("targetKind", "ImplBranch"),
            ("targetPrefixField", "fn"),
            ("guardKind", "Impl"),
            ("minus", "nullable,conditional")),

        // ⑦ 实现自述产出必须被**每个分支**兑现（承诺 ↔ 实现，同一 `each` 谓词、零新代码）：
        //    来源 = Impl 事实的 declared（描述符第三参 producedPorts），目标 = 该 fn 的 ImplBranch。
        //    本条与 ⑤ 的区别：⑤ 的承诺来自 .ushar 的 outports（声明面），本条的承诺来自 C# 代码自己
        //    （实现面），因此即便 .ushar 漏写 outports 也能抓到「代码说产 X，实际分支不产 X」。
        StaticRuleSpec.Of(
            "impl.outport.declared",
            UsharpDiagnosticCatalog.FunctionPortUnrealized,
            StaticFactKind.Impl,
            StaticContractPredicates.Each,
            ("field", "declared"),
            ("targetKind", "ImplBranch"),
            ("targetPrefixField", "fn")),

        // ⑧ 抽取盲区必须进 CI 输出（Warning）：判据对「无事实」的语义是跳过，若盲区不可见，
        //    「没抽到这个函数」与「抽到了且合规」在输出上完全同形 —— 这是框架层最大的假绿来源。
        StaticRuleSpec.Of(
            "impl.coverage.gap",
            UsharpDiagnosticCatalog.ImplCoverageGap,
            StaticFactKind.ImplSkip,
            StaticContractPredicates.Report,
            ("field", "reason"),
            ("text", "实现面抽调盲区（该函数出参判据被跳过，本次未参与校验）")),
    };
}
