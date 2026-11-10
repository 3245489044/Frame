#nullable enable

using System;
using System.Collections.Generic;

namespace Modules.Leveling.Registry;

/// <summary>
/// 四个既有消费者的**接入签名**（本轮只给形状，不接线、不改变任何消费者行为）。
/// <para>
/// 接入方式统一为三步，消费者只提供数据，不提供判定：
/// <list type="number">
/// <item>声明载体与范围：<c>RegistryConsumerAdapters.ForXxx(scope)</c> → <see cref="RegistryCarrier"/>。</item>
/// <item>提供必需集与实际集：<c>new RegistryCarrierInput(carrier.Id, required, evidence)</c>；
/// <see cref="CoverageEvidence.ObservedScope"/> 必须填**实际枚举到的根**，否则无法证明范围没被替换。</item>
/// <item>求差：<c>RegistryClosure.Evaluate(spec, inputs)</c>，报告自行决定阻断或仅记录。</item>
/// </list>
/// 未接入 = 不构建 <see cref="RegistrySpec"/> = 零行为变化；缺键/未登记只会出现在报告里。
/// </para>
/// </summary>
public static class RegistryConsumerAdapters
{
    /// <summary>启动入口载体 id。</summary>
    public const string LaunchEntriesCarrierId = "launch.entries";

    /// <summary>日志词表载体 id。</summary>
    public const string LogVocabularyCarrierId = "log.vocabulary";

    /// <summary>着色器阶段载体 id。</summary>
    public const string ShaderStagesCarrierId = "surface.shader-stages";

    /// <summary>降级原因码载体 id。</summary>
    public const string DegradeReasonCodesCarrierId = "surface.degrade-reasons";

    /// <summary>
    /// 启动 Entries：<c>Entries</c> 表 ↔ <c>EnableMent</c> 顶层 <c>*.bat</c>，双向 Error（漏登记 / 登记了磁盘没有 / 重复登记）。
    /// <para>接入签名：</para>
    /// <code>
    /// var carrier = RegistryConsumerAdapters.ForLaunchEntries(
    ///     new CoverageScope(
    ///         Id: "enablement-top",
    ///         Kind: ScopeKind.Directory,
    ///         Root: "EnableMent",
    ///         Traversal: ScopeTraversal.TopLevel,
    ///         ExpectedMinimum: entries.Count,                    // 见证：批处理数不得少于登记数
    ///         WitnessKeys: new[] { "UI启动.bat", "交互启动.bat" })); // 见证：这些入口不得被移出
    ///
    /// var input = new RegistryCarrierInput(
    ///     carrier.Id,
    ///     Required: entries.Select(e =&gt; new RegistryRequirement(e.Script, launchPsd1Path, e.Line)).ToArray(),
    ///     Actual: new CoverageEvidence(
    ///         bats.Select(b =&gt; new RegistryEntry(b.Name, b.FullName)).ToArray(),
    ///         ScopeHonored: true,
    ///         ObservedScope: "EnableMent"));                     // 必须报实际枚举根
    /// </code>
    /// </summary>
    public static RegistryCarrier ForLaunchEntries(
        CoverageScope scope,
        IReadOnlyList<RegistryWaiver>? waivers = null,
        string? origin = null)
        => new(
            LaunchEntriesCarrierId,
            "启动入口登记（Entries ↔ EnableMent 顶层 *.bat）",
            scope,
            RegistryClosureMode.Closed,
            RegistryKeyComparison.OrdinalIgnoreCase,
            waivers,
            origin);

    /// <summary>
    /// 日志词表：发射 id（必需）↔ 全部 <c>*log_messages.json</c> 的 id（实际）。
    /// 缺口（发射了但词表没有）为 Error；词表有但从未发射仅 Warning，不误伤。
    /// <para>因词表分散在 24 个文件，建议 `ScopeKind.Logical` + `ExpectedMinimum: 24` 作见证；
    /// 只用一个目录当范围会被新增/移动的文件绕过。</para>
    /// <para>接入签名：<c>ForLogVocabulary(scope)</c> + 必需集来自词表门禁的发射点扫描（含 file:line），
    /// 实际集来自 24 个 JSON 的 id 并集；`ObservedScope` 填实际命中的文件列表指纹。</para>
    /// </summary>
    public static RegistryCarrier ForLogVocabulary(
        CoverageScope scope,
        IReadOnlyList<RegistryWaiver>? waivers = null,
        string? origin = null)
        => new(
            LogVocabularyCarrierId,
            "日志词表（发射 id ↔ 词表 id）",
            scope,
            RegistryClosureMode.Audit,
            RegistryKeyComparison.Ordinal,
            waivers,
            origin);

    /// <summary>
    /// 着色器阶段：构建门声明的阶段清单（必需）↔ 实际产出的阶段（实际），双向 Error。
    /// 缺失缓冲不得再被 <c>continue</c> 当成"不需要"——它在这里是缺口。
    /// <para>接入签名：<c>ForShaderStages(scope)</c>；范围用 `ScopeKind.Logical`，
    /// `WitnessKeys` 填构建门当前声明的全部阶段名（阶段清单被删一项即可被发现）。</para>
    /// </summary>
    public static RegistryCarrier ForShaderStages(
        CoverageScope scope,
        IReadOnlyList<RegistryWaiver>? waivers = null,
        string? origin = null)
        => new(
            ShaderStagesCarrierId,
            "着色器阶段（构建门阶段清单 ↔ 产物阶段）",
            scope,
            RegistryClosureMode.Closed,
            RegistryKeyComparison.Ordinal,
            waivers,
            origin);

    /// <summary>
    /// 降级原因码：闭集（必需）↔ 实际发射/处理的原因码（实际）。
    /// 只查"实际越界"（发射了闭集外的码 = Error）；闭集里暂未使用的码不算缺口。
    /// <para>接入签名：<c>ForDegradeReasonCodes(scope)</c>；范围用 `ScopeKind.Logical`，
    /// `WitnessKeys` 填闭集全部原因码，必需集 = 闭集常量表，实际集 = 运行期/静态扫描到的原因码。</para>
    /// </summary>
    public static RegistryCarrier ForDegradeReasonCodes(
        CoverageScope scope,
        IReadOnlyList<RegistryWaiver>? waivers = null,
        string? origin = null)
        => new(
            DegradeReasonCodesCarrierId,
            "降级原因码（闭集 ↔ 实际发射）",
            scope,
            RegistryClosureMode.Vocabulary,
            RegistryKeyComparison.Ordinal,
            waivers,
            origin);
}
