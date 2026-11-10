#nullable enable

namespace UiBackend.Abstractions;

/// <summary>
/// 跳过的原因分类（诊断单源）：把「真·合法跳过」与「异常降级成 Skip」区分开——
/// 前者是业务/去重的显式决策（不得判失败），后者是装配/计划失败（必须判失败，禁伪装成功）。
/// </summary>
public enum RenderSkipReason
{
    /// <summary>未声明原因（有产物，或迁移期旧式 Skip）。</summary>
    None = 0,

    /// <summary>真·合法跳过：业务显式决定本拍不写。</summary>
    NoChange = 1,

    /// <summary>真·合法跳过：输入指纹未变（去重命中，0 渲染 0 写回）。</summary>
    Fingerprint = 2,

    /// <summary>异常降级：装配/计划阶段抛异常，本拍无法产出（携带 <see cref="RenderOutput.Failure"/>）。</summary>
    Failure = 3,
}

/// <summary>
/// 渲染产物（L1 通用契约，P0「领域只产产物」）——业务/渲染侧函数调用的**类型化返回**：
/// <see cref="Text"/> 为叙述/文本结果（经宿主写回或 DOM set），<see cref="Plan"/> 为写回计划
/// （由写协调器 <see cref="IUiRenderExecutor"/> 单点执行）。二者互斥；均为空 ⇒ <see cref="Skip"/>（不写）。
/// <para>取代「领域内直呼通道写回」：领域只产本对象，DOM 落地由框架协调器负责（去字符串哨兵）。</para>
/// <para>P1：跳过必须可归因——<see cref="SkipReason"/> 说明为什么没写，<see cref="Failure"/> 携带异常摘要；
/// 调用方据 <see cref="IsFailure"/> 把「异常降级」与「合法跳过」分开判（前者不得算成功）。</para>
/// </summary>
public sealed record RenderOutput(string? Text = null, UiWritePlan? Plan = null)
{
    /// <summary>跳过原因（有产物时无意义；<see cref="RenderSkipReason.None"/> = 未声明）。</summary>
    public RenderSkipReason SkipReason { get; init; }

    /// <summary>异常摘要（仅 <see cref="RenderSkipReason.Failure"/> 时非空；含异常类型，便于定位抛出点）。</summary>
    public string? Failure { get; init; }

    /// <summary>不写（显式空产物；等价「无输出」，禁哨兵串）。合法跳过，不算失败。</summary>
    public static RenderOutput Skip { get; } = new();

    /// <summary>异常降级产物：不写，但必须按失败处理（<see cref="IsSkip"/> 仍为 true）。</summary>
    public static RenderOutput Failed(System.Exception exception)
    {
        System.ArgumentNullException.ThrowIfNull(exception);
        return new() { SkipReason = RenderSkipReason.Failure, Failure = Describe(exception) };
    }

    /// <summary>叙述结果（文本）。</summary>
    public static RenderOutput Narrative(string? text) => new(text);

    /// <summary>写回计划产物（由协调器执行）。</summary>
    public static RenderOutput Write(UiWritePlan plan) => new(null, plan);

    /// <summary>是否无产物（不写）。</summary>
    public bool IsSkip => string.IsNullOrEmpty(Text) && Plan is null;

    /// <summary>是否异常降级型跳过（不得判成功）。</summary>
    public bool IsFailure => SkipReason == RenderSkipReason.Failure;

    /// <summary>是否携带写回计划。</summary>
    public bool HasPlan => Plan is not null;

    /// <summary>文本 ↔ 产物隐式转换（兼容既有返回纯文本的注册函数；null/空 ⇒ Skip）。</summary>
    public static implicit operator RenderOutput(string? text)
        => string.IsNullOrEmpty(text) ? Skip : new(text);

    /// <summary>回退为文本（文本为空 ⇒ 空串）。</summary>
    public override string ToString() => Text ?? string.Empty;

    /// <summary>异常摘要单源：类型 + 消息（不含栈，避免日志膨胀；栈由调用方按需追加）。</summary>
    private static string Describe(System.Exception exception)
        => exception.GetType().Name + ": " + exception.Message;
}
