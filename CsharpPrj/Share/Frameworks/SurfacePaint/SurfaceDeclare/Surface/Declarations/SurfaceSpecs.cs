#nullable enable

using System;
using System.Collections.Generic;

namespace Share.Conversation.Rendering.Surface;

/// <summary>容器规格（结构寻址单位）：<c>view:key</c> 为全局主键（DOM 名只在所属视图内唯一）。</summary>
/// <param name="Key">DOM 名（<c>data-name</c>）。</param>
/// <param name="View">所属视图键。</param>
/// <param name="Owner">所有者视图（必须等于 <paramref name="View"/>）。</param>
/// <param name="Role">角色（region/stream/shell/item/overlay/composer）。</param>
/// <param name="Slot">结构槽（main/seg/head/subhead/aside/overlay/composer/content/stream）。</param>
/// <param name="Mapping">结构映射 id。</param>
/// <param name="Write">写模式（replace/append/leaf）。</param>
/// <param name="Lifecycle">生命周期（on-demand/persistent）。</param>
/// <param name="Parent">父容器键（空 = 视图根直属）。</param>
/// <param name="Region">关联 region kind（可空）。</param>
/// <param name="Appearance">容器级外观槽 → 材质 id。</param>
public sealed record SurfaceContainerSpec(
    string Key,
    string View,
    string Owner,
    string Role,
    string Slot,
    string Mapping,
    string Write,
    string Lifecycle,
    string Parent,
    string Region,
    IReadOnlyDictionary<string, string> Appearance)
{
    /// <summary>全局主键（view:key）。</summary>
    public string Id => View + ":" + Key;

    /// <summary>是否流容器（append-only）。</summary>
    public bool IsStream => string.Equals(Role, "stream", System.StringComparison.Ordinal);
}

/// <summary>容器 → 载体结构映射（唯一桥）。</summary>
/// <param name="Id">映射 id。</param>
/// <param name="Target">目标语义（container/item/cell/槽名）。</param>
/// <param name="Kind">种类（container/item/cell）。</param>
/// <param name="Carriers">载体 id → 结构属性（tag/cls/control/prefix…）。</param>
public sealed record SurfaceMappingSpec(
    string Id,
    string Target,
    string Kind,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Carriers)
{
    /// <summary>该载体的结构属性（未声明 ⇒ null：调用方可见降级）。</summary>
    /// <param name="carrierId">载体 id。</param>
    public IReadOnlyDictionary<string, string>? Carrier(string carrierId)
        => carrierId is not null && Carriers.TryGetValue(carrierId, out var props) ? props : null;
}

/// <summary>一层图元（z 序由解析期排序）。</summary>
/// <param name="Name">层名。</param>
/// <param name="Primitive">图元（fill/gradient/stroke/shadow/backdrop/specular…）。</param>
/// <param name="Z">叠放序（同相位落笔序，无物理含义）。</param>
/// <param name="Params">参数（value 可为 token 名，解析期换值）。</param>
public sealed record SurfaceLayerSpec(
    string Name, string Primitive, int Z, IReadOnlyDictionary<string, string> Params)
{
    /// <summary>
    /// 该层在中性体积模型里的 z 起点（材质局部坐标，抽象深度单位）。空串 = **未声明**（Unknown），
    /// 与 <c>"0"</c>（显式零厚度薄片的起点）是两个事实，禁按缺省补 0。
    /// </summary>
    public string Depth { get; init; } = string.Empty;

    /// <summary>
    /// 该层占据的 z 长度。<see cref="Depth"/> 空串 = 未声明（Unknown）；<c>"0"</c> = 零厚度薄片（不参与体积求值，等价于现状）；
    /// <c>&gt; 0</c> = 声明了介质体积。相交由区间求交推导，不在此声明。
    /// </summary>
    public string Thickness { get; init; } = string.Empty;
}

/// <summary>材质 = 层引用（角色 → 层名）+ fallback（载体做不到时的回退材质）。</summary>
/// <param name="Name">材质名。</param>
/// <param name="Fallback">回退材质（空 = 无）。</param>
/// <param name="Layers">层角色 → 层名。</param>
public sealed record SurfaceMaterialDeclaration(
    string Name, string Fallback, IReadOnlyDictionary<string, string> Layers)
{
    /// <summary>装饰能力声明原文（<c>decor</c> 列；空串须配合 <see cref="DecorDeclared"/> 读）。解析成能力位在 <see cref="SurfaceResolver"/>。</summary>
    public string Decor { get; init; } = string.Empty;

    /// <summary>
    /// 是否显式写过 <c>decor</c>（含显式空串）。<c>false</c> = 静默缺声明 ⇒ 契约必红；
    /// <c>true</c> 且 <see cref="Decor"/> 为空 = 显式声明「本面不承接装饰」。
    /// </summary>
    public bool DecorDeclared { get; init; }

    /// <summary>
    /// z 相交时的行为枚举（<c>stack</c> / <c>penetrate</c>）。空串 = **未声明**（消费侧按缺省 <c>stack</c> 运行），
    /// 与显式 <c>"stack"</c>（声明过「本材质层叠」）是两个事实，禁把缺省值写回本字段。
    /// </summary>
    public string Overlap { get; init; } = string.Empty;

    /// <summary>材质族（只用于分组与默认值，**不参与判定**；判定读 <see cref="Ops"/>）。</summary>
    public string Family { get; init; } = string.Empty;

    /// <summary>算子组合（空 = 由层栈 primitive 推导；显式声明优先）。</summary>
    public IReadOnlyList<string> Ops { get; init; } = Array.Empty<string>();

    /// <summary>材质值（键 → 值或 token 名；数值真源仍由声明令牌承担）。</summary>
    public IReadOnlyDictionary<string, string> Values { get; init; } = EmptyMap();

    /// <summary>能力前置（如 <c>backdrop=true</c>；只读，不参与名字判定）。</summary>
    public IReadOnlyDictionary<string, string> Requires { get; init; } = EmptyMap();

    /// <summary>档位声明（id + order + 覆盖值；空 = 由令牌 tier 键推导）。</summary>
    public IReadOnlyList<SurfaceTierSpec> Tiers { get; init; } = Array.Empty<SurfaceTierSpec>();

    /// <summary>算子回退（op → 回退 op / none；缺省 = 无回退，缺算子必须显式降级）。</summary>
    public IReadOnlyDictionary<string, string> OpFallback { get; init; } = EmptyMap();

    /// <summary>空映射（只读）。</summary>
    public static IReadOnlyDictionary<string, string> EmptyMap()
        => new Dictionary<string, string>(StringComparer.Ordinal);
}

/// <summary>算子声明（<c>surface.ops</c> 的一行；只描述能力与成本，不描述材质）。</summary>
/// <param name="Id">算子 id（blur / tint / refract / aniso / grain…）。</param>
/// <param name="Kind">类别（color / filter / distort / texture / geometry）。</param>
/// <param name="Unit">参数单位（px / ratio / none）。</param>
/// <param name="Range">值域（声明原文，如 <c>0..1</c>）。</param>
/// <param name="Cost">成本档（low / medium / high）。</param>
public sealed record SurfaceOpSpec(
    string Id,
    string Kind,
    string Unit,
    string Range,
    string Cost);

/// <summary>档位声明（<c>materials[].tiers[]</c> 的一行）。</summary>
/// <param name="Id">档位 id（t0…；与声明键同源）。</param>
/// <param name="Order">档位序（**唯一比较依据**；越大越强）。</param>
/// <param name="Overrides">该档的值覆盖。</param>
public sealed record SurfaceTierSpec(
    string Id,
    int Order,
    IReadOnlyDictionary<string, string> Overrides)
{
    /// <summary>无覆盖的空档。</summary>
    /// <param name="id">档位 id。</param>
    /// <param name="order">档位序。</param>
    public static SurfaceTierSpec Of(string id, int order) => new(id, order, SurfaceMaterialDeclaration.EmptyMap());
}

/// <summary>宿主事实 → 档位上限的声明行（替代代码里的档位枚举映射）。</summary>
/// <param name="Id">行 id（稳定）。</param>
/// <param name="Axis">轴（quality / composition / backdrop）。</param>
/// <param name="Value">轴取值（枚举词）。</param>
/// <param name="MaxTier">该取值可达的最高档 id。</param>
public sealed record SurfaceTierCapSpec(string Id, string Axis, string Value, string MaxTier);

/// <summary>载体能力格（载体 × 算子 → 三态 + 兑现方式）。</summary>
/// <param name="Carrier">载体 id。</param>
/// <param name="OpId">算子 id。</param>
/// <param name="Support">三态（supported / emulated / unsupported / supported-opaque）。</param>
/// <param name="Fulfillment">兑现方式（op id / none；空 = 未声明）。</param>
public sealed record SurfaceCarrierCapability(string Carrier, string OpId, string Support, string Fulfillment);

/// <summary>外观档（Profile）：继承链 + 值覆盖 + 语义槽 → 材质映射。</summary>
/// <param name="Name">档名。</param>
/// <param name="Extends">父档（空 = 无）。</param>
/// <param name="Values">token 覆盖。</param>
/// <param name="Materials">语义槽 → 材质 id。</param>
public sealed record SurfaceProfileSpec(
    string Name,
    string Extends,
    IReadOnlyDictionary<string, string> Values,
    IReadOnlyDictionary<string, string> Materials)
{
    /// <summary>
    /// 本档能力下界原文（<c>requires</c> 列）：档级唯一可宣告「这一档有 pagefield/chrome/ring/edgeband/texture」的地方。
    /// 空串 = 显式声明「本档不承诺装饰」；<see cref="RequiresDeclared"/> 为 <c>false</c> = 根本没决策 ⇒ 结构不闭合。
    /// </summary>
    public string Requires { get; init; } = string.Empty;

    /// <summary>是否显式写过 <c>requires</c>（发射器保证为 <c>true</c>；缺失即生成器报错）。</summary>
    public bool RequiresDeclared { get; init; }
}

/// <summary>载体能力：图元三态（supported/emulated/unsupported）。</summary>
/// <param name="Id">载体 id。</param>
/// <param name="Dialect">方言（css/gdi/plain…）。</param>
/// <param name="Caps">图元 → 三态。</param>
public sealed record SurfaceCarrierSpec(
    string Id, string Dialect, IReadOnlyDictionary<string, string> Caps)
{
    /// <summary>该图元在本载体的三态（未声明 ⇒ unsupported，可见降级）。</summary>
    /// <param name="primitive">图元名。</param>
    [System.Obsolete("改用 CapabilityMatrix.SpecOf(carrier, channel, primitive)（通道/值域感知）；本方法下一版本移除。")]
    public string Capability(string primitive)
        => primitive is not null && Caps.TryGetValue(primitive, out var state) ? state : "unsupported";

    /// <summary>兑现方式（算子 → 实际兑现算子 / none；缺省 = 未声明，不猜 supported）。</summary>
    public IReadOnlyDictionary<string, string> Fulfillment { get; init; }
        = SurfaceMaterialDeclaration.EmptyMap();
}

/// <summary>资源声明（载体无关相对路径；九宫格/填充语义由载体投影器解释）。</summary>
/// <param name="Id">资源 id（层 <c>params.asset</c> 引用它）。</param>
/// <param name="Kind">资源种类（texture/decal）。</param>
/// <param name="Src">载体无关相对路径（禁绝对路径）。</param>
/// <param name="Slice">九宫格切片宽度（空/0 = 不平铺九宫格）。</param>
/// <param name="Repeat">平铺方式（repeat/no-repeat）。</param>
/// <param name="Anchor">锚点（background-position 语义）。</param>
public sealed record SurfaceAssetSpec(
    string Id, string Kind, string Src, string Slice, string Repeat, string Anchor);

