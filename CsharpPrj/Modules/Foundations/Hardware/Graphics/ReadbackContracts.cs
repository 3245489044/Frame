using System;

namespace Modules.Hardware.Graphics;

/// <summary>异步回读五态（禁 bool 压平「未就绪 / 非法 / 设备丢失 / 满」）。</summary>
public enum ReadbackStatus
{
    /// <summary>已取到有效像素。</summary>
    Ready,

    /// <summary>GPU 尚未完成（本帧不等待，下次再取）。</summary>
    NotReady,

    /// <summary>Map 返回不可用子资源（空指针 / 行距不足），本帧丢弃。</summary>
    Invalid,

    /// <summary>设备被移除/重置，需整体熔断。</summary>
    DeviceLost,

    /// <summary>
    /// 槽位已满，本次提交被拒绝（节奏问题，不是故障）。
    /// <para>它是独立状态而不是被 bool 压平掉的 <c>false</c>：调用方据此区分「GPU 跟不上」
    /// 与其他失败，并可用连续满态拍数判断队列是否已经自锁。</para>
    /// </summary>
    Full,

    /// <summary>
    /// 显存准入拒绝：staging 租用不足（资源压力，不是故障），本拍未拷贝。
    /// <para>与 <see cref="Full"/> 分开：满态是队列深度问题，本态是预算硬上限问题；
    /// 调用方应把两者分别记账，才能区分「该降频」与「该收缩工作集」。</para>
    /// </summary>
    ResourceRejected,
}

/// <summary>
/// 一次「拷入 staging 槽」的结果。拒绝时必须带原因（可归因），不允许用 bool 压平。
/// </summary>
public readonly record struct ReadbackCopyResult(bool Copied, string Reason)
{
    /// <summary>拷贝已提交。</summary>
    public static ReadbackCopyResult Success() => new(true, string.Empty);

    /// <summary>未拷贝；<paramref name="reason"/> 为稳定原因码（用于日志与门禁）。</summary>
    public static ReadbackCopyResult Rejected(string reason) => new(false, reason ?? string.Empty);
}

/// <summary>一次 Map 请求的结果种类：成功 / GPU 尚未完成 / 永久失败（三态，禁 bool）。</summary>
public enum MapOutcomeKind
{
    /// <summary>映射成功，行视图见 <see cref="MappedRows"/>。</summary>
    Got,

    /// <summary>GPU 仍在绘制（可重试），不是失败。</summary>
    NotReady,

    /// <summary>永久失败：本帧不可用，必须出队；是否升至设备级由 <see cref="MapOutcome.DeviceLost"/> 决定。</summary>
    Failed,
}

/// <summary>
/// 映射后的行视图：裸指针 + 行距（两者都由后端取得，语义平台中立）。
/// <para>行距充分性（<c>RowPitch ≥ 行字节</c>）与指针判空由状态机判定，后端不重复判。</para>
/// </summary>
public readonly record struct MappedRows(IntPtr DataPointer, int RowPitch);

/// <summary>
/// Map 的三态结果。永久失败必须携带「是否设备级致命」与平台返回码，
/// 使状态机能在不认平台枚举的前提下区分熔断（<see cref="ReadbackStatus.DeviceLost"/>）
/// 与本帧丢弃（<see cref="ReadbackStatus.Invalid"/>）。
/// </summary>
public readonly record struct MapOutcome(MapOutcomeKind Kind, bool DeviceLost, int FaultCode)
{
    public static MapOutcome Got() => new(MapOutcomeKind.Got, false, 0);

    public static MapOutcome NotReady() => new(MapOutcomeKind.NotReady, false, 0);

    /// <summary>永久失败；<paramref name="deviceLost"/> 为 true 表示设备被移除/重置。</summary>
    public static MapOutcome Failed(bool deviceLost, int faultCode)
        => new(MapOutcomeKind.Failed, deviceLost, faultCode);
}

/// <summary>
/// 回读后端端口：只回答「拷到第几号 staging 槽」「Map 结果三态」「Unmap」，不含状态机。
/// <para>槽位数量、满态排空、有界自旋、超时归因一律由 <see cref="AsyncReadbackPump{TSource}"/> 负责，
/// 后端不得自行重写这些判定（否则出现第二份状态机）。</para>
/// </summary>
public interface IReadbackBackend<in TSource>
{
    /// <summary>
    /// 把 <paramref name="source"/> 拷入指定 staging 槽并提交命令（不等待完成）。
    /// <para>返回 <see cref="ReadbackCopyResult.Copied"/> = false 表示本拍没有拷贝（如 staging 显存准入拒绝）；
    /// 状态机据此不入队，并把原因原样带给调用方。</para>
    /// </summary>
    ReadbackCopyResult CopyToSlot(int slot, TSource source);

    /// <summary>发起非阻塞 Map；成功时经 <paramref name="rows"/> 给出行视图。</summary>
    MapOutcome TryMapStart(int slot, out MappedRows rows);

    /// <summary>结束本次 Map（仅在 <see cref="TryMapStart"/> 返回 <see cref="MapOutcomeKind.Got"/> 后调用）。</summary>
    void Unmap(int slot);
}
