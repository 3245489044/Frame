#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using Share.Conversation.Rendering.Surface;
using SurfacePaint.Contracts;
using UiBackend;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 合成期指针采样的**唯一定义处**。
/// <para><b>采样时刻</b>：<see cref="Align"/> 的调用点 = <c>SurfaceFrameComposer.Compose</c> 第一行
/// （像素生产开始之前）。旧口径是聚拢阶段（<c>surface-pointer</c> 采集时）取一次样本，
/// 而聚拢与合成之间还隔着采集封送（既有实测 <c>gatherMs=61.74–803.94ms</c>）与排队；
/// 合成实际用的是「聚拢那一刻的光标」。改成合成入口采样后，交付用的位置与像素生产同一时刻，
/// 期望滞后量级从「排队 + 封送 + 合成」降到「合成 + 上屏」（≈ 一次合成，0.15–0.6s 量级）。</para>
/// <para><b>为什么是推入式绑定</b>：本工程（Share，层 2）不得读前端静态单例；载体在
/// <c>WinFormsPointerSource.Attach/Detach</c> 把自己的「无 Control 读取器」推入本处，
/// 与 <c>SurfaceLightRegistry</c> 由载体推入发布的口径一致。未绑定 ⇒ <see cref="Align"/> 原样返回，
/// 测试/探针路径行为逐位不变。</para>
/// <para><b>为什么绑的是委托而不是 <c>ISurfacePointerSource</c></b>：<c>Compose</c> 在后台线程执行且契约是
/// 「不触碰 Control」；接口的 <c>Read()</c> 会经 <c>Current()</c> 读窗体状态。这里只绑一个纯字段读取器
///（指针坐标/可见性/时间戳），合成线程不做任何 Control 访问。</para>
/// </summary>
public static class SurfacePointerComposeSample
{
    private static Func<SurfacePointerState>? _sampler;

    private static long _alignedSamples;
    private static long _unboundAligns;

    /// <summary>「合成入口重新采样并真的替换了聚拢样本」的次数（进程级累计）。</summary>
    public static long AlignedSamples => Interlocked.Read(ref _alignedSamples);

    /// <summary>「没有已绑定指针源」的合成次数（进程级累计；非 0 ⇒ 采样时刻对齐未生效）。</summary>
    public static long UnboundAligns => Interlocked.Read(ref _unboundAligns);

    /// <summary>
    /// 绑定载体指针读取器（装配期一次；传 null = 解绑）。
    /// <para>读取器必须是纯字段读（可后台线程调用，禁止触碰 Control）。</para>
    /// </summary>
    /// <param name="sampler">指针读取器；null 表示本窗口不再提供指针。</param>
    public static void Bind(Func<SurfacePointerState>? sampler) => Volatile.Write(ref _sampler, sampler);

    /// <summary>
    /// 用「合成入口时刻」的指针样本替换聚拢样本，并把指针发射体同步到同一位置。
    /// <para>只替换指针成员：环境光/签名/覆盖区一律不动（<see cref="SurfaceLightState.LightSignature"/>
    /// 保持原值，<c>SurfaceEngineFramePump</c> 的同源判定不会误报 <c>light-frame-mismatch</c>）。</para>
    /// <para>光态里本来就没有指针发射体（例如载体直接注入了固定光态）⇒ 只更新 <see cref="SurfaceGatherFrame.Pointer"/>，
    /// 不凭空追加指针成员（禁伪造）。</para>
    /// </summary>
    /// <param name="gather">本轮聚拢事实。</param>
    /// <param name="viewport">窗口视口（提供客户区屏幕原点与 DIP 尺寸，与发布侧同一口径）。</param>
    /// <returns>指针已对齐的聚拢事实（未绑定时原样返回同一实例）。</returns>
    public static SurfaceGatherFrame Align(SurfaceGatherFrame gather, SurfaceViewport viewport)
    {
        var sampler = Volatile.Read(ref _sampler);
        if (sampler is null)
        {
            Interlocked.Increment(ref _unboundAligns);
            return gather;
        }

        var fresh = sampler();
        // 两次都不可见 ⇒ 没有可对齐的新样本（窗口外移动不改变任何像素）。
        if (!fresh.Inside && !gather.Pointer.Inside) return gather;
        // 采样必须单调向前：聚拢之后的样本才允许覆盖，避免旧样本把新样本顶回去。
        if (fresh.StampMs < gather.Pointer.StampMs) return gather;

        Interlocked.Increment(ref _alignedSamples);
        // 视口退化（0 尺寸，如探针/离屏预演）时无法重建发射体：只换位置样本，不动光态。
        if (viewport.HostWidthDip <= 0 || viewport.HostHeightDip <= 0)
        {
            return gather with { Pointer = fresh };
        }

        return gather with
        {
            Pointer = fresh,
            Light = AlignLight(gather.Light, fresh, viewport),
        };
    }

    /// <summary>
    /// 页场光态：剥离指针成员。
    /// <para><b>结构事实</b>：页场图元只有 Gradient/Shadow/Spot（<c>SurfaceAmbientScene.BuildSceneItems</c>），
    /// 而窗口级 <see cref="SurfaceLightState.PointerRadiusDips"/> 恒为 0（<c>SurfaceLightPointer.Apply</c> 只写
    /// <see cref="SurfaceLightState.PointerWeight"/> 与发射体），引擎着色器的 <c>PointerFalloff</c> 因此恒为 0
    /// ⇒ 页场从不落指针光斑。它被指针「污染」的只有缓存身份：引擎请求 token = <c>light.CacheToken</c>（含
    /// <c>P{PointerToken}</c>），指针每动一次页场必 miss。剥离后像素逐位不变、token 不再含 P，页场可跨指针移动复用。</para>
    /// </summary>
    /// <param name="light">窗口级光态（可空）。</param>
    /// <returns>不含指针成员的光态（无指针成员时原样返回）。</returns>
    public static SurfaceLightState? WithoutPointer(SurfaceLightState? light)
    {
        if (light is not { } value || value.Emitters is not { Count: > 0 } emitters) return light;

        var hasPointer = false;
        for (var i = 0; i < emitters.Count; i++)
        {
            if (emitters[i].Kind == SurfaceLightEmitterKind.Pointer)
            {
                hasPointer = true;
                break;
            }
        }

        if (!hasPointer) return value;

        var kept = new List<SurfaceLightEmitter>(emitters.Count);
        for (var i = 0; i < emitters.Count; i++)
        {
            if (emitters[i].Kind != SurfaceLightEmitterKind.Pointer) kept.Add(emitters[i]);
        }

        return value with { Emitters = kept, PointerWeight = 0f };
    }

    private static SurfaceLightState? AlignLight(
        SurfaceLightState? light, SurfacePointerState fresh, SurfaceViewport viewport)
    {
        if (light is not { } value || value.Emitters is not { Count: > 0 } emitters) return light;

        var hasPointer = false;
        var tint = 0;
        for (var i = 0; i < emitters.Count; i++)
        {
            var emitter = emitters[i];
            if (emitter.Kind != SurfaceLightEmitterKind.Pointer) continue;
            hasPointer = true;
            if (tint == 0) tint = emitter.TintArgb;
        }

        // 本光态不含指针成员 ⇒ 不追加（禁把「无指针」的固定光态改写成有指针）。
        if (!hasPointer) return value;

        var freshEmitter = SurfaceLightPointer.BuildPointerEmitter(
            fresh, viewport.HostOriginXDip, viewport.HostOriginYDip,
            viewport.HostWidthDip, viewport.HostHeightDip);
        if (freshEmitter is { } built && tint != 0) freshEmitter = built with { TintArgb = tint };

        var next = new List<SurfaceLightEmitter>(emitters.Count + 1);
        for (var i = 0; i < emitters.Count; i++)
        {
            if (emitters[i].Kind != SurfaceLightEmitterKind.Pointer) next.Add(emitters[i]);
        }

        if (freshEmitter is { } keptPointer) next.Add(keptPointer);

        var oldWeight = value.PointerWeight;
        var newWeight = freshEmitter?.Weight ?? 0f;
        var specular = value.Specular;
        if (value.HasValue && newWeight != oldWeight && SurfaceLightPointer.SpecBoost > 0f)
        {
            // Apply 把镜面抬升写成 Specular × (1 + boost·weight)；权重变化时必须按同一公式回算，
            // 否则「指针离开窗口」后镜面仍停在抬升值（全局高光偏亮，像素错）。
            var factor = 1f + SurfaceLightPointer.SpecBoost * oldWeight;
            if (factor > 1e-6f)
            {
                var baseSpecular = specular / factor;
                specular = Math.Clamp(
                    baseSpecular * (1f + SurfaceLightPointer.SpecBoost * newWeight), 0f, 1f);
            }
        }

        return value with
        {
            Emitters = next,
            PointerWeight = newWeight,
            // 窗口级半径此前恒 0，使 SurfaceFrameComposer.PointerTouchesCard 的廉价前置判定恒假；
            // 这里同步真实半径，命中判定与光斑落笔（ForCard 的 PointerRadiusDips）同源。
            PointerRadiusDips = freshEmitter?.RadiusDips ?? 0f,
            PointerTintArgb = freshEmitter?.TintArgb ?? 0,
            Specular = specular,
        };
    }
}
