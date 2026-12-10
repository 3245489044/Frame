using System;

namespace Modules.Threading;

/// <summary>
/// UI 运行期超时的**唯一声明表**（数值单源；<see cref="TimingDefaults"/> 的 UI 分区从这里取值转调）。
/// <para>层级不变式：任一嵌套对满足 Inner &lt; Outer —— 内层先落定，外层才有资格收尾；
/// 破坏即装配期 fail-fast（<see cref="Validate"/>），不靠注释。</para>
/// <para>禁在消费点写 <c>FromSeconds(30)</c> / <c>30_000</c> 字面量：本表是唯一写者
/// （守卫 = <c>Check-UiRuntimeContract.ps1</c> C1；消费面只允许引用本表字段）。</para>
/// </summary>
public static class UiTimeouts
{
    // —— 单次交互动作（UI 线程内）——

    /// <summary>帧采集封送（一次采集拍的上界）。</summary>
    public static readonly TimeSpan CardCapture = TimeSpan.FromMilliseconds(2_000);

    /// <summary>句柄强制创建（句柄未建时等 HandleCreated 的上界）。</summary>
    public static readonly TimeSpan HandleCreate = TimeSpan.FromSeconds(2);

    /// <summary>HTML 回流探针（单次探针上界；重试次数由探针自身声明）。</summary>
    public static readonly TimeSpan LoopbackProbe = TimeSpan.FromSeconds(3);

    /// <summary>跨线程封送放弃（同步封送等待的上界）。</summary>
    public static readonly TimeSpan MarshalGiveUp = TimeSpan.FromSeconds(10);

    /// <summary>封送慢告警节拍（只告警，不结束等待）。</summary>
    public static readonly TimeSpan MarshalWarn = TimeSpan.FromSeconds(5);

    /// <summary>结构写入封送（创建/重建控件结构）的放弃上界。</summary>
    public static readonly TimeSpan StructureWriteGiveUp = TimeSpan.FromSeconds(21);

    // —— 一次命令 / 一次加载（跨相位）——

    /// <summary>慢命令告警阈值（只告警，不终止）。</summary>
    public static readonly TimeSpan CommandSlow = TimeSpan.FromSeconds(15);

    /// <summary>afterLoad / initCommands 等待上界（scope 生命周期据此落 Failed，不再停在 Loading）。</summary>
    public static readonly TimeSpan AfterLoad = TimeSpan.FromSeconds(30);

    /// <summary>
    /// 命令卡死判据（看门狗阈值）。
    /// <para><b>必须 &gt; <see cref="AfterLoad"/></b>：同值时真实原因（afterLoad 未回）与
    /// 外层归因（判卡）会在同一时刻竞争，先到者改写归因（UI-1 病灶）。</para>
    /// </summary>
    public static readonly TimeSpan CommandHang = TimeSpan.FromSeconds(45);

    /// <summary>未声明 timeout 的命令执行的兜底上界。</summary>
    public static readonly TimeSpan AsyncCommandDefault = TimeSpan.FromMinutes(5);

    /// <summary>
    /// 层级不变式（装配期一次；破坏即 fail-fast）。
    /// 判据载体 = 本表字段本身，不含执行者叙述。
    /// </summary>
    public static void Validate()
    {
        Require(HandleCreate, MarshalGiveUp, nameof(HandleCreate));
        Require(MarshalGiveUp, AfterLoad, nameof(MarshalGiveUp));
        Require(AfterLoad, CommandHang, nameof(AfterLoad));
        Require(CommandSlow, CommandHang, nameof(CommandSlow));
        Require(StructureWriteGiveUp, AsyncCommandDefault, nameof(StructureWriteGiveUp));
    }

    private static void Require(TimeSpan inner, TimeSpan outer, string name)
    {
        if (inner >= outer)
        {
            throw new InvalidOperationException(
                $"UI 超时层级违约：{name}({inner}) 必须 < {outer}（内层先落定，否则归因会被外层改写）");
        }
    }
}
