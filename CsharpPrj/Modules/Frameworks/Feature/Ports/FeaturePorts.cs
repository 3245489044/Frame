using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Feature;

/// <summary>
/// 功能事实源（领域唯一投影点）：给定上下文产出纯数据事实集。
/// <para>纪律：内核不取数、不读库、不读文件；实现只在本端口之后（Projects 适配层）。</para>
/// </summary>
public interface IFeatureFactsSource
{
    /// <summary>事实源注册键（声明面 <c>factsSourceId</c> 的唯一解析目标）。</summary>
    string SourceId { get; }

    /// <summary>投影当前拍（结构缺陷 ⇒ 抛，禁产半成品）。</summary>
    FeatureFacts Build();
}

/// <summary>
/// 功能声明源（真源适配端口）：<c>.ushar</c> → 冻结 JSON 由上层实现。
/// <para>内核不解析 <c>.ushar</c>（与 Modules.Wiring 同规）；本端口只交原文。</para>
/// </summary>
public interface IFeatureDeclarationSource
{
    /// <summary>取声明原文（不可得 ⇒ false，不抛）。</summary>
    bool TryGetJson(out string json);
}

/// <summary>
/// 选择来源（通用契约）：给定作用域/槽，返回候选快照并承接写回。
/// <para>纪律：每个 <see cref="SourceId"/> 注册点恰一处；未解析 ⇒ 显式 fault（禁静默降级）。</para>
/// </summary>
public interface ISelectionSource
{
    /// <summary>注册键（声明面 <c>sourceId</c> 的唯一解析目标）。</summary>
    string SourceId { get; }

    /// <summary>读取候选与当前选中（只读）。</summary>
    SelectionSnapshot Read(SelectionQuery query);

    /// <summary>写回选择（底层单点由实现决定）。</summary>
    Task<SelectionApplyResult> TryApplyAsync(SelectionApplyRequest request, CancellationToken ct = default);
}

/// <summary>选择查询：来源 + 功能/facet 定位 + 作用域/槽 + 可选基准版本。</summary>
public sealed record SelectionQuery(
    string SourceId,
    string BlockId,
    string FacetId,
    string Scope,
    string Slot,
    string? BaseRevision = null);

/// <summary>候选选项：键 + 显示名 + 文本（候选原文，供预览）。</summary>
public sealed record SelectionOption(string Key, string Label, string Text, bool Selected);

/// <summary>
/// 候选快照：<paramref name="Revision"/> 是内容指纹（选项 + 选中集）；
/// <paramref name="EmptyReason"/> 非空表示「确实没有候选」，禁伪造默认选中。
/// </summary>
public sealed record SelectionSnapshot(
    IReadOnlyList<SelectionOption> Options,
    IReadOnlyList<string> SelectedKeys,
    string Revision,
    string? EmptyReason);

/// <summary>写回请求：整集覆写 + 可选基准版本（乐观并发）。</summary>
public sealed record SelectionApplyRequest(
    string SourceId,
    string BlockId,
    string FacetId,
    string Scope,
    string Slot,
    IReadOnlyList<string> SelectedKeys,
    string? BaseRevision = null);

/// <summary>写回结果：失败必须给原因（禁部分成功报成功）。</summary>
public sealed record SelectionApplyResult(bool Ok, string? Reason, string? NewRevision)
{
    /// <summary>成功回执（新版本可选）。</summary>
    public static SelectionApplyResult Success(string? newRevision = null) => new(true, null, newRevision);

    /// <summary>失败回执（原因必填）。</summary>
    public static SelectionApplyResult Failure(string reason) => new(false, reason, null);
}

/// <summary>
/// 选择来源目录（注册表单源）：按 <see cref="ISelectionSource.SourceId"/> 解析；
/// 重复注册 ⇒ 抛（同名来源两份实现 = 判据二源）。
/// </summary>
public sealed class SelectionSourceCatalog
{
    private readonly Dictionary<string, ISelectionSource> _sources = new(StringComparer.Ordinal);

    /// <summary>已注册来源键（排序稳定）。</summary>
    public IReadOnlyList<string> SourceIds
    {
        get
        {
            var keys = new List<string>(_sources.Keys);
            keys.Sort(StringComparer.Ordinal);
            return keys;
        }
    }

    /// <summary>注册来源（空键/重复键 ⇒ 抛）。</summary>
    public void Register(ISelectionSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (string.IsNullOrWhiteSpace(source.SourceId))
            throw new InvalidOperationException(FeatureCodes.SelectionSourceMissing + ":empty-source-id");

        if (_sources.ContainsKey(source.SourceId))
            throw new InvalidOperationException(FeatureCodes.SelectionSourceMissing + ":duplicate:" + source.SourceId);

        _sources[source.SourceId] = source;
    }

    /// <summary>按键解析（未注册 ⇒ false；调用方必须给显式 fault）。</summary>
    public bool TryGet(string? sourceId, out ISelectionSource source)
    {
        if (string.IsNullOrWhiteSpace(sourceId))
        {
            source = null!;
            return false;
        }

        return _sources.TryGetValue(sourceId!, out source!);
    }
}

/// <summary>功能操作结果：失败必须给原因（禁部分成功报成功）。</summary>
/// <param name="OutputKey">本次操作产生的真实实体键（仅新增类操作；null = 无）。</param>
public sealed record FeatureOpResult(bool Ok, string? Reason, string? OutputKey = null)
{
    /// <summary>成功。</summary>
    public static FeatureOpResult Success { get; } = new(true, null);

    /// <summary>成功并回传真实实体键（<c>new:</c> 占位 id → 真键的唯一回填面）。</summary>
    public static FeatureOpResult SuccessWith(string? outputKey)
        => string.IsNullOrWhiteSpace(outputKey) ? Success : new(true, null, outputKey);

    /// <summary>失败（原因必填）。</summary>
    public static FeatureOpResult Failure(string reason) => new(false, reason);
}

/// <summary>
/// 功能操作处理者（域适配唯一入口）：内核不认识域字符串，域分派只在此层实现。
/// </summary>
public interface IFeatureOpHandler
{
    /// <summary>是否处理该操作（局部判定，禁读外部状态）。</summary>
    bool CanHandle(FeatureOp op);

    /// <summary>执行（失败必须返回原因）。</summary>
    Task<FeatureOpResult> ApplyAsync(FeatureOp op, CancellationToken ct = default);
}
