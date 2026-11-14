
#nullable enable

using System;
using System.Collections.Generic;
using System.Windows.Forms;
using ECS.Core;
using ECS.Bridge;
using FrameworkAbstractions.WinFormsAbstractions;
using FrontEndDriven.ControlLookup;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.ECS.Components;
using FrontEndDriven.Utils;
using Modules.ComponentData.Extensions;
using Modules.Threading;
using Plate.HtmlViewer;
using TConfig.Controls;
using UiBackend.Html;

namespace FrontEndDriven.ControlInteraction.State;

/// <summary>
/// ECS 状态访问器（M3·事件与命令收编 + P2·值语义契约接管）：命令 set/get 与 GUI 输入回灌统一读写 ECS 状态。
/// 真源方向：契约投影物理成功后才提交 ECS（ControlValueComponent 只承载「已投影成功」的值，投影失败不产生可读值）；
/// 读分离为两条语义——
///   <see cref="GetValue"/>（命令/脚本真源读，DOM 承载控件活文档优先 → ECS 优先 → 物理兜底）；
///   <see cref="GetLiveValue"/>（交互分发实时真值读，DOM 承载控件活文档优先 → 物理优先 → ECS 兜底）。
/// <para>DOM 承载控件（htmlviewer）单列一条：内容可经区域写回（region-*）直接落 DOM 而不回写 ECS 值，
/// 故「当前页面文本」以活文档 <c>textContent</c> 为真源（与 HTML 桥 get 同源）；活文档不可用时回落既有链并记诊断。</para>
/// 值语义经 <see cref="IControlService"/>（ControlValueBridge / ValueContractRegistry）——ListView 等选择型控件的
/// "匹配选中 + 回读 Tag 规范值"由契约承载，不再散落控件类型特判（原 ListView 专用分支已删除）。
/// </summary>
public sealed class EcsStateAccessor : IEcsStateAccessor
{
    // P1·封送超时诊断单源：把 Plate 侧封送器的超时事件接入 FrontEndDriven 日志（未装配时封送器仍抛异常，不静默）。
    static EcsStateAccessor()
    {
        UiThreadMarshaler.Diagnostics ??= (key, data) => FrontEndDrivenLog.Log(key, data);
    }

    private readonly EntityManager _entityManager;
    private readonly ControlPool _controlPool;
    private readonly IControlService _valueService;
    private readonly EntityQueryService _entityQuery;

    /// <summary>覆盖写代次账（P1 合并判据的唯一载体）：目标 → 最新代次；最后一笔完成即回收条目，无长期留存。</summary>
    private readonly Dictionary<string, long> _writeVersions = new(StringComparer.Ordinal);
    private readonly object _writeVersionGate = new();

    /// <summary>投影回声标记（UI 线程内）：本次投影自身触发的物理值变更信号不得另起一次写（ECS 由本次投影结果提交）。</summary>
    [ThreadStatic] private static string? t_projectionTarget;

    /// <summary>写入结果（内部判据形态）：成功仅一种，未投影/放弃/失败分列——不得压平为 bool false。</summary>
    private enum WriteOutcome { Landed, Skipped, Abandoned, Failed }

    /// <summary>
    /// 读取用途（E09）：把原本的布尔旗标 <c>ecsFirst</c> 升级为显式契约，权威归属在此声明。
    /// <para><see cref="Committed"/> = 权威读：ECS 已提交状态优先，服务命令 / 脚本 / 断言 / 追加写的基值之外的一切跨拍读。</para>
    /// <para><see cref="Live"/> = 事件瞬间读：物理控件当前值优先，只服务用户触发事件的分发参数（如下拉框已选但 ECS 未回灌）。</para>
    /// 两者可合法分歧（一个是声明真源、一个是物理事实），正因为如此，用途必须由调用方显式选择，不能靠读方法名猜。
    /// </summary>
    private enum ValueReadPurpose { Committed, Live }

    public EcsStateAccessor(
        EntityManager entityManager,
        ControlPool controlPool,
        IControlService valueService,
        EntityQueryService entityQuery)
    {
        _entityManager = entityManager ?? throw new ArgumentNullException(nameof(entityManager));
        _controlPool = controlPool ?? throw new ArgumentNullException(nameof(controlPool));
        _valueService = valueService ?? throw new ArgumentNullException(nameof(valueService));
        _entityQuery = entityQuery ?? throw new ArgumentNullException(nameof(entityQuery));
    }

    /// <summary>
    /// 控件值**权威读**（E09 声明的唯一权威出口）：ECS 状态（ControlValueComponent）→ 物理契约读 → ControlInfo 兜底。
    /// 命令 / 脚本 / 断言 / 结果契约一律用本方法；<see cref="GetLiveValue"/> 只服务事件触发瞬间，不得作为判定依据。
    /// </summary>
    public string? GetValue(string controlName)
    {
        if (string.IsNullOrWhiteSpace(controlName)) return null;

        var entity = FindEntityByName(controlName);
        if (!entity.IsValid) return null;

        // 真源优先：ECS 状态（ControlValueComponent）→ 物理契约读 → ControlInfo 兜底
        return ReadValue(entity, ValueReadPurpose.Committed);
    }

    /// <summary>
    /// 交互实时值读（事件分发参数真值读）：DOM 承载控件（htmlviewer）取活文档文本 → 物理控件当前真值（值语义契约）
    /// → ECS 状态 → ControlInfoComponent.Text。
    /// 与 <see cref="GetValue"/>（ECS 真源优先、权威读）语义互补：本方法服务用户触发事件时的"当前 UI 状态"，
    /// 避免空值/过期 ECS 状态遮蔽物理选择（如下拉框已选但 ECS 未回灌/为空的场景）。
    /// 不是权威读：不得用于断言/命令结果/跨拍判定。
    /// </summary>
    public string? GetLiveValue(string controlName)
    {
        if (string.IsNullOrWhiteSpace(controlName)) return null;

        var entity = FindEntityByName(controlName);
        if (!entity.IsValid) return null;

        // 物理真值优先：物理契约读 → ECS 状态兜底 → ControlInfo 兜底
        return ReadValue(entity, ValueReadPurpose.Live);
    }

    /// <summary>
    /// DOM 承载控件（<see cref="HtmlViewer"/>）的活文档文本读：唯一判据 = 控件类型，值取 <c>document.body.textContent</c>。
    /// 不可用（UI 线程同步门面拒绝 / 句柄未建 / WebView2 未就绪）⇒ null + 结构化诊断，由既有读链兜底（不静默吞）。
    /// </summary>
    private string? TryReadDocumentText(Entity entity)
    {
        try
        {
            if (_controlPool.GetControl(entity) is not HtmlViewer viewer) return null;
            if (viewer.TryGetDocumentText(out var text)) return text;

            FrontEndDrivenLog.Log("EcsStateAccessor_LiveText_unavailable",
                new { controlName = _controlPool.GetControlName(entity) });
            return null;
        }
        catch (Exception ex)
        {
            FrontEndDrivenLog.Log("EcsStateAccessor_LiveText_failed",
                new { controlName = _controlPool.GetControlName(entity), error = ex.Message });
            return null;
        }
    }

    /// <summary>
    /// 公共读链（GetValue/GetLiveValue 近复制收敛）：DOM 承载控件活文档前置 → 三段式回退（ECS 状态 / 物理契约读 / ControlInfo.Text），
    /// 由 <paramref name="purpose"/> 决定优先级顺序：
    /// Committed（权威读，GetValue）ECS 优先；Live（事件瞬间读，GetLiveValue）物理优先。
    /// 尾部均为 ControlInfo.Text 兜底。兜底/异常处理单点维护，消除两条链各自复制。
    /// </summary>
    private string? ReadValue(Entity entity, ValueReadPurpose purpose)
    {
        var ecsFirst = purpose == ValueReadPurpose.Committed;

        // DOM 承载控件（htmlviewer）：页面内容由区域写回（region-*）直接落 DOM，ECS 值只是「最近一次整页写」的快照；
        // 读数以活文档 textContent 为权威（与 HTML 桥 get 同源），否则 get/assert 会读到挂载期陈旧值（假红/假绿）。
        if (TryReadDocumentText(entity) is { } liveDocumentText) return liveDocumentText;

        // P2·契约读：物理控件经值语义契约（默认语义）读取（如 ListView 选中项 Tag??Text）
        string? ReadPhysical()
        {
            try
            {
                var control = _controlPool.GetControl(entity);
                if (control != null)
                {
                    var value = _valueService.GetValue(control);
                    if (value != null)
                        return value.ToString();
                }
            }
            catch (Exception ex)
            {
                FrontEndDrivenLog.Log(ecsFirst
                        ? "EcsStateAccessor_GetValue_contract_failed"
                        : "EcsStateAccessor_GetLiveValue_contract_failed",
                    new { controlName = _controlPool.GetControlName(entity), error = ex.Message });
            }
            return null;
        }

        string? ReadEcs()
            => _entityManager.TryGetComponent<ControlValueComponent>(entity, out var valueComp)
                && valueComp.Value != null
                ? valueComp.Value
                : null;

        if (ecsFirst)
        {
            if (ReadEcs() is { } ecsValue) return ecsValue;
            if (ReadPhysical() is { } physicalValue) return physicalValue;
        }
        else
        {
            if (ReadPhysical() is { } physicalValue) return physicalValue;
            if (ReadEcs() is { } ecsValue) return ecsValue;
        }

        if (_entityManager.TryGetComponent<ControlInfoComponent>(entity, out var info))
            return info.Text;

        return null;
    }

    /// <summary>
    /// 追加写（outputMode=append 输出语义，终端/日志型目标专用）：
    /// 读取目标控件当前显示值（物理优先，见 <see cref="GetLiveValue"/>）→ 追加一行 → 复用 <see cref="SetValue"/>
    /// 投影并按落地结果提交 ECS。基值取物理真值，避免覆盖经非 ECS 路径直写的内容（如命令回显）。
    /// 空文本按空行追加（保持「每次运行一行」的节奏，不静默丢弃）。
    /// </summary>
    public bool AppendValue(string controlName, string? value)
    {
        if (string.IsNullOrWhiteSpace(controlName)) return false;

        var line = value ?? string.Empty;
        var current = GetLiveValue(controlName);

        string next;
        if (string.IsNullOrEmpty(current))
            next = line;
        else if (current.EndsWith(Environment.NewLine, StringComparison.Ordinal)
                 || current.EndsWith("\n", StringComparison.Ordinal))
            next = current + line;
        else
            next = current + Environment.NewLine + line;

        var written = SetValue(controlName, next);
        FrontEndDrivenLog.Log("EcsStateAccessor_AppendValue",
            new { controlName, appendedLength = line.Length, totalLength = next.Length, written });
        if (written) FollowTail(controlName);
        return written;
    }

    /// <summary>
    /// 终端跟随：写后把插入点移到文本末尾并滚动至光标——追加输出像控制台一样始终显示最新一行。
    /// 仅对多行文本框（<see cref="TextBoxBase"/>）生效；其它控件类型直接跳过（无滚动语义）。
    /// </summary>
    private void FollowTail(string controlName)
    {
        var entity = FindEntityByName(controlName);
        if (!entity.IsValid) return;

        var control = _controlPool.GetControl(entity);
        if (control is not TextBoxBase textBox) return;

        // 纯视觉跟随：放弃/失败不构成写入事实，不需要账目（值落地与否已由 SetValue 的投影结果承载）。
        UiThreadHelper.DispatchIfNeeded(control, () =>
        {
            textBox.SelectionStart = textBox.TextLength;
            textBox.ScrollToCaret();
        }, UiThreadHelper.WriteBackMarshalBound);
    }

    public bool SetValue(string controlName, string? value)
    {
        if (string.IsNullOrWhiteSpace(controlName)) return false;

        // 投影回声：本次投影自身触发的物理值变更信号（同一 UI 线程内、同一目标）不得另起一次写——ECS 由本次投影结果提交。
        if (t_projectionTarget is { } projectingTarget
            && string.Equals(projectingTarget, controlName, StringComparison.Ordinal))
            return true;

        // P1·回写合并（唯一判据=代次账）：同一目标的覆盖式文本写只保留最后一次。
        // 启动推进中（Engine_Start → 状态框连续推进）多个写回会并发在途，故被更新值超越的旧值不投影，
        // 直接按「已合并」返回（最终值由更新代次负责落地）。
        var version = BeginWrite(controlName);
        if (CurrentVersion(controlName) != version)
        {
            FrontEndDrivenLog.Log("EcsStateAccessor_SetValue_coalesced",
                new
                {
                    controlName,
                    droppedValue = TruncatePreview(value),
                    version,
                    latestVersion = CurrentVersion(controlName)
                });
            return true;
        }

        WriteOutcome outcome;
        try
        {
            outcome = SetValueCore(controlName, value, version);
        }
        catch
        {
            DrainWrite(controlName, version);
            throw;
        }

        // 期间出现更新值 ⇒ 最终值由更新代次负责落地，本代次不构成失败（避免把「被合并」误判成写回失败）。
        return outcome == WriteOutcome.Landed || !DrainWrite(controlName, version);
    }

    private long BeginWrite(string controlName)
    {
        lock (_writeVersionGate)
        {
            var version = _writeVersions.TryGetValue(controlName, out var latest) ? latest + 1 : 1;
            _writeVersions[controlName] = version;
            return version;
        }
    }

    private long CurrentVersion(string controlName)
    {
        lock (_writeVersionGate)
            return _writeVersions.TryGetValue(controlName, out var latest) ? latest : 0;
    }

    /// <summary>本代次完成：最后一笔完成即回收账目（drain）；返回本代次是否为最后一笔。</summary>
    private bool DrainWrite(string controlName, long version)
    {
        lock (_writeVersionGate)
        {
            if (_writeVersions.TryGetValue(controlName, out var latest) && latest != version) return false;
            _writeVersions.Remove(controlName);
            return true;
        }
    }

    private WriteOutcome SetValueCore(string controlName, string? value, long version)
    {
        var entity = FindEntityByName(controlName);
        if (!entity.IsValid) return WriteOutcome.Skipped;

        bool controlFound = false;
        string? physicalAfter = null;
        string? canonical = null;
        var committed = false;

        try
        {
            var control = _controlPool.GetControl(entity);
            if (control == null)
            {
                // E-1/E-2：投影未发生 ⇒ 不提交 ECS（不产生可读幽灵值）、不发布值变更（await 不得据此放行）。
                FrontEndDrivenLog.Log("EcsStateAccessor_SetValue_no_control",
                    new { controlName, value, entityId = entity.Id.ToString(), errorKind = "skipped-no-control" });
                LogProjection(controlName, entity, value, controlFound: false, physicalAfter: "(no control)", projection: "skipped", error: null);
                return WriteOutcome.Skipped;
            }
            controlFound = true;

            // D5 收敛：单一服务入口——契约写（默认语义）+ 契约未覆盖类型经物理内核（IControlService 内部兜底）。
            // 跨线程安全：命令/脚本在后台线程执行，物理控件写与写后回读须封送到 UI 线程，
            // 否则 ECS 投影遇 TreeView/ListView 等原生控件抛「正在从错误的线程调用」跨线程异常（StateSnapshot 确定性约束）。
            var bound = UiThreadHelper.WriteBackMarshalBound;
            var marshal = UiThreadHelper.DispatchIfNeeded(control, () =>
            {
                var previousTarget = t_projectionTarget;
                t_projectionTarget = controlName;
                try
                {
                    canonical = _valueService.SetValue(control, value);
                    physicalAfter = TryReadPhysicalText(control);

                    // E-1：投影成功且本代次仍是最新 ⇒ 同一临界区内提交 ECS（提交 = 已投影成功，唯一个 ECS 写点）。
                    if (CurrentVersion(controlName) != version) return;
                    _entityManager.AddOrSetComponent(entity, new ControlValueComponent { Value = canonical ?? value });
                    committed = true;
                }
                finally
                {
                    t_projectionTarget = previousTarget;
                }
            }, bound);

            if (!marshal.IsSuccess)
            {
                // E-6/D-2：直接消费统一等待结果——「放弃」（被等方可能仍在执行）与「失败」不再压成同一判据；
                // 预算/耗时取本次实际生效的 bound 与结果体（与封送同一来源），不再旁取 Plate 侧常量。
                var kind = marshal.Outcome switch
                {
                    TimeoutOutcome.Abandoned => "marshal-abandoned",
                    TimeoutOutcome.Cancelled => "marshal-cancelled",
                    _ => "projection-failed"
                };
                FrontEndDrivenLog.Log("EcsStateAccessor_SetValue_projection_failed",
                    new
                    {
                        controlName,
                        entityId = entity.Id.ToString(),
                        error = marshal.Error?.Message ?? marshal.Outcome.ToString(),
                        errorKind = kind,
                        uiMarshalBound = bound.Label,
                        uiMarshalBudgetMs = bound.IsBounded ? bound.GiveUpAfterMs : (int?)null,
                        uiMarshalElapsedMs = (int)Math.Min(int.MaxValue, (long)marshal.Elapsed.TotalMilliseconds),
                        note = marshal.Outcome == TimeoutOutcome.Abandoned
                            ? "放弃等待：委托仍在 UI 队列，值可能稍后落地；本次不提交 ECS、不发布值变更"
                            : null
                    });
                LogProjection(controlName, entity, value, controlFound, physicalAfter: "(not landed)",
                    projection: marshal.Outcome == TimeoutOutcome.Abandoned ? "abandoned" : "failed",
                    error: marshal.Error?.Message);
                return marshal.Outcome == TimeoutOutcome.Abandoned ? WriteOutcome.Abandoned : WriteOutcome.Failed;
            }
        }
        catch (Exception ex)
        {
            FrontEndDrivenLog.Log("EcsStateAccessor_SetValue_projection_failed",
                new
                {
                    controlName,
                    entityId = entity.Id.ToString(),
                    error = ex.Message,
                    errorKind = "projection-failed",
                    uiMarshalBound = (string?)null,
                    uiMarshalBudgetMs = (int?)null,
                    uiMarshalElapsedMs = (int?)null,
                    note = (string?)null
                });
            LogProjection(controlName, entity, value, controlFound, physicalAfter: "(exception)", projection: "failed", error: ex.Message);
            return WriteOutcome.Failed;
        }

        // 投影期间被更新代次超越 ⇒ 物理已落地但本代次不提交/不发布（ECS 与发布由该代次负责）。
        if (!committed) return WriteOutcome.Landed;

        if (canonical != null && !string.Equals(canonical, value, StringComparison.Ordinal))
        {
            FrontEndDrivenLog.Log("EcsStateAccessor_SetValue_canonical",
                new { controlName, value, canonical });
        }

        FrontEndDrivenLog.Log("EcsStateAccessor_SetValue",
            new { controlName, value, entityId = entity.Id.ToString() });

        // 输出联动诊断（Info）：物理投影是否真正写入可见控件、写后物理值——定位「ECS 已写但界面不刷新」断点。
        LogProjection(controlName, entity, value, controlFound, physicalAfter, projection: "written", error: null);

        // E-2：发布只发生在落地后（await 的完成判据与物理投影是同一事实）。
        PublishValueChange(controlName, canonical ?? value);

        return WriteOutcome.Landed;
    }

    /// <summary>输出联动诊断日志（见 fde_log_messages.json，Debug）：报告物理投影结果与写后物理真值。
    /// value/physicalAfter 超长（如 htmlviewer 整页 HTML）截断为摘要 + 长度计数，避免几 KB 内容刷屏。</summary>
    private void LogProjection(string controlName, Entity entity, string? value, bool controlFound, string? physicalAfter, string projection, string? error)
    {
        FrontEndDrivenLog.Log("EcsStateAccessor_SetValue_projection",
            new
            {
                controlName,
                entityId = entity.Id.ToString(),
                value = TruncatePreview(value),
                controlFound,
                physicalAfter = TruncatePreview(physicalAfter),
                projection,
                error
            });
    }

    /// <summary>超长文本截断为预览（前 200 字符 + 长度计数）；空/短文本原样。</summary>
    private static string? TruncatePreview(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= 200) return text;
        return text[..200] + $"…(len={text.Length})";
    }

    /// <summary>反射读物理控件当前 Text（写后回读），用于确认投影是否落到可见控件。</summary>
    private static string? TryReadPhysicalText(object control)
    {
        try
        {
            return control.GetType().GetProperty("Text")?.GetValue(control)?.ToString();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 发布桥：仅当物理投影已落地（并已提交 ECS）后发布到响应式 ComponentDataStore（键 control:{name}），
    /// 供 await 等响应式消费者订阅（事件驱动等待，非轮询）。未投影/放弃/失败一律不发布。
    /// </summary>
    private void PublishValueChange(string controlName, string? value)
    {
        try
        {
            _entityManager.GetComponentDataStore().Set($"control.{controlName}", value);
        }
        catch (Exception ex)
        {
            FrontEndDrivenLog.Log("EcsStateAccessor_PublishValueChange_failed",
                new { controlName, error = ex.Message });
        }
    }

    private Entity FindEntityByName(string controlName)
        => EntityLookup.FindByName(_entityQuery, controlName);
}

