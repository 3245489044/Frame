#nullable enable

using System;
using System.Collections.Generic;

namespace UiBackend;

/// <summary>
/// 语义仰角（面与面之间的视觉高程）：只决定合成序与背景采样带，不决定材质档与几何归属。
/// <para>与 <see cref="GlassTier"/> 分工：tier 管材质可达层，elevation 管「谁在谁上面」；两者不得互相替代。</para>
/// </summary>
public enum SurfaceElevation
{
    /// <summary>页场（最底层，承接整窗背景）。</summary>
    Page = 0,

    /// <summary>内容面（面板 / 侧栏 / 输入区 / 内容流）。</summary>
    Content = 1,

    /// <summary>抬升面（气泡 / 悬浮卡片等高于内容但非浮层）。</summary>
    Raised = 2,

    /// <summary>浮层（下拉 / 菜单 / 悬浮面板）。</summary>
    Overlay = 3,

    /// <summary>模态（对话框 / 遮罩层）。</summary>
    Modal = 4,

    /// <summary>光标层（拖拽残影 / 指针附件）。</summary>
    Cursor = 5,
}

/// <summary>
/// 仰角解析与排序口径（**唯一入口**）：声明值优先，其次结构槽表，再次角色表，末路 <see cref="SurfaceElevation.Content"/>。
/// <para>槽/角色表是结构表（不是令牌值）：新增槽只改表，不改判定分支。</para>
/// </summary>
public static class SurfaceElevationOrder
{
    private static readonly IReadOnlyDictionary<string, SurfaceElevation> SlotTable =
        new Dictionary<string, SurfaceElevation>(StringComparer.OrdinalIgnoreCase)
        {
            ["host_surface"] = SurfaceElevation.Page,
            ["region_surface"] = SurfaceElevation.Page,
            ["panel_surface"] = SurfaceElevation.Content,
            ["sidebar_surface"] = SurfaceElevation.Content,
            ["composer_surface"] = SurfaceElevation.Content,
            ["stream_surface"] = SurfaceElevation.Content,
            ["bubble_surface"] = SurfaceElevation.Content,
            ["row_surface"] = SurfaceElevation.Content,
            ["row_hover"] = SurfaceElevation.Content,
            ["leaf_surface"] = SurfaceElevation.Content,
            ["nested_surface"] = SurfaceElevation.Content,
            ["overlay_surface"] = SurfaceElevation.Overlay,
            ["modal_surface"] = SurfaceElevation.Modal,
            ["cursor_surface"] = SurfaceElevation.Cursor,
        };

    private static readonly IReadOnlyDictionary<string, SurfaceElevation> RoleTable =
        new Dictionary<string, SurfaceElevation>(StringComparer.OrdinalIgnoreCase)
        {
            ["host"] = SurfaceElevation.Page,
            ["region"] = SurfaceElevation.Page,
            ["face"] = SurfaceElevation.Content,
            ["card"] = SurfaceElevation.Content,
            ["nested"] = SurfaceElevation.Content,
            ["leaf"] = SurfaceElevation.Content,
            ["stream"] = SurfaceElevation.Content,
            ["overlay"] = SurfaceElevation.Overlay,
            ["modal"] = SurfaceElevation.Modal,
            ["cursor"] = SurfaceElevation.Cursor,
        };

    /// <summary>结构槽 → 仰角（未声明 ⇒ null，不伪造）。</summary>
    /// <param name="slot">材质槽名。</param>
    public static SurfaceElevation? ForSlot(string? slot)
        => !string.IsNullOrWhiteSpace(slot) && SlotTable.TryGetValue(slot!, out var value) ? value : null;

    /// <summary>角色 → 仰角（未声明 ⇒ null）。</summary>
    /// <param name="role">声明角色。</param>
    public static SurfaceElevation? ForRole(string? role)
        => !string.IsNullOrWhiteSpace(role) && RoleTable.TryGetValue(role!, out var value) ? value : null;

    /// <summary>
    /// 解析仰角：声明值 → 槽表 → 角色表 → <see cref="SurfaceElevation.Content"/>。
    /// </summary>
    /// <param name="declared">声明原文（可空；受控词见 <see cref="TryParse"/>）。</param>
    /// <param name="slot">结构/材质槽。</param>
    /// <param name="role">声明角色。</param>
    public static SurfaceElevation Of(string? declared, string? slot, string? role)
    {
        if (TryParse(declared, out var parsed)) return parsed;
        if (ForSlot(slot) is { } bySlot) return bySlot;
        if (ForRole(role) is { } byRole) return byRole;
        return SurfaceElevation.Content;
    }

    /// <summary>受控词解析（page/content/raised/overlay/modal/cursor；大小写不敏感）。</summary>
    /// <param name="text">声明原文。</param>
    /// <param name="elevation">解析结果（失败 ⇒ <see cref="SurfaceElevation.Content"/>）。</param>
    public static bool TryParse(string? text, out SurfaceElevation elevation)
    {
        switch (text?.Trim().ToLowerInvariant())
        {
            case "page":
                elevation = SurfaceElevation.Page;
                return true;
            case "content":
                elevation = SurfaceElevation.Content;
                return true;
            case "raised":
                elevation = SurfaceElevation.Raised;
                return true;
            case "overlay":
                elevation = SurfaceElevation.Overlay;
                return true;
            case "modal":
                elevation = SurfaceElevation.Modal;
                return true;
            case "cursor":
                elevation = SurfaceElevation.Cursor;
                return true;
            default:
                elevation = SurfaceElevation.Content;
                return false;
        }
    }

    /// <summary>合成序比较（升序 = 由低到高；越高越后叠入）。</summary>
    /// <param name="left">左值。</param>
    /// <param name="right">右值。</param>
    public static int Compare(SurfaceElevation left, SurfaceElevation right)
        => ((int)left).CompareTo((int)right);

    /// <summary>
    /// 仰角 → 几何高度（0..1）：仅供阴影模型（A7）以标量入参派生几何，不是视觉参数。
    /// </summary>
    /// <param name="elevation">仰角。</param>
    public static float Height(SurfaceElevation elevation) => elevation switch
    {
        SurfaceElevation.Page => 0f,
        SurfaceElevation.Content => 0.25f,
        SurfaceElevation.Raised => 0.5f,
        SurfaceElevation.Overlay => 0.7f,
        SurfaceElevation.Modal => 0.85f,
        SurfaceElevation.Cursor => 1f,
        _ => 0.25f,
    };
}
