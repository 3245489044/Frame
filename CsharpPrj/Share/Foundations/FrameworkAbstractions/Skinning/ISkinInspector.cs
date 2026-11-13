#nullable enable

namespace FrameworkAbstractions.Skinning;

/// <summary>
/// 外观诊断/像素判定的中性读面（命令层与皮肤实现之间的唯一桥）。
/// <para>为什么需要：<c>BackEndDriven</c>（命令层）与 <c>FrontEndDriven</c>（皮肤实现）互不可引用
/// （FrontEndDriven → StateHoldDriven → BackEndDriven 已构成单向链），故以本接口做依赖倒置。</para>
/// <para>实现唯一：<c>FrontEndDriven.WinForms.Paint.Carrier.Diagnostics.SkinInspector</c>；消费方：断言命令（skin-binding / skin-pixels）。</para>
/// </summary>
public interface ISkinInspector
{
    /// <summary>装配/绑定单行描述（结构事实；键序固定，可直接作为失败证据）。</summary>
    string DescribeBinding();

    /// <summary>读单个绑定字段（未知键 ⇒ false；键受控见实现）。</summary>
    /// <param name="key">字段键（enabled/profile/carrier/catalog/layers/unresolvedTokens/attached/painted/global/fingerprint）。</param>
    /// <param name="value">字段值（字符串；数值以不变文化输出）。</param>
    bool TryGetBinding(string key, out string value);

    /// <summary>未解析色值明细（无 ⇒ 空串）。</summary>
    string DescribeUnresolved();

    /// <summary>
    /// 通道/达成判据（结构判据，micro）：该控件在其换肤通道下是否达成（属性通道已接管 / owner-draw 已挂材质）。
    /// <para>与 <see cref="TryInspectPixels"/> 分轴：像素判据只适用于 owner-draw；属性通道的"已接管"是结构事实，
    /// 本方法返回 <see cref="SkinChannelVerdict.StructuralOnly"/> 并在证据里保留 <c>NotApplicable</c>。</para>
    /// </summary>
    /// <param name="controlName">目标控件名。</param>
    /// <param name="evidence">单行证据（通道 + 判据码 + 适用性 + verdict-scope）。</param>
    /// <returns>结构裁决三态（<see cref="SkinChannelVerdict"/>）。</returns>
    SkinChannelVerdict TryInspectChannel(string controlName, out string evidence);

    /// <summary>
    /// 像素判定：控件真实绘制结果 vs 未换肤基线（只读实测，无实现自绘期望）。
    /// </summary>
    /// <param name="controlName">目标控件名（唯一查找口径由实现负责）。</param>
    /// <param name="criteria">采样密度与上下界判据。</param>
    /// <param name="evidence">单行证据（无论通过与否都写出；失败含逐点明细）。</param>
    /// <returns>是否通过。</returns>
    bool TryInspectPixels(string controlName, SkinPixelCriteria criteria, out string evidence);

    /// <summary>
    /// 捕获当前像素到进程内快照（后续用 <see cref="TryComparePixels"/> 做「与基线相等/回落/不累积」判定）。
    /// <para>为什么需要：未换肤基线（BackColor）无法表达「指针光关闭后回到开启前的像素」，必须能对同一控件的前后帧比差。</para>
    /// </summary>
    /// <param name="controlName">目标控件名。</param>
    /// <param name="grid">网格边长（0/1 ⇒ 历史 9 点）。</param>
    /// <param name="captureId">快照 id（同进程内覆盖）。</param>
    /// <param name="evidence">单行证据。</param>
    bool TryCapturePixels(string controlName, int grid, string captureId, out string evidence);

    /// <summary>
    /// 像素判定：当前帧 vs 已捕获快照（逐点 RGBA 距离；上下界同时可判，失败输出逐点明细）。
    /// </summary>
    /// <param name="controlName">目标控件名。</param>
    /// <param name="grid">网格边长（必须与捕获时一致，否则判红）。</param>
    /// <param name="captureId">捕获 id。</param>
    /// <param name="criteria">上下界（作用在「与快照的最大偏移」）。</param>
    /// <param name="evidence">单行证据（失败含逐点明细）。</param>
    bool TryComparePixels(string controlName, int grid, string captureId, SkinPixelCriteria criteria, out string evidence);

    /// <summary>
    /// 区域像素判定：在**宿主控件客户区**的指定矩形内网格采样，并排除指定区域（卡片/阴影带/装饰）。
    /// <para>为什么需要：页面级环境光/径向光只落在 PageField 等页面承载面，而可单点探针的控件都是
    /// 不透明卡片 face —— 控件级 <c>skin-pixels</c> 对页面级光照结构性失明。</para>
    /// <para>采样的是宿主真实绘制位图的像素（<see cref="System.Windows.Forms.Control.DrawToBitmap"/>），
    /// 不是按公式重建的颜色；因此断言只能来自实测像素，不会把实现模型固化成期望。</para>
    /// </summary>
    /// <param name="hostName">宿主控件名（窗体或页面容器）。</param>
    /// <param name="region">采样矩形（宿主客户区**物理像素**；宽/高 ≤ 0 ⇒ 整个客户区）。</param>
    /// <param name="criteria">上下界/基线模式/网格密度（<see cref="SkinPixelCriteria.Grid"/>）。</param>
    /// <param name="evidence">单行证据（含区域统计与实际采样点；失败时含逐点明细）。</param>
    bool TryInspectRegion(string hostName, SkinRegionSpec region, SkinPixelCriteria criteria, out string evidence);

    /// <summary>捕获宿主区域像素到进程内快照（供关闭光源后「回到基线/不残留」逐点比差）。</summary>
    /// <param name="hostName">宿主控件名。</param>
    /// <param name="region">采样矩形（同上）。</param>
    /// <param name="criteria">网格密度（<see cref="SkinPixelCriteria.Grid"/>）。</param>
    /// <param name="captureId">快照 id（同进程内覆盖）。</param>
    /// <param name="evidence">单行证据。</param>
    bool TryCaptureRegion(string hostName, SkinRegionSpec region, SkinPixelCriteria criteria, string captureId, out string evidence);

    /// <summary>区域像素判定：当前帧 vs 已捕获快照（逐点 RGBA 距离；上下界同时可判）。</summary>
    /// <param name="hostName">宿主控件名。</param>
    /// <param name="region">采样矩形（必须与捕获时一致，否则采样点数不符即判红）。</param>
    /// <param name="criteria">上下界/基线模式/网格密度。</param>
    /// <param name="captureId">快照 id。</param>
    /// <param name="evidence">单行证据（失败含最偏离的采样点与色值）。</param>
    bool TryCompareRegion(string hostName, SkinRegionSpec region, SkinPixelCriteria criteria, string captureId, out string evidence);
}

/// <summary>
/// <see cref="ISkinInspector.TryInspectChannel"/> 的三态结构裁决：把「不适用」与「真正失败」分开，禁把 <c>NotApplicable</c> 压成失败。
/// </summary>
public enum SkinChannelVerdict
{
    /// <summary>结构判据未达成或不可判定（propertyOwned=0 / 材质缺失 / 目录未就绪 / 通道不支持）。</summary>
    Fail = 0,

    /// <summary>结构已达成但该通道不产出像素证据（属性通道已接管）：像素判据不适用，不是失败。</summary>
    StructuralOnly = 1,

    /// <summary>结构已达成且像素判据适用（owner-draw 已挂材质）。</summary>
    Pass = 2,
}

/// <summary>矩形（宿主客户区物理像素；<see cref="Width"/>/<see cref="Height"/> ≤ 0 表示由调用方解释为全区域）。</summary>
public readonly record struct SkinRect(int X, int Y, int Width, int Height);

/// <summary>
/// 区域采样规格（宿主客户区物理像素）。
/// <para>排除语义：所有排除矩形都会按 <paramref name="ExcludeMargin"/> 向外扩张，用来吃掉卡片投影/描边/装饰带；
/// 落在任一排除矩形内的网格点被跳过（并在证据里计数）。</para>
/// </summary>
/// <param name="X">区域左上角 X（宿主客户区物理像素）。</param>
/// <param name="Y">区域左上角 Y（宿主客户区物理像素）。</param>
/// <param name="Width">区域宽（≤ 0 ⇒ 宿主客户区宽）。</param>
/// <param name="Height">区域高（≤ 0 ⇒ 宿主客户区高）。</param>
/// <param name="ExcludeControls">要排除的控件名（按其客户区矩形，坐标换算到宿主客户区）。</param>
/// <param name="ExcludeRects">额外排除矩形（已是宿主客户区坐标）。</param>
/// <param name="ExcludeMargin">排除矩形外扩像素（阴影带/装饰；0 ⇒ 不外扩）。</param>
public readonly record struct SkinRegionSpec(
    int X,
    int Y,
    int Width,
    int Height,
    IReadOnlyList<string>? ExcludeControls = null,
    IReadOnlyList<SkinRect>? ExcludeRects = null,
    int ExcludeMargin = 0);

/// <summary>
/// 像素判据（上下界同时可判 + 「等于基线（±ε）」模式）。
/// <para>历史缺口：旧实现只判 <c>MaxDelta &gt;= minDelta</c> 一个下界，无法断言「关闭后回到基线、不残留、不累积」。</para>
/// </summary>
/// <param name="MinDelta">最大偏移的下界（0 ⇒ 不判下界）。</param>
/// <param name="MaxDelta">最大偏移的上界（<see cref="double.PositiveInfinity"/> ⇒ 不判上界）。</param>
/// <param name="ExpectBaseline">true ⇒ 只判「最大偏移 ≤ <paramref name="BaselineEpsilon"/>」（等于基线模式）。</param>
/// <param name="BaselineEpsilon">等于基线模式的容差（RGBA 距离；默认 2.0，覆盖 8bit 量化）。</param>
/// <param name="Grid">网格边长（0/1 ⇒ 历史 9 点）。</param>
public readonly record struct SkinPixelCriteria(
    double MinDelta = 0,
    double MaxDelta = double.PositiveInfinity,
    bool ExpectBaseline = false,
    double BaselineEpsilon = 2.0,
    int Grid = 0);
