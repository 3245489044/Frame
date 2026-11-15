#nullable enable

using System;
using System.Collections.Generic;

namespace UiBackend;

/// <summary>某一玻璃层的形态参数（声明值；光仍由 <see cref="SurfaceLightFrame"/> 唯一提供）。</summary>
/// <param name="BlurSigma">模糊半径（DIP；0 = 不模糊）。</param>
/// <param name="RefractStrength">折射强度（0..1）。</param>
/// <param name="Dispersion">色散（0..1）。</param>
/// <param name="FresnelStrength">菲涅尔边缘强度（0..1）。</param>
public readonly record struct SurfaceGlassLayer(
    float BlurSigma,
    float RefractStrength,
    float Dispersion,
    float FresnelStrength);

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
public enum SurfaceGlassCompute
{
    /// <summary>GDI+ 离屏自绘（<c>CpuSurfaceBackend</c>）。</summary>
    Cpu = 0,

    /// <summary>引擎帧泵（<c>SurfaceEngineFramePump</c>）。</summary>
    Engine = 1,

    /// <summary>CSS 投影（<c>backdrop-filter</c>）。</summary>
    Css = 2,
}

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
        var name = SurfaceGlassFeatureText.TokenOf(feature);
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
        var evidence = compute switch
        {
            // 引擎帧泵把四项全部写进绘制项（Params.x..z + Fresnel）。
            SurfaceGlassCompute.Engine =>
                "assumed:Frame/CsharpPrj/Share/Frameworks/SurfacePaint/Engine/SurfaceEngineFramePump.cs:983-1010",
            // CSS 通道：该载体已声明 css_* 四键，兜底不可达；若真缺键，以 CSS 投影的唯一产出点为准（backdrop-filter 只写 blur）。
            SurfaceGlassCompute.Css =>
                "assumed:Frame/CsharpPrj/Operation/FrontEndDriven/Rendering/Html/Surface/CssSurfaceProjector.cs:291-302",
            // GDI：只有 SurfaceRaster.Blur 一个真算点；CPU 落笔只读 emits/blur，折射/色散/菲涅尔无通道。
            _ => feature == SurfaceGlassFeature.Blur
                ? "assumed:Frame/CsharpPrj/Share/Frameworks/SurfacePaint/Raster/SurfaceRaster.cs:74-112"
                : "assumed:Frame/CsharpPrj/Share/Frameworks/SurfacePaint/SurfacePaintEngine.cs:320-345",
        };
        var state = compute switch
        {
            SurfaceGlassCompute.Engine => SurfaceGlassDeliveryState.Native,
            SurfaceGlassCompute.Css => feature == SurfaceGlassFeature.Blur
                ? SurfaceGlassDeliveryState.Native
                : SurfaceGlassDeliveryState.Unsupported,
            _ => feature == SurfaceGlassFeature.Blur
                ? SurfaceGlassDeliveryState.Native
                : SurfaceGlassDeliveryState.Unsupported,
        };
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

    private static float ValueOf(in SurfaceGlassLayer layer, SurfaceGlassFeature feature) => feature switch
    {
        SurfaceGlassFeature.Blur => layer.BlurSigma,
        SurfaceGlassFeature.Refract => layer.RefractStrength,
        SurfaceGlassFeature.Dispersion => layer.Dispersion,
        SurfaceGlassFeature.Fresnel => layer.FresnelStrength,
        _ => 0f,
    };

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
}
