#nullable enable

using System;
using System.Collections.Generic;

namespace Modules.Leveling.Registry;

/// <summary>范围载体形态。决定"范围是否成立"由谁证明。</summary>
public enum ScopeKind
{
    /// <summary>目录：范围根必须存在且位于 <see cref="RegistrySpec.Root"/> 之下。</summary>
    Directory = 0,

    /// <summary>单文件：范围根必须存在（如一份登记表）。</summary>
    File = 1,

    /// <summary>逻辑闭集：没有磁盘坐标（如枚举/常量表），必须由见证（<see cref="CoverageScope.WitnessKeys"/>）证明未被缩小。</summary>
    Logical = 2,
}

/// <summary>范围枚举深度。必须显式声明，禁"扫到谁算谁"。</summary>
public enum ScopeTraversal
{
    /// <summary>仅顶层。</summary>
    TopLevel = 0,

    /// <summary>递归全部子目录。</summary>
    Recursive = 1,
}

/// <summary>
/// 覆盖范围声明：一个载体"应当被枚举到哪里"的显式事实。
/// <para>
/// 范围不是从扫描推出来的，而是**声明出来的**；声明本身还要被校验（存在、在锚点内、非空、
/// 按声明枚举、见证未缺失）。因此 <see cref="Root"/> 是可被门禁复查的事实，而不是运行时顺手拿到的东西。
/// </para>
/// <para>
/// <see cref="WitnessKeys"/> / <see cref="ExpectedMinimum"/> 是对"范围被缩小/实例被移出"的见证：
/// 没有见证的范围只能证明"范围内没缺"，不能证明"范围没被改小"（<c>R-005</c> 告警）。
/// </para>
/// </summary>
/// <param name="Id">范围 id（出现在违规里）。</param>
/// <param name="Kind">范围形态。</param>
/// <param name="Root">范围根（相对 <see cref="RegistrySpec.Root"/> 或位于其下的绝对路径）。</param>
/// <param name="Traversal">枚举深度（显式声明）。</param>
/// <param name="ExpectedMinimum">见证：范围内至少有这么多实例（不足 ⇒ 范围可疑）。</param>
/// <param name="WitnessKeys">见证：这些键必须仍可见（缺失 ⇒ 实例被移出范围）。</param>
/// <param name="Origin">声明来源（file:line 或登记表 id，审计用）。</param>
public sealed record CoverageScope(
    string Id,
    ScopeKind Kind,
    string Root,
    ScopeTraversal Traversal = ScopeTraversal.Recursive,
    int? ExpectedMinimum = null,
    IReadOnlyList<string>? WitnessKeys = null,
    string? Origin = null)
{
    /// <summary>见证键（空集合而非 null）。</summary>
    public IReadOnlyList<string> EffectiveWitnessKeys => WitnessKeys ?? Array.Empty<string>();

    /// <summary>是否有任何见证（数量下限或键见证）。</summary>
    public bool HasWitness => ExpectedMinimum is not null || EffectiveWitnessKeys.Count > 0;
}

/// <summary>
/// 求差方向与严重度。四个模式覆盖"闭集双向"与"开放集单向"两类真实载体。
/// <list type="bullet">
/// <item><see cref="Closed"/>：双向 Error。必需缺失 = 缺口；实际多余 = 未登记（启动 Entries、着色器阶段）。</item>
/// <item><see cref="RequiredOnly"/>：只查"必需 − 实际"，缺为 Error；实际多余忽略。</item>
/// <item><see cref="Vocabulary"/>：只查"实际 − 必需"，越界为 Error；必需未用忽略（降级原因码：发射了闭集外的码）。</item>
/// <item><see cref="Audit"/>：双向，但"实际多余"仅 Warning（日志词表：词表里有但从未发射）。</item>
/// </list>
/// </summary>
public enum RegistryClosureMode
{
    /// <summary>双向 Error。</summary>
    Closed = 0,

    /// <summary>只查缺口（必需 − 实际）。</summary>
    RequiredOnly = 1,

    /// <summary>只查越界（实际 − 必需）。</summary>
    Vocabulary = 2,

    /// <summary>双向审计：缺口 Error，多余 Warning。</summary>
    Audit = 3,
}

/// <summary>键比较口径。文件名词表用 <see cref="OrdinalIgnoreCase"/>，id/码用 <see cref="Ordinal"/>。</summary>
public enum RegistryKeyComparison
{
    /// <summary>大小写敏感（id / 码）。</summary>
    Ordinal = 0,

    /// <summary>大小写不敏感（文件名）。</summary>
    OrdinalIgnoreCase = 1,
}

/// <summary>
/// 按键豁免：缺口不是"删掉"的，而是**带理由、带次数上限**地放行。
/// <para>与 <see cref="ReferenceWaiver"/> 同一纪律（理由必填、硬上限、逐次计数、用尽即恢复为 Error），
/// 差别只在匹配对象是"载体键"而非"路径边"。</para>
/// </summary>
/// <param name="CarrierId">所属载体。</param>
/// <param name="KeyPattern">键模式（支持 <c>*</c> / <c>?</c>；无通配符 = 精确键）。</param>
/// <param name="Reason">理由（必填；空 ⇒ 声明非法）。</param>
/// <param name="MaxUses">使用次数上限（≥1；用尽后恢复缺口）。</param>
public sealed record RegistryWaiver(
    string CarrierId,
    string KeyPattern,
    string Reason,
    int MaxUses)
{
    /// <summary>不限次数（仍逐次计数、逐次产出告警；不推荐）。</summary>
    public const int Unlimited = int.MaxValue;
}

/// <summary>
/// 一个登记载体：声明工具 + 实际枚举的同一主体。
/// <para><see cref="Mode"/> 与 <see cref="Comparison"/> 是载体语义，必须显式声明；没有默认放行。</para>
/// </summary>
/// <param name="Id">载体 id（<c>launch.entries</c> / <c>log.vocabulary</c> / …）。</param>
/// <param name="Title">人读标题（诊断用）。</param>
/// <param name="Scope">覆盖范围声明（必填；范围自身会被校验）。</param>
/// <param name="Mode">求差方向与严重度。</param>
/// <param name="Comparison">键比较口径。</param>
/// <param name="Waivers">该载体的按键豁免。</param>
/// <param name="Origin">载体来源（file:line 或登记表 id）。</param>
public sealed record RegistryCarrier(
    string Id,
    string Title,
    CoverageScope Scope,
    RegistryClosureMode Mode = RegistryClosureMode.Closed,
    RegistryKeyComparison Comparison = RegistryKeyComparison.Ordinal,
    IReadOnlyList<RegistryWaiver>? Waivers = null,
    string? Origin = null)
{
    /// <summary>豁免（空集合而非 null）。</summary>
    public IReadOnlyList<RegistryWaiver> EffectiveWaivers => Waivers ?? Array.Empty<RegistryWaiver>();

    /// <summary>本载体的键比较器。</summary>
    public StringComparer Comparer => Comparison == RegistryKeyComparison.OrdinalIgnoreCase
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;
}

/// <summary>外部登记表格式（决定用哪个 <see cref="IExternalKeyReader"/>）。</summary>
public enum RegistryExternalFormat
{
    /// <summary>PowerShell 数据文件的字符串数组键（<c>Key = @( 'a' 'b' )</c>）。</summary>
    Psd1Array = 0,

    /// <summary>JSON：<c>Key</c> 为空取顶层属性名；为数组取字符串元素；为对象取属性名。</summary>
    JsonKeySet = 1,
}

/// <summary>
/// 对既有登记表的**续读**声明：不复制内容、不改原表，只把某个键展开成某载体的必需项。
/// <para><see cref="File"/> 相对 <see cref="RegistrySpec.Root"/>。<see cref="CarrierId"/> 必须已声明。</para>
/// </summary>
public sealed record ExternalRegistryDeclaration(
    string Id,
    string CarrierId,
    string File,
    string Key,
    RegistryExternalFormat Format = RegistryExternalFormat.Psd1Array,
    string? Origin = null);

/// <summary>
/// 登记闭合声明：<see cref="Root"/> 是所有范围根的**唯一锚点**；
/// <see cref="Carriers"/> 是"有哪些载体、各自范围在哪"的唯一声明面。
/// </summary>
/// <param name="Schema">必须是 <see cref="SupportedSchema"/>。</param>
/// <param name="Root">锚点（通常 = 仓库根）；范围根逃出它 ⇒ <c>R-004</c>。</param>
/// <param name="Carriers">载体声明。</param>
/// <param name="External">可续读的外部登记表。</param>
/// <param name="Origin">声明来源。</param>
public sealed record RegistrySpec(
    string Schema,
    string Root,
    IReadOnlyList<RegistryCarrier> Carriers,
    IReadOnlyList<ExternalRegistryDeclaration>? External = null,
    string? Origin = null)
{
    /// <summary>唯一受支持的声明 schema。</summary>
    public const string SupportedSchema = "registry-closure-v1";

    /// <summary>外部登记表（空集合而非 null）。</summary>
    public IReadOnlyList<ExternalRegistryDeclaration> ExternalRegistries
        => External ?? Array.Empty<ExternalRegistryDeclaration>();
}

/// <summary>必需项（声明侧）。<see cref="File"/> + <see cref="Line"/> 是缺口可跳转的坐标。</summary>
/// <param name="Key">键。</param>
/// <param name="File">声明点文件。</param>
/// <param name="Line">声明点行号（1-based；0=未知）。</param>
/// <param name="Reason">必需依据（外部登记表 id / 调用点等）。</param>
public sealed record RegistryRequirement(string Key, string? File = null, int Line = 0, string? Reason = null);

/// <summary>实际项（登记/枚举侧）。</summary>
/// <param name="Key">键。</param>
/// <param name="File">实例所在文件。</param>
/// <param name="Line">实例所在行（0=未知）。</param>
/// <param name="Origin">登记来源（登记表/目录/生成物）。</param>
public sealed record RegistryEntry(string Key, string? File = null, int Line = 0, string? Origin = null);

/// <summary>
/// 一次实际枚举的证据。范围是否成立不靠"扫到了"，而靠这里显式报告：
/// <see cref="ScopeHonored"/> 表示是否真的按声明范围枚举；<see cref="ObservedScope"/> 是实际枚举到的根。
/// 两者与声明不符 ⇒ <c>R-004</c>（范围被替换/移动）。
/// </summary>
public sealed record CoverageEvidence(
    IReadOnlyList<RegistryEntry> Entries,
    bool ScopeHonored = true,
    string? ObservedScope = null,
    string? Note = null);

/// <summary>一个载体的实测输入：必需集 + 实际集证据。</summary>
public sealed record RegistryCarrierInput(
    string CarrierId,
    IReadOnlyList<RegistryRequirement> Required,
    CoverageEvidence Actual);
