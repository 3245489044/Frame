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

public sealed class WinFormsOutputPort
    : IControlCreationOutput, IEventSubscriptionOutput
{
    private readonly WinFormsUIAdapter _winFormsAdapter;
    private readonly EntityManager _entityManager;
    private readonly ControlPool _controlPool;
    private readonly ContainerBasisResolver _basisResolver;
    private readonly ISplitterAdapter _adapter;
    private readonly WinFormApplier _winFormApplier;

    public bool IsFirstApply => _isFirstApplySnapshot;
    private bool _isFirstApplySnapshot = true;

    public int LastAppliedNodeCount { get; private set; }

    private readonly Dictionary<object, Action> _splitterUnsubscribeActions = new();

    /// <summary>真实鼠标拖拽标记（SplitterMoving 只由鼠标移动触发；程序化 SetSplitterDistance 不会触发）。</summary>
    private readonly Dictionary<object, SplitterCancelEventHandler> _splitterMovingHandlers = new();

    private readonly HashSet<object> _splitterDragActive = new();

    private bool _suppressProjectionEvents;

    public WinFormsOutputPort(
        WinFormsUIAdapter winFormsAdapter,
        EntityManager entityManager,
        ControlPool controlPool,
        ISplitterAdapter adapter,
        FrontEndDriven.Shared.Utils.EntityIdCache? entityIdCache = null)
    {
        _winFormsAdapter = winFormsAdapter ?? throw new ArgumentNullException(nameof(winFormsAdapter));
        _entityManager = entityManager ?? throw new ArgumentNullException(nameof(entityManager));
        _controlPool = controlPool ?? throw new ArgumentNullException(nameof(controlPool));
        _basisResolver = new ContainerBasisResolver(entityManager, controlPool);
        _adapter = adapter ?? throw new ArgumentNullException(nameof(adapter));

        // R1：快照驱动投影（唯一路径）——带 EntityManager 的 AppliedSnapshotRegistry 随实体销毁自动清理
        // （EntityDestroying 订阅，杜绝残留快照 → 虚假差异）；旧物理差异路径（GetCoreChanged）已随双轨开关移除。
        _winFormApplier = new WinFormApplier(controlPool, adapter, entityIdCache,
            new FrontEndDriven.WinForms.Applier.AppliedSnapshotRegistry(entityManager), entityManager);
    }

    public ApplyResult ApplySnapshot(WinFormSnapshot snapshot)
    {
        if (snapshot == null)
            throw new ArgumentNullException(nameof(snapshot));

        FrontEndDrivenLog.Log("WinFormsOutputPort_ApplySnapshot_start",
            new { controlCount = snapshot.Controls.Count, relationCount = snapshot.Relations.Count });

        _suppressProjectionEvents = true;
        ApplyResult applyResult;
        try
        {
            applyResult = _winFormApplier.Apply(snapshot);
        }
        finally
        {
            _suppressProjectionEvents = false;
        }

        LastAppliedNodeCount = snapshot.Controls.Count;

        // S3：ECS_MISMATCH 审计已移至挂载后（RenderStageRunner 在管线含挂载+ECS 重排后调用 RunMismatchAudit）。
        // 布局真源在挂载后（ReflowNow 重算 + 投影）才收敛；在 ApplySnapshot 内审计将先于物理 Bounds 写入而误报。

        _isFirstApplySnapshot = false;

        // P7：挂载结果回传（AllMounted=false → 上层审计/断言可判定「控件未挂载可见」）
        return applyResult;
    }

    /// <summary>
    /// S3·挂载后 ECS_MISMATCH 只读审计（每次渲染管线完成、含挂载 + 挂载后 ECS 重排后调用）。
    /// 布局真源在挂载后（ReflowNow 重算 + 投影）才收敛——物理≠ECS 须于此后比对，否则首渲误报。
    /// A4：scope 非空时只审计本作用域容器（其他作用域仅在其自身渲染后审计），无 ScopeComponent 的骨架容器仍纳入。
    /// 返回缺陷数（ComboBox DropDownList 平台豁免不计）；审计本身失败返回 -1（区别于「0 缺陷」）。
    /// </summary>
    public int RunMismatchAudit(string? scope = null)
    {
        try
        {
            // 布局真源在挂载后（ReflowNow 重算 + 投影）收敛，TabPage 基准由同步父区推导、
            // TabControl.Resize 触发 reflow 自愈——无需审计前再补捕获/重排。

            return SyncActualContainerSizes(scope);
        }
        catch (Exception ex)
        {
            FrontEndDrivenLog.Log("SyncActualContainerSizes_failed",
                new { context = "RunMismatchAudit", scope, error = ex.Message });
            return -1; // A4：吞异常报 0 会让「审计没跑成」看起来像「零缺陷」
        }
    }


    public void CreateControl(Entity entity, string controlType)
    {
        var control = ControlStrategyRegistry.Create<Control>(controlType);
        if (control == null)
        {
            // E-11：未注册的控件类型不得静默丢弃——留下可检索痕迹（此前创建失败后 Pending 被移除，控件永久缺失）。
            FrontEndDriven.Diagnostics.FrontEndDrivenLog.Log("capability_dropped",
                new { entity = entity.ToString(), reason = "control_type_not_registered", controlType });
            return;
        }

        var typeComp = _entityManager.GetComponent<ControlTypeComponent>(entity);
        var controlName = typeComp.Name ?? entity.ToString();
        _controlPool.Register(entity, controlName, control);

        // 行为属性应用（multiline/readOnly/scrollBars 创建期应用）；AutoSize 统一由布局应用内核
        // （PropertyApplier.SetBounds 分支）保证，此处不再创建期补丁（S3·单一权威）。
        ApplyControlBehavior(entity, control);

        // P1-6·原生控件属性规格统一（仅属性，不改绘制管线/不新增 owner-draw）。
        ApplyNativeControlSpec(control);

        // 静态数据应用（items/selectedIndex/checkedItems/columns/view/checked/dropDownStyle 创建期应用，
        // 经 ControlStaticDataApplier 类型驱动；与 ApplyControlBehavior 同构，单点应用，不做快照差异重复应用）。
        ApplyStaticData(entity, control);

        // M3·交互采集：物理控件事件 → ECS 事件链（命令 click 与 GUI 人手点击同链；幂等挂接）
        var capturePort = AppServiceProvider.Resolve<FrontEndDriven.ControlInteraction.EventBinding.InputCapturePort>();
        capturePort?.Subscribe(control, entity);
    }

    /// <summary>
    /// 行为属性应用：ControlBehaviorComponent（ControlFactory 从 ControlConfig 写入）→ 物理控件。
    /// AutoSize=false 使布局高度由 ECS 驱动（禁原生单行自动回缩）；Multiline/ReadOnly/ScrollBars 按配置生效。
    /// </summary>
    private void ApplyControlBehavior(Entity entity, Control control)
    {
        if (control is not TextBoxBase textBoxBase)
            return;

        // S3：AutoSize 统一由布局应用内核（PropertyApplier.SetBounds 分支）在应用前强制关闭——
        // 布局高度由 ECS 驱动，行为适配下沉到单一权威，此处不再创建期补丁。
        if (!_entityManager.TryGetComponent<ControlBehaviorComponent>(entity, out var behavior))
            return;

        if (behavior.Multiline)
        {
            textBoxBase.Multiline = true;

            if (textBoxBase is TextBox textBox && !string.IsNullOrWhiteSpace(behavior.ScrollBars))
                textBox.ScrollBars = ParseScrollBars(behavior.ScrollBars);
        }

        if (behavior.ReadOnly)
            textBoxBase.ReadOnly = true;
    }

    /// <summary>
    /// P1-6·原生控件属性规格统一：树/列表/页签/输入框按固定规格落属性，语义色仍由材质（PropertyProjector）驱动。
    /// 只改属性，不做 owner-draw；圆角/自绘树留给 P2。
    /// </summary>
    private static void ApplyNativeControlSpec(Control control)
    {
        switch (control)
        {
            case TreeView tree:
                tree.ShowLines = false;
                tree.ShowPlusMinus = true;
                tree.Indent = 14;
                tree.FullRowSelect = true;
                tree.HideSelection = false;
                break;
            case ListView list:
                list.FullRowSelect = true;
                list.GridLines = false;
                list.OwnerDraw = false;
                // 行高：SmallImageList(1×22) 抬高行距（仅未装配时补，避免覆盖调用方图标）。
                list.SmallImageList ??= new ImageList { ImageSize = new Size(1, 22) };
                break;
            case TabControl tabs:
                tabs.Appearance = TabAppearance.Normal;
                if (tabs.ItemSize.Height < 28)
                    tabs.ItemSize = new Size(tabs.ItemSize.Width, 28);
                tabs.Padding = new Point(12, 4);
                break;
            case TextBox textBox:
                // 输入框保留 1px 边框；间距由容器布局控制。
                textBox.BorderStyle = BorderStyle.FixedSingle;
                break;
        }
    }

    /// <summary>
    /// 静态数据应用：ControlStaticDataComponent（ControlFactory 从 ControlConfig 写入）→ 物理控件。
    /// 创建期单点应用（与 ApplyControlBehavior 同构），不做快照差异重复应用，避免双写。
    /// 覆盖但未登记应用器的类型 → 显式告警（声明即覆盖守卫：有静态数据却被丢弃，不再静默）。
    /// </summary>
    private void ApplyStaticData(Entity entity, Control control)
    {
        if (!_entityManager.TryGetComponent<ControlStaticDataComponent>(entity, out var data))
            return;

        var typeComp = _entityManager.GetComponent<ControlTypeComponent>(entity);
        var type = typeComp.Type;

        // 物理控件 Name 在创建期尚未由属性应用（PropertyApplier）设置 → 用实体侧 ControlInfoComponent 名，
        // 保证日志可定位到具体控件（多个同型控件不混淆）。
        string controlName = _entityManager.TryGetComponent<ControlInfoComponent>(entity, out var info)
            ? info.Name
            : control.Name;

        if (!ControlStaticDataApplier.HasApplier(type))
        {
            FrontEndDrivenLog.Log("ControlStaticData_dropped_no_applier",
                new { controlName, controlType = type });
            return;
        }

        ControlStaticDataApplier.Apply(type, control, data);

        FrontEndDrivenLog.Log("ControlStaticData_applied",
            new { controlName, controlType = type, itemCount = data.Items?.Count ?? 0 });
    }

    private static ScrollBars ParseScrollBars(string value)
    {
        return value.Trim().ToLowerInvariant() switch
        {
            "both" => ScrollBars.Both,
            "horizontal" => ScrollBars.Horizontal,
            "vertical" => ScrollBars.Vertical,
            _ => ScrollBars.None
        };
    }

    public void AddToParent(Entity childEntity, Entity parentEntity)
    {
        // 父子挂载唯一权威阶段 = WinFormApplier.ApplyRelations（Create 阶段仅尽力而为，不静默丢边）。
        // 此处任一控件解析失败只记录诊断日志，父链最终由 Apply 阶段建立；不做入队补挂（避免双父链）。
        var childControl = _controlPool.GetControl(childEntity);
        if (childControl == null)
        {
            FrontEndDrivenLog.Log("WinFormsOutputPort_Skip_ChildNotReady",
                new { childEntityId = childEntity.Id.ToString(), parentEntityId = parentEntity.Id.ToString(), note = "子控件未入池，父链由 WinFormApplier.ApplyRelations 建立" });
            return;
        }

        SplitterPanelHelper.ResolveSplitterParent(
            _entityManager, parentEntity,
            out var resolvedParent, out var targetPanel);
        parentEntity = resolvedParent;

        var parentControl = _controlPool.GetControl(parentEntity);
        if (parentControl == null)
        {
            FrontEndDrivenLog.Log("WinFormsOutputPort_Skip_ParentNotReady",
                new { childEntityId = childEntity.Id.ToString(), parentEntityId = parentEntity.Id.ToString(), note = "父控件未入池，父链由 WinFormApplier.ApplyRelations 建立" });
            return;
        }

        if (!SplitterPanelHelper.TryAddControl(_adapter, parentControl, targetPanel, childControl))
        {
            FrontEndDrivenLog.Log("WinFormsOutputPort_Skip_InvalidTargetPanel",
                new { childEntityId = childEntity.Id.ToString(), parentEntityId = parentEntity.Id.ToString(), targetPanel });
        }
    }

    public void RegisterMapping(Entity entity, string controlName, object control)
    {
        _controlPool.Register(entity, controlName, (Control)control);
    }


    public void SubscribeSplitterMoved(object control, Entity entity)
    {
        UnsubscribeSplitterMoved(control);

        var unsubscribe = _adapter.SubscribeSplitterMoved(control,
            (sender, e) => OnSplitterMoved(sender, e, entity));
        _splitterUnsubscribeActions[control] = unsubscribe;

        // P1·真实拖拽标记来源：SplitterMoving 仅由鼠标移动产生（键盘/程序化调整不触发）。
        if (control is SplitContainer splitContainer && !splitContainer.IsDisposed)
        {
            SplitterCancelEventHandler onMoving = (_, _) => _splitterDragActive.Add(control);
            splitContainer.SplitterMoving += onMoving;
            _splitterMovingHandlers[control] = onMoving;
        }
    }

    public void UnsubscribeSplitterMoved(object control)
    {
        if (_splitterUnsubscribeActions.TryGetValue(control, out var unsubscribe))
        {
            unsubscribe();
            _splitterUnsubscribeActions.Remove(control);
        }

        if (_splitterMovingHandlers.TryGetValue(control, out var onMoving)
            && control is SplitContainer splitContainer && !splitContainer.IsDisposed)
        {
            splitContainer.SplitterMoving -= onMoving;
        }

        _splitterMovingHandlers.Remove(control);
        _splitterDragActive.Remove(control);
    }

    public void UnsubscribeSplitterMoved(Entity entity)
    {
        var control = _controlPool.GetControl(entity);
        if (control != null)
            UnsubscribeSplitterMoved(control);
    }

    private void OnSplitterMoved(object? sender, EventArgs e, Entity entity)
    {
        if (sender == null || !entity.IsValid) return;

        // 投影期间（ApplySnapshot）抑制：不读回自投影产生的 SplitterDistance，避免「投影 → 事件 → 再投影」自循环。
        // 布局投影（LayoutProjector.ProjectScope）同样抑制：程序化 SetSplitterDistance 会再次触发本事件，
        // 若此时物理尺寸尚未收敛到 ECS，按 distance/物理宽 回写会把配置比例固化失真（启动后二次 Resize 即触发）。
        if (_suppressProjectionEvents
            || FrontEndDriven.ControlRender.Layout.LayoutProjector.IsProjectionInProgress)
            return;

        // P1·只在真实鼠标拖拽时落盘：SplitterMoved 在 MouseUp 触发（此时 MouseButtons 已为 None，
        // 不能用它判定），故以 SplitterMoving（仅鼠标移动触发）作为「真实拖拽」证据；
        // 键盘微调/程序化 SetSplitterDistance 不写用户态缓存。
        if (!_splitterDragActive.Remove(sender))
            return;

        try
        {
            if (!_entityManager.TryGetComponent<SplitterRatioComponent>(entity, out var ecsRatio))
                return;

            var (width, height) = _winFormsAdapter.GetSize(sender);
            var orientation = _adapter.GetOrientation(sender);
            int dimension = orientation == Orientation.Vertical ? width : height;
            if (dimension <= 0) return;

            double physicalRatio = SplitterMath.NormalizeRatio(
                (double)_adapter.GetSplitterDistance(sender) / dimension);

            // Phase 4·Splitter 真源闭环：物理拖拽比例回写 ECS（SplitterRatioComponent 为唯一真源），
            // 使后续布局重算（宿主 Resize 触发的 RecomputeAndProject / splitter 所属 scope 的 ForceReflow）使用新比例，
            // 不再用旧比例覆盖物理拖拽结果——这是对 M1「拖拽被回滚」缺陷的正确收敛（M1 靠放弃回灌规避，现以真源回灌 + scope 感知重算根治）。
            // 0.01 容差：比例未实质变化不写、不触发重排，兼作循环兜底（程序化 SetSplitterDistance 再次触发本事件的幂等短路）。
            if (Math.Abs(physicalRatio - ecsRatio.Ratio) > 0.01)
            {
                _entityManager.AddOrSetComponent(entity, new SplitterRatioComponent { Ratio = physicalRatio });

                FrontEndDrivenLog.Log("OnSplitterMoved_truth_update",
                    new { entityId = entity.Id.ToString(), ratio = physicalRatio });

                // R3·统一调度：splitter 拖拽经 LayoutSubsystem.RequestReflow 汇入 LayoutScheduler，
                // 与宿主 Resize 重排共用同一 latest-wins 调度、UI 线程单消费者串行（消除并发踩踏/重复投影）。
                if (_entityManager.TryGetComponent<ScopeComponent>(entity, out var scopeComp)
                    && !string.IsNullOrWhiteSpace(scopeComp.Scope))
                {
                    // 用户态落盘（唯一写点）：拖拽真源 → 缓存；配置面保持只读。
                    var controlName = _entityManager.TryGetComponent<ControlInfoComponent>(entity, out var info)
                        ? info.Name
                        : null;
                    if (!string.IsNullOrWhiteSpace(controlName))
                    {
                        AppServiceProvider.Resolve<IUiLayoutStateStore>()
                            ?.SetSplitterRatio(scopeComp.Scope, controlName!, physicalRatio);
                    }

                    AppServiceProvider.Resolve<FrontEndDriven.ControlRender.Layout.LayoutSubsystem>()
                        ?.RequestReflow(scopeComp.Scope);
                }
            }
        }
        catch (Exception ex)
        {
            FrontEndDrivenLog.Log("OnSplitterMoved_audit_failed",
                new { entityId = entity.Id.ToString(), error = ex.Message });
        }
    }


    private int SyncActualContainerSizes(string? scope = null)
    {
        // M1·真源单向化：本方法为只读一致性审计（不回写 ECS）。
        // ECS 布局为唯一真源；WinForms 实际尺寸仅与 ECS ContainerSizeComponent 比对，
        // 不一致即 ECS_MISMATCH 缺陷（S3：从 Debug 常态记录升 Warning 缺陷信号，计数计入 ApplyResult.MismatchCount）。
        var containerEntities = _entityManager.GetEntities<ContainerSizeComponent>();
        int mismatchCount = 0;

        foreach (var entity in containerEntities)
        {
            // A4：scope 参数落地——非空时只审计本作用域（含无 scope 的骨架容器），
            // 避免「渲染 Side 时把 MainLayout 的瞬态不一致算进本次结果」。
            if (!string.IsNullOrWhiteSpace(scope)
                && _entityManager.TryGetComponent<ScopeComponent>(entity, out var entityScope)
                && !string.IsNullOrEmpty(entityScope.Scope)
                && !string.Equals(entityScope.Scope, scope, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var control = _controlPool.GetControl(entity);
            if (control == null) continue;

            try
            {
                // R3：复用尺寸读取辅助（GetSize 组合入口）
                (int actualWidth, int actualHeight) = _winFormsAdapter.GetSize(control);

                if (actualWidth > 0 && actualHeight > 0)
                {
                    var current = _entityManager.GetComponent<ContainerSizeComponent>(entity);

                    var expectedWidth = current.Width;
                    var expectedHeight = current.Height;
                    if (_entityManager.TryGetComponent<HostBasisComponent>(entity, out var basis) && basis.IsValid)
                    {
                        // M1·布局基准意图化：root 实体以 HostBasisComponent 为布局基准（ContainerSizeComponent 仅配置初始值），
                        // 审计预期取 HostBasisComponent；子容器仍以 ContainerSizeComponent 为准。
                        expectedWidth = basis.Width;
                        expectedHeight = basis.Height;
                    }
                    else if (control is TabPage
                             && _entityManager.TryGetComponent<ParentEntityComponent>(entity, out var parentComp)
                             && parentComp.ParentEntity.IsValid
                             && _basisResolver.TryResolveChildArea(parentComp.ParentEntity, out _, out _, out var tabW, out var tabH))
                    {
                        // TabPage 为 TabControl 托管子容器：可达成显示区 = 父 TabControl 同步父区扣页签条+边框 inset，
                        // 由 ContainerBasisResolver 同步推导（父 ContainerSize 减 DisplayRectangle 偏移），
                        // 替代陈旧 ContainerSizeComponent——消除「TabPage 尺寸不一致」审计误报（与布局真源一致）。
                        expectedWidth = tabW;
                        expectedHeight = tabH;
                    }

                    if (Math.Abs(expectedWidth - actualWidth) > 2
                        || Math.Abs(expectedHeight - actualHeight) > 2)
                    {
                        // 重构前 Tab-managed 容器（TabPage）需要托管几何特殊预期；现在 TabPage 的
                        // ContainerSizeComponent 已是「同步父区扣 inset」的可达成值 = 物理显示区，审计直接匹配。
                        if (control is ComboBox comboBox && comboBox.DropDownStyle == ComboBoxStyle.DropDownList)
                        {
                            // S3·ComboBox 平台豁免：DropDownList 实际高度由字体约束（SetBounds 高度不生效），
                            // 属平台固有行为，记 Debug 豁免声明、不计缺陷。
                            FrontEndDrivenLog.Log("SyncActualContainerSizes_combo_exempted",
                                new
                                {
                                    entityId = entity.Id.ToString(),
                                    controlName = control?.Name,
                                    ecsWidth = expectedWidth,
                                    ecsHeight = expectedHeight,
                                    actualWidth,
                                    actualHeight
                                });
                            continue;
                        }

                        mismatchCount++;
                        FrontEndDrivenLog.Log("SyncActualContainerSizes_mismatch",
                            new
                            {
                                entityId = entity.Id.ToString(),
                                controlName = control?.Name,
                                controlType = control?.GetType().Name,
                                ecsWidth = expectedWidth,
                                ecsHeight = expectedHeight,
                                actualWidth,
                                actualHeight,
                                note = "ExternalConsistency: ECS 布局为唯一真源，WinForms 实际尺寸仅审计不回写"
                            });
                    }
                }
            }
            catch (Exception ex)
            {
                FrontEndDrivenLog.Log("SyncActualContainerSizes_failed",
                    new { entityId = entity.Id.ToString(), controlName = control?.Name, error = ex.Message });
            }
        }

        return mismatchCount;
    }

    internal WinFormsUIAdapter WinFormsAdapter => _winFormsAdapter;
}
