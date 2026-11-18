#nullable enable

using System;
using Share.Conversation.Rendering.Surface;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 整屏求值用的入射角来源（**唯一实现点**）：把声明光方向投影成屏幕平面的入射角正弦。
/// <para><b>为什么取光方向</b>：UI 是平面，正视没有视角差；能形成非零入射的结构事实只有声明光场
/// （<c>appearance.ushar</c> 的 <c>light_sun_azimuth/light_sun_elevation</c> → <c>SurfaceLightFrame.Sun</c>）。
/// 屏幕法向 = +z（指向观察者）⇒ <c>sinθ = √(Sun.X² + Sun.Y²)</c>；无光场 ⇒ 0（正视，不伪造角度）。</para>
/// <para><b>禁止在别处再算</b>：<c>SurfaceEvalParameters</c> 的入射正弦只从本类取；
/// 行内写 <c>0f</c> 等于把「折射分支永不执行」固化（需求 N3 的反例）。</para>
/// </summary>
internal static class SurfaceViewOptics
{
    /// <summary>无光场时的入射正弦（正视：不产生折射位移）。</summary>
    internal const float NormalIncidence = 0f;

    /// <summary>
    /// 声明光方向 → 屏幕平面入射角正弦（[0,1]）。
    /// <para>光方向已由 <c>SurfaceLightFrame</c> 构造期归一化；这里再归一化是为防零向量（返回 0）。</para>
    /// </summary>
    /// <param name="light">光帧读取结果（<see cref="SurfaceLightRead.Frame"/> 为 null ⇒ 正视）。</param>
    internal static float IncidentSinThetaOf(in SurfaceLightRead light)
    {
        if (light.Frame is not { } frame) return NormalIncidence;

        var sun = frame.Sun.Normalized();
        var planar = MathF.Sqrt(sun.X * sun.X + sun.Y * sun.Y);
        return float.IsFinite(planar) ? Math.Clamp(planar, 0f, 1f) : NormalIncidence;
    }
}
