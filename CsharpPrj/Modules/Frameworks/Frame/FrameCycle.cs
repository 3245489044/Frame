#nullable enable

using System;

namespace Modules.Frameworks.Frame;

/// <summary>
/// 帧片段来源（**纯数据端口**）：载体实现本接口描述「本帧有哪些可画片段」，内核只按深度与声明序定序。
/// <para>端口刻意不含任何领域词：片段键是不透明标识，内核不解释其语义，也不读材质/槽/档位。</para>
/// </summary>
public interface IFramePartSource
{
    /// <summary>片段键（不透明；用于定序对账与问题归因）。</summary>
    string PartKey { get; }

    /// <summary>片段深度（升序 = 绘制序）。</summary>
    int Depth { get; }
}

/// <summary>
/// 帧事实来源（**纯数据端口**）：只回答「介质/主体集合是否变化」，不解释键内容。
/// <para>与 <see cref="FrameEquivalenceKeys"/> 配套：键形状进内核，取值由载体保持不透明。</para>
/// </summary>
public interface IFrameFactsSource
{
    /// <summary>取本帧介质键（未声明 ⇒ false）。</summary>
    /// <param name="key">介质键。</param>
    bool TryGetMediumKey(out string key);

    /// <summary>取本帧主体集合键（未声明 ⇒ false）。</summary>
    /// <param name="key">主体集合键。</param>
    bool TryGetSubjectKey(out string key);
}

/// <summary>帧回退端口：某片段无法按计划兑现时，载体给出「换手段」或「显式原因」。</summary>
public interface IFrameFallback
{
    /// <summary>尝试回退一个片段（无回退 ⇒ false，调用方按片段失败记账）。</summary>
    /// <param name="partKey">片段键。</param>
    /// <param name="reason">未回退原因（false 时必填；禁空串）。</param>
    bool TryFallback(string partKey, out string reason);
}

/// <summary>帧问题出口：载体把「不可兑现/降级」的事实写进统一账，内核不自行构造原因码。</summary>
public interface IFrameIssueSink
{
    /// <summary>登记一条问题。</summary>
    /// <param name="code">受控原因码（由载体词表定义）。</param>
    /// <param name="subject">问题主体（片段键或卡键）。</param>
    void Report(string code, string subject);
}

/// <summary>
/// 一帧的纯数据结果（**不上移载体对象**）：只含计数与恒等式，供域侧投影成自己的快照。
/// </summary>
/// <param name="Parts">已兑现片段数。</param>
/// <param name="Skipped">输入等价跳过数。</param>
/// <param name="Aborted">未记账退出数。</param>
/// <param name="IdentityHolds">账本恒等式是否成立。</param>
public readonly record struct FrameOutcome(int Parts, int Skipped, int Aborted, bool IdentityHolds);
