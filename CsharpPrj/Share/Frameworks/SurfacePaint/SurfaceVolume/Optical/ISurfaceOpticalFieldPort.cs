using System;

namespace Share.SurfaceVolume.Optical;

/// <summary>
/// 唯一交接点：前端提交一帧，产出一份不可变快照。
/// <para><b>唯一写入口</b>：其它任何代码不得直接写覆盖存储；实现必须整批校验、一次提交、版本至多 +1。</para>
/// <para><b>幂等</b>：同一 <c>(cards, frameSeq)</c> 重放得到同一 Version 与同一快照内容。</para>
/// <para><b>失败语义</b>：失败时 Version 不变、上一份快照继续有效；失败事实由返回的
/// <see cref="SurfaceFieldCommit"/> 与 <see cref="LastCommit"/> 可见化，<b>不写入快照</b>。</para>
/// </summary>
public interface ISurfaceOpticalFieldPort
{
    /// <summary>提交一帧（唯一写入口）。</summary>
    /// <param name="cards">本帧光学卡（任意顺序；实现按 NearDepthDip → FaceId → Order 定序）。</param>
    /// <param name="frameSeq">帧序号（单调；同序号重放必须幂等）。</param>
    SurfaceFieldCommit CommitFrame(ReadOnlySpan<SurfaceOpticalCard> cards, long frameSeq);

    /// <summary>最近一次提交结果（成功或失败都入账）。</summary>
    SurfaceFieldCommit LastCommit { get; }

    /// <summary>当前快照（后端唯一输入；不可变）。</summary>
    ISurfaceOpticalField Snapshot();
}
