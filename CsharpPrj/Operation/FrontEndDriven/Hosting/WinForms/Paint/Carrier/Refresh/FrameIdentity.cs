#nullable enable

namespace FrontEndDriven.WinForms.Paint.Carrier.Refresh;

/// <summary>
/// 一拍帧身份（本拍证据行的**唯一**帧口径）：窗口 + 拍序 + 快照代次 + 是否产出。
/// <para>为什么必须有它：<c>frame.pipeline.timing</c> / <c>phases</c> / <c>capture.wait</c> / <c>compose.thread</c>
/// 过去各自在发射时读渲染器的 <c>LastGeneration</c>。合成在工作线程完成时会改写该字段，
/// 于是同一次刷新在日志里出现两个 <c>frame</c> 值（「哪一拍」按出口漂移）。</para>
/// <para>绑定点唯一 = 拍起点（<c>PushOnceAsync</c> 拿到契约结果之后、任何证据行之前）；此后所有出口只读本结构体。</para>
/// <para>口径：<see cref="Frame"/> 有值 ⇔ <see cref="Produced"/>。未产出时的「无值」由占位词承载，不以 0 / -1 冒充。</para>
/// </summary>
internal readonly record struct FrameIdentity(string Window, long PumpSeq, long? Generation, bool Produced)
{
    /// <summary>帧字段的唯一投影：产出 ⇒ 代次；未产出 ⇒ null（= 无值占位词）。</summary>
    public long? Frame => Produced ? Generation : null;

    /// <summary>绑定一拍身份（拍起点唯一调用点）：代次只在「本拍确实走过渲染」时可读。</summary>
    public static FrameIdentity Bind(string window, long pumpSeq, bool rendered, long? generation, bool produced)
        => new(window, pumpSeq, rendered ? generation : null, produced);
}
