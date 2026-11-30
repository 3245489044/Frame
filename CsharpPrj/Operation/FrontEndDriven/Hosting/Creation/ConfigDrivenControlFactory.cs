
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using ECS.Core;
using ECS.Bridge;
using TConfig;
using TConfig.ECS.Components;
using ECS.Components;
using FrontEndDriven.ECS;
using FrontEndDriven.ECS.Components;
using FrontEndDriven.Container;
using FrontEndDriven.ControlRender.Layout;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.Abstractions;
using FrontEndDriven.Protocol;
using FrontEndDriven.Shared.Utils;
using FrameworkAbstractions.ComponentRegistry;

namespace FrontEndDriven.ECS.Creation;

public class ConfigDrivenControlFactory
{
    private readonly EntityManager _entityManager;
    private readonly ControlFactory _controlFactory;

    /// <summary>
    /// 用户比例缓存的可信区间（越界即视为脏值，回退配置设计值）。
    /// 必须与 FileDriven.Execution.Settings.UiLayoutStateStore.MinPersistedSplitterRatio 保持同值
    /// （Frame 不引用 FileDriven.Execution，故此处以同值常量对齐，任一侧调整须同步）。
    /// </summary>
    private const double MinPersistedSplitterRatio = 0.15;

    /// <summary>上界：必须与 UiLayoutStateStore.MaxPersistedSplitterRatio 保持同值。</summary>
    private const double MaxPersistedSplitterRatio = 0.85;

    /// <summary>旧版缓存（无指纹）与配置声明值允许的最大偏差——超出视为「被旧配置压住」的脏值。</summary>
    private const double LegacyRatioMaxDelta = 0.25;

    private string _currentScope = "MainLayout";

    /// <summary>本次加载配置的布局指纹（version + 分隔声明哈希）；null = 无指纹（不做指纹门禁）。</summary>
    private string? _layoutFingerprint;

    public ConfigDrivenControlFactory(
        EntityManager entityManager,
        ControlFactory controlFactory)
    {
        _entityManager = entityManager ?? throw new ArgumentNullException(nameof(entityManager));
        _controlFactory = controlFactory ?? throw new ArgumentNullException(nameof(controlFactory));
    }
    
    public Entity Convert(UIConfiguration config, string scope = "MainLayout")
    {
        _currentScope = scope;
        var rootEntity = CreateRootEntity(config);
        ConvertChildren(config, rootEntity);
        return rootEntity;
    }

    public Entity CreateRootEntity(UIConfiguration config)
    {
        if (config == null)
            throw new ArgumentNullException(nameof(config));

        // root 实体为容器面板，非窗体：Type="panel" 保证 ControlTypeRegistry/ControlStrategyRegistry 可创建实际控件，
        // 避免 Type="form" 未被注册导致 root 控件创建失败、关系挂载错位触发 WinForms 循环控件引用
        // S2（作用域根命名隔离·根治 D1 同名 root 覆盖）：根名由固定 "root" 改为 "root:{scope}"（scope 唯一化），
        // 使 _controlPool 按实体名注册天然跨 scope 唯一，杜绝各 scope 同名 "root" 实体在 _nameToControl 中互相覆盖。
        var rootName = $"root:{_currentScope}";

        var rootEntity = _controlFactory.CreateFromConfig(new ControlConfig
        {
            Type = "panel",
            Name = rootName,
            Text = config.Form?.Title ?? "Root"
        });

        AddControlInfoComponent(rootEntity, rootName, config.Form?.Title ?? "Root", true);

        // 根容器尺寸的唯一真源是宿主基准：创建期既无句柄（DeviceDpi 恒 96）也无可达宿主客户区，
        // 把 form 的 DIP 设计尺寸当设备像素写入会与 HostBasisSystem 各持一份根尺寸，
        // 并经 BasisFeedbackChannel 把该值回灌成基准（高 DPI 下整窗锁死在设计尺寸）。
        // 故此处只声明比例语义，容器尺寸留待挂载后由宿主基准（HostBasisComponent）结算。
        _entityManager.AddComponent(rootEntity, new ProportionalLayoutComponent
        {
            Left = 0, Top = 0, Width = 1, Height = 1
        });

        // 设计画布令牌：仅**内容配置**（ConfigRole.Content）按「等比居中画布」布局。
        // 壳配置（如 MainLayout）仍铺满宿主：它天生要承载 splitter/命令区并随窗口响应，套画布会误留边。
        if (config.Form is { Width: > 0, Height: > 0 } form
            && FrontEndDriven.Shared.ConfigRoleResolver.GetRole(config) == FrontEndDriven.Shared.ConfigRole.Content)
        {
            _entityManager.AddComponent(rootEntity,
                new DesignCanvasComponent { WidthDip = form.Width, HeightDip = form.Height });
        }

        AddPendingComponents(rootEntity, includeCapability: false);
        // E3（单轨澄清）：root 实体**不建实体控件**——根容器控件由宿主注入路径（RegisterRootContainer / ContainerRegistry）
        // 注册，AddPendingComponents(includeCapability:false) 跳过 PendingCapabilityComponent，
        // 使 root 不被 EcsCapabilityApplier 重复创建（防双轨重复创建；原实现「加完再删」冗余往返已收敛，C8）。
        // 普通控件（view/control）则保留 PendingCapabilityComponent，统一经 EcsCapabilityApplier 建树并 Register(entity,name,control)。
        // root 的物理挂载与宿主寻址完全依赖 HostMountService.AttachRootToHost 按 "root:{scope}" 解析，不再经实体->控件映射。

        return rootEntity;
    }

    public void ConvertChildren(UIConfiguration config, Entity rootEntity)
    {
        if (config == null)
            throw new ArgumentNullException(nameof(config));
        if (!rootEntity.IsValid)
            throw new ArgumentException("rootEntity 无效，请确保已通过 CreateRootEntity 创建。", nameof(rootEntity));

        // P1·布局指纹：本次配置的「版本 + 分隔声明」决定用户比例缓存是否仍属同一版式。
        // 消费顺序关键：先算新指纹、再在 ConvertControl 内与缓存旧指纹比对、最后（全部转换完成）落盘新指纹。
        _layoutFingerprint = ComputeLayoutFingerprint(
            config.Version,
            config.Views?.SelectMany(v => MergeChildren(v.Controls)),
            c => c.Name,
            c => c.Type,
            c => c.SplitterDistance,
            c => c.Layout,
            c => MergeChildren(c.Controls, c.Panel1Controls, c.Panel2Controls));

        if (config.Views is { Count: > 0 })
        {
            for (int i = 0; i < config.Views.Count; i++)
            {
                ConvertView(config.Views[i], rootEntity, i);
            }
        }

        StampLayoutFingerprint();
    }

    private void ConvertView(ViewConfig view, Entity parentEntity, int siblingOrder)
    {
        var controlConfig = new ControlConfig
        {
            Type = string.IsNullOrEmpty(view.Type) ? "panel" : view.Type,
            Name = view.Name,
            Text = view.Name,
            Controls = view.Controls,
            Layout = new LayoutPosition { Left = 0, Top = 0, Width = 1, Height = 1 }
        };

        ConvertControl(controlConfig, parentEntity, "view", siblingOrder);
    }

    private void ConvertControl(ControlConfig control, Entity parentEntity, string? parentType, int siblingOrder = 0)
    {
        // 结构校验（声明层早期拦截，避免挂载层静默跳过产生孤儿控件）：
        // 由统一校验器 ValidateStructure 判定容器嵌套约束（tabpage/splitterpanel 宿主、tabcontrol 子类型、容器叶子）。
        // 例：pageConversation 被误写成 tabcontrol 的同级兄弟时，此处当场报 Error 而非静默 orphaning。
        ValidateStructure(control, parentType);

        var entity = _controlFactory.CreateFromConfig(control);

        AddControlInfoComponent(entity, control.Name, control.Text, control.Enabled ?? true);

        // 兄弟顺序建模：记录控件在父容器声明数组中的 0 基下标，使挂载序 = 声明序（不依赖 ECS 枚举序）。
        _entityManager.AddOrSetComponent(entity, new SiblingOrderComponent
        {
            OrderIndex = siblingOrder
        });

        _entityManager.AddComponent(entity, new ParentEntityComponent
        {
            ParentEntity = parentEntity
        });

        AddPendingComponents(entity);
        ApplyHiddenSemantics(entity, control);

        // 容器语义组件注入（TabControl 一等容器）：
        //  tabcontrol → TabContainerComponent(SelectedIndex) 承载选中态（显式注入，不依赖 WinForms 隐式 auto-select）。
        //  TabPage 语义由物理类型在挂载端口与可见性检查器裁决，不设独立组件。
        if (string.Equals(control.Type, "tabcontrol", StringComparison.OrdinalIgnoreCase))
        {
            _entityManager.AddOrSetComponent(entity, new TabContainerComponent
            {
                SelectedIndex = control.SelectedIndex ?? 0
            });
        }

        if (string.Equals(control.Type, "splitcontainer", StringComparison.OrdinalIgnoreCase))
        {
            // 用户态优先 > 配置声明 > 0.5（与 LayoutSystem 缺省兜底一致）。
            // 读缓存在 ECS 真源创建前完成：首次投影即用户比例，无需「先默认后纠正」。
            double ratioValue = control.SplitterDistance ?? 0.5;

            if (!string.IsNullOrWhiteSpace(control.Name)
                && AppServiceProvider.Resolve<IUiLayoutStateStore>() is { } layoutState
                && layoutState.TryGetSplitterRatio(_currentScope, control.Name, out var saved)
                && IsUsableCachedRatio(layoutState, control.Name, saved, ratioValue))
            {
                ratioValue = saved;
                FrontEndDrivenLog.Log("ConfigDrivenControlFactory_splitter_restored",
                    new { scope = _currentScope, controlName = control.Name, ratio = saved });
            }

            // 无条件建组件：无配置项的 splitter 也必须能被拖拽回写/持久化（修「缺组件即不记录」）。
            _entityManager.AddOrSetComponent(entity, new SplitterRatioComponent
            {
                // 合法域归一只经 SplitterMath.NormalizeRatio（NaN/Infinity 回退 DefaultRatio，越界夹取）。
                Ratio = SplitterMath.NormalizeRatio(ratioValue)
            });
        }


        if (control.Controls is { Count: > 0 })
        {
            for (int i = 0; i < control.Controls.Count; i++)
            {
                ConvertControl(control.Controls[i], entity, control.Type, i);
            }
        }

        if (control.Panel1Controls is { Count: > 0 })
        {
            var panel1Entity = CreateSplitterPanelEntity(entity, $"{control.Name}_Panel1", UIProtocol.SplitterPanel1, control.Orientation);
            for (int i = 0; i < control.Panel1Controls.Count; i++)
            {
                ConvertControl(control.Panel1Controls[i], panel1Entity, "splitterpanel", i);
            }
        }

        if (control.Panel2Controls is { Count: > 0 })
        {
            var panel2Entity = CreateSplitterPanelEntity(entity, $"{control.Name}_Panel2", UIProtocol.SplitterPanel2, control.Orientation);
            for (int i = 0; i < control.Panel2Controls.Count; i++)
            {
                ConvertControl(control.Panel2Controls[i], panel2Entity, "splitterpanel", i);
            }
        }
    }

    private Entity CreateSplitterPanelEntity(Entity parentEntity, string name, string panelSide, string? orientation)
    {
        var panelEntity = _controlFactory.CreateFromConfig(new ControlConfig
        {
            Type = "splitterpanel",
            Name = name,
            Text = name,
            Layout = new LayoutPosition { Left = 0, Top = 0, Width = 1, Height = 1 }
        });

        AddControlInfoComponent(panelEntity, name, name, true);

        _entityManager.AddComponent(panelEntity, new ParentEntityComponent
        {
            ParentEntity = parentEntity
        });

        _entityManager.AddComponent(panelEntity, new SplitterPanelComponent
        {
            PanelSide = panelSide,
            Orientation = orientation ?? "Vertical"
        });

        // D-04：SplitterPanel 不建物理控件（由 SplitContainer 自身承载），与 root 同口径跳过 PendingCapability，
        // 避免「加 → EcsCapabilityApplier 再删」的每帧往返（原丢弃分支已随之删除，C8 口径统一）。
        AddPendingComponents(panelEntity, includeCapability: false);

        return panelEntity;
    }

    /// <summary>
    /// M4 配置结构前置校验（统一校验器）：在声明层早期拦截容器嵌套约束，避免挂载层静默跳过产生孤儿控件。
    /// 约束：tabpage/splitterpanel 必须嵌套于合法宿主；tabcontrol 直接子控件必须为 tabpage；
    /// 必须含子的容器（tabcontrol/splitcontainer）不得作为叶子。违规一律输出 Error（提示人工修配置）。
    /// </summary>
    private void ValidateStructure(ControlConfig control, string? parentType)
    {
        if (control == null)
            return;

        var type = control.Type;

        // M4 既有：tabpage 必须嵌套于 tabcontrol，否则无 TabControl 宿主 → 不显示。
        if (Is(type, "tabpage") && !Is(parentType, "tabcontrol"))
        {
            FrontEndDrivenLog.Log("ConfigDrivenControlFactory_tabpage_misnested",
                new { controlName = control.Name, parentType = parentType ?? "(none)" });
        }

        // M4 扩展1：splitterpanel 必须嵌套于 splitcontainer（配置显式声明 splitterpanel 类型时）。
        if (Is(type, "splitterpanel") && !Is(parentType, "splitcontainer"))
        {
            FrontEndDrivenLog.Log("ConfigDrivenControlFactory_splitterpanel_misnested",
                new { controlName = control.Name, parentType = parentType ?? "(none)" });
        }

        // M4 扩展2：tabcontrol 的直接子控件必须为 tabpage（tabpage 是 tabcontrol 的唯一合法子类型）。
        if (Is(parentType, "tabcontrol") && !Is(type, "tabpage"))
        {
            FrontEndDrivenLog.Log("ConfigDrivenControlFactory_tabcontrol_nonpage_child",
                new { controlName = control.Name, childType = type ?? "(none)", parentType });
        }

        // M4 扩展3：必须含子的容器（tabcontrol/splitcontainer）不得作为叶子（无任何子控件声明）。
        if (IsRequiredChildContainer(type) && !HasAnyChildren(control))
        {
            FrontEndDrivenLog.Log("ConfigDrivenControlFactory_container_leaf",
                new { controlName = control.Name, type = type ?? "(none)" });
        }
    }

    private static bool Is(string? a, string b)
        => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>必须含子控件的容器类型（缺子即结构错误；panel/groupbox 可合法为空占位）。</summary>
    private static bool IsRequiredChildContainer(string? type)
        => Is(type, "tabcontrol") || Is(type, "splitcontainer");

    private static bool HasAnyChildren(ControlConfig control)
        => control.Controls is { Count: > 0 }
           || control.Panel1Controls is { Count: > 0 }
           || control.Panel2Controls is { Count: > 0 };

    private void AddControlInfoComponent(Entity entity, string name, string text, bool enabled)
    {
        _entityManager.AddComponent(entity, new ControlInfoComponent
        {
            Name = name ?? string.Empty,
            Text = text ?? string.Empty,
            Enabled = enabled,
            Visible = true
        });
    }

    private void AddPendingComponents(Entity entity, bool includeCapability = true)
    {
        // C8：includeCapability 参数化——root 实体不需要 PendingCapabilityComponent（不建物理控件），
        // 由 CreateRootEntity 传 false，消除「先 AddPendingComponents 再 RemoveComponent」的冗余往返。
        if (includeCapability && !_entityManager.HasComponent<PendingCapabilityComponent>(entity))
            _entityManager.AddComponent(entity, new PendingCapabilityComponent());

        if (!_entityManager.HasComponent<PendingLayoutComponent>(entity))
            _entityManager.AddComponent(entity, new PendingLayoutComponent());

        if (!_entityManager.HasComponent<PendingStyleComponent>(entity))
            _entityManager.AddComponent(entity, new PendingStyleComponent());

        if (!_entityManager.HasComponent<EventBindingStateComponent>(entity))
            _entityManager.AddComponent(entity, new EventBindingStateComponent
            {
                State = EventBindingState.Pending
            });

        if (!_entityManager.HasComponent<ScopeComponent>(entity))
            _entityManager.AddComponent(entity, new ScopeComponent
            {
                Scope = _currentScope
            });
    }

    /// <summary>
    /// 从配置声明 hiddenSemantics 填充可见性语义组件（Phase ②：配置驱动的扩展点）。
    /// 缺省（未声明/无效值）不写组件 → 可见性解析器按类型/运行时结构语义（tab/空容器）或 ExpectVisible 兜底。
    /// </summary>
    private void ApplyHiddenSemantics(Entity entity, ControlConfig control)
    {
        if (string.IsNullOrWhiteSpace(control.HiddenSemantics))
            return;

        if (!TryParseVisibilityIntent(control.HiddenSemantics, out var intent))
        {
            FrontEndDrivenLog.Log("ConfigDrivenControlFactory_invalid_hiddenSemantics",
                new { controlName = control.Name, value = control.HiddenSemantics });
            return;
        }

        _entityManager.AddComponent(entity, new VisibilitySemanticsComponent
        {
            Intent = intent,
            Reason = "config-declared",
            // 语义隐藏（如整页/条件区）通常应被子控件继承；显式隐藏(deferred)与应可见不继承。
            InheritToChildren = intent == VisibilityIntent.SemanticHidden
        });
    }

    /// <summary>
    /// hiddenSemantics 字符串 → VisibilityIntent 映射（大小写不敏感）。未知值返回 false 并置 ExpectVisible。
    /// 合法输入源 = FrontEndDrivenConstants.HiddenSemanticsAllowedValues（与 ContractBuilder schema 校验共用单一真源）——
    /// 新增语义值须同时登记常量并在本 switch 补映射，避免「校验通过但解析失败」的漂移。
    /// </summary>
    private static bool TryParseVisibilityIntent(string value, out VisibilityIntent intent)
    {
        var trimmed = value.Trim();
        if (!FrontEndDriven.FrontEndDrivenConstants.HiddenSemanticsAllowedValues.Contains(trimmed))
        {
            intent = VisibilityIntent.ExpectVisible;
            return false;
        }

        switch (trimmed.ToLowerInvariant())
        {
            case "expect":
            case "expect-visible":
                intent = VisibilityIntent.ExpectVisible;
                return true;
            case "semantic":
            case "semantic-hidden":
                intent = VisibilityIntent.SemanticHidden;
                return true;
            case "deferred":
            case "deferred-hidden":
                intent = VisibilityIntent.DeferredHidden;
                return true;
            default:
                intent = VisibilityIntent.ExpectVisible;
                return false;
        }
    }

    /// <summary>
    /// 缓存比例可信性判定（P1·根治「配置改了但被旧缓存压住」）：
    /// ① 越界（[0.15,0.85] 之外）⇒ 脏值；② 指纹不一致 ⇒ 整 scope 作废；
    /// ③ 旧版无指纹缓存 ⇒ 与配置声明值偏差 &gt; 0.25 才作废（兼容升级前缓存，不阻塞启动）。
    /// 任一丢弃都回退配置设计值并记 <c>ConfigDrivenControlFactory_layout_cache_stale</c>。
    /// </summary>
    private bool IsUsableCachedRatio(IUiLayoutStateStore store, string controlName, double cached, double configured)
    {
        if (cached < MinPersistedSplitterRatio || cached > MaxPersistedSplitterRatio)
        {
            LogStale(controlName, cached, configured, "out-of-range");
            store.ResetSplitterRatios(_currentScope);
            return false;
        }

        // 无指纹（未接线）时退化为仅区间校验：不因缺指纹而丢弃合法用户比例。
        if (string.IsNullOrEmpty(_layoutFingerprint))
            return true;

        var cachedFingerprint = store.GetLayoutFingerprint(_currentScope);
        if (string.IsNullOrEmpty(cachedFingerprint))
        {
            if (Math.Abs(cached - configured) > LegacyRatioMaxDelta)
            {
                LogStale(controlName, cached, configured, "legacy-outlier");
                store.ResetSplitterRatios(_currentScope);
                return false;
            }

            return true;
        }

        if (!string.Equals(cachedFingerprint, _layoutFingerprint, StringComparison.Ordinal))
        {
            LogStale(controlName, cached, configured, "config-changed");
            store.ResetSplitterRatios(_currentScope);
            return false;
        }

        return true;
    }

    private void LogStale(string controlName, double cached, double configured, string reason)
    {
        FrontEndDrivenLog.Log("ConfigDrivenControlFactory_layout_cache_stale", new
        {
            scope = _currentScope,
            controlName,
            ratio = Math.Round(cached, 4),
            configured = Math.Round(configured, 4),
            reason
        });
    }

    /// <summary>把本次加载的布局指纹落盘（下次启动据此判定缓存是否仍属同一版式）。</summary>
    private void StampLayoutFingerprint()
    {
        if (string.IsNullOrEmpty(_layoutFingerprint))
            return;

        AppServiceProvider.Resolve<IUiLayoutStateStore>()?.SetLayoutFingerprint(_currentScope, _layoutFingerprint);
    }

    /// <summary>
    /// 布局指纹 = 配置 version + 全部控件版式声明值的序列哈希（前 16 位十六进制）。
    /// 覆盖每一处会改变「可用宽度 / 行带 / 分隔位置」的声明：嵌套结构、type/name、layout 矩形、
    /// 最小宽高、超额回收优先级、布局意图与分隔比例。只改文案/日志开关不会误清用户比例；
    /// 任何版式数值变化都会让旧比例缓存失效——旧实现只拼分隔器的名称与声明比例，
    /// 面板内容与子控件版式变化不参与指纹，有效比例因此可以长期盖住声明值。
    /// 泛型化：控件类型由调用点推断，核心目录内不出现可变配置类型。
    /// </summary>
    private static string ComputeLayoutFingerprint<T>(
        string? version,
        IEnumerable<T>? roots,
        Func<T, string?> nameOf,
        Func<T, string?> typeOf,
        Func<T, double?> splitterOf,
        Func<T, LayoutPosition?> layoutOf,
        Func<T, IEnumerable<T>?> childrenOf)
    {
        var builder = new StringBuilder(version?.Trim() ?? string.Empty);
        AppendLayoutDeclarations(roots, builder, nameOf, typeOf, splitterOf, layoutOf, childrenOf);

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()));
        return System.Convert.ToHexString(hash).Substring(0, 16).ToLowerInvariant();
    }

    private static void AppendLayoutDeclarations<T>(
        IEnumerable<T>? controls,
        StringBuilder builder,
        Func<T, string?> nameOf,
        Func<T, string?> typeOf,
        Func<T, double?> splitterOf,
        Func<T, LayoutPosition?> layoutOf,
        Func<T, IEnumerable<T>?> childrenOf)
    {
        if (controls is null)
            return;

        foreach (var control in controls)
        {
            builder.Append('|')
                .Append(typeOf(control) ?? string.Empty)
                .Append(':')
                .Append(nameOf(control) ?? string.Empty);

            var layout = layoutOf(control);
            if (layout is not null)
            {
                builder.Append(':')
                    .Append(layout.Left.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                    .Append(layout.Top.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                    .Append(layout.Width.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                    .Append(layout.Height.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                    .Append(layout.Right.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                    .Append(layout.Bottom.ToString("R", CultureInfo.InvariantCulture)).Append(';')
                    .Append(layout.MinWidth).Append(',')
                    .Append(layout.MinHeight).Append(',')
                    .Append(layout.ShrinkPriority).Append(',')
                    .Append(layout.GrowPriority).Append(';')
                    .Append(layout.Intent ?? string.Empty).Append(',')
                    .Append(layout.Dock ?? string.Empty).Append(',')
                    .Append(layout.Anchor ?? string.Empty);
            }

            builder.Append(":sd=")
                .Append((splitterOf(control) ?? 0.5).ToString("R", CultureInfo.InvariantCulture));

            AppendLayoutDeclarations(childrenOf(control), builder, nameOf, typeOf, splitterOf, layoutOf, childrenOf);
        }
    }

    private static IEnumerable<T> MergeChildren<T>(params IEnumerable<T>?[] parts)
    {
        foreach (var part in parts)
        {
            if (part is null)
                continue;
            foreach (var item in part)
                yield return item;
        }
    }
}