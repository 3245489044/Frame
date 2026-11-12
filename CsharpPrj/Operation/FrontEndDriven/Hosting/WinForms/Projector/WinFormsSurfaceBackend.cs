#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FrontEndDriven.WinForms.Applier;
using FrontEndDriven.WinForms.Paint;
using Share.Conversation.Rendering.Surface;

namespace FrontEndDriven.WinForms.Projector;

/// <summary>
/// WinForms 后端投影器：<see cref="RenderPlan"/> → <see cref="WinFormSnapshot"/>（控件族取自载体映射声明）。
/// <para>缺映射的单元记入 <see cref="UnsupportedCells"/>（可见降级；禁静默丢字段）。</para>
/// </summary>
public sealed class WinFormsSurfaceBackend : IBackendProjector<WinFormSnapshot>
{
    private readonly SurfaceMapDeclaration _map;
    private readonly UiDeclaration? _declaration;
    private readonly ComponentCatalog? _catalog;
    private readonly string? _skin;
    private readonly ResolvedSurface? _surface;
    private readonly HashSet<UnsupportedSlot> _unsupported = new();

    /// <param name="map">载体映射声明。</param>
    /// <param name="backendId">后端 id（声明面键）。</param>
    /// <param name="declaration">UI 个性化声明（可空 ⇒ 仅结构映射，零行为变化）。</param>
    /// <param name="skin">皮肤 id（可空 ⇒ 声明默认档）。</param>
    /// <param name="surface">已解析表面（可空 ⇒ 原 ControlConfig 路径）。</param>
    public WinFormsSurfaceBackend(
        SurfaceMapDeclaration map,
        string backendId = "winforms",
        UiDeclaration? declaration = null,
        string? skin = null,
        ResolvedSurface? surface = null)
    {
        _map = map ?? throw new ArgumentNullException(nameof(map));
        _declaration = declaration;
        // 组件契约（唯一 id 空间）：原生族与声明单元共用一份描述符，缺口在此可归因。
        _catalog = declaration is null ? null : ComponentCatalog.Build(declaration);
        _skin = skin;
        _surface = surface;
        BackendId = backendId;
    }

    /// <inheritdoc />
    public string BackendId { get; }

    /// <inheritdoc />
    public IReadOnlyList<UnsupportedSlot> UnsupportedCells => _unsupported.ToList();

    /// <inheritdoc />
    public WinFormSnapshot Project(RenderPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var snapshot = new WinFormSnapshot();
        var counter = 0;
        var theme = UiThemeSelection.Resolve(_declaration, _skin);
        foreach (var node in plan.Roots)
        {
            ProjectNode(node, null, 0, snapshot, ref counter, theme);
        }

        return snapshot;
    }

    private void ProjectNode(
        UiSurfaceNode node, string? parentId, int order, WinFormSnapshot snapshot, ref int counter, ResolvedUi? theme)
    {
        var control = ControlType(node.Role);
        if (control is null)
        {
            _unsupported.Add(new UnsupportedSlot(BackendId, node.Role, string.Empty, "missing-structure"));
            return;
        }

        counter++;
        var id = $"{node.Key}#{counter.ToString(CultureInfo.InvariantCulture)}";
        var descriptor = new ControlDescriptor
        {
            Id = id,
            Name = node.Key,
            Type = control,
            Text = $"{node.Class}",
            Visible = true,
            Enabled = node.State != UiNodeState.Disabled,
            Dock = "Top",
        };
        // M5a：容器结构（控件类型/Dock）与已解析材质引用；不在此层做图元绘制（M5b）。
        if (_surface?.Container(node.Key) is { } container)
        {
            if (container.Structure.TryGetValue("control", out var structureControl)
                && !string.IsNullOrWhiteSpace(structureControl))
            {
                descriptor.Type = structureControl;
            }

            if (container.Structure.TryGetValue("dock", out var structureDock)
                && !string.IsNullOrWhiteSpace(structureDock))
            {
                descriptor.Dock = structureDock;
                descriptor.HasDock = true;
            }

            descriptor.SkinRefs = container.Materials;
            // 解析期一条事实只在拥有它的层级登记（容器级 → container.Issues，材质级 → material.Issues）。
            // 描述符的诊断日志是**读取侧聚合**：两个层级拼在一起，不构成第二次登记。
            descriptor.Issues = AggregateIssues(container);
        }

        ApplyTheme(descriptor, theme?.ThemeFor(node.Role, node.Class), node.State, node.Role, theme);
        snapshot.Controls.Add(descriptor);

        if (parentId is not null)
        {
            snapshot.Relations.Add(new ChildRelation
            {
                ParentId = parentId,
                ChildId = id,
                OrderIndex = order,
            });
        }

        var childOrder = 0;
        foreach (var field in node.Fields)
        {
            if (field.IsNotApplicable) continue;
            var fieldControl = ControlType(field.Cell);
            if (fieldControl is null)
            {
                _unsupported.Add(new UnsupportedSlot(BackendId, field.Cell, string.Empty, "missing-structure"));
                continue;
            }

            counter++;
            var fieldId = $"{id}/{field.Name}#{counter.ToString(CultureInfo.InvariantCulture)}";
            var fieldDescriptor = new ControlDescriptor
            {
                Id = fieldId,
                Name = field.Name,
                Type = fieldControl,
                Text = $"{field.Label ?? field.Name}: {TextOf(field)}",
                Visible = true,
                Enabled = true,
                Dock = "Top",
            };
            ApplyTheme(fieldDescriptor, theme?.ThemeForCell(field.Cell), field.IsUnknown ? UiNodeState.Unknown : UiNodeState.Open, field.Cell, theme);
            snapshot.Controls.Add(fieldDescriptor);
            snapshot.Relations.Add(new ChildRelation { ParentId = id, ChildId = fieldId, OrderIndex = childOrder++ });
        }

        foreach (var child in node.Children)
        {
            ProjectNode(child, id, childOrder++, snapshot, ref counter, theme);
        }
    }

    private string? ControlType(string key)
    {
        if (string.Equals(key, SurfaceRoleIds.Fold, StringComparison.Ordinal))
        {
            return _map.Props(BackendId, "attach") is { } attach
                   && attach.TryGetValue("control", out var foldControl)
                   && !string.IsNullOrWhiteSpace(foldControl)
                ? foldControl
                : "FoldPanel";
        }

        return _map.Props(BackendId, key) is { } props && props.TryGetValue("control", out var control)
            && !string.IsNullOrWhiteSpace(control)
            ? control
            : null;
    }

    /// <summary>
    /// 应用声明式主题：槽位绑定 prop → 控件属性；未支持属性/槽位 → <see cref="UnsupportedCells"/>（可见降级）。
    /// <para>结构来自角色部件、外观来自呈现类部件（合并由 <see cref="UiTheme"/> 单点裁决）。</para>
    /// <para>状态先于主题落描述符：无主题的控件也必须可见其禁用/未知态。</para>
    /// </summary>
    private void ApplyTheme(
        ControlDescriptor descriptor, UiTheme? theme, UiNodeState state, string key, ResolvedUi? resolved)
    {
        var themeStateId = UiNodeVisualStates.ThemeStateIdOf(state);
        ApplyVisualState(descriptor, state);
        if (theme is null) return;

        foreach (var visual in theme.Visuals(BackendId, themeStateId))
        {
            if (!string.Equals(visual.Bind, "prop", StringComparison.Ordinal)) continue;
            switch (visual.Prop)
            {
                case "ForeColor":
                    descriptor.ForeColor = visual.Value;
                    break;
                case "BackColor":
                    descriptor.BackColor = visual.Value;
                    break;
                case "FontFamily":
                    // 声明是 CSS 候选列表：归一化后才写描述符（WinForms 不认列表，直接赋值会静默换字）。
                    descriptor.FontFamily = SurfaceFontResolver.ResolveFamily(visual.Value);
                    break;
                case "FontSize":
                    if (TryParseSize(visual.Value, out var size))
                    {
                        // 令牌声明口径 = dip(px@96dpi)；控件字体以 pt 计，必须换算（否则物理尺寸大 4/3）。
                        var unit = resolved?.UnitOf(visual.Token) ?? TokenUnit.None;
                        descriptor.FontSize = unit == TokenUnit.Dip ? SurfaceCarrierUnits.DipToPoint(size) : size;
                    }
                    else
                    {
                        _unsupported.Add(new UnsupportedSlot(BackendId, key, visual.Slot, "size"));
                    }

                    break;
                case "Padding":
                    // 通道已在声明面登记（ui_slot_pad → Padding），属性投影尚未接线：
                    // 用独立原因码显式记账（不落默认桶、不静默），Applier 接线后此分支自然失效。
                    _unsupported.Add(new UnsupportedSlot(BackendId, key, visual.Slot, "padding-channel-pending"));
                    break;
                default:
                    // 缺口归因：走组件契约查该槽位在本载体声明的通道，而不是无差别落「未支持」桶。
                    var channel = _catalog?.For(key)?.ChannelOf(BackendId, visual.Slot) ?? ComponentChannel.Unsupported;
                    _unsupported.Add(new UnsupportedSlot(BackendId, key, visual.Slot, "channel-" + channel.ToString().ToLowerInvariant()));
                    break;
            }
        }

        foreach (var slot in theme.MissingSlots(BackendId, themeStateId)) _unsupported.Add(new UnsupportedSlot(BackendId, key, slot, "token-missing"));
    }

    /// <summary>
    /// 状态投影（与 HTML 同一合并器）：属性面只承载颜色通道 ⇒ 环/变换降级必须留原因码。
    /// <para>本方法不写 Bounds/Dock/Size，也不触发刷新；呈现由属性应用器本地生效。</para>
    /// </summary>
    private void ApplyVisualState(ControlDescriptor descriptor, UiNodeState state)
    {
        var resolved = UiNodeVisualStates.Resolve(state, VisualCapabilities.ForCarrier(BackendId));
        descriptor.StateId = resolved.PrimaryId;
        if (resolved.States.Count > 1) descriptor.States = resolved.StackedIds;
        descriptor.StateDegradation = resolved.DegradationReason;
    }

    /// <summary>声明值（单位less）→ 控件字号；解析失败 ⇒ 可见降级（禁静默默认）。</summary>
    private static bool TryParseSize(string value, out float size)
        => float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out size);

    /// <summary>
    /// 描述符诊断用的**读取侧聚合**（容器级 + 材质级）。解析期仍各自单点登记，这里只做拉平，不改变账本。
    /// </summary>
    private static IReadOnlyList<SurfaceIssue> AggregateIssues(ResolvedContainer container)
    {
        var materialCount = 0;
        foreach (var material in container.Materials.Values) materialCount += material.Issues.Count;
        if (materialCount == 0) return container.Issues;

        var issues = new List<SurfaceIssue>(container.Issues.Count + materialCount);
        issues.AddRange(container.Issues);
        foreach (var material in container.Materials.Values) issues.AddRange(material.Issues);
        return issues;
    }

    private static string TextOf(UiField field) => FieldTextFormatter.Format(field, SurfaceGlyphs.Unknown);
}
