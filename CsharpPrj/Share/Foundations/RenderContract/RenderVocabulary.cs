#nullable enable

using System;

namespace Share.RenderContract;

/// <summary>
/// 渲染原因码的**唯一词表**（L0）：HTML / WinForms / Surface 三条栈共用。
/// <para>纪律：产生方只引用本类常量，不得再手写字面量；新增原因码只改这一处。
/// 原因码格式固定为 <c>code</c> 或 <c>code:cause</c>（分隔符由 <see cref="Separator"/> 冻结）。</para>
/// <para>本层只冻结词，不含失败分级：Degradable / Structural / Fatal 的判定归 L3 相位层，
/// 本类不提供「哪个码可降级」的第二张表。</para>
/// <para>边界：表面域已存在的细分码枚举（<c>SurfacePaint.Contracts.SurfaceReason</c>）仍是该域的唯一取值域，
/// 不得向它新增跨栈原因码；本类只承载三条栈共用的原因码，两者同义项在 B6 载体等价批收口。</para>
/// </summary>
public static class RenderReason
{
    /// <summary>Code 与 Cause 的分隔符（唯一）。</summary>
    public const char Separator = ':';

    // ---- 数据面（P2：Gather）----

    /// <summary>读数不可用：该域本次取数失败，产出空态并携带本码（逐域降级，不阻断整帧）。</summary>
    public const string ReadUnavailable = "read-unavailable";

    // ---- 产面（P5：Cells/Project）----

    /// <summary>区域 producer 失败：只降该区，其余区仍为 Live。</summary>
    public const string ProducerFailed = "producer-failed";

    // ---- 装配（P0：Declare）----

    /// <summary>程序集错配 / 符号缺失（TypeLoad / MissingMethod）：属可降级，不得记为 ExecutionFailure。</summary>
    public const string AssemblyMismatch = "assembly-mismatch";

    // ---- 呈现（P6：Compose/Present）：两条时间轴必须分开 ----

    /// <summary>时间停滞：时钟轴「多久没有新拍」。</summary>
    public const string TimeStall = "time-stall";

    /// <summary>交付未达：交付轴「本拍有上屏机会但没有落笔」。与 <see cref="TimeStall"/> 不得共用一个码。</summary>
    public const string DeliveryMiss = "delivery-miss";

    // ---- 快照代次（Aged 通道：不计缺失、不复位呈现模型）----

    /// <summary>快照代次落后（cause 形如 <c>a-&gt;b</c>）；属 Aged，不得进入缺失通道。</summary>
    public const string StaleGeneration = "stale-generation";

    // ---- 关系跳过（按原因分档计数，禁一个混合计数）----

    /// <summary>端点未映射。</summary>
    public const string EndpointUnmapped = "endpoint-unmapped";

    /// <summary>派生未声明。</summary>
    public const string DeriveUndeclared = "derive-undeclared";

    /// <summary>重复声明 / 重复映射。</summary>
    public const string Duplicate = "duplicate";

    /// <summary>多处挂载。</summary>
    public const string MultiMount = "multi-mount";

    // ---- 布局 ----

    /// <summary>布局存在未稳定实体（必须与 <c>layout.settled</c> 事实配对）。</summary>
    public const string LayoutUnsettled = "layout-unsettled";

    /// <summary>布局几何非法（结构性问题，按硬失败处理）。</summary>
    public const string LayoutIllegal = "layout-illegal";

    /// <summary>拼装原因码：<paramref name="cause"/> 为空 ⇒ 只返回 Code（不产出悬空分隔符）。</summary>
    /// <param name="code">受控码（应取自本类常量）。</param>
    /// <param name="cause">可选的细化因子（如 <c>MainWindow</c> / <c>a-&gt;b</c>）。</param>
    /// <exception cref="ArgumentException">码为空。</exception>
    public static string Format(string code, string? cause = null)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            throw new ArgumentException("render.reason-empty: 原因码不得为空", nameof(code));
        }

        return string.IsNullOrEmpty(cause) ? code : code + Separator + cause;
    }
}

/// <summary>
/// 区域状态词（L0）：区域产面结果的闭集，供 P5/P6 与事实层共用。
/// <para>「空态」必须带原因码（<see cref="RenderReason"/>），禁以空字符串表示。</para>
/// </summary>
public static class RenderRegionState
{
    /// <summary>本区正常产面。</summary>
    public const string Live = "live";

    /// <summary>本区无面（原因是必填项，见 <see cref="RenderReason.ProducerFailed"/> 等）。</summary>
    public const string Empty = "empty";
}

/// <summary>
/// 事实键的**共享命名空间**（L0）：装配事实与帧事实共用一个点分小写命名空间。
/// <para>已知事实在此登记为 <see cref="FactKey"/> 值；新增事实键必须加入本类，禁止各栈自造同义键
/// （也禁止在别处写 <c>new FactKey("…")</c> 的第二份字面量）。</para>
/// <para>原因分档不进入键名（键保持稳定），分档信息放在 <c>FactScope</c> 的最细归因单元里。</para>
/// </summary>
public static class RenderFactKeys
{
    /// <summary>装配完整度：已装配能力数 / 声明能力数（决定项由差集推导）。
    /// <para>产出方 = <c>Modules.Composition.PortAssembly.AssemblyFact</c>（其 <c>Bound/Declared</c> 在 B1 投影为本事实值）；
    /// 键字面量只在那一处与本处各出现一次，不得再有第三处。</para></summary>
    public static readonly FactKey AssemblyCompleteness = new("assembly.completeness");

    /// <summary>布局未稳定实体数（必须与 <see cref="LayoutSettled"/> 配对）。对应 08 的 <c>Layout_Pending_Unsettled</c>。</summary>
    public static readonly FactKey LayoutPending = new("layout.pending");

    /// <summary>布局已追平数（<see cref="LayoutPending"/> 的配对事实）。08 缺失的「追平对照」。</summary>
    public static readonly FactKey LayoutSettled = new("layout.settled");

    /// <summary>布局非法几何数。对应 08 的 <c>illegal</c>。</summary>
    public static readonly FactKey LayoutIllegal = new("layout.illegal");

    /// <summary>本帧降级数（必须带基线 + 增量）。对应 08 的 <c>degraded</c>。</summary>
    public static readonly FactKey FrameDegraded = new("frame.degraded");

    /// <summary>关系跳过数（原因分档放在 Scope，不在键名里拼接）。对应 08 的 <c>relation_skipped</c>。</summary>
    public static readonly FactKey RelationSkipped = new("relation.skipped");

    /// <summary>未建模项数（字段级清单另存 artifact）。对应 08 的 <c>unmodeled</c>。</summary>
    public static readonly FactKey ModelUnmodeled = new("model.unmodeled");
}

/// <summary>事实所属层（L0）：同一条事实账本按层分组，禁止跨层混槽。</summary>
public enum FactLevel
{
    /// <summary>装配事实（P0：能力声明与绑定结果）。</summary>
    Assembly = 0,

    /// <summary>帧事实（P2–P5：取数 / 布局 / 产面）。</summary>
    Frame = 1,

    /// <summary>呈现事实（P6：上屏机会与交付结果）。</summary>
    Present = 2,
}

/// <summary>责任主体类别（L0）：事实的 owner 必须是可追责的一类主体，不是一个自由字符串。</summary>
public enum FactOwnerKind
{
    /// <summary>控件族（如 TextBox / Panel）。</summary>
    ControlFamily = 0,

    /// <summary>端口（如 measure / paint / present）。</summary>
    Port = 1,

    /// <summary>工作流 / 管线（如 layout / compose）。</summary>
    Workflow = 2,

    /// <summary>渲染载体（如 html / winforms / card）。</summary>
    Renderer = 3,
}

/// <summary>
/// 消费方登记名（L0）：事实必须说明「谁消费」。
/// <para>空集合不可构造（见 <see cref="FactConsumers"/>）；只记不看的必须显式登记
/// <see cref="Accepted"/>，而不是沉默。</para>
/// </summary>
public static class FactConsumerNames
{
    /// <summary>启动 / 发布门禁。</summary>
    public const string Gate = "gate";

    /// <summary>看板 / 健康行。</summary>
    public const string Dashboard = "dashboard";

    /// <summary>告警。</summary>
    public const string Alert = "alert";

    /// <summary>测试断言。</summary>
    public const string Test = "test";

    /// <summary>接受项：明确「只记不看」，不得用空集合代替。</summary>
    public const string Accepted = "accepted";
}
