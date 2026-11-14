#nullable enable

using System;
using ECS.Core;
using ECS.Bridge;
using ECS.Components;
using TConfig;
using FrontEndDriven.ECS.Components;
using System.Collections.Generic;
using System.Linq;
using CSG.Unified;
using FrontEndDriven.Abstractions;
using FrontEndDriven.ControlLookup;
using FrontEndDriven.Protocol;
using FrontEndDriven.WinForms.Adapter;
using FrontEndDriven.WinForms.Applier;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.ECS;
using FrontEndDriven.ECS.Creation;
using FrontEndDriven.ControlRender.Layout;
using FrontEndDriven.Shared;
using FrontEndDriven.Shared.Utils;
using TConfig.ECS.Components;
using System.Windows.Forms;
using FrameworkAbstractions.ComponentRegistry;
using FrontEndDriven.ControlInteraction.Interaction;
using Share.EventBindingOrchestrator.Binding;

namespace Ports;

public sealed class CsgEntryPoint
{
    private readonly EntityManager _entityManager;
    private readonly EntityQueryService _entityQuery;

    public CsgEntryPoint(EntityManager entityManager, EntityQueryService entityQuery)
    {
        _entityManager = entityManager ?? throw new ArgumentNullException(nameof(entityManager));
        _entityQuery = entityQuery ?? throw new ArgumentNullException(nameof(entityQuery));
    }


    private sealed record ControlData
    {
        public string Id { get; init; } = string.Empty;
        public string EntityIdStr { get; init; } = string.Empty;
        public string Type { get; init; } = string.Empty;
        public string? Name { get; init; }
        public string Text { get; init; } = string.Empty;
        public bool Enabled { get; init; }
        public bool Visible { get; init; }

        public bool HasLayout { get; init; }
        public int Left { get; init; }
        public int Top { get; init; }
        public int Width { get; init; }
        public int Height { get; init; }

        public bool HasDock { get; init; }
        public string? Dock { get; init; }
        public string? Anchor { get; init; }

        public bool HasStyle { get; init; }
        public string? FontFamily { get; init; }
        public float FontSize { get; init; }
        public bool FontBold { get; init; }
        public bool FontItalic { get; init; }
        public bool FontUnderline { get; init; }
        public string? ForeColor { get; init; }
        public string? BackColor { get; init; }
        public int BorderWidth { get; init; }
        public string? BorderColor { get; init; }

        public int? SelectedIndex { get; init; }

        public List<string>? Items { get; init; }

        public List<EventBindingInfo>? EventBindings { get; init; }

        public string? ExecutionResult { get; init; }
        public bool? ExecutionSuccess { get; init; }
        public string? ExecutionError { get; init; }
    }

    private sealed record EventBindingInfo(string EventName, string FunctionName);


    public CanonicalForm Collect()
    {
        FrontEndDrivenLog.Log("CsgEntryPoint_Collect_start");

        var builder = new CanonicalFormBuilder()
            .WithMetadata(UIProtocol.Meta_PipelineStage, "render")
            .WithMetadata(UIProtocol.Meta_Timestamp, DateTime.UtcNow.ToString("O"));

        CollectAllInOnePass(builder);

        var result = builder.Build();

        FrontEndDrivenLog.Log("CsgEntryPoint_Collect_complete",
            new { entityCount = result.Nodes?.Count ?? 0 });

        return result;
    }

    /// <summary>
    /// 收集快照（作用域感知，S3）。
    /// scope 非空时仅收集该作用域实体（经 ScopeComponent 过滤），消除「Side 渲染却收集 MainLayout 全量」的快照语义失真。
    /// scope 为 null/空 时保持原全量语义（兼容旧调用）。
    /// </summary>
    public WinFormSnapshot CollectSnapshot(string? scope = null)
    {
        var controls = new List<ControlDescriptor>();
        var relations = new List<ChildRelation>();

        // R1：共享收集骨架（实体枚举 + SplitterPanel 过滤 + CollectComponentData 单一数据源）
        foreach (var (entity, data) in EnumerateControls(scope))
        {
            controls.Add(ToControlDescriptor(data));

            var childRelation = BuildChildRelation(entity);
            if (childRelation != null)
                relations.Add(childRelation);
        }

        var result = new WinFormSnapshot
        {
            Controls = controls,
            Relations = relations
        };

        return result;
    }
    /// <summary>
    /// 收集骨架通用化（R1）：实体枚举 + SplitterPanel 过滤 + 共享 CollectComponentData 唯一数据源。
    /// Collect() 与 CollectSnapshot() 均经此枚举，消除逐行重复；新增第三输出形态仅需在此上追加转换。
    /// 无参版保持全量语义（兼容 CanonicalForm 收集等旧调用路径）。
    /// </summary>
    private IEnumerable<(Entity Entity, ControlData Data)> EnumerateControls()
        => EnumerateControls(null);

    /// <summary>
    /// 作用域感知枚举（S3）：scope 非空时仅返回 ScopeComponent.Scope 匹配的实体；
    /// scope 为 null/空 时返回全部实体（全量收集兼容路径）。
    /// D2 收敛：实体枚举（排除 SplitterPanel + scope 过滤）统一经 EntityQueryService.QueryControls，
    /// 消除本处手写过滤与查询服务重复（基集一致：ControlTypeComponent + 非 SplitterPanel + scope）。
    /// </summary>
    private IEnumerable<(Entity Entity, ControlData Data)> EnumerateControls(string? scope)
    {
        foreach (var entity in _entityQuery.QueryControls(scope))
        {
            yield return (entity, CollectComponentData(entity));
        }
    }


    private void CollectAllInOnePass(CanonicalFormBuilder builder)
    {
        // R1：共享收集骨架（实体枚举 + SplitterPanel 过滤 + CollectComponentData 单一数据源）
        foreach (var (_, data) in EnumerateControls())
        {
            var props = ToCanonicalProps(data);

            builder.AddNode(
                id: data.Id,
                label: data.Name ?? data.Id,
                type: CanonicalNodeType.Control,
                properties: props);
        }
    }

    private ControlData CollectComponentData(Entity entity)
    {
        var typeComp = _entityManager.GetComponent<ControlTypeComponent>(entity);

        bool hasInfoComp = _entityManager.TryGetComponent<ControlInfoComponent>(entity, out var infoComp);
        if (!hasInfoComp)
        {
            FrontEndDrivenLog.Log("CsgEntryPoint_CollectComponentData_missing_ControlInfoComponent",
                new { entity = entity.ToString(), type = typeComp.Type ?? "unknown" });
        }

        bool hasLayout = _entityManager.TryGetComponent<ComputedLayoutComponent>(entity, out var layout);
        bool hasLayoutIntent = _entityManager.TryGetComponent<LayoutIntentComponent>(entity, out var layoutIntent);
        bool hasStyle = _entityManager.TryGetComponent<MergedStyleComponent>(entity, out var style);
        bool hasBindings = _entityManager.TryGetComponent<EventBindingsComponent>(entity, out var bindComp);
        var execResult = GetLatestExecutionResult(entity.Id);

        List<EventBindingInfo>? eventBindings = null;
        if (hasBindings && bindComp.Bindings is { Count: > 0 })
        {
            eventBindings = bindComp.Bindings
                .Select(b => new EventBindingInfo(
                    b.EventName ?? string.Empty,
                    b.FunctionName ?? string.Empty))
                .ToList();
        }

        var data = new ControlData
        {
            Id = entity.ToString(),
            EntityIdStr = entity.Id.ToString(),
            Type = typeComp.Type ?? "unknown",
            Name = hasInfoComp ? infoComp.Name : null,
            Text = hasInfoComp ? infoComp.Text ?? string.Empty : string.Empty,
            Enabled = hasInfoComp && infoComp.Enabled,
            Visible = !hasInfoComp || infoComp.Visible,

            HasLayout = hasLayout,
            Left = hasLayout ? layout.Left : 0,
            Top = hasLayout ? layout.Top : 0,
            Width = hasLayout ? layout.Width : 0,
            Height = hasLayout ? layout.Height : 0,

            // M2·布局意图化：dock/anchor 由 RenderPort 原生接管（不写像素 Bounds）
            HasDock = hasLayoutIntent && string.Equals(layoutIntent.Intent, "dock", StringComparison.OrdinalIgnoreCase),
            Dock = hasLayoutIntent && string.Equals(layoutIntent.Intent, "dock", StringComparison.OrdinalIgnoreCase)
                ? layoutIntent.Dock
                : null,
            Anchor = hasLayoutIntent && string.Equals(layoutIntent.Intent, "anchor", StringComparison.OrdinalIgnoreCase)
                ? layoutIntent.Anchor
                : null,

            HasStyle = hasStyle,
            FontFamily = hasStyle ? style.FontFamily : null,
            FontSize = hasStyle ? style.FontSize : 0,
            FontBold = hasStyle && style.Bold,
            FontItalic = hasStyle && style.Italic,
            FontUnderline = hasStyle && style.Underline,
            ForeColor = hasStyle && !string.IsNullOrWhiteSpace(style.ForeColor) ? style.ForeColor : null,
            BackColor = hasStyle && !string.IsNullOrWhiteSpace(style.BackColor) ? style.BackColor : null,
            BorderWidth = hasStyle ? style.BorderWidth : 0,
            BorderColor = hasStyle && !string.IsNullOrWhiteSpace(style.BorderColor) ? style.BorderColor : null,

            // SplitterDistance 不进 ControlData：该属性唯一权威 = LayoutProjector + SplitterMath（挂载后按比例投影），
            // 收集侧再算一份就是在物理未就绪时留下第二个候选值。

            SelectedIndex = _entityManager.TryGetComponent<TabContainerComponent>(entity, out var tabContainer)
                ? tabContainer.SelectedIndex
                : (_entityManager.TryGetComponent<ControlStaticDataComponent>(entity, out var staticData)
                    ? staticData.SelectedIndex
                    : null),

            Items = _entityManager.TryGetComponent<ControlStaticDataComponent>(entity, out var staticDataItems)
                ? staticDataItems.Items
                : null,

            EventBindings = eventBindings,

            ExecutionResult = execResult?.Result?.ToString(),
            ExecutionSuccess = execResult?.Success,
            ExecutionError = execResult?.ErrorMessage
        };

        return data;
    }


    /// <summary>
    /// 两种产物（CSG 节点属性 / 控件描述符）共用的字段投影：缺省口径只在此结算一次，两侧只做形态转换。
    /// 禁在两侧各自兜底——此前字体族默认值只在 CSG 侧、SplitterDistance 只在 CSG 侧被剥离，同一份 ControlData 给出两个答案。
    /// </summary>
    private sealed record ProjectedFields
    {
        public string Id { get; init; } = string.Empty;
        public string EntityIdStr { get; init; } = string.Empty;
        public string Type { get; init; } = string.Empty;

        /// <summary>名称缺省 = Id（描述符字段非空）；CSG 侧按可选键语义由 <see cref="HasName"/> 决定是否写键。</summary>
        public string Name { get; init; } = string.Empty;
        public bool HasName { get; init; }

        public string Text { get; init; } = string.Empty;
        public bool Enabled { get; init; }
        public bool Visible { get; init; }

        public bool HasLayout { get; init; }
        public int Left { get; init; }
        public int Top { get; init; }
        public int Width { get; init; }
        public int Height { get; init; }

        public bool HasStyle { get; init; }

        /// <summary>字体族缺省 = 声明默认字体族（「缺字体族」是缺值，不是「未声明」）。</summary>
        public string FontFamily { get; init; } = string.Empty;
        public float FontSize { get; init; }
        public bool FontBold { get; init; }
        public bool FontItalic { get; init; }
        public bool FontUnderline { get; init; }
        public string? ForeColor { get; init; }
        public string? BackColor { get; init; }
        public int BorderWidth { get; init; }
        public string? BorderColor { get; init; }
    }

    private static ProjectedFields Project(ControlData data) => new()
    {
        Id = data.Id,
        EntityIdStr = data.EntityIdStr,
        Type = data.Type,
        Name = data.Name ?? data.Id,
        HasName = data.Name != null,
        Text = data.Text,
        Enabled = data.Enabled,
        Visible = data.Visible,
        HasLayout = data.HasLayout,
        Left = data.Left,
        Top = data.Top,
        Width = data.Width,
        Height = data.Height,
        HasStyle = data.HasStyle,
        FontFamily = data.FontFamily ?? FrontEndDriven.FrontEndDrivenConstants.DefaultFontFamily,
        FontSize = data.FontSize,
        FontBold = data.FontBold,
        FontItalic = data.FontItalic,
        FontUnderline = data.FontUnderline,
        ForeColor = data.ForeColor,
        BackColor = data.BackColor,
        BorderWidth = data.BorderWidth,
        BorderColor = data.BorderColor
    };

    private static Dictionary<string, object?> ToCanonicalProps(ControlData data)
    {
        var fields = Project(data);
        var props = new Dictionary<string, object?>
        {
            [UIProtocol.Prop_ControlType] = fields.Type,
            [UIProtocol.Meta_EntityId] = fields.EntityIdStr,
            [UIProtocol.Prop_Text] = fields.Text,
            [UIProtocol.Prop_Enabled] = fields.Enabled,
            [UIProtocol.Prop_Visible] = fields.Visible
        };

        if (fields.HasName)
            props[UIProtocol.Prop_Name] = fields.Name;

        if (fields.HasLayout)
        {
            props[UIProtocol.Prop_Left] = fields.Left;
            props[UIProtocol.Prop_Top] = fields.Top;
            props[UIProtocol.Prop_Width] = fields.Width;
            props[UIProtocol.Prop_Height] = fields.Height;
        }

        if (fields.HasStyle)
        {
            props[UIProtocol.Prop_FontFamily] = fields.FontFamily;
            props[UIProtocol.Prop_FontSize] = fields.FontSize;
            props[UIProtocol.Prop_FontBold] = fields.FontBold;
            props[UIProtocol.Prop_FontItalic] = fields.FontItalic;
            props[UIProtocol.Prop_FontUnderline] = fields.FontUnderline;
            if (fields.ForeColor != null)
                props[UIProtocol.Prop_ForeColor] = fields.ForeColor;
            if (fields.BackColor != null)
                props[UIProtocol.Prop_BackColor] = fields.BackColor;
            props[UIProtocol.Prop_BorderWidth] = fields.BorderWidth;
            if (fields.BorderColor != null)
                props[UIProtocol.Prop_BorderColor] = fields.BorderColor;
        }

        // SplitterDistance 不进入任何产物（CSG 节点属性与控件描述符同口径）：该属性唯一权威 = LayoutProjector + SplitterMath
        // （挂载后按比例投影；WinFormApplier 对含 SplitterRatioComponent 的控件同样剥离该键），收集侧写第二份只会在物理未就绪时留下不一致候选值。

        if (data.EventBindings is { Count: > 0 })
        {
            props[UIProtocol.Prop_EventBindings] = string.Join(",",
                data.EventBindings.Select(b => b.EventName));
            props[UIProtocol.Prop_FunctionNames] = string.Join(",",
                data.EventBindings.Select(b => b.FunctionName));
        }

        return props;
    }


    private static ControlDescriptor ToControlDescriptor(ControlData data)
    {
        var fields = Project(data);
        var desc = new ControlDescriptor
        {
            Id = fields.Id,
            Name = fields.Name,
            Type = fields.Type,
            Text = fields.Text,
            Enabled = fields.Enabled,
            Visible = fields.Visible
        };

        if (fields.HasLayout)
        {
            desc.Left = fields.Left;
            desc.Top = fields.Top;
            desc.Width = fields.Width;
            desc.Height = fields.Height;
        }

        if (fields.HasStyle)
        {
            desc.FontFamily = fields.FontFamily;
            desc.FontSize = fields.FontSize;
            desc.FontBold = fields.FontBold;
            desc.FontItalic = fields.FontItalic;
            desc.FontUnderline = fields.FontUnderline;
            desc.ForeColor = fields.ForeColor;
            desc.BackColor = fields.BackColor;
            desc.BorderWidth = fields.BorderWidth;
            desc.BorderColor = fields.BorderColor;
        }

        // SplitterDistance 与 CSG 侧同口径：不写（唯一权威 = LayoutProjector + SplitterMath，见 ToCanonicalProps 处说明）。

        desc.SelectedIndex = data.SelectedIndex;

        desc.Items = data.Items;

        // M2·布局意图化：原生 Dock/Anchor 意图透传（dock/anchor 实体不写像素 Bounds）
        desc.HasDock = data.HasDock;
        desc.Dock = data.Dock;
        desc.Anchor = data.Anchor;

        if (data.EventBindings is { Count: > 0 })
        {
            desc.EventBindings = data.EventBindings
                .Select(b => new EventBindingDescriptor
                {
                    EventName = b.EventName,
                    FunctionName = b.FunctionName
                })
                .ToList();
        }

        desc.ExecutionResult = data.ExecutionResult;
        desc.ExecutionSuccess = data.ExecutionSuccess ?? false;
        desc.ExecutionError = data.ExecutionError;

        return desc;
    }


    private ExecutionResultComponent? GetLatestExecutionResult(int sourceEntityId)
    {
        // D10：单次扫描取最大 CompletedTimestamp（免全量排序）——语义与原 OrderByDescending.FirstOrDefault 等价。
        ExecutionResultComponent? latest = null;
        foreach (var e in _entityManager.GetEntities<ExecutionResultComponent>())
        {
            var r = _entityManager.GetComponent<ExecutionResultComponent>(e);
            if (r.SourceEntityId != sourceEntityId)
                continue;
            if (latest == null)
            {
                latest = r;
                continue;
            }
            var current = latest.GetValueOrDefault();
            if (r.CompletedTimestamp > current.CompletedTimestamp)
                latest = r;
        }
        return latest;
    }

    private ChildRelation? BuildChildRelation(Entity entity)
    {
        if (!_entityManager.TryGetComponent<ParentEntityComponent>(entity, out var parentComp)
            || !parentComp.ParentEntity.IsValid)
            return null;

        SplitterPanelHelper.ResolveSplitterParent(
            _entityManager, parentComp.ParentEntity,
            out var effectiveParent, out var targetPanel);

        // 兄弟顺序：读取声明下标（SiblingOrderComponent），供挂载按 (ParentId, OrderIndex) 稳定排序。
        int orderIndex = 0;
        if (_entityManager.TryGetComponent<SiblingOrderComponent>(entity, out var sibling))
            orderIndex = sibling.OrderIndex;

        return new ChildRelation
        {
            ParentId = effectiveParent.ToString(),
            ChildId = entity.ToString(),
            TargetPanel = targetPanel,
            OrderIndex = orderIndex
        };
    }
}
