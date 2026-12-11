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

    /// <summary>afterLoad / initCommands 单次函数等待上界（函数级；scope 生命周期不据此落 Failed）。</summary>
    public static readonly TimeSpan AfterLoad = TimeSpan.FromSeconds(30);

    /// <summary>
    /// scope afterLoad 相位的**单条预算**（initCommands/onAfterLoad 整体一条命令的上界）。
    /// <para>必须 &gt; <see cref="AfterLoad"/>：函数级超时先落定（归因 = 该函数超时），
    /// 本预算只作「工作仍未返回」的兜底取消，不得与函数超时同值（同值 ⇒ 归因竞争）。</para>
    /// </summary>
    public static readonly TimeSpan AfterLoadCap = TimeSpan.FromSeconds(35);

    /// <summary>
    /// scope afterLoad 相位的**整批预算**（一个 scope 的 PostLoad 相位总量，取消后不再发起后续条目）。
    /// <para>必须 &gt; 单条预算：否则第一条刚跑完批量就已到期（D5 零余量病灶）；
    /// 必须 &lt; <see cref="CommandHang"/>：外层判卡不得先于真实原因落定。</para>
    /// </summary>
    public static readonly TimeSpan AfterLoadBatchCap = TimeSpan.FromSeconds(40);

    /// <summary>
    /// 命令卡死判据（看门狗阈值）。
    /// <para><b>必须 &gt; <see cref="AfterLoadBatchCap"/></b>：同值时真实原因（afterLoad 未回/被取消）与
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
        // 加载相位阶梯：函数级(30) < 单条预算(35) < 整批预算(40) < 判卡(45)。
        Require(AfterLoad, AfterLoadCap, nameof(AfterLoad));
        Require(AfterLoadCap, AfterLoadBatchCap, nameof(AfterLoadCap));
        Require(AfterLoad, CommandHang, nameof(AfterLoad));
        Require(AfterLoadBatchCap, CommandHang, nameof(AfterLoadBatchCap));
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
