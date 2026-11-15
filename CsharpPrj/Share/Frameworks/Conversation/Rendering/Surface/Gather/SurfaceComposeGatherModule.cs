#nullable enable

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Modules.Gather;
using Share.SurfacePaint.Hosting;
using UiBackend;

namespace Share.Conversation.Rendering.Surface.Gather;

/// <summary>
/// 组合域聚拢模块：<c>surface-decor</c>（装饰计划唯一出口）+ <c>surface-viewport</c>（转发）。
/// <para>装饰输入 = <c>surface-plan</c> 产物（<see cref="SurfaceFrameContext.Plan"/>）+ 卡片几何（<see cref="SurfaceFrameContext.Cards"/>）。</para>
/// <para>阶段顺序由声明 <c>deps</c> 保证（input → decor）；本模块不自行排序。</para>
/// </summary>
public sealed class SurfaceComposeGatherModule : IGatherModule
{
    private readonly GatherViewSpec _view;
    private readonly SurfaceFrameContext _context;
    private readonly Func<SurfaceViewport> _viewport;
    private readonly Func<bool> _pageFieldAvailable;

    /// <summary>构造模块。</summary>
    /// <param name="view">聚拢视图声明。</param>
    /// <param name="context">帧作用域共享槽（读 Plan/Cards）。</param>
    /// <param name="viewport">窗口视口取值。</param>
    /// <param name="pageFieldAvailable">页场是否可用（由宿主注入；本层不引 Ambient）。</param>
    public SurfaceComposeGatherModule(
        GatherViewSpec view,
        SurfaceFrameContext context,
        Func<SurfaceViewport> viewport,
        Func<bool> pageFieldAvailable)
    {
        _view = view ?? throw new ArgumentNullException(nameof(view));
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _viewport = viewport ?? throw new ArgumentNullException(nameof(viewport));
        _pageFieldAvailable = pageFieldAvailable ?? throw new ArgumentNullException(nameof(pageFieldAvailable));
    }

    /// <inheritdoc />
    public string Name => "surface-compose-gather";

    /// <inheritdoc />
    public void Declare(GatherModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.FromView(_view);

        builder.ProvideFor(_view, "surface-decor", (_, _) => Task.FromResult<object?>(Decor()));
        builder.ProvideFor(_view, "surface-viewport", (_, _) => Task.FromResult<object?>(_viewport()));
    }

    /// <summary>按当前帧上下文组装装饰产物（唯一实现 = <see cref="SurfaceDecorPlan.Resolve"/>）。</summary>
    private SurfaceDecorBundle Decor()
    {
        var planBundle = _context.Plan;
        var cards = _context.Cards;
        if (cards.Count == 0) return SurfaceDecorBundle.Empty;

        var entries = new Dictionary<string, SurfaceDecorEntry>(StringComparer.Ordinal);
        var pageField = _pageFieldAvailable();
        foreach (var card in cards)
        {
            var role = planBundle.DescribeCard(card.ContainerKey, card.MaterialSlot);
            // 角色声明优先；未声明容器由策略表从「槽 + 父链深度」派生（不再在这里写 if-chain）。
            var roleName = string.IsNullOrWhiteSpace(role?.Role)
                ? SurfaceRolePolicy.Of(card.MaterialSlot, card.DepthHint)
                : role!.Role;
            // B6-4：角色 → 声明槽（host/card/nested/leaf/region/stream/overlay）；未声明角色沿用采集槽。
            var slot = planBundle.RoleSlot(roleName);
            if (slot.Length == 0) slot = card.MaterialSlot;

            var paintsFace = SurfaceRolePolicy.PaintsFace(roleName);
            // 不产面角色不得回落到采集槽（那会把结构容器又画成一张完整卡）。
            var material = planBundle.FindMaterial(slot)
                           ?? (paintsFace ? planBundle.FindMaterial(card.MaterialSlot) : null);
            if (material is null)
            {
                if (!paintsFace)
                {
                    // 结构/嵌套/叶子角色不消费材质：缺映射不构成「声明缺失」，按继承面显式登记。
                    entries[card.Key] = new SurfaceDecorEntry(
                        card.Key, roleName, "nested", card.DepthHint, SurfaceDecorPlan.None, slot, false)
                    {
                        Elevation = SurfaceElevationOrder.Of(null, slot, roleName),
                    };
                    continue;
                }

                entries[card.Key] = SurfaceDecorEntry.Missing(card.Key, slot);
                continue;
            }

            var tier = role?.Tier ?? (card.DepthHint > 0 ? "nested" : "root");
            var depth = role?.Depth ?? card.DepthHint;
            var scope = ScopeOf(roleName, material);
            // 不产面：阶段集显式为空的唯一判据（继承父面/页场）。
            // 但「缺声明」不因不产面而豁免：没写 decor 的嵌套/叶子同样记账（非空即红）。
            var decorPlan = paintsFace
                ? SurfaceDecorPlan.Resolve(material, scope, pageField)
                : new SurfaceDecorPlan(
                    SurfaceDecoration.None,
                    Array.Empty<SurfacePaintStage>(),
                    material.DecorDeclared ? string.Empty : "decor-undeclared:" + material.MaterialId);
            entries[card.Key] = new SurfaceDecorEntry(
                card.Key, roleName, tier, depth, decorPlan, slot,
                MissingDeclaration: decorPlan.Missing.Length > 0)
            {
                // 声明期唯一赋值点：仰角只在这里定型，合成器与作用域只读。
                Elevation = SurfaceElevationOrder.Of(null, slot, roleName),
            };
        }

        return new SurfaceDecorBundle(entries);
    }

    private static SurfaceDecorScope ScopeOf(string role, ResolvedMaterial material)
    {
        if (string.Equals(role, SurfaceRolePolicy.Host, StringComparison.OrdinalIgnoreCase)
            || string.Equals(role, SurfaceRolePolicy.Region, StringComparison.OrdinalIgnoreCase))
        {
            return SurfaceDecorScope.PageHost;
        }

        return (material.Decoration & SurfaceDecoration.PageField) != 0
            ? SurfaceDecorScope.Material
            : SurfaceDecorScope.Face;
    }
}
