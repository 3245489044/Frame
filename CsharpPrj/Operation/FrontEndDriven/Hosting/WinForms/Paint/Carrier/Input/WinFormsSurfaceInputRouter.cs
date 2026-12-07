#nullable enable

using System;
using System.Collections.Generic;
using Card.Surface.Contract.Input;
using Card.Surface.Contract.Scene;

namespace FrontEndDriven.WinForms.Paint.Carrier.Input;

/// <summary>
/// 窗口内输入路由（**只翻译坐标与语义**）：鼠标 → 命中 / 焦点；滚轮 → 内容偏移。
/// <para>为什么放载体：坐标换算（屏幕 ↔ 客户区）与消息来源是平台事实；判定本身
/// （<see cref="SurfaceHitMap"/> / <see cref="SurfaceFocusChain"/> / <see cref="SurfaceScrollState"/>）
/// 在契约层，载体不得再写一份。</para>
/// <para>不按控件家族分支：角色只从层数据的 <see cref="SurfaceHitPolicy"/> 来。</para>
/// <para><b>实验/未接线</b>：当前生产输入由 WinFormsPointerSource + CardDragSession 等真实消息链承担；
/// 本类仅作为契约纯函数的载体侧测试适配器保留，启用前必须接入真实消息过滤器与逐窗生命周期。</para>
/// </summary>
[Obsolete("实验性契约适配器，生产输入尚未接线；启用前需接入真实消息过滤器与逐窗生命周期。", false)]
internal sealed class WinFormsSurfaceInputRouter
{
    private readonly SurfaceScrollState _scroll = new();
    private IReadOnlyList<SurfaceLayer> _layers = Array.Empty<SurfaceLayer>();
    private IReadOnlyList<string> _chain = Array.Empty<string>();

    /// <summary>当前焦点层键（null = 无焦点）。</summary>
    internal string? FocusKey { get; private set; }

    /// <summary>最近一次命中结论（null = 未命中；供诊断）。</summary>
    internal string? LastHitKey { get; private set; }

    /// <summary>滚动状态（只读消费方用它算内容偏移）。</summary>
    internal SurfaceScrollState Scroll => _scroll;

    /// <summary>装载本拍层数据（同一帧只调一次；顺序真源来自场景）。</summary>
    /// <param name="layers">层（数组序 = 由下到上）。</param>
    internal void Load(IReadOnlyList<SurfaceLayer>? layers)
    {
        _layers = layers ?? Array.Empty<SurfaceLayer>();
        _chain = SurfaceFocusChain.Build(_layers);
        if (FocusKey is not null && !ContainsKey(_chain, FocusKey)) FocusKey = null;
    }

    /// <summary>鼠标命中（客户区坐标，单位 = 视口 DIP）。</summary>
    /// <param name="xDip">X（DIP）。</param>
    /// <param name="yDip">Y（DIP）。</param>
    /// <returns>命中的层键（null = 未命中）。</returns>
    internal string? HitTest(float xDip, float yDip)
    {
        LastHitKey = SurfaceHitMap.Hit(_layers, xDip, yDip);
        return LastHitKey;
    }

    /// <summary>点击：命中可聚焦层时转移焦点（未命中 ⇒ 焦点不变）。</summary>
    /// <param name="xDip">X（DIP）。</param>
    /// <param name="yDip">Y（DIP）。</param>
    internal string? ClickAndFocus(float xDip, float yDip)
    {
        var hit = SurfaceHitMap.Hit(_layers, xDip, yDip, SurfaceHitPolicy.Focusable);
        LastHitKey = hit;
        if (hit is not null) FocusKey = hit;
        return hit;
    }

    /// <summary>Tab / Shift+Tab（只在可聚焦层之间移动）。</summary>
    /// <param name="backward">是否反向。</param>
    internal string? MoveFocus(bool backward)
    {
        FocusKey = backward
            ? SurfaceFocusChain.Previous(_chain, FocusKey)
            : SurfaceFocusChain.Next(_chain, FocusKey);
        return FocusKey;
    }

    /// <summary>滚轮（只改内容偏移，不改层序/几何）。</summary>
    /// <param name="xDip">指针 X（DIP）。</param>
    /// <param name="yDip">指针 Y（DIP）。</param>
    /// <param name="deltaDip">滚动增量（负 = 内容上移）。</param>
    /// <param name="contentDip">内容总高（DIP）。</param>
    /// <param name="viewportDip">视口高（DIP）。</param>
    /// <returns>偏移是否变化（调用方据此决定要不要重合成）。</returns>
    internal bool Wheel(float xDip, float yDip, float deltaDip, float contentDip, float viewportDip)
    {
        var key = SurfaceHitMap.Hit(_layers, xDip, yDip, SurfaceHitPolicy.Scroll);
        if (key is null) return false;
        return _scroll.ScrollBy(key, deltaDip, contentDip, viewportDip);
    }

    private static bool ContainsKey(IReadOnlyList<string> keys, string key)
    {
        for (var index = 0; index < keys.Count; index++)
        {
            if (string.Equals(keys[index], key, StringComparison.Ordinal)) return true;
        }

        return false;
    }
}
