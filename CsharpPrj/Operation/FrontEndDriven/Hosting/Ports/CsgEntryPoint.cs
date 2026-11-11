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

        public int SplitterDistance { get; init; }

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

            SplitterDistance = CalculateSplitterDistance(entity),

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


    private static Dictionary<string, object?> ToCanonicalProps(ControlData data)
    {
        var props = new Dictionary<string, object?>
        {
            [UIProtocol.Prop_ControlType] = data.Type,
            [UIProtocol.Meta_EntityId] = data.EntityIdStr,
            [UIProtocol.Prop_Text] = data.Text,
            [UIProtocol.Prop_Enabled] = data.Enabled,
            [UIProtocol.Prop_Visible] = data.Visible
        };

        if (data.Name != null)
            props[UIProtocol.Prop_Name] = data.Name;

        if (data.HasLayout)
        {
            props[UIProtocol.Prop_Left] = data.Left;
            props[UIProtocol.Prop_Top] = data.Top;
            props[UIProtocol.Prop_Width] = data.Width;
            props[UIProtocol.Prop_Height] = data.Height;
        }

        if (data.HasStyle)
        {
            props[UIProtocol.Prop_FontFamily] = data.FontFamily ?? FrontEndDriven.FrontEndDrivenConstants.DefaultFontFamily;
            props[UIProtocol.Prop_FontSize] = data.FontSize;
            props[UIProtocol.Prop_FontBold] = data.FontBold;
            props[UIProtocol.Prop_FontItalic] = data.FontItalic;
            props[UIProtocol.Prop_FontUnderline] = data.FontUnderline;
            if (data.ForeColor != null)
                props[UIProtocol.Prop_ForeColor] = data.ForeColor;
            if (data.BackColor != null)
                props[UIProtocol.Prop_BackColor] = data.BackColor;
            props[UIProtocol.Prop_BorderWidth] = data.BorderWidth;
            if (data.BorderColor != null)
                props[UIProtocol.Prop_BorderColor] = data.BorderColor;
        }

        // SplitterDistance 不进入 CSG 节点属性：该属性唯一权威 = LayoutProjector + SplitterMath（挂载后按比例投影；
        // WinFormApplier 对含 SplitterRatioComponent 的控件同样剥离该键），此处写第二份只会在物理未就绪时留下不一致候选值。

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
        var desc = new ControlDescriptor
        {
            Id = data.Id,
            Name = data.Name ?? data.Id,
            Type = data.Type,
            Text = data.Text,
            Enabled = data.Enabled,
            Visible = data.Visible
        };

        if (data.HasLayout)
        {
            desc.Left = data.Left;
            desc.Top = data.Top;
            desc.Width = data.Width;
            desc.Height = data.Height;
        }

        if (data.HasStyle)
        {
            desc.FontFamily = data.FontFamily;
            desc.FontSize = data.FontSize;
            desc.FontBold = data.FontBold;
            desc.FontItalic = data.FontItalic;
            desc.FontUnderline = data.FontUnderline;
            desc.ForeColor = data.ForeColor;
            desc.BackColor = data.BackColor;
            desc.BorderWidth = data.BorderWidth;
            desc.BorderColor = data.BorderColor;
        }

        desc.SplitterDistance = data.SplitterDistance;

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

    private int CalculateSplitterDistance(Entity entity)
    {
        if (_entityManager.TryGetComponent<SplitterRatioComponent>(entity, out var ratio)
            && _entityManager.TryGetComponent<ComputedLayoutComponent>(entity, out var compLayout))
        {
            // E1 收敛：方向感知基准（SplitterMath 单一权威），与 LayoutProjector 反应式布局一致，
            // 消除残留 Math.Max 对横向分割（比高还宽）取错基准维度的漂移。
            return SplitterMath.Distance(ratio.Ratio, ResolveOrientation(entity), compLayout.Width, compLayout.Height);
        }
        return 0;
    }

    /// <summary>
    /// 解析 SplitContainer 实体方向（E1）：物理方向优先，取不到物理控件时回退该 splitter 的配置声明。
    /// 回退规则唯一真源 = SplitterMath.ResolveOrientation（与 SplitterLayoutSolver 同一处），
    /// 不再在此恒定回退 Vertical（否则与「配置声明 Horizontal」的布局结算分叉）。
    /// </summary>
    private Orientation ResolveOrientation(Entity entity)
        => SplitterMath.ResolveOrientation(ResolvePhysicalOrientation(entity), ResolveConfiguredOrientation(entity));

    private static Orientation? ResolvePhysicalOrientation(Entity entity)
    {
        var pool = FrameworkAbstractions.ComponentRegistry.AppServiceProvider.Resolve<ControlPool>();
        return pool?.GetControl(entity) is SplitContainer sc && !sc.IsDisposed
            ? sc.Orientation
            : null;
    }

    /// <summary>配置声明方向：取该 splitter 下属面板实体的 <see cref="SplitterPanelComponent.Orientation"/>。</summary>
    private string? ResolveConfiguredOrientation(Entity splitterEntity)
    {
        foreach (var panelEntity in _entityManager.GetEntities<SplitterPanelComponent>())
        {
            if (_entityManager.TryGetComponent<ParentEntityComponent>(panelEntity, out var parent)
                && parent.ParentEntity == splitterEntity)
            {
                return _entityManager.GetComponent<SplitterPanelComponent>(panelEntity).Orientation;
            }
        }
        return null;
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
