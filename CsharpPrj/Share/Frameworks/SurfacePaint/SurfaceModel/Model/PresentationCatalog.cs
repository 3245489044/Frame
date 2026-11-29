#nullable enable

using System;
using System.Collections.Generic;

namespace Share.Conversation.Rendering.Surface;

/// <summary>呈现词面单源（声明面只认字符串；枚举只在域侧结构判定处使用）。</summary>
public static class PresentationWords
{
    /// <summary>未知类（可见占位；不冒充过程面）。</summary>
    public const string Unknown = "unknown";

    /// <summary>气泡面。</summary>
    public const string Bubble = "bubble";

    /// <summary>过程面。</summary>
    public const string Process = "process";

    /// <summary>操作面。</summary>
    public const string Operation = "operation";

    /// <summary>通知面。</summary>
    public const string Notice = "notice";

    /// <summary>不按分类分段。</summary>
    public const string GroupingNone = "none";

    /// <summary>连续同类成段。</summary>
    public const string GroupingContinuousCategory = "continuous-category";

    /// <summary>段横幅。</summary>
    public const string RenderBanner = "banner";

    /// <summary>流式段。</summary>
    public const string RenderStream = "stream";

    /// <summary>平铺段。</summary>
    public const string RenderPlain = "plain";

    /// <summary>主字段 = 字段序首个可见字段。</summary>
    public const string PrimaryFirstField = "first-field";
}

/// <summary>
/// 呈现目录中立契约（机制侧唯一查询口）：机制只按词面取判据，不持有产品词与域枚举。
/// <para>域侧适配实现示例：<c>Share.Conversation.Presentation.PresentationDeclaration</c>。</para>
/// </summary>
public interface IPresentationCatalog
{
    /// <summary>声明是否可用（类清单非空）。</summary>
    bool IsDeclared { get; }

    /// <summary>已声明呈现类标识集（判定「声明词」用）。</summary>
    IReadOnlyCollection<string> ClassIds { get; }

    /// <summary>终答事实类（空 = 未声明）。</summary>
    string TerminalClass { get; }

    /// <summary>操作面通道词。</summary>
    string OperationChannelWord { get; }

    /// <summary>过程面通道词。</summary>
    string ProcessChannelWord { get; }

    /// <summary>操作面类（null = 未声明）。</summary>
    string? OperationClass { get; }

    /// <summary>过程面类（null = 未声明）。</summary>
    string? ProcessClass { get; }

    /// <summary>组节点呈现类。</summary>
    string GroupClass { get; }

    /// <summary>分组模式（<see cref="PresentationWords.GroupingNone"/> / <see cref="PresentationWords.GroupingContinuousCategory"/>）。</summary>
    string GroupingMode { get; }

    /// <summary>行折叠摘要截断上限（字符数；0 = 不截断）。</summary>
    int RowFoldMaxChars { get; }

    /// <summary>角色词 → 兜底类（未登记 ⇒ null）。</summary>
    string? RoleFallbackClassOf(string roleWord);

    /// <summary>结构面词（未声明/未知 ⇒ <see cref="PresentationWords.Unknown"/>）。</summary>
    string SurfaceWordOf(string? classId);

    /// <summary>是否气泡面（只有气泡面可以成为锚点）。</summary>
    bool IsBubbleSurface(string? classId);

    /// <summary>行形态是否气泡（未声明 ⇒ false）。</summary>
    bool IsBubbleRender(string? classId);

    /// <summary>样式 token（未声明 ⇒ 面词，便于可见降级）。</summary>
    string StyleOf(string? classId);

    /// <summary>类静态强调 token（未声明 ⇒ null；规则求值失败时的兜底位）。</summary>
    string? EmphasisOf(string? classId) => null;

    /// <summary>行摘要主字段（未声明 ⇒ <see cref="PresentationWords.PrimaryFirstField"/>）。</summary>
    string PrimaryOf(string? classId);

    /// <summary>类所属分类（未注册 ⇒ null：调用方须显式可见化，禁猜）。</summary>
    string? CategoryOf(string? classId);

    /// <summary>分类文案（未解析/未声明 ⇒ 回退标识）。</summary>
    string CategoryLabel(string? categoryId);

    /// <summary>段渲染形态（未声明 ⇒ <see cref="PresentationWords.RenderBanner"/>）。</summary>
    string CategoryRenderOf(string? categoryId);

    /// <summary>段内行是否折叠为摘要行（未声明 ⇒ false）。</summary>
    bool CategoryRowFold(string? categoryId);

    /// <summary>分类是否已声明（未声明 ⇒ false：按非分类段处理）。</summary>
    bool HasCategory(string? categoryId);

    /// <summary>分类默认展开（未声明 ⇒ false）。</summary>
    bool CategoryOpensByDefault(string? categoryId);

    /// <summary>分类「有异常才展开」（未声明 ⇒ false）。</summary>
    bool CategoryOpensOnError(string? categoryId);
}

/// <summary>空目录（声明不可用）：一切落 unknown，不猜、不成气泡。</summary>
public sealed class EmptyPresentationCatalog : IPresentationCatalog
{
    /// <summary>唯一实例。</summary>
    public static readonly EmptyPresentationCatalog Instance = new();

    private EmptyPresentationCatalog()
    {
    }

    /// <inheritdoc />
    public bool IsDeclared => false;

    /// <inheritdoc />
    public IReadOnlyCollection<string> ClassIds => Array.Empty<string>();

    /// <inheritdoc />
    public string TerminalClass => string.Empty;

    /// <inheritdoc />
    public string OperationChannelWord => PresentationWords.Operation;

    /// <inheritdoc />
    public string ProcessChannelWord => PresentationWords.Process;

    /// <inheritdoc />
    public string? OperationClass => null;

    /// <inheritdoc />
    public string? ProcessClass => null;

    /// <inheritdoc />
    public string GroupClass => PresentationWords.Process;

    /// <inheritdoc />
    public string GroupingMode => PresentationWords.GroupingNone;

    /// <inheritdoc />
    public int RowFoldMaxChars => 0;

    /// <inheritdoc />
    public string? RoleFallbackClassOf(string roleWord) => null;

    /// <inheritdoc />
    public string SurfaceWordOf(string? classId) => PresentationWords.Unknown;

    /// <inheritdoc />
    public bool IsBubbleSurface(string? classId) => false;

    /// <inheritdoc />
    public bool IsBubbleRender(string? classId) => false;

    /// <inheritdoc />
    public string StyleOf(string? classId) => PresentationWords.Unknown;

    /// <inheritdoc />
    public string PrimaryOf(string? classId) => PresentationWords.PrimaryFirstField;

    /// <inheritdoc />
    public string? CategoryOf(string? classId) => null;

    /// <inheritdoc />
    public string CategoryLabel(string? categoryId) => categoryId ?? string.Empty;

    /// <inheritdoc />
    public string CategoryRenderOf(string? categoryId) => PresentationWords.RenderBanner;

    /// <inheritdoc />
    public bool CategoryRowFold(string? categoryId) => false;

    /// <inheritdoc />
    public bool HasCategory(string? categoryId) => false;

    /// <inheritdoc />
    public bool CategoryOpensByDefault(string? categoryId) => false;

    /// <inheritdoc />
    public bool CategoryOpensOnError(string? categoryId) => false;
}
