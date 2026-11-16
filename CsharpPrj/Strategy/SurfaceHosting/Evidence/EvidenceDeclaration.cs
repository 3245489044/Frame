#nullable enable

using System;

namespace Strategy.SurfaceHosting.Evidence;

/// <summary>
/// 一条证据行的声明（msgId + 闸类别）。
/// <para><see cref="WindowMs"/> 仅为记录值：真实窗口由证据 Sink 的预算声明单源给出，
/// 调用点不得用本字段另造一个窗口（避免「两处各写一套毫秒」）。</para>
/// </summary>
public sealed class EvidenceDeclaration
{
    internal EvidenceDeclaration(string messageId, GateKind gate, int windowMs)
    {
        MessageId = messageId;
        Gate = gate;
        WindowMs = windowMs;
    }

    /// <summary>受控键（即日志 msgId）。</summary>
    public string MessageId { get; }

    /// <summary>闸类别。</summary>
    public GateKind Gate { get; }

    /// <summary>记录用窗口毫秒（0 = 由 Sink 预算单源决定）。</summary>
    public int WindowMs { get; }

    public override string ToString() => MessageId + ":" + Gate;
}

/// <summary>
/// 证据出口（L3 适配）：把「闸类别 + 载荷」落到具体日志实现。
/// <para>L1 不引用 <c>Share.SurfacePaint</c>，故窗口/折叠/形状判定全部经本端口注入；
/// 实现方必须保持「抑制条数不丢」（<c>theorems:TH-23</c>）。</para>
/// </summary>
public interface IEvidenceSink
{
    /// <summary>
    /// 按声明类别放行并落盘（载荷 = 单个对象，由 Sink 以 <paramref name="declaration"/> 的 msgId 写出）。
    /// </summary>
    /// <param name="declaration">声明（msgId + 类别）。</param>
    /// <param name="subject">主体（窗口键）。</param>
    /// <param name="shape">状态/形状签名（Changed/Shape 必填）。</param>
    /// <param name="payload">载荷工厂（入参 = 本次回填的抑制条数）。</param>
    /// <param name="fold">折叠回填回调（source, windowMs, suppressed）。</param>
    /// <returns>true = 主行已落盘。</returns>
    bool Emit(
        EvidenceDeclaration declaration,
        string subject,
        string? shape,
        Func<long, object> payload,
        Action<string, int, long> fold);

    /// <summary>
    /// 按「结论闸」放行并落盘：结论键与上次已落盘的不同才写；相同 ⇒ 只累计折叠数。
    /// </summary>
    /// <param name="declaration">声明（类别必须是 <see cref="GateKind.Conclusion"/>）。</param>
    /// <param name="subject">主体（窗口键）。</param>
    /// <param name="conclusion">结论键（只含结论内容，不含测量值）。</param>
    /// <param name="payload">载荷工厂（入参 = 本次回填的抑制条数）。</param>
    /// <param name="fold">折叠回填回调（source, windowMs, suppressed）。</param>
    /// <returns>true = 主行已落盘。</returns>
    bool EmitConclusion(
        EvidenceDeclaration declaration,
        string subject,
        string conclusion,
        Func<long, object> payload,
        Action<string, int, long> fold);

    /// <summary>
    /// 按声明类别放行并落盘（主行写入由调用方提供：一拍内可能产出多行/多出口）。
    /// </summary>
    /// <param name="declaration">声明（msgId + 类别）。</param>
    /// <param name="subject">主体（窗口键）。</param>
    /// <param name="shape">状态/形状签名（Changed/Shape 必填）。</param>
    /// <param name="emitMain">主行写入（入参 = 本次回填的抑制条数）。</param>
    /// <param name="fold">折叠回填回调（source, windowMs, suppressed）。</param>
    /// <returns>true = 主行已落盘。</returns>
    bool EmitRows(
        EvidenceDeclaration declaration,
        string subject,
        string? shape,
        Action<long> emitMain,
        Action<string, int, long> fold);

    /// <summary>直接落盘（Conditional 类别 / 无闸行）。</summary>
    void Write(string messageId, object payload);

    /// <summary>折叠账落盘（按 (窗口, source) 汇总；窗口与汇总由实现方单点承担）。</summary>
    void ReportFolded(string window, string source, long suppressed);

    /// <summary>取走并清零某 (msgId, 主体) 的抑制条数（用于本窗口折叠账）。</summary>
    long ConsumeSuppressed(string messageId, string subject);
}
