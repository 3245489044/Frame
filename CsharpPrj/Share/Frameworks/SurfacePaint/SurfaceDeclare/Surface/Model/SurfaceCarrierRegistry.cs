#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using Card.Contract.Plan;
using UiBackend;

namespace Share.Conversation.Rendering.Surface;

/// <summary>
/// 载体能力事实（**唯一登记**）：合成能力 + alpha 写出口 + 采集准入。
/// <para>为什么必须显式登记：此前同一事实散在四处——声明 <c>engine.ui.carrier</c>、
/// <c>carrier_*_composition</c> 设置、控件族表、以及 <c>GetType().Name.ToLowerInvariant()</c> 的隐式兜底；
/// 未登记载体（如窗口化 WebView2）会被"碰巧"当普通节点采集（分析 11.17 E13）。</para>
/// </summary>
/// <param name="CarrierId">载体 id（登记键，唯一）。</param>
/// <param name="AlphaOutlet">该载体页底的写出口。</param>
/// <param name="Composition">载体合成能力（决定 alpha 能否兑现）。</param>
/// <param name="Capture">采集准入（WM_PRINT 可采样性）。</param>
/// <param name="Reason">可审计原因码（非空）。</param>
/// <param name="ControlTypes">该载体承接的控件类型键（运行时类型识别用）。</param>
/// <param name="Pinned">true = 合成能力是物理事实，声明词不得覆盖（禁「声明说能透」翻案）。</param>
public sealed record SurfaceCarrierAbility(
    string CarrierId,
    UiWriteOutlet AlphaOutlet,
    UiCarrierComposition Composition,
    UiCapabilityLevel Capture,
    string Reason,
    IReadOnlyList<string>? ControlTypes = null,
    bool Pinned = false);

/// <summary>
/// 载体能力登记表（**唯一读取面**）：载体 id / 控件类型键 → <see cref="SurfaceCarrierAbility"/>。
/// <para>未登记 ⇒ null（调用方显式降级，禁隐式 ToLowerInvariant 猜测）。</para>
/// </summary>
public static class SurfaceCarrierRegistry
{
    /// <summary>合成能力声明词的前缀（<c>carrier_&lt;id&gt;_composition</c>）。</summary>
    public const string CompositionSettingPrefix = "carrier_";

    /// <summary>合成能力声明词的后缀。</summary>
    public const string CompositionSettingSuffix = "_composition";

    private static readonly object Gate = new();
    private static readonly Dictionary<string, SurfaceCarrierAbility> ByCarrier = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, SurfaceCarrierAbility> ByControlType = new(StringComparer.OrdinalIgnoreCase);
    private static bool _defaultsLoaded;
    private static long _pinnedMismatches;

    /// <summary>
    /// 声明词与固定物理事实冲突的次数（E-03：<c>Pinned</c> 不得被声明覆盖）。
    /// <para>裁决不变（物理事实优先）；本计数存在的理由是「声明说 layered 而载体事实是 none」必须可观测，
    /// 否则冲突只表现为「配置写了但没用」，读者无法区分「未声明」与「声明被无视」。</para>
    /// </summary>
    public static long PinnedMismatches => Interlocked.Read(ref _pinnedMismatches);

    /// <summary>登记一个载体能力（重复登记覆盖）。</summary>
    /// <param name="ability">载体能力事实。</param>
    public static void Register(SurfaceCarrierAbility ability)
    {
        ArgumentNullException.ThrowIfNull(ability);
        EnsureDefaults();
        lock (Gate)
        {
            ByCarrier[ability.CarrierId] = ability;
            if (ability.ControlTypes is null) return;
            foreach (var type in ability.ControlTypes)
            {
                if (string.IsNullOrWhiteSpace(type)) continue;
                ByControlType[type] = ability;
            }
        }
    }

    /// <summary>按载体 id 取能力（未登记 ⇒ null）。</summary>
    /// <param name="carrierId">载体 id。</param>
    public static SurfaceCarrierAbility? For(string? carrierId)
    {
        if (carrierId is not { Length: > 0 }) return null;
        EnsureDefaults();
        lock (Gate) return ByCarrier.TryGetValue(carrierId, out var ability) ? ability : null;
    }

    /// <summary>
    /// 载体别名 → 登记载体 id（**唯一归一实现**）：登记命中 ⇒ <see cref="SurfaceCarrierAbility.CarrierId"/>；
    /// 未登记 ⇒ 原样返回（不猜测）；空 ⇒ 默认载体。
    /// <para>读写两侧都经此归一，别名槽不再产生「写了 alias、读了 canonical」的静默空槽。</para>
    /// </summary>
    /// <param name="carrierId">载体 id 或已登记的别名。</param>
    public static string CanonicalCarrier(string? carrierId)
    {
        if (carrierId is not { Length: > 0 }) return SurfaceHostFacts.DefaultCarrier;
        var ability = For(carrierId);
        return ability?.CarrierId ?? carrierId;
    }

    /// <summary>按控件类型键取能力（未登记 ⇒ null，禁按名字猜）。</summary>
    /// <param name="controlTypeKey">运行时类型键。</param>
    public static SurfaceCarrierAbility? ForControl(string? controlTypeKey)
    {
        if (controlTypeKey is not { Length: > 0 }) return null;
        EnsureDefaults();
        lock (Gate) return ByControlType.TryGetValue(controlTypeKey, out var ability) ? ability : null;
    }

    /// <summary>全部登记（诊断/门禁用）。</summary>
    public static IReadOnlyCollection<SurfaceCarrierAbility> All
    {
        get
        {
            EnsureDefaults();
            lock (Gate) return ByCarrier.Values;
        }
    }

    /// <summary>
    /// 解析生效能力：登记事实 ⊕ 声明词 <c>carrier_&lt;id&gt;_composition</c>。
    /// <para><see cref="SurfaceCarrierAbility.Pinned"/>=true 时声明词**不得**覆盖（物理事实优先）；
    /// 但声明与事实冲突必须留可见证据（E-03：<see cref="PinnedMismatches"/> + 原因码）。
    /// 未登记 ⇒ null（调用方用 <see cref="Unregistered"/> 显式降级）。</para>
    /// <para>D-03 cross-ref：采集准入（<see cref="SurfaceCarrierAbility.Capture"/>）与「玻璃面自采样防护」
    /// 「前景遮挡」是三条正交判据——准入只回答「WM_PRINT 能不能采到」，不得兼任后两者的否证。</para>
    /// </summary>
    /// <param name="carrierId">载体 id。</param>
    /// <param name="settings">声明设置表（可空）。</param>
    public static SurfaceCarrierAbility? Resolve(string? carrierId, IReadOnlyDictionary<string, string>? settings)
    {
        var ability = For(carrierId);
        if (ability is null) return null;

        var key = CompositionSettingPrefix + ability.CarrierId + CompositionSettingSuffix;
        var declared = settings is not null && settings.TryGetValue(key, out var word) ? word : null;

        if (ability.Pinned)
        {
            // 物理事实优先：声明不得翻案。但「声明与事实不一致」是配置错误，必须计数 + 带原因码。
            if (declared is null) return ability;
            if (CompositionOf(declared) is { } declaredPinned && declaredPinned != ability.Composition)
            {
                Interlocked.Increment(ref _pinnedMismatches);
                return ability with
                {
                    Reason = UiReason.Format("carrier-composition-pinned-mismatch", ability.CarrierId + "/" + declared),
                };
            }

            return ability;
        }

        if (declared is null) return ability;

        var composition = CompositionOf(declared);
        if (composition is null)
        {
            // 声明写了词但词不在词表（E-09）：不改变裁决（保持 fail-closed 的原能力），只让「声明写错」可见。
            return ability with
            {
                Reason = UiReason.Format("carrier-composition-undeclared", ability.CarrierId + "/" + declared),
            };
        }
        return ability with
        {
            Composition = composition.Value,
            Reason = UiReason.Format("carrier-composition-declared", ability.CarrierId + "/" + declared),
        };
    }

    /// <summary>未登记载体的显式降级事实（None/Platform/Unknown：透明不可能成立）。</summary>
    /// <param name="carrierId">载体 id。</param>
    public static SurfaceCarrierAbility Unregistered(string? carrierId)
        => new(
            string.IsNullOrWhiteSpace(carrierId) ? "-" : carrierId!,
            UiWriteOutlet.Platform,
            UiCarrierComposition.None,
            UiCapabilityLevel.Unknown,
            UiReason.Format("carrier-unregistered", string.IsNullOrWhiteSpace(carrierId) ? "-" : carrierId!),
            Pinned: true);

    /// <summary>
    /// 合成能力声明词 → 枚举（词表单源 = <see cref="SurfaceCompositionWords"/>；未声明/未知 ⇒ null）。
    /// <para>未知词必须返回 null 而不是 <c>None</c>：<c>None</c> 是「已声明无合成」，与「声明写错」是两回事
    /// （E-09：同值会让 <c>carrier_&lt;id&gt;_composition=engin</c> 静默按无合成执行且无记录）。</para>
    /// </summary>
    /// <param name="word">声明词。</param>
    public static UiCarrierComposition? CompositionOf(string? word)
    {
        if (string.IsNullOrWhiteSpace(word)) return null;
        if (!SurfaceCompositionWords.TryParse(word, out var capability)) return null;
        return capability.Mode switch
        {
            SurfaceCompositionMode.None => UiCarrierComposition.None,
            SurfaceCompositionMode.WholeWindowDwm => UiCarrierComposition.Dwm,
            SurfaceCompositionMode.LayeredWindow => UiCarrierComposition.Layered,
            SurfaceCompositionMode.DirectComposition => UiCarrierComposition.Dcomp,
            SurfaceCompositionMode.EngineComposition => UiCarrierComposition.Engine,
            _ => null,
        };
    }

    private static void EnsureDefaults()
    {
        if (_defaultsLoaded) return;
        lock (Gate)
        {
            if (_defaultsLoaded) return;
            RegisterCore();
            _defaultsLoaded = true;
        }
    }

    private static void RegisterCore()
    {
        // 窗口化 WebView2：独立 HWND，无合成器 ⇒ 不兑现逐像素 alpha（物理事实，Pinned）。
        // 采集：WM_PRINT 无响应 ⇒ Unsupported，禁计入「内容平坦」证据。
        ByCarrier["html"] = new SurfaceCarrierAbility(
            "html", UiWriteOutlet.WebViewController, UiCarrierComposition.None,
            UiCapabilityLevel.Unsupported, "carrier-html:windowed-webview2-no-compositor",
            new[] { "htmlviewer", "webview2" }, Pinned: true);
        // 同一载体的声明别名（engine.ui.carrier 用 html_page；宿主 CarrierId 可能用 html）。
        ByCarrier["html_page"] = ByCarrier["html"];
        ByCarrier["webview2"] = ByCarrier["html"];

        ByCarrier["winforms_owner_draw"] = new SurfaceCarrierAbility(
            "winforms_owner_draw", UiWriteOutlet.BitmapFace, UiCarrierComposition.None,
            UiCapabilityLevel.Supported, "carrier-winforms:native-hwnd");
        ByCarrier["winforms_property"] = new SurfaceCarrierAbility(
            "winforms_property", UiWriteOutlet.ControlBackColor, UiCarrierComposition.None,
            UiCapabilityLevel.Supported, "carrier-winforms:property-face");
        // 诊断专用（无声明面）：engine.ui.carrier 只声明 winforms_owner_draw / winforms_property，
        // 本条目无声明入口 ⇒ 仅宿主直传 carrierId 时可达，不得据本条目判定「WinForms 计划可用」。
        ByCarrier["winforms_composed"] = new SurfaceCarrierAbility(
            "winforms_composed", UiWriteOutlet.CompositeSlice, UiCarrierComposition.Engine,
            UiCapabilityLevel.Emulated, "carrier-winforms:diagnostic-only-no-declaration");
        // 宿主**实际使用**的载体 id（WinFormsStateChannel.CarrierId = "winforms"）。
        // 此前未登记 ⇒ For("winforms")=null ⇒ Unregistered(None/Pinned) ⇒ MaxTier=T0 ⇒
        // 玻璃档被钳死、整窗合成永不参与（2026-11-18 现场：composition=None / effectiveTier=T0）。
        // 登记为 Engine：像素由引擎/CPU 合成产出，宿主只贴位图；采集准入 Emulated（WM_PRINT 不可靠）。
        // 注意：这是「载体可承载的合成通道」声明，不等于「本帧一定合成成功」——成功与否仍由交付账判定。
        ByCarrier["winforms"] = new SurfaceCarrierAbility(
            "winforms", UiWriteOutlet.CompositeSlice, UiCarrierComposition.Engine,
            UiCapabilityLevel.Emulated, "carrier-winforms:composed");

        ByControlType["htmlviewer"] = ByCarrier["html"];
        ByControlType["webview2"] = ByCarrier["html"];
    }
}
