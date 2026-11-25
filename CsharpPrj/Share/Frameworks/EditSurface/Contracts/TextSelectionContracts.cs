using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Share.EditSurface;

/// <summary>
/// 文本选择来源（通用契约）：给定作用域/槽，返回候选快照并承接写回。
/// <para>纪律：每个 <see cref="SourceId"/> 注册点恰一处；未解析 ⇒ 显式 fault（禁静默降级）。</para>
/// </summary>
public interface ITextSelectionSource
{
    /// <summary>注册键（声明面 <c>sourceId</c> 的唯一解析目标）。</summary>
    string SourceId { get; }

    /// <summary>读取候选与当前选中（只读）。</summary>
    TextSelectionSnapshot Read(TextSelectionQuery query);

    /// <summary>写回选择（底层单点由实现决定：域 writer / 行命令 / 段覆写契约）。</summary>
    Task<TextSelectionApplyResult> TryApplyAsync(TextSelectionApplyRequest request, CancellationToken ct = default);
}

/// <summary>选择查询：来源 + 块/facet 定位 + 作用域/槽 + 可选基准版本。</summary>
public sealed record TextSelectionQuery(
    string SourceId,
    string BlockId,
    string FacetId,
    string Scope,
    string Slot,
    string? BaseRevision = null);

/// <summary>候选选项：键 + 显示名 + 文本（候选原文，供预览）。</summary>
public sealed record TextSelectionOption(string Key, string Label, string Text, bool Selected);

/// <summary>
/// 候选快照：<paramref name="Revision"/> 是内容指纹（选项 + 选中集）；
/// <paramref name="EmptyReason"/> 非空表示「确实没有候选」，禁伪造默认选中。
/// </summary>
public sealed record TextSelectionSnapshot(
    IReadOnlyList<TextSelectionOption> Options,
    IReadOnlyList<string> SelectedKeys,
    string Revision,
    string? EmptyReason);

/// <summary>写回请求：整集覆写 + 可选基准版本（乐观并发）。</summary>
public sealed record TextSelectionApplyRequest(
    string SourceId,
    string BlockId,
    string FacetId,
    string Scope,
    string Slot,
    IReadOnlyList<string> SelectedKeys,
    string? BaseRevision = null);

/// <summary>写回结果：失败必须给原因（禁部分成功报成功）。</summary>
public sealed record TextSelectionApplyResult(bool Ok, string? Reason, string? NewRevision)
{
    /// <summary>成功回执（新版本可选）。</summary>
    public static TextSelectionApplyResult Success(string? newRevision = null) => new(true, null, newRevision);

    /// <summary>失败回执（原因必填）。</summary>
    public static TextSelectionApplyResult Failure(string reason) => new(false, reason, null);
}

/// <summary>
/// 选择来源目录（注册表单源）：按 <see cref="ITextSelectionSource.SourceId"/> 解析；
/// 重复注册 ⇒ 抛（同名来源两份实现 = 判据二源）。
/// </summary>
public sealed class TextSelectionSourceCatalog
{
    private readonly Dictionary<string, ITextSelectionSource> _sources = new(StringComparer.Ordinal);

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
    public void Register(ITextSelectionSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (string.IsNullOrWhiteSpace(source.SourceId))
            throw new InvalidOperationException(EditSurfaceCodes.SelectionSourceMissing + ":empty-source-id");

        if (_sources.ContainsKey(source.SourceId))
            throw new InvalidOperationException(EditSurfaceCodes.SelectionSourceMissing + ":duplicate:" + source.SourceId);

        _sources[source.SourceId] = source;
    }

    /// <summary>按键解析（未注册 ⇒ false；调用方必须给显式 fault）。</summary>
    public bool TryGet(string? sourceId, out ITextSelectionSource source)
    {
        if (string.IsNullOrWhiteSpace(sourceId))
        {
            source = null!;
            return false;
        }

        return _sources.TryGetValue(sourceId!, out source!);
    }
}
