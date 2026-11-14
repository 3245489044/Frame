#nullable enable

using System;
using System.Collections.Generic;
using ContractFramework.Diagnostics;
using Modules.CapabilityResolution;
using SurfacePaint.Contracts;
using UiBackend;

namespace Share.Conversation.Rendering.Surface;

/// <summary>参数级能力协商结果（声明值 → 生效声明值 + 不支持参数清单）。</summary>
/// <param name="DeclaredTier">声明层级（材料声明上限）。</param>
/// <param name="EffectiveDeclaredTier">按能力矩阵钳制后的声明值（供 <see cref="SurfaceGlassSpec.Clamp"/> 使用）。</param>
/// <param name="Ledger">协商记录（记录壳容器，只 Add；不支持参数与协商问题都由它投影出来）。</param>
public sealed record SurfaceGlassNegotiation(
    GlassTier DeclaredTier,
    GlassTier EffectiveDeclaredTier,
    OutletLedger Ledger)
{
    /// <summary>参数不支持码（唯一拼写；投影与登记同取本常量）。</summary>
    public const string ParamUnsupportedCode = "param-unsupported";

    /// <summary>载体不支持的参数名（逐项记账 <c>param-unsupported</c>；首现序）。</summary>
    public IReadOnlyList<string> UnsupportedParams
    {
        get
        {
            var records = Ledger.Records;
            var unsupported = new List<string>(records.Count);
            foreach (var record in records)
            {
                if (record.Code == ParamUnsupportedCode) unsupported.Add(record.Subject);
            }

            return unsupported;
        }
    }

    /// <summary>协商问题（码 + 细节；调用方必须入账，禁丢弃）。</summary>
    public IReadOnlyList<SurfaceIssue> Issues
    {
        get
        {
            var records = Ledger.Records;
            var issues = new SurfaceIssue[records.Count];
            for (var i = 0; i < records.Count; i++) issues[i] = new SurfaceIssue(records[i]);
            return issues;
        }
    }

    /// <summary>是否发生了参数级降级。</summary>
    public bool Degraded => EffectiveDeclaredTier < DeclaredTier || HasUnsupportedParam();

    private bool HasUnsupportedParam()
    {
        foreach (var record in Ledger.Records)
        {
            if (record.Code == ParamUnsupportedCode) return true;
        }

        return false;
    }
}

/// <summary>
/// 参数级能力协商门（**唯一协商点**）：复用 <see cref="CapabilityMatrix"/>，不改
/// <see cref="SurfaceGlassSpec.Clamp"/> 签名——只在进入选层前把「声明层级」钳到载体真能兑现的上限。
/// <para>分层归属：本门只回答「声明值该不该降」，最终生效层级仍由 <see cref="SurfaceGlassSpec.Clamp"/> 单点裁决。</para>
/// <para>矩阵键文法沿用 <c>&lt;channel&gt;_&lt;primitive&gt;</c>：通道取 <see cref="ChannelDraw"/> /
/// <see cref="ChannelEngine"/> / <see cref="ChannelCss"/>，参数名不含下划线。</para>
/// </summary>
public static class SurfaceGlassCapabilityGate
{
    /// <summary>GDI 自绘通道。</summary>
    public const string ChannelDraw = "draw";

    /// <summary>引擎帧泵通道。</summary>
    public const string ChannelEngine = "engine";

    /// <summary>CSS 投影通道。</summary>
    public const string ChannelCss = "css";

    /// <summary>背景模糊参数。</summary>
    public const string ParamBlur = "blur";

    /// <summary>菲涅尔边缘光参数（CSS 可模拟）。</summary>
    public const string ParamFresnel = "fresnel";

    /// <summary>折射位移参数（CSS 无采样通道）。</summary>
    public const string ParamRefract = "refract";

    /// <summary>色散参数（CSS 无波长分离）。</summary>
    public const string ParamDispersion = "dispersion";

    /// <summary>背景采样作用域参数（CSS 不可枚举）。</summary>
    public const string ParamBackdropScope = "backdrop-scope";

    /// <summary>协商发生的阶段（= SurfaceDegradationStage.Declare 的词面；Conversation 引不到 Share.SurfacePaint）。</summary>
    private const string StageDeclare = "Declare";

    /// <summary>协商的影响范围（= SurfaceDegradationScope.Face 的词面）。</summary>
    private const string ScopeFace = "Face";

    /// <summary>
    /// 参数 → 该参数开始生效的最低玻璃层级（与声明形态表同口径；<c>null</c> = 只记账、不降档，属叠加项）。
    /// </summary>
    private static readonly (string Param, GlassTier? Floor)[] TierParams =
    {
        (ParamBlur, GlassTier.T0),
        (ParamFresnel, null),
        (ParamRefract, GlassTier.T2),
        (ParamDispersion, GlassTier.T3),
    };

    /// <summary>
    /// 协商：逐参数查能力三态；<see cref="CapabilityState.Unsupported"/> ⇒ 记 <c>param-unsupported:&lt;param&gt;</c>，
    /// 门槛型参数同时把声明层级钳到门槛之下（叠加型参数只记账，不因缺失而抹掉模糊）。
    /// </summary>
    /// <param name="capabilities">能力矩阵（可空 ⇒ 只用内置表）。</param>
    /// <param name="carrier">载体 id（空 ⇒ 只按通道内置表判定）。</param>
    /// <param name="channel">写面通道（空 ⇒ <see cref="ChannelDraw"/>）。</param>
    /// <param name="declared">材料声明的层级上限。</param>
    public static SurfaceGlassNegotiation Negotiate(
        CapabilityMatrix? capabilities, string? carrier, string? channel, GlassTier declared)
    {
        var ledger = new OutletLedger();
        var effective = declared;
        foreach (var (param, floor) in TierParams)
        {
            if (StateOf(capabilities, carrier, channel, param) != CapabilityState.Unsupported) continue;

            ledger.Add(
                SurfaceGlassNegotiation.ParamUnsupportedCode, StageDeclare, ScopeFace, param,
                detail: null, action: OutletAction.Degrade.ToString());
            if (floor is { } value && effective >= value) effective = (GlassTier)((int)value - 1);
        }

        return new SurfaceGlassNegotiation(declared, effective, ledger);
    }

    /// <summary>查询某载体某通道对某参数的能力三态（声明优先；未声明 ⇒ 内置表）。</summary>
    /// <param name="capabilities">能力矩阵（可空）。</param>
    /// <param name="carrier">载体 id。</param>
    /// <param name="channel">写面通道。</param>
    /// <param name="param">参数名。</param>
    public static CapabilityState StateOf(
        CapabilityMatrix? capabilities, string? carrier, string? channel, string param)
    {
        var resolvedChannel = string.IsNullOrWhiteSpace(channel) ? ChannelDraw : channel!;
        if (capabilities is not null && !string.IsNullOrEmpty(carrier) && capabilities.HasCarrier(carrier!))
        {
            return capabilities.SpecOf(carrier!, resolvedChannel, param).State;
        }

        return BuiltIn(resolvedChannel, param);
    }

    /// <summary>该通道能否声明可枚举的采样作用域。</summary>
    /// <param name="capabilities">能力矩阵（可空）。</param>
    /// <param name="carrier">载体 id。</param>
    /// <param name="channel">写面通道。</param>
    public static bool ScopeEnumerable(CapabilityMatrix? capabilities, string? carrier, string? channel)
        => StateOf(capabilities, carrier, channel, ParamBackdropScope) != CapabilityState.Unsupported;

    /// <summary>内置能力表（声明缺席时的显式缺省；与 01 文档载体矩阵同口径）。</summary>
    private static CapabilityState BuiltIn(string channel, string param)
        => channel switch
        {
            ChannelEngine => CapabilityState.Supported,
            ChannelCss => param switch
            {
                ParamBlur => CapabilityState.Supported,
                _ => CapabilityState.Unsupported,
            },
            _ => param switch
            {
                ParamBlur or ParamFresnel or ParamBackdropScope => CapabilityState.Supported,
                _ => CapabilityState.Unsupported,
            },
        };
}
