#nullable enable

using System;
using ContractFramework.Diagnostics;
using SurfacePaint.Contracts;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 降级发生的阶段（属于「码」的一个维度，存储期不拼进文本）。
/// </summary>
public enum SurfaceDegradationStage
{
    /// <summary>未标注。</summary>
    Unknown = 0,

    /// <summary>声明/采集期。</summary>
    Declare,

    /// <summary>计划/解析/事实装配期。</summary>
    Plan,

    /// <summary>组合器自身（后端选择、页场、前置闸）。</summary>
    Compose,

    /// <summary>引擎后端产面。</summary>
    Engine,

    /// <summary>CPU 后端产面。</summary>
    Cpu,

    /// <summary>分层累加器（裁片/叠入/建场）。</summary>
    Layer,

    /// <summary>帧发布/投递。</summary>
    Publish,

    /// <summary>端口/跨层调用。</summary>
    Transport,
}

/// <summary>
/// 降级的影响范围（属于「码」的一个维度）：卡 / 面 / 层 / 帧 / 窗。
/// </summary>
public enum SurfaceDegradationScope
{
    /// <summary>未标注。</summary>
    Unknown = 0,

    /// <summary>单张卡。</summary>
    Card,

    /// <summary>单个卡面。</summary>
    Face,

    /// <summary>单个分层。</summary>
    Layer,

    /// <summary>整帧。</summary>
    Frame,

    /// <summary>整窗。</summary>
    Window,
}

/// <summary>
/// 降级的码：受控词（<see cref="SurfaceReason"/>）+ 阶段 + 范围。
/// <para>三段都是类型字段；文本码只在 <see cref="Text"/> 按 <see cref="SurfaceReasonCode.Of"/> 取。</para>
/// </summary>
/// <param name="Kind">受控词（唯一词表 <see cref="SurfaceReason"/>）。</param>
/// <param name="Stage">发生阶段。</param>
/// <param name="Scope">影响范围。</param>
public readonly record struct SurfaceDegradationCode(
    SurfaceReason Kind,
    SurfaceDegradationStage Stage,
    SurfaceDegradationScope Scope)
{
    /// <summary>稳定文本码（唯一映射点；不含分隔符）。</summary>
    public string Text => SurfaceReasonCode.Of(Kind);
}

/// <summary>
/// 一次降级的结构化记录：<see cref="Code"/> + <see cref="Subject"/> + <see cref="Detail"/>。
/// <para>存储期只留字段，不拼字符串；文本只在日志边界经 <see cref="Render"/> 渲染一次（转义与文法归 <see cref="OutletRecord"/>）。</para>
/// <para><see cref="Subject"/> 是不透明标识，允许含分隔符（卡 key 形如 <c>winforms:00000001:MainView</c>）；
/// 转义由壳唯一实现，写入点一律原样传入，**不得**在此类之外再做局部转义（否则双重转义）。</para>
/// <para><see cref="Detail"/> 是尾段叶子，可含分隔符，不参与切分。</para>
/// </summary>
public readonly record struct SurfaceDegradation
{
    /// <summary>构造一条降级（主体是不透明标识，任何字符都合法）。</summary>
    /// <param name="code">结构化码。</param>
    /// <param name="subject">主体（卡 key / 层 key / 面 key / 窗口 id；可空）。</param>
    /// <param name="detail">细节（原始原因码/异常类型名；可空）。</param>
    public SurfaceDegradation(SurfaceDegradationCode code, string? subject, string? detail)
    {
        Code = code;
        Subject = subject ?? string.Empty;
        Detail = detail ?? string.Empty;
    }

    /// <summary>结构化码（受控词 + 阶段 + 范围）。</summary>
    public SurfaceDegradationCode Code { get; }

    /// <summary>受控词（<see cref="Code"/> 的快捷读取）。</summary>
    public SurfaceReason Kind => Code.Kind;

    /// <summary>主体（卡/层/面/窗口标识；原样存储，含分隔符也合法）。</summary>
    public string Subject { get; }

    /// <summary>细节（原始原因；尾段叶子，可含分隔符）。</summary>
    public string Detail { get; }

    /// <summary>按受控词 + 阶段 + 范围造一条降级。</summary>
    /// <param name="kind">受控词。</param>
    /// <param name="stage">发生阶段。</param>
    /// <param name="scope">影响范围。</param>
    /// <param name="subject">主体（可空）。</param>
    /// <param name="detail">细节（可空）。</param>
    public static SurfaceDegradation Create(
        SurfaceReason kind, SurfaceDegradationStage stage, SurfaceDegradationScope scope,
        string? subject = null, string? detail = null)
        => new(new SurfaceDegradationCode(kind, stage, scope), subject, detail);

    /// <summary>
    /// 「码 + 细节」两个既有字段 → 结构化（计划/解析问题的入参形态）。
    /// <para>码不入词表 ⇒ 码落 <see cref="SurfaceReason.Unspecified"/>，原文整段进细节，不丢信息。</para>
    /// </summary>
    /// <param name="code">受控码或旧码。</param>
    /// <param name="detail">已分离的细节。</param>
    /// <param name="stage">发生阶段。</param>
    /// <param name="scope">影响范围。</param>
    /// <param name="subject">主体（可空）。</param>
    public static SurfaceDegradation FromParts(
        string? code, string? detail, SurfaceDegradationStage stage, SurfaceDegradationScope scope,
        string? subject = null)
    {
        var trimmed = code?.Trim() ?? string.Empty;
        if (SurfaceReasonCode.TryParse(trimmed, out var kind))
        {
            return Create(kind, stage, scope, subject, detail);
        }

        // 未入词表：保留原文（码可能自带细节），整段进 Detail。
        var raw = string.IsNullOrEmpty(detail) ? trimmed : trimmed + OutletRecord.Separator + detail;
        return Create(SurfaceReason.Unspecified, stage, scope, subject, raw);
    }

    /// <summary>
    /// 旧文本「码[:细节]」→ 结构化（旧数据的唯一入口）。
    /// <para>只按**第一个**分隔符取码（分隔符文法与写向同源：<see cref="OutletRecord.Separator"/>），余下整段是细节。</para>
    /// </summary>
    /// <param name="text">旧文本（可空；空 ⇒ null）。</param>
    /// <param name="stage">发生阶段。</param>
    /// <param name="scope">影响范围。</param>
    /// <param name="subject">主体（可空）。</param>
    public static SurfaceDegradation? FromLegacy(
        string? text, SurfaceDegradationStage stage, SurfaceDegradationScope scope, string? subject = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        var raw = text!.Trim();
        var cut = raw.IndexOf(OutletRecord.Separator);
        if (cut < 0)
        {
            return SurfaceReasonCode.TryParse(raw, out var bare)
                ? Create(bare, stage, scope, subject)
                : Create(SurfaceReason.Unspecified, stage, scope, subject, raw);
        }

        var head = raw[..cut];
        var tail = raw[(cut + 1)..];
        return SurfaceReasonCode.TryParse(head, out var kind)
            ? Create(kind, stage, scope, subject, tail)
            : Create(SurfaceReason.Unspecified, stage, scope, subject, raw);
    }

    /// <summary>
    /// 投影成记录壳（**唯一形状**在 <see cref="OutletRecord"/>）：码 + 阶段 + 范围 + 主体 + 细节。
    /// <para>动作维未接：本账本只承载「降级」事实，动作由出口处按控制流升级（属行为裁定批）。</para>
    /// </summary>
    public OutletRecord ToOutlet()
        => new(Code.Text, Code.Stage.ToString(), Code.Scope.ToString(), Subject, Detail);

    /// <summary>
    /// 日志边界渲染（唯一文本化点在 <see cref="OutletRecord.Render"/>）：<c>码:主体:细节</c>，恒三段（缺省主体写 <c>-</c>）。
    /// <para>码由 <see cref="SurfaceReasonCode"/> 保证不含分隔符；主体按壳的转义规则处理，含分隔符的卡 key 不会破坏段数。</para>
    /// </summary>
    public string Render() => ToOutlet().Render();
}

/// <summary>
/// 降级清单的结构化容器见 <see cref="SurfaceDegradationSet"/>（文件：SurfacePaint/SurfaceDegradationSet.cs）。
/// <para>本文件只定义单条降级记录与码；清单容器放在框架根命名空间，供 <see cref="SurfacePaintReport"/> 直接引用。</para>
/// </summary>
