#nullable enable

using System;
using System.Collections.Generic;

namespace UiBackend;

/// <summary>
/// 形态参数的**唯一登记项**（令牌 / 能力词 / 单位 / 值域 / 背板依赖）。
/// <para>为什么需要登记表：旧实现把参数固化进 <c>float4</c> 并按 feature 手写 switch，新增一项时
/// 未列出的分支静默取 0；令牌名、caps 词、背板依赖也各写一份，漂移只能靠人眼。
/// 现在「有哪些参数、叫什么、值域多少、是否依赖背板」只在 <see cref="SurfaceGlassParameterRegistry"/> 写一次。</para>
/// </summary>
/// <param name="Feature">形态参数身份。</param>
/// <param name="DeclarationToken"><c>appearance.ushar</c> 声明令牌（如 <c>glass_blur_sigma</c>）。</param>
/// <param name="CapabilityToken">能力矩阵 caps 词（如 <c>blur</c>，拼成 <c>draw_/engine_/css_</c> 键）。</param>
/// <param name="Unit">单位（dip / ratio）。</param>
/// <param name="Min">值域下界（含）。</param>
/// <param name="Max">值域上界（含）。</param>
/// <param name="DependsOnBackdrop">是否依赖背板像素（必须与 <see cref="SurfaceGlassOpticsDependency"/> 同源）。</param>
/// <param name="RequiresDirectionalContent">是否要求方向性/高频内容（折射 / 色散；低频谱只够模糊）。</param>
/// <param name="MinimumQuality">该效果允许的最低画质档（预算未声明时不参与）。</param>
/// <param name="RequiredPrecision">该效果生效所需的兑现精度（只对依赖背板的效果求值）。</param>
/// <param name="DeliversOnCpu">
/// 是否在 CPU / CSS 路径有独立像素产出点（决定兑现表「声明缺席」兜底状态）。
/// <para>引擎路径写满全部登记项，故只有这一列需要逐项声明；兜底逻辑遍历本表，不再按 <see cref="SurfaceGlassFeature.Blur"/> 手写分支。</para>
/// </param>
/// <param name="Consumer">唯一消费点（结构事实，须能在源码定位）。</param>
public readonly record struct SurfaceGlassParameter(
    SurfaceGlassFeature Feature,
    string DeclarationToken,
    string CapabilityToken,
    string Unit,
    float Min,
    float Max,
    bool DependsOnBackdrop,
    bool RequiresDirectionalContent,
    SurfaceFrameQuality MinimumQuality,
    SurfacePrecision RequiredPrecision,
    bool DeliversOnCpu,
    string Consumer);

/// <summary>
/// 形态参数登记表（唯一处）：令牌、值域、背板依赖与消费点都从这里取。
/// <para>装配入口调用 <see cref="EnsureValid"/>：登记表漂移或值与登记不符 ⇒ 抛，不得静默沿用。</para>
/// </summary>
public static class SurfaceGlassParameterRegistry
{
    /// <summary>全部形态参数（顺序即声明面 / 引擎槽位 / 兑现表的稳定序）。</summary>
    public static readonly IReadOnlyList<SurfaceGlassParameter> All = new[]
    {
        new SurfaceGlassParameter(
            SurfaceGlassFeature.Blur, "glass_blur_sigma", "blur", "dip", 0f, 32f, true,
            false, SurfaceFrameQuality.Minimal, SurfacePrecision.Emulated, true,
            "SurfaceFrameComposer（σ 走 SurfaceRaster.Blur） / SurfaceEngineFramePump.BuildItems（Params.x）"),
        new SurfaceGlassParameter(
            SurfaceGlassFeature.Refract, "glass_refract_strength", "refract", "ratio", 0f, 1f, true,
            true, SurfaceFrameQuality.Balanced, SurfacePrecision.Exact, false,
            "SurfaceEngineFramePump.BuildItems（Params.y）"),
        new SurfaceGlassParameter(
            SurfaceGlassFeature.Dispersion, "glass_dispersion", "dispersion", "ratio", 0f, 1f, true,
            true, SurfaceFrameQuality.Full, SurfacePrecision.Exact, false,
            "SurfaceEngineFramePump.BuildItems（Params.z）"),
        new SurfaceGlassParameter(
            SurfaceGlassFeature.Fresnel, "glass_fresnel_strength", "fresnel", "ratio", 0f, 1f, false,
            false, SurfaceFrameQuality.Minimal, SurfacePrecision.Emulated, false,
            "SurfaceEngineFramePump.BuildItems（Params.w）"),
    };

    private static readonly Dictionary<SurfaceGlassFeature, int> Index = BuildIndex();

    /// <summary>登记项在 <see cref="All"/> 中的序（未登记 ⇒ -1）。</summary>
    /// <param name="feature">形态参数。</param>
    public static int IndexOf(SurfaceGlassFeature feature)
        => Index.TryGetValue(feature, out var index) ? index : -1;

    /// <summary>取登记项（未登记 ⇒ 抛）。</summary>
    /// <param name="feature">形态参数。</param>
    public static SurfaceGlassParameter Get(SurfaceGlassFeature feature)
    {
        var index = IndexOf(feature);
        if (index < 0) throw new InvalidOperationException("glass-parameter-unregistered:" + feature);
        return All[index];
    }

    /// <summary>声明令牌名（未登记 ⇒ 抛）。</summary>
    /// <param name="feature">形态参数。</param>
    public static string DeclarationTokenOf(SurfaceGlassFeature feature) => Get(feature).DeclarationToken;

    /// <summary>能力矩阵 caps 词（未登记 ⇒ 抛）。</summary>
    /// <param name="feature">形态参数。</param>
    public static string CapabilityTokenOf(SurfaceGlassFeature feature) => Get(feature).CapabilityToken;

    /// <summary>是否依赖背板像素（未登记 ⇒ 抛）。</summary>
    /// <param name="feature">形态参数。</param>
    public static bool DependsOnBackdrop(SurfaceGlassFeature feature) => Get(feature).DependsOnBackdrop;

    /// <summary>
    /// 按登记表建一组值（**唯一构造口**）：缺项 / 重复 / 非有限 / 越界一律抛。
    /// <para>新增登记项后，旧的定长构造会在这里报 <c>glass-parameter-missing</c>，而不是静默补 0。</para>
    /// </summary>
    /// <param name="entries">参数 → 值。</param>
    public static float[] CreateValues(params (SurfaceGlassFeature Feature, float Value)[] entries)
    {
        var values = new float[All.Count];
        var seen = new bool[All.Count];
        foreach (var (feature, value) in entries)
        {
            var index = IndexOf(feature);
            if (index < 0) throw new InvalidOperationException("glass-parameter-unregistered:" + feature);
            if (seen[index]) throw new InvalidOperationException("glass-parameter-duplicated:" + feature);
            seen[index] = true;
            values[index] = value;
        }

        for (var i = 0; i < seen.Length; i++)
        {
            if (!seen[i]) throw new InvalidOperationException("glass-parameter-missing:" + All[i].Feature);
        }

        EnsureValuesInRange(values);
        return values;
    }

    /// <summary>一组值是否覆盖全部登记项且落在值域内。</summary>
    /// <param name="values">按 <see cref="All"/> 序排列的值。</param>
    public static IReadOnlyList<string> ValidateValues(IReadOnlyList<float> values)
    {
        var issues = new List<string>();
        if (values.Count != All.Count)
        {
            issues.Add("glass-parameter-coverage:" + values.Count + "/" + All.Count);
            return issues;
        }

        for (var i = 0; i < All.Count; i++)
        {
            var parameter = All[i];
            var value = values[i];
            if (!float.IsFinite(value))
            {
                issues.Add("glass-parameter-nonfinite:" + parameter.DeclarationToken);
            }
            else if (value < parameter.Min || value > parameter.Max)
            {
                issues.Add(
                    "glass-parameter-range:" + parameter.DeclarationToken + "=" + value
                    + " not in [" + parameter.Min + "," + parameter.Max + "]");
            }
        }

        return issues;
    }

    /// <summary>登记表自洽校验（身份/令牌唯一、值域合法、背板依赖与既有谓词同源、消费点已登记）。</summary>
    public static IReadOnlyList<string> Validate()
    {
        var issues = new List<string>();
        var features = new HashSet<SurfaceGlassFeature>();
        var declarations = new HashSet<string>(StringComparer.Ordinal);
        var capabilities = new HashSet<string>(StringComparer.Ordinal);
        foreach (var parameter in All)
        {
            if (!features.Add(parameter.Feature))
            {
                issues.Add("glass-parameter-feature-duplicated:" + parameter.Feature);
            }

            if (string.IsNullOrWhiteSpace(parameter.DeclarationToken)
                || !declarations.Add(parameter.DeclarationToken)
                || !parameter.DeclarationToken.StartsWith("glass_", StringComparison.Ordinal))
            {
                issues.Add("glass-parameter-declaration-invalid:" + parameter.DeclarationToken);
            }

            if (string.IsNullOrWhiteSpace(parameter.CapabilityToken)
                || !capabilities.Add(parameter.CapabilityToken))
            {
                issues.Add("glass-parameter-capability-invalid:" + parameter.CapabilityToken);
            }

            if (!float.IsFinite(parameter.Min) || !float.IsFinite(parameter.Max) || parameter.Min > parameter.Max)
            {
                issues.Add("glass-parameter-range-invalid:" + parameter.DeclarationToken);
            }

            if (string.IsNullOrWhiteSpace(parameter.Consumer))
            {
                issues.Add("glass-parameter-accountability-missing:" + parameter.DeclarationToken);
            }
        }

        // 覆盖校验：三份事实（背板依赖 / 方向性 / 最低质量）分属两张登记表，二者都必须覆盖全部效果。
        // 背板依赖只在本表（SurfaceGlassOpticsDependency 仅转发），因此不再对拍第二份字面量。
        foreach (var feature in Enum.GetValues<SurfaceGlassFeature>())
        {
            if (IndexOf(feature) < 0)
            {
                issues.Add("glass-parameter-uncovered:" + feature);
            }

            try
            {
                _ = SurfaceGlassEffectRules.Of(feature);
            }
            catch (ArgumentOutOfRangeException)
            {
                issues.Add("glass-effect-uncovered:" + feature);
            }
        }

        return issues;
    }

    /// <summary>校验失败即抛（登记表是编译期常量；漂移属编程错误，禁静默沿用）。装配入口每帧调用。</summary>
    public static void EnsureValid()
    {
        if (_validated) return;
        var issues = Validate();
        if (issues.Count > 0)
        {
            throw new InvalidOperationException("glass-parameter-registry:" + string.Join(";", issues));
        }

        _validated = true;
    }

    private static void EnsureValuesInRange(IReadOnlyList<float> values)
    {
        var issues = ValidateValues(values);
        if (issues.Count > 0)
        {
            throw new InvalidOperationException("glass-parameter-values:" + string.Join(";", issues));
        }
    }

    private static Dictionary<SurfaceGlassFeature, int> BuildIndex()
    {
        var index = new Dictionary<SurfaceGlassFeature, int>();
        for (var i = 0; i < All.Count; i++)
        {
            // 登记表自身重复项由 Validate() 报；这里保留首项，避免静态初始化抛。
            index.TryAdd(All[i].Feature, i);
        }

        return index;
    }

    private static volatile bool _validated;
}

/// <summary>
/// 某一玻璃层的形态参数（声明值；光仍由 <see cref="SurfaceLightFrame"/> 唯一提供）。
/// <para>值按 <see cref="SurfaceGlassParameterRegistry"/> 的稳定序存储；读取**只经登记表查序**，
/// 不再有「按 feature 手写 switch、未列出静默 0」的第二口径。</para>
/// </summary>
public readonly struct SurfaceGlassLayer
{
    private readonly float[]? _values;

    /// <summary>按登记表全量构造（参数顺序与登记表一致）。</summary>
    /// <param name="blurSigma">模糊半径（DIP；0 = 不模糊）。</param>
    /// <param name="refractStrength">折射强度（0..1）。</param>
    /// <param name="dispersion">色散（0..1）。</param>
    /// <param name="fresnelStrength">菲涅尔边缘强度（0..1）。</param>
    public SurfaceGlassLayer(
        float blurSigma,
        float refractStrength,
        float dispersion,
        float fresnelStrength)
    {
        _values = SurfaceGlassParameterRegistry.CreateValues(
            (SurfaceGlassFeature.Blur, blurSigma),
            (SurfaceGlassFeature.Refract, refractStrength),
            (SurfaceGlassFeature.Dispersion, dispersion),
            (SurfaceGlassFeature.Fresnel, fresnelStrength));
    }

    /// <summary>按登记表序直接构造（长度必须等于登记项数；供测试/投影使用）。</summary>
    /// <param name="values">按 <see cref="SurfaceGlassParameterRegistry.All"/> 序排列的值。</param>
    public SurfaceGlassLayer(IReadOnlyList<float> values)
    {
        var copy = new float[values.Count];
        for (var i = 0; i < values.Count; i++) copy[i] = values[i];
        var issues = SurfaceGlassParameterRegistry.ValidateValues(copy);
        if (issues.Count > 0)
        {
            throw new InvalidOperationException("glass-parameter-values:" + string.Join(";", issues));
        }

        _values = copy;
    }

    /// <summary>是否覆盖全部登记项（默认值 / 未初始化 ⇒ false）。</summary>
    public bool IsComplete
        => _values is { Length: > 0 } && _values.Length == SurfaceGlassParameterRegistry.All.Count;

    /// <summary>模糊半径（DIP）。</summary>
    public float BlurSigma => ValueOf(SurfaceGlassFeature.Blur);

    /// <summary>折射强度。</summary>
    public float RefractStrength => ValueOf(SurfaceGlassFeature.Refract);

    /// <summary>色散。</summary>
    public float Dispersion => ValueOf(SurfaceGlassFeature.Dispersion);

    /// <summary>菲涅尔边缘强度。</summary>
    public float FresnelStrength => ValueOf(SurfaceGlassFeature.Fresnel);

    /// <summary>按登记表序取值（未登记 / 未初始化 ⇒ 抛）。</summary>
    /// <param name="feature">形态参数。</param>
    public float ValueOf(SurfaceGlassFeature feature)
    {
        var index = SurfaceGlassParameterRegistry.IndexOf(feature);
        if (index < 0) throw new InvalidOperationException("glass-parameter-unregistered:" + feature);
        if (_values is null || index >= _values.Length)
        {
            throw new InvalidOperationException("glass-layer-incomplete:" + feature);
        }

        return _values[index];
    }

    /// <summary>按登记表序的全部值（未初始化 ⇒ 空）。</summary>
    public IReadOnlyList<float> Values => _values ?? Array.Empty<float>();

    /// <summary>全 0 形态（登记表长度；未达层/不透明规格用）。</summary>
    public static readonly SurfaceGlassLayer Zero = new(new float[SurfaceGlassParameterRegistry.All.Count]);

    /// <summary>
    /// 把给定效果项归零（其余按登记表序保留）。**按表遍历**，新增光学项不需要改调用方。
    /// </summary>
    /// <param name="features">要归零的效果项。</param>
    public SurfaceGlassLayer Without(IReadOnlyList<SurfaceGlassFeature> features)
    {
        if (_values is null || features.Count == 0) return this;
        var copy = CopyValues();
        for (var i = 0; i < features.Count; i++)
        {
            var index = SurfaceGlassParameterRegistry.IndexOf(features[i]);
            if (index >= 0) copy[index] = 0f;
        }

        return new SurfaceGlassLayer(copy);
    }

    /// <summary>把所有「依赖背板像素」的项归零（材质显式关闭背板；染色/润边保留）。</summary>
    public SurfaceGlassLayer WithoutBackdropDependent()
    {
        if (_values is null) return this;
        var copy = CopyValues();
        var all = SurfaceGlassParameterRegistry.All;
        for (var i = 0; i < all.Count && i < copy.Length; i++)
        {
            if (all[i].DependsOnBackdrop) copy[i] = 0f;
        }

        return new SurfaceGlassLayer(copy);
    }

    private float[] CopyValues()
    {
        var copy = new float[SurfaceGlassParameterRegistry.All.Count];
        if (_values is null) return copy;
        for (var i = 0; i < copy.Length && i < _values.Length; i++) copy[i] = _values[i];
        return copy;
    }
}

/// <summary>
/// 体积光学声明值（<c>glass_transmittance / glass_absorb_color / glass_ior / glass_blur_per_depth</c>）。
/// <para>全部可空：<c>null</c> = 该令牌未声明（Unknown），与声明值 0/1 是两个事实，禁按缺省补齐。</para>
/// <para>单位：τ 用「声明深度单位」（<c>appearance.ushar</c> 的中性体积坐标系，1 单位 = 1 个 z 步），
/// 因此 σ = −ln τ 的单位是 1/声明深度单位。<b>本类型不把深度单位换成 DIP 或 cm</b>：
/// 唯一的物理换算桥是 <c>PenetrationContract.CmPerDip = 2.54/96</c>，只在「世界光学 1/cm ↔ 穿透 1/DIP」那一侧使用；
/// <c>SurfaceLightFieldProbe</c> 的 <c>0.6 cm/DIP</c> 只做 UI→世界格的位置映射，与 σ/厚度无关。两桥禁混算（差 22.68 倍）。</para>
/// </summary>
/// <param name="TransmittancePerDepthUnit">单位深度透射率 τ（每声明深度单位；1 = 全透）。</param>
/// <param name="AbsorbColorArgb">介质吸收色（sRGB 8 位打包 0xRRGGBB；线性化只在消费者唯一入口做）。</param>
/// <param name="Ior">折射率（无量纲，≥1；1 = 无折射位移）。</param>
/// <param name="BlurPerDepth">背景核宽随深度增长系数（σ 单位/深度单位；0 = 不分深度模糊）。</param>
/// <remarks>板厚不在本类型：唯一来源是层声明的 <c>thickness</c>（<c>glass_thickness</c> 令牌已退役，避免双真值）。</remarks>
public readonly record struct SurfaceGlassOptics(
    float? TransmittancePerDepthUnit,
    int? AbsorbColorArgb,
    float? Ior,
    float? BlurPerDepth)
{
    /// <summary>未声明（全部 Unknown）。</summary>
    public static readonly SurfaceGlassOptics None = default;
}

/// <summary>
/// 兑现计算路径（**值域与既有 <c>carrier.compute</c> 键同词**：cpu / engine / css）。
/// <para>同一个宿主载体可以有多条计算路径（winforms = cpu ∨ engine），因此「能兑现哪几项」必须按本枚举分行，
/// 不能按载体 id 分行 —— 否则引擎停帧回落到 CPU 时，两路会被迫共用一行。</para>
/// </summary>
// 兑现计算路径的唯一身份已迁入 Ui.Vocabulary（UiGlassCompute）；
// 本项目经 VocabularyAliases.cs 做编译期名称绑定（不定义第二类型）。

/// <summary>
/// 光学项在某计算路径上的兑现状态（三值，**不是强度**）。
/// <para>强度由档位回答；本枚举只回答「这一项有没有产出像素」。
/// <see cref="Emulated"/> 计入集合（有可见近似、值仍保留），<see cref="Unsupported"/> 不计入（必须摘除并记账）。</para>
/// </summary>
public enum SurfaceGlassDeliveryState
{
    /// <summary>本路径不产出该项像素。</summary>
    Unsupported = 0,

    /// <summary>本路径按声明值产出该项像素。</summary>
    Native = 1,

    /// <summary>有可见近似，但不等于声明值（值保留、逐项记账）。</summary>
    Emulated = 2,
}

/// <summary>兑现状态的来源：声明优先；声明缺席才兜底，且兜底必须显式标注（禁静默默认）。</summary>
public enum SurfaceGlassDeliverySource
{
    /// <summary>来自 <c>appearance.ushar</c> 的载体能力声明。</summary>
    Declared = 0,

    /// <summary>声明缺席时的代码侧兜底（<see cref="SurfaceGlassDeliveryCell.Evidence"/> 必须给出源码位置）。</summary>
    Assumed = 1,
}

/// <summary>兑现表的一格（计算路径 × 光学项）。</summary>
/// <param name="Compute">计算路径。</param>
/// <param name="Feature">光学项。</param>
/// <param name="State">兑现状态。</param>
/// <param name="Source">来源（声明 / 兜底）。</param>
/// <param name="Evidence">可核对证据（<c>declared:&lt;caps 键&gt;=&lt;词&gt;</c> 或 <c>assumed:&lt;源码位置&gt;</c>）。</param>
public readonly record struct SurfaceGlassDeliveryCell(
    SurfaceGlassCompute Compute,
    SurfaceGlassFeature Feature,
    SurfaceGlassDeliveryState State,
    SurfaceGlassDeliverySource Source,
    string Evidence)
{
    /// <summary>本格是否计入兑现集合（<see cref="SurfaceGlassDeliveryState.Unsupported"/> 不计入）。</summary>
    public bool Delivers => State != SurfaceGlassDeliveryState.Unsupported;
}

/// <summary>
/// 载体 × 计算路径 × 光学项 的**兑现表**（唯一数据源）：档位只回答强度，本表回答「这一档声明的几项光学真的产出哪几项」。
/// <para>取值优先读声明（<c>&lt;channel&gt;_&lt;feature&gt;</c>，如 <c>css_blur</c>）；键缺失才落兜底，并标注 <see cref="SurfaceGlassDeliverySource.Assumed"/>
/// 与源码位置。**禁止**用 <c>CapabilityMatrix.SpecOf</c> 建表：它把「缺键」压成 <c>unsupported</c>，会把「没声明」误判成「声明了不支持」。</para>
/// </summary>
public sealed class SurfaceGlassDeliveryTable
{
    /// <summary>未建表（历史重载 / 未装配声明）：不产生任何兑现结论，保持旧行为。</summary>
    public static readonly SurfaceGlassDeliveryTable None = new(
        string.Empty, Array.Empty<SurfaceGlassDeliveryCell>());

    private readonly SurfaceGlassDeliveryCell[] _cells;

    /// <summary>构造兑现表。</summary>
    /// <param name="carrier">载体 id（来源记账用）。</param>
    /// <param name="cells">全部格子（应为 3 路径 × 4 项）。</param>
    public SurfaceGlassDeliveryTable(string carrier, IReadOnlyList<SurfaceGlassDeliveryCell> cells)
    {
        Carrier = carrier ?? string.Empty;
        _cells = new SurfaceGlassDeliveryCell[cells.Count];
        for (var i = 0; i < cells.Count; i++) _cells[i] = cells[i];
    }

    /// <summary>载体 id。</summary>
    public string Carrier { get; }

    /// <summary>是否建过表（<c>false</c> ⇒ 所有查询都不得据此降级）。</summary>
    public bool IsDeclared => _cells.Length > 0;

    /// <summary>取一格（未登记 ⇒ <c>Unsupported</c> + <c>Assumed</c>，证据写明未登记）。</summary>
    /// <param name="compute">计算路径。</param>
    /// <param name="feature">光学项。</param>
    public SurfaceGlassDeliveryCell CellOf(SurfaceGlassCompute compute, SurfaceGlassFeature feature)
    {
        foreach (var cell in _cells)
        {
            if (cell.Compute == compute && cell.Feature == feature) return cell;
        }

        return new SurfaceGlassDeliveryCell(
            compute, feature, SurfaceGlassDeliveryState.Unsupported, SurfaceGlassDeliverySource.Assumed,
            "assumed:table-cell-unregistered:" + compute + "/" + feature);
    }

    /// <summary>取兑现状态。</summary>
    /// <param name="compute">计算路径。</param>
    /// <param name="feature">光学项。</param>
    public SurfaceGlassDeliveryState StateOf(SurfaceGlassCompute compute, SurfaceGlassFeature feature)
        => CellOf(compute, feature).State;

    /// <summary>
    /// 按声明建表：逐计算路径查 <c>&lt;channel&gt;_&lt;feature&gt;</c>（cpu 先查 <c>draw_</c> 再查裸键，与能力矩阵的通道文法一致）；
    /// 键缺失 ⇒ 兜底常量 + <c>assumed:&lt;源码位置&gt;</c>。
    /// </summary>
    /// <param name="carrier">载体 id。</param>
    /// <param name="caps">该载体的能力声明词典（可空 ⇒ 全部兜底）。</param>
    public static SurfaceGlassDeliveryTable FromCaps(string carrier, IReadOnlyDictionary<string, string>? caps)
    {
        var cells = new List<SurfaceGlassDeliveryCell>(12);
        foreach (var compute in Computes)
        {
            foreach (var feature in SurfaceGlassFeatureText.Ordered)
            {
                cells.Add(CellFromCaps(compute, feature, caps));
            }
        }

        return new SurfaceGlassDeliveryTable(carrier, cells);
    }

    /// <summary>全部计算路径（建表用；顺序固定）。</summary>
    public static readonly SurfaceGlassCompute[] Computes =
    {
        SurfaceGlassCompute.Cpu,
        SurfaceGlassCompute.Engine,
        SurfaceGlassCompute.Css,
    };

    private static SurfaceGlassDeliveryCell CellFromCaps(
        SurfaceGlassCompute compute, SurfaceGlassFeature feature, IReadOnlyDictionary<string, string>? caps)
    {
        var name = SurfaceGlassParameterRegistry.CapabilityTokenOf(feature);
        if (caps is not null)
        {
            foreach (var prefix in PrefixesOf(compute))
            {
                var key = prefix.Length == 0 ? name : prefix + name;
                if (!caps.TryGetValue(key, out var word) || string.IsNullOrWhiteSpace(word)) continue;
                return new SurfaceGlassDeliveryCell(
                    compute, feature, StateOfWord(word), SurfaceGlassDeliverySource.Declared,
                    "declared:" + key + "=" + word.Trim());
            }
        }

        return Assumed(compute, feature);
    }

    private static string[] PrefixesOf(SurfaceGlassCompute compute) => compute switch
    {
        SurfaceGlassCompute.Css => new[] { "css_" },
        SurfaceGlassCompute.Engine => new[] { "engine_" },
        // 裸键在能力矩阵里归属于 draw 通道（CapabilityMatrix.DefaultChannel）。
        _ => new[] { "draw_", "" },
    };

    private static SurfaceGlassDeliveryState StateOfWord(string word) => word.Trim().ToLowerInvariant() switch
    {
        "supported" => SurfaceGlassDeliveryState.Native,
        "emulated" => SurfaceGlassDeliveryState.Emulated,
        _ => SurfaceGlassDeliveryState.Unsupported,
    };

    /// <summary>
    /// 声明缺席时的兜底（**逐格带源码位置**，可顺着位置核）。取值只记录「该路径真的有兑现点」：
    /// 没有消费点的项一律 <see cref="SurfaceGlassDeliveryState.Unsupported"/>，不得登记成 <c>emulated</c>。
    /// </summary>
    private static SurfaceGlassDeliveryCell Assumed(SurfaceGlassCompute compute, SurfaceGlassFeature feature)
    {
        // 逐项事实从登记表取：新增光学项只登记，不再改这里的分支。
        var parameter = SurfaceGlassParameterRegistry.Get(feature);
        var evidence = compute switch
        {
            // 引擎帧泵把登记表里的全部项写进绘制项。
            SurfaceGlassCompute.Engine =>
                "assumed:Frame/CsharpPrj/Share/Frameworks/SurfacePaint/Engine/SurfaceEngineFramePump.cs:404-460",
            // CSS 通道：兜底不可达；若真缺键，以 CSS 投影的唯一产出点为准（backdrop-filter 只写 blur）。
            SurfaceGlassCompute.Css =>
                "assumed:Frame/CsharpPrj/Operation/FrontEndDriven/Rendering/Html/Surface/CssSurfaceProjector.cs:291-302",
            // GDI：只有登记为「CPU 有独立产出」的项才有真算点；其余无通道。
            _ => parameter.DeliversOnCpu
                ? "assumed:Frame/CsharpPrj/Share/Frameworks/SurfacePaint/Raster/SurfaceRaster.cs:74-112"
                : "assumed:Frame/CsharpPrj/Share/Frameworks/SurfacePaint/SurfacePaintEngine.cs:320-345",
        };
        // 引擎路径全兑现；CPU / CSS 仅登记为有独立产出点的项兑现。
        var state = compute == SurfaceGlassCompute.Engine || parameter.DeliversOnCpu
            ? SurfaceGlassDeliveryState.Native
            : SurfaceGlassDeliveryState.Unsupported;
        return new SurfaceGlassDeliveryCell(
            compute, feature, state, SurfaceGlassDeliverySource.Assumed, evidence);
    }
}

/// <summary>
/// 体积光学令牌的**值域登记表与执行点**（越界即夹，登记表不合法即抛）。
/// <para>放在 Plate（装配侧可引用）而不是 Engine 契约里：这些值在装配期就被消费成像素，
/// 契约侧只保留「有槽位的 b0 四分量」（<c>GameEditor.Surface.SurfaceGlassContract</c>）。</para>
/// <para>原 <c>glass_thickness</c> 已退役：板厚的唯一来源是层 <c>thickness</c>，声明面不再存在该令牌。</para>
/// </summary>
public static class SurfaceGlassOpticalRules
{
    /// <summary>单位深度透射率 τ（每声明深度单位；1 = 全透）。</summary>
    public const string TokenTransmittance = "glass_transmittance";

    /// <summary>介质吸收色（sRGB 8 位打包 0xRRGGBB）。</summary>
    public const string TokenAbsorbColor = "glass_absorb_color";

    /// <summary>折射率（无量纲，≥1）。</summary>
    public const string TokenIor = "glass_ior";

    /// <summary>背景核宽随深度增长系数（px/dip）。</summary>
    public const string TokenBlurPerDepth = "glass_blur_per_depth";

    /// <summary>单条光学令牌的值域契约。</summary>
    /// <param name="Token">声明令牌名。</param>
    /// <param name="Unit">单位（ratio / srgb8 / ratio / px-dip）。</param>
    /// <param name="Min">值域下界（含）。</param>
    /// <param name="Max">值域上界（含）。</param>
    /// <param name="Consumer">唯一消费点（结构事实，须能在源码定位）。</param>
    /// <param name="Degrade">越界/缺值时的显式降级行为。</param>
    public readonly record struct Rule(
        string Token,
        string Unit,
        float Min,
        float Max,
        string Consumer,
        string Degrade);

    /// <summary>登记表（唯一处）；<see cref="EnsureValid"/> 在装配入口执行。</summary>
    public static readonly IReadOnlyList<Rule> Rules = new[]
    {
        new Rule(
            TokenTransmittance, "ratio/dip", 1e-3f, 1f,
            Consumer: "SurfacePlanBuilder.OpticsOf → SurfaceGlassCompositionMath.SigmaPerDepthUnit（σ=-ln τ）",
            Degrade: "越界夹到 [1e-3,1]；τ=1 ⇒ σ=0（全透），τ 压到 0 不允许（更不透明请加大层厚度）"),
        new Rule(
            TokenAbsorbColor, "srgb8", 0f, 16777215f,
            Consumer: "SurfaceVolumeAssembler → PenetrationVolume.Tint（LinearColor.FromSrgb8 线性化）",
            Degrade: "越界夹到 0..0xFFFFFF；缺值 ⇒ 白（不染色）"),
        new Rule(
            TokenIor, "ratio", 1f, 3f,
            Consumer: "SurfaceEngineFramePump.BuildItems（IorDeviationRatio 折算进 Params.y）",
            Degrade: "越界夹到 [1,3]；1 ⇒ 无折射位移"),
        new Rule(
            TokenBlurPerDepth, "px/dip", 0f, 4f,
            Consumer: "SurfaceFrameComposer（SurfaceEvalParameters.BlurPerDepth）"
                      + " + SurfaceFramePlanRequestFactory.BlurSigmaDipsOf（σ = thickness × k，1 深度单位 = 1 DIP）",
            Degrade: "越界夹到 [0,4]；0 ⇒ 背景不分深度模糊"),
    };

    /// <summary>按令牌取登记项（未登记 ⇒ false）。</summary>
    /// <param name="token">声明令牌名。</param>
    /// <param name="rule">登记项。</param>
    public static bool TryGet(string token, out Rule rule)
    {
        foreach (var candidate in Rules)
        {
            if (!string.Equals(candidate.Token, token, StringComparison.Ordinal)) continue;
            rule = candidate;
            return true;
        }

        rule = default;
        return false;
    }

    /// <summary>把光学值夹到登记值域（未登记 ⇒ <paramref name="value"/> 原样；NaN ⇒ 下界）。</summary>
    /// <param name="token">声明令牌名。</param>
    /// <param name="value">原始值。</param>
    public static float ClampOptical(string token, float value)
    {
        if (!TryGet(token, out var rule)) return value;
        if (!float.IsFinite(value)) return rule.Min;
        return Math.Clamp(value, rule.Min, rule.Max);
    }

    /// <summary>登记表自洽校验（令牌唯一、值域合法、消费点/降级已登记）。</summary>
    public static IReadOnlyList<string> ValidateOptical()
    {
        var issues = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rule in Rules)
        {
            if (string.IsNullOrWhiteSpace(rule.Token) || !seen.Add(rule.Token))
            {
                issues.Add("optical-token-invalid:" + rule.Token);
            }

            if (rule.Min > rule.Max)
            {
                issues.Add("optical-range-invalid:" + rule.Token);
            }

            if (string.IsNullOrWhiteSpace(rule.Consumer) || string.IsNullOrWhiteSpace(rule.Degrade))
            {
                issues.Add("optical-accountability-missing:" + rule.Token);
            }
        }

        return issues;
    }

    /// <summary>校验失败即抛（登记表是编译期常量；漂移属编程错误，禁静默沿用）。装配入口每帧调用。</summary>
    public static void EnsureOpticalValid()
    {
        if (_validated) return;
        SurfaceGlassParameterRegistry.EnsureValid();
        var issues = ValidateOptical();
        if (issues.Count > 0)
        {
            throw new InvalidOperationException("glass-optical-rules:" + string.Join(";", issues));
        }

        _validated = true;
    }

    private static volatile bool _validated;
}

/// <summary>
/// 玻璃形态声明表（tier → 参数 + 染色）：**唯一值源**是 <c>appearance.ushar</c> 的
/// <c>glass_*</c> 令牌；本类型只承载装配期读取结果，不做档位硬编码。
/// </summary>
public sealed class SurfaceGlassLookTable
{
    private readonly IReadOnlyDictionary<GlassTier, SurfaceGlassLayer> _layers;

    /// <summary>空表：未装配声明 ⇒ 选层显式降级（不得伪造玻璃形态）。</summary>
    public static readonly SurfaceGlassLookTable Empty = new(
        new Dictionary<GlassTier, SurfaceGlassLayer>(), unchecked((int)0xFF000000));

    /// <summary>构造声明表（无体积光学声明）。</summary>
    /// <param name="layers">tier → 形态。</param>
    /// <param name="tintArgb">玻璃染色（0xAARRGGBB）。</param>
    public SurfaceGlassLookTable(
        IReadOnlyDictionary<GlassTier, SurfaceGlassLayer> layers,
        int tintArgb)
        : this(layers, tintArgb, SurfaceGlassOptics.None)
    {
    }

    /// <summary>构造声明表（含体积光学声明值）。</summary>
    /// <param name="layers">tier → 形态。</param>
    /// <param name="tintArgb">玻璃染色（0xAARRGGBB）。</param>
    /// <param name="optics">体积光学声明值（未声明字段为 <c>null</c>）。</param>
    public SurfaceGlassLookTable(
        IReadOnlyDictionary<GlassTier, SurfaceGlassLayer> layers,
        int tintArgb,
        SurfaceGlassOptics optics)
        : this(layers, tintArgb, optics, SurfaceGlassDeliveryTable.None)
    {
    }

    /// <summary>构造声明表（含体积光学与兑现表）。</summary>
    /// <param name="layers">tier → 形态。</param>
    /// <param name="tintArgb">玻璃染色（0xAARRGGBB）。</param>
    /// <param name="optics">体积光学声明值（未声明字段为 <c>null</c>）。</param>
    /// <param name="delivery">载体 × 计算路径 × 光学项的兑现表（未装配声明 ⇒ <see cref="SurfaceGlassDeliveryTable.None"/>）。</param>
    public SurfaceGlassLookTable(
        IReadOnlyDictionary<GlassTier, SurfaceGlassLayer> layers,
        int tintArgb,
        SurfaceGlassOptics optics,
        SurfaceGlassDeliveryTable delivery)
    {
        _layers = layers ?? throw new ArgumentNullException(nameof(layers));
        TintArgb = tintArgb;
        Optics = optics;
        Delivery = delivery ?? SurfaceGlassDeliveryTable.None;
        EnsureValid();
    }

    /// <summary>玻璃染色（0xAARRGGBB）。</summary>
    public int TintArgb { get; }

    /// <summary>体积光学声明值（与档位无关的全局声明；未声明字段为 <c>null</c>）。</summary>
    public SurfaceGlassOptics Optics { get; }

    /// <summary>
    /// 该载体的**兑现表**（计算路径 × 光学项）：档位只给强度，本表给「这一档声明的几项真的产出哪几项」。
    /// <para>未装配声明 ⇒ <see cref="SurfaceGlassDeliveryTable.None"/>（选层不据此降级，保持旧行为）。</para>
    /// </summary>
    public SurfaceGlassDeliveryTable Delivery { get; }

    /// <summary>是否装配了声明形态。</summary>
    public bool IsDeclared => _layers.Count > 0;

    /// <summary>取某层形态（未声明 ⇒ false）。</summary>
    /// <param name="tier">玻璃层。</param>
    /// <param name="layer">形态。</param>
    public bool TryGet(GlassTier tier, out SurfaceGlassLayer layer)
        => _layers.TryGetValue(tier, out layer);

    /// <summary>
    /// 某形态参数开始生效的最低档（**从声明推导**：最低的非零档）。
    /// <para>生效面（选层 / 参数可用性）的门槛只从这里取；不要在选层侧再抄一份档位数字。</para>
    /// <para><c>null</c> = 该参数在全部已声明档上都是 0（未声明或永久关闭），不是「需要 T0」。</para>
    /// </summary>
    /// <param name="feature">形态参数。</param>
    public GlassTier? FloorOf(SurfaceGlassFeature feature)
    {
        foreach (var tier in SurfaceTierCompat.SupportedTiers)
        {
            if (!_layers.TryGetValue(tier, out var layer)) continue;
            if (ValueOf(layer, feature) > 0f) return tier;
        }

        return null;
    }

    /// <summary>
    /// 某档某形态参数的声明值（未声明该档 ⇒ 0）。**唯一取值口**：档位升效面与「内容型降级」都从这里读，
    /// 别处不得再写一份「按 feature 取字段」的 switch。
    /// </summary>
    /// <param name="tier">玻璃层。</param>
    /// <param name="feature">形态参数。</param>
    public float DeclaredValue(GlassTier tier, SurfaceGlassFeature feature)
        => _layers.TryGetValue(tier, out var layer) ? ValueOf(layer, feature) : 0f;

    private static float ValueOf(in SurfaceGlassLayer layer, SurfaceGlassFeature feature)
        => layer.ValueOf(feature);

    /// <summary>
    /// 声明档（**唯一来源**）：声明表里能给出的最高档；未装配声明 ⇒ <c>null</c>（未声明，不是 T4）。
    /// <para>各载体别再自己抄一遍「取最高已声明档」的循环，否则同一张表会推出两个声明档。</para>
    /// </summary>
    public GlassTier? HighestTier
    {
        get
        {
            for (var i = SurfaceTierCompat.MaxSupportedOrder; i >= SurfaceTierCompat.MinSupportedOrder; i--)
            {
                var tier = SurfaceTierCompat.FromOrder(i);
                if (_layers.ContainsKey(tier)) return tier;
            }

            return null;
        }
    }

    /// <summary>
    /// 声明表完整性校验：每层覆盖全部登记项且值在值域内；已声明档必须是连续区间（中间不得空洞）；
    /// 档身份必须属于受支持集合。仅返回问题，不抛（供门禁/测试读取）。
    /// </summary>
    public IReadOnlyList<string> Validate()
    {
        var issues = new List<string>();
        foreach (var pair in _layers)
        {
            if (!SurfaceTierCompat.IsSupported(pair.Key))
            {
                issues.Add("glass-tier-unsupported:" + pair.Key);
                continue;
            }

            if (!pair.Value.IsComplete)
            {
                issues.Add("glass-layer-incomplete:" + pair.Key);
                continue;
            }

            foreach (var issue in SurfaceGlassParameterRegistry.ValidateValues(pair.Value.Values))
            {
                issues.Add(issue + "@" + pair.Key);
            }
        }

        int? first = null;
        int? last = null;
        foreach (var tier in SurfaceTierCompat.SupportedTiers)
        {
            if (!_layers.ContainsKey(tier)) continue;
            var order = SurfaceTierCompat.OrderOf(tier);
            first ??= order;
            last = order;
        }

        if (first is not null && last is not null)
        {
            for (var order = first.Value; order <= last.Value; order++)
            {
                var tier = SurfaceTierCompat.FromOrder(order);
                if (!_layers.ContainsKey(tier)) issues.Add("glass-tier-gap:" + tier);
            }
        }

        return issues;
    }

    /// <summary>校验失败即抛（声明表是装配期输入的契约，完整性错误不得带病运行）。</summary>
    public void EnsureValid()
    {
        if (_validated) return;
        SurfaceGlassParameterRegistry.EnsureValid();
        var issues = Validate();
        if (issues.Count > 0)
        {
            throw new InvalidOperationException("glass-look-table:" + string.Join(";", issues));
        }

        _validated = true;
    }

    private bool _validated;
}
