#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using FrameworkAbstractions.ComponentRegistry;
using FrontEndDriven.Abstractions;
using FrontEndDriven.Diagnostics;
using Share.Conversation.Rendering.Surface;
using UiBackend;

namespace FrontEndDriven.WinForms.Paint.Kernel;

/// <summary>
/// 画质设置（用户态）：与窗体尺寸/分隔比例**同一存储件**（数据根 <c>\UI\ui-layout-state.json</c> 的 <c>surface</c> 节点）。
/// <para>值是「覆盖项」：缺项 ⇒ 回退表面声明（surface.generated.json）的默认值，不写回配置。</para>
/// <para>旧 <c>panels[panel/graphics]</c> 兼容读已删除（U-6）：用户态唯一载体 = <c>surface</c> 节点。</para>
/// </summary>
internal static class SurfaceQualitySettings
{
    /// <summary>面板作用域（与 UI 布局 scope 命名空间隔离）。</summary>
    internal const string Scope = "panel/graphics";

    internal const string KeyProfile = "profile";
    internal const string KeyEngine = "engine";
    internal const string KeyQuality = "quality";
    internal const string KeyTier = "tier";
    internal const string KeyAmbient = "ambient";
    internal const string KeyRadial = "radial";
    internal const string KeyEdge = "edge";

    /// <summary>鼠标光源开关（与 ambient/radial/edge 同一处持久化；未记录 ⇒ 开启）。</summary>
    internal const string KeyPointer = "pointer";

    /// <summary>壁纸选择（id / auto / off；未设置 ⇒ 走 Profile 声明值）。</summary>
    internal const string KeyWallpaper = "wallpaper";

    /// <summary>
    /// 材质令牌 alpha 覆盖（设计值；<c>follow</c>/未设置 ⇒ 用声明令牌的原值）。
    /// <para>载体 = GraphicsSettings.json 的「④ 表面材质设计值」组；值域 0..255。</para>
    /// </summary>
    internal const string KeyAlphaFaceFill = "alpha_face_fill";

    /// <summary>按钮底令牌 <c>control_fill</c> 的 alpha 覆盖。</summary>
    internal const string KeyAlphaControlFill = "alpha_control_fill";

    /// <summary>卡面令牌 <c>card_fill</c> 的 alpha 覆盖。</summary>
    internal const string KeyAlphaCardFill = "alpha_card_fill";

    /// <summary>已持久化的覆盖项（null = 未设置，走声明缺省）。档位不在此列：它是切档请求，不是装配覆盖。</summary>
    internal sealed record Values(
        bool? EngineEnabled,
        string? EngineQuality,
        GlassTier? Tier,
        bool? AmbientEnabled,
        float? RadialAlpha,
        float? EdgeWidth,
        bool? PointerEnabled,
        string? WallpaperId,
        int? FaceFillAlpha = null,
        int? ControlFillAlpha = null,
        int? CardFillAlpha = null)
    {
        internal static readonly Values Empty = new(null, null, null, null, null, null, null, null, null, null, null);
    }

    /// <summary>
    /// 单键读（**唯一入口**）：只读 <c>surface.values</c>；空白值视为未设置。
    /// <para>旧 <c>panels[Scope]</c> 兜底已删除（U-6）：同一事实不再有两个载体。</para>
    /// </summary>
    /// <param name="key">键名。</param>
    /// <param name="value">命中的原值（未裁空白；调用方按需 <c>Trim</c>）。</param>
    internal static bool TryReadParam(string key, out string value)
    {
        value = string.Empty;
        var store = AppServiceProvider.Resolve<IUiLayoutStateStore>();
        if (store is null)
            return false;

        if (store.TryGetSurfaceValues(out var surface)
            && surface.TryGetValue(key, out var current)
            && !string.IsNullOrWhiteSpace(current))
        {
            value = current;
            return true;
        }

        return false;
    }

    /// <summary>
    /// 用户主动切换时要应用的档（草稿优先）：<c>surface.values.profile</c>；
    /// 未改过下拉时回落已提交 <see cref="CommittedProfile"/>。
    /// <para>只由 <see cref="SurfaceAppearanceSwitch"/> 消费；它表达"用户请求的档"，不是"当前档"。</para>
    /// </summary>
    internal static string? RequestedProfile()
        => TryReadParam(KeyProfile, out var profile) ? profile.Trim() : CommittedProfile();

    /// <summary>
    /// 已提交的档（启动装配的唯一依据）：只读 <c>surface.selection</c>。
    /// <para>旧文件无 <c>surface</c> 节点 ⇒ 未提交（回落声明 <c>active_profile</c>），不再读 <c>panels.profile</c>。</para>
    /// </summary>
    internal static string? CommittedProfile()
    {
        var store = AppServiceProvider.Resolve<IUiLayoutStateStore>();
        if (store is null)
            return null;

        if (!store.TryGetSurfaceSelection(out var selection) || string.IsNullOrWhiteSpace(selection.Profile))
        {
            return null;
        }

        // 未知/历史档不在这里猜测映射：保留 requestedProfile 供诊断，返回当前 profile 由
        // SurfaceAppearanceSwitch 按声明校验；启动失效时统一 Defaulted 并记录原因。
        if (!string.IsNullOrWhiteSpace(selection.MigrationReason)
            && !string.Equals(selection.MigrationReason, "schema-v1-read", StringComparison.Ordinal))
        {
            SurfaceCompatLog.Log("SurfaceQualitySettings_selection_migration", new
            {
                requested = selection.RequestedProfile,
                profile = selection.Profile,
                reason = selection.MigrationReason,
                schema = selection.SchemaVersion
            });
        }

        return selection.Profile.Trim();
    }

    /// <summary>读取持久化覆盖项（只读 <c>surface.values</c>；无记录 ⇒ 全 null）。</summary>
    internal static Values Load()
    {
        var store = AppServiceProvider.Resolve<IUiLayoutStateStore>();
        if (store is null)
            return Values.Empty;

        // 旧 panels[Scope] 不再合并（U-6）：同一键只能有一个取值来源；空白值与 TryReadParam 同口径（视为未设置）。
        var merged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (store.TryGetSurfaceValues(out var surface))
        {
            foreach (var pair in surface)
            {
                if (!string.IsNullOrWhiteSpace(pair.Value)) merged[pair.Key] = pair.Value;
            }
        }

        if (merged.Count == 0)
            return Values.Empty;

        var raw = (IReadOnlyDictionary<string, string>)merged;

        string? Get(string key)
            => raw.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

        return new Values(
            EngineEnabled: ParseBool(Get(KeyEngine)),
            EngineQuality: Get(KeyQuality),
            Tier: ParseTier(Get(KeyTier)),
            AmbientEnabled: ParseBool(Get(KeyAmbient)),
            RadialAlpha: ParseFloat(Get(KeyRadial)),
            EdgeWidth: ParseFloat(Get(KeyEdge)),
            PointerEnabled: ParseBool(Get(KeyPointer)),
            WallpaperId: Get(KeyWallpaper),
            FaceFillAlpha: ParseAlpha255(Get(KeyAlphaFaceFill)),
            ControlFillAlpha: ParseAlpha255(Get(KeyAlphaControlFill)),
            CardFillAlpha: ParseAlpha255(Get(KeyAlphaCardFill)));
    }

    // 令牌合并的唯一实现 = Share.SurfacePaint.Materials.SurfaceAmbientTokenMerge（此处不再保留第二份；
    // 设计值 alpha 的唯一换算 = SurfaceTokenAlphaOverrides，在 SurfaceResolver 令牌解析处应用）。

    /// <summary>读取用户壁纸选择（原样 Trim；未记录 ⇒ null；<c>off</c> 表示显式关闭）。</summary>
    internal static string? ReadWallpaper()
        => TryReadParam(KeyWallpaper, out var value) ? value.Trim() : null;

    /// <summary>写用户壁纸选择（null/空 ⇒ 删除该键，回到 Profile 声明值）并立即落盘。</summary>
    /// <param name="id">壁纸 id / auto / off / null。</param>
    internal static void WriteWallpaper(string? id)
    {
        var store = AppServiceProvider.Resolve<IUiLayoutStateStore>();
        if (store is null) return;
        store.SetSurfaceValue(KeyWallpaper, string.IsNullOrWhiteSpace(id) ? null : id!.Trim());
        store.Flush();
    }

    private static bool? ParseBool(string? text)
        => text?.ToLowerInvariant() switch
        {
            "on" or "true" or "1" => true,
            "off" or "false" or "0" => false,
            _ => null,
        };

    private static float? ParseFloat(string? text)
        => float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && float.IsFinite(value)
            ? value
            : null;

    /// <summary>alpha 设计值解析（0..255；<c>follow</c>/越界/非数字 ⇒ null = 跟随声明）。</summary>
    private static int? ParseAlpha255(string? text)
        => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value is >= 0 and <= 255
            ? value
            : null;

    private static int _unsupportedTierLogged;

    private static GlassTier? ParseTier(string? text)
    {
        // tier=Unsupported 是「声明不支持的画质上限」，不是可用选择：视为未设置，回落声明默认。
        if (string.Equals(text?.Trim(), "unsupported", StringComparison.OrdinalIgnoreCase))
        {
            if (Interlocked.Exchange(ref _unsupportedTierLogged, 1) == 0)
            {
                FrontEndDrivenLog.Log("SurfaceQualitySettings_tier_unsupported_ignored", new
                {
                    scope = Scope,
                    value = text
                });
            }

            return null;
        }

        return text?.ToLowerInvariant() switch
        {
            "t0" => GlassTier.T0,
            "t1" => GlassTier.T1,
            "t2" => GlassTier.T2,
            "t3" => GlassTier.T3,
            "t4" => GlassTier.T4,
            _ => null,
        };
    }
}
