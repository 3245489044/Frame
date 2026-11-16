#nullable enable

using System;
using System.Collections.Generic;

namespace Strategy.SurfaceHosting.Evidence;

/// <summary>
/// 每窗证据出口：把「本窗口的一条事实」与「唯一闸类别」绑定。
/// <para>三条结构性保证（<c>AX.NoSilentOutlet</c> / <c>Strategy.SingleImplementation</c>）：
/// ① 同一 msgId 只能声明一次闸类别（重复且不一致 ⇒ 立即失败，防同一事实两条闸口径）；
/// ② 折叠账按本窗口的 (msgId) 抑制计数累计，**不消费进程级「取走并清零」计数器**（两窗并存不吞账）；
/// ③ 形状签名只由调用方给出的结构身份构成，本类不把测量值拼进签名。</para>
/// </summary>
public sealed class WindowEvidenceEmitter
{
    private readonly string _windowId;
    private readonly IEvidenceSink _sink;
    private readonly Dictionary<string, EvidenceDeclaration> _declared = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _foldPending = new(StringComparer.Ordinal);

    /// <param name="windowId">窗口身份（折叠账的窗口维度）。</param>
    /// <param name="sink">证据出口（L3 适配）。</param>
    public WindowEvidenceEmitter(string windowId, IEvidenceSink sink)
    {
        if (string.IsNullOrEmpty(windowId)) throw new ArgumentException("窗口身份不能为空", nameof(windowId));
        _windowId = windowId;
        _sink = sink ?? throw new ArgumentNullException(nameof(sink));
    }

    /// <summary>声明一条证据（幂等；同 msgId 不同闸类别 ⇒ 抛）。</summary>
    public EvidenceDeclaration Declare(string messageId, GateKind kind, int windowMs = 0)
    {
        ArgumentException.ThrowIfNullOrEmpty(messageId);
        if (_declared.TryGetValue(messageId, out var existing))
        {
            if (existing.Gate != kind)
            {
                throw new InvalidOperationException(
                    "evidence-gate-conflict: '" + messageId + "' 已声明为 " + existing.Gate
                    + "，不得再声明为 " + kind + "（一 msgId 一闸类别）。");
            }

            return existing;
        }

        var declaration = new EvidenceDeclaration(messageId, kind, windowMs);
        _declared[messageId] = declaration;
        return declaration;
    }

    /// <summary>按声明放行并落盘（Conditional / EveryBeat / Windowed）。</summary>
    /// <param name="declaration">声明。</param>
    /// <param name="payload">载荷工厂（入参 = 回填的抑制条数）。</param>
    public bool Emit(EvidenceDeclaration declaration, Func<long, object> payload)
    {
        ArgumentNullException.ThrowIfNull(declaration);
        ArgumentNullException.ThrowIfNull(payload);
        EnsureCurrent(declaration);

        if (declaration.Gate == GateKind.Conditional)
        {
            _sink.Write(declaration.MessageId, payload(0));
            return true;
        }

        if (declaration.Gate is GateKind.Changed or GateKind.Shape or GateKind.Conclusion)
        {
            throw new InvalidOperationException(
                "evidence-shape-required: '" + declaration.MessageId + "' 是 "
                + declaration.Gate + " 类别，必须经 EmitShape / EmitConclusion 提供结构签名。");
        }

        return _sink.Emit(declaration, _windowId, null, payload, NoteFold);
    }

    /// <summary>按声明放行并落盘（Changed / Shape；<paramref name="shape"/> 只含结构身份）。</summary>
    public bool EmitShape(EvidenceDeclaration declaration, string shape, Func<long, object> payload)
    {
        ArgumentNullException.ThrowIfNull(declaration);
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(shape);
        EnsureCurrent(declaration);
        EnsureShapeGate(declaration);

        return _sink.Emit(declaration, _windowId, shape, payload, NoteFold);
    }

    /// <summary>
    /// 按声明放行并落盘（Changed / Shape），主行写入由调用方提供：一拍内可能产出多行/多出口。
    /// </summary>
    public bool EmitShapeRows(EvidenceDeclaration declaration, string shape, Action<long> emitMain)
    {
        ArgumentNullException.ThrowIfNull(declaration);
        ArgumentNullException.ThrowIfNull(emitMain);
        ArgumentNullException.ThrowIfNull(shape);
        EnsureCurrent(declaration);
        EnsureShapeGate(declaration);

        return _sink.EmitRows(declaration, _windowId, shape, emitMain, NoteFold);
    }

    /// <summary>
    /// 按「结论闸」放行并落盘：结论键与上次已落盘的不同才写，相同 ⇒ 只累计折叠数（无心跳）。
    /// <para>结论键只含结论内容（分支码 / 状态集 / 后端来源）；毫秒、代次、条数、帧号一律不进键
    /// （进了就是每拍「新结论」，闸退化为直通）。</para>
    /// </summary>
    public bool EmitConclusion(EvidenceDeclaration declaration, string conclusion, Func<long, object> payload)
    {
        ArgumentNullException.ThrowIfNull(declaration);
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(conclusion);
        EnsureCurrent(declaration);
        if (declaration.Gate != GateKind.Conclusion)
        {
            throw new InvalidOperationException(
                "evidence-conclusion-unexpected: '" + declaration.MessageId + "' 是 "
                + declaration.Gate + " 类别，不接受结论键（应走对应入口）。");
        }

        return _sink.EmitConclusion(declaration, _windowId, conclusion, payload, NoteFold);
    }

    private static void EnsureShapeGate(EvidenceDeclaration declaration)
    {
        if (declaration.Gate is not (GateKind.Changed or GateKind.Shape))
        {
            throw new InvalidOperationException(
                "evidence-shape-unexpected: '" + declaration.MessageId + "' 是 "
                + declaration.Gate + " 类别，不接受结构签名（应走 Emit / EmitConclusion）。");
        }
    }

    /// <summary>
    /// 折叠账唯一出口：把本窗口累计的抑制条数按 source 报到折叠账（30s 汇总由实现方单点）。
    /// <para>调用频率 = 拍边界；无待回填 ⇒ 不产生任何输出。</para>
    /// </summary>
    public void FlushFold()
    {
        if (_foldPending.Count == 0) return;

        KeyValuePair<string, long>[] pending;
        lock (_foldPending) 
        {
            pending = new KeyValuePair<string, long>[_foldPending.Count];
            var index = 0;
            foreach (var pair in _foldPending) pending[index++] = pair;
            _foldPending.Clear();
        }

        foreach (var pair in pending)
        {
            _sink.ReportFolded(_windowId, pair.Key, pair.Value);
        }
    }

    /// <summary>当前待回填的抑制条数（诊断用；不进证据行）。</summary>
    public long PendingFold
    {
        get { lock (_foldPending) { long total = 0; foreach (var value in _foldPending.Values) total += value; return total; } }
    }

    /// <summary>
    /// 本窗口的抑制计数（直接取本窗口主体的闸计数，**不读全局取走并清零计数器**）。
    /// </summary>
    public long WindowSuppressed(EvidenceDeclaration declaration)
    {
        ArgumentNullException.ThrowIfNull(declaration);
        return _sink.ConsumeSuppressed(declaration.MessageId, _windowId);
    }

    private void NoteFold(string source, int windowMs, long suppressed)
    {
        if (suppressed <= 0 || string.IsNullOrEmpty(source)) return;
        lock (_foldPending)
        {
            _foldPending.TryGetValue(source, out var current);
            _foldPending[source] = current + suppressed;
        }
    }

    private void EnsureCurrent(EvidenceDeclaration declaration)
    {
        if (!_declared.TryGetValue(declaration.MessageId, out var existing) || !ReferenceEquals(existing, declaration))
        {
            throw new InvalidOperationException(
                "evidence-undeclared: '" + declaration.MessageId + "' 未在本窗口声明（禁止绕过声明表发射）。");
        }
    }
}
