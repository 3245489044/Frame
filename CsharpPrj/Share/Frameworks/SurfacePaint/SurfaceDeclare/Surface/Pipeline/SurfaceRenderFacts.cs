#nullable enable

using System;
using System.Collections.Generic;
using Share.Conversation.Rendering.Surface.Contract;
using Share.SurfacePaint.Hosting;
using UiBackend;

namespace Share.Conversation.Rendering.Surface;

/// <summary>
/// 一帧的渲染事实（**唯一读取面**）：光 / 背景 / 玻璃计划 / 阶段所有权 / 降级原因。
/// <para>载体只读这一份，禁各自直读 registry/host（L-1/L-2/G-2 收口）。</para>
/// </summary>
/// <param name="Light">运行时光读取结果（帧 + 原因）。</param>
/// <param name="Backdrop">背后内容源（按控件/按帧传入）。</param>
/// <param name="Glass">玻璃计划（选层 + 所有权 + 降级）。</param>
/// <param name="Ownership">阶段所有权（= Glass.Ownership 的快捷读取）。</param>
/// <param name="Degradations">降级原因码（稳定去重）。</param>
public sealed record SurfaceRenderFacts(
    SurfaceLightRead Light,
    SurfaceTextureFrame Backdrop,
    SurfaceGlassPlan Glass,
    SurfaceStageOwnership Ownership,
    IReadOnlyList<string> Degradations)
{
    /// <summary>载体是否应贴引擎帧（Base 阶段归引擎）。</summary>
    public bool EngineOwnsFace => Glass.EngineOwns(SurfacePaintStage.Base);

    internal static IReadOnlyList<string> Distinct(List<string> values)
    {
        if (values.Count == 0) return Array.Empty<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<string>(values.Count);
        foreach (var value in values)
        {
            if (string.IsNullOrWhiteSpace(value)) continue;
            if (seen.Add(value)) result.Add(value);
        }

        return result;
    }
}

/// <summary>
/// 渲染事实装配（**唯一入口**）：一次取光帧 + 宿主事实 + 玻璃计划。
/// </summary>
public static class SurfaceRenderFactsReader
{
    /// <summary>
    /// 读取一帧事实。
    /// </summary>
    /// <param name="backdrop">本控件/本帧的背景源（null ⇒ 用宿主事实里的登记值）。</param>
    /// <param name="facts">窗口级宿主事实源（null ⇒ 回落进程级 <see cref="SurfaceHostFacts"/>）。</param>
    public static SurfaceRenderFacts Read(
        SurfaceTextureFrame? backdrop = null, ISurfaceHostFactSource? facts = null)
        => Read(backdrop, facts?.Current ?? SurfaceHostFacts.Current);

    /// <summary>
    /// 读取一帧事实（**显式快照重载**）：调用方已按身份解析出宿主事实时用它，避免再读一次全局默认槽。
    /// </summary>
    /// <param name="backdrop">本控件/本帧的背景源（null ⇒ 用宿主事实里的登记值）。</param>
    /// <param name="host">宿主事实快照（**必须是 <see cref="SurfaceHostFactResolver"/> 的产物**：逐字段来源已合并）。</param>
    public static SurfaceRenderFacts Read(SurfaceTextureFrame? backdrop, SurfaceHostFactsSnapshot host)
    {
        ArgumentNullException.ThrowIfNull(host);
        var light = SurfaceLightReader.Read();
        var source = backdrop ?? host.Backdrop;
        // 选层走唯一入口（SurfaceContractResolver）：与 SurfaceHostFacts.Glass 同一实现；
        // 准入是选层的第 5 个可达键（Unsupported ⇒ 扣到未达层）。
        // 声明档只在真的有人声明时传入（未声明 ⇒ null ⇒ glass-undeclared，不落成「碰巧 T0」）。
        var spec = SurfaceContractResolver.ResolveSpec(
            host.Composition,
            source.FromTextureFrame(),
            host.Declared is { IsDeclared: true } declared ? declared.Tier : null,
            host.BudgetDeclared ? host.Budget : null,
            host.Look,
            host.Admission);
        var plan = SurfaceGlassPlanProjection.Build(spec, host.Composition, source);

        var degradations = new List<string>(plan.Degradations);
        if (!light.HasFrame && !string.IsNullOrWhiteSpace(light.Reason)) degradations.Add(light.Reason);
        // 背板状态 → 降级码只由计划所有者出（SurfaceGlassPlan.Negotiate）：内容型降级优先、等待态不记码。
        // 本处只搬运 plan.Degradations；再追加一次即绕过那条判据（同一状态两个结论）。

        return new SurfaceRenderFacts(light, source, plan, plan.Ownership, SurfaceRenderFacts.Distinct(degradations));
    }
}
