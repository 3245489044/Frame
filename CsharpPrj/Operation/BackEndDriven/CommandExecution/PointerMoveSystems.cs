#nullable enable

using System.Windows.Forms;
using ECS.Core;
using FrameworkAbstractions.ComponentRegistry;
using FrameworkAbstractions.Input;
using FrameworkAbstractions.WinFormsAbstractions;
using BackEndDriven.Diagnostics;
using CommandFramework.Execution;
using CommandFramework.Execution.Commands;
using MathematicalAlgorithms.Surface;

namespace BackEndDriven.CommandExecution;

/// <summary>
/// pointer-move 命令（脚本能力缺口补齐）：把指针**注入真实输入入口**，驱动与用户移动鼠标同一条链路
/// （<c>WinFormsPointerSource.PreFilterMessage</c> → <c>ApplyPointer</c> → Sample → 按键分支 → NotifyChanged
/// → 16ms 合并 → PublishPointer → Compose → 落笔）。
/// <para>为什么不是"测试后门"：hover 本来就是 UI 测试的必备能力；注入只改变"谁产生坐标"，
/// 不改变注入后的任何后续分支（实现承诺：注入与真实鼠标共用 <c>ApplyPointer</c>）。</para>
/// <para>语法：<c>pointer-move &lt;controlName&gt; [value="x=&lt;dip&gt; y=&lt;dip&gt; settle=&lt;ms&gt;"]</c>。
/// <c>x/y</c> 为**相对目标控件客户区**的 DIP（96 基准）；缺省 = 控件客户区中心。</para>
/// <para>坐标系：脚本/DIP → 物理像素（<c>*dpi/96</c>）→ 控件客户区 → 窗口客户区，与 <c>Sample</c> 的归一化互逆。</para>
/// </summary>
public class PointerMoveSystem : CommandSystemBase
{
    private readonly IControlFinder? _controlFinder;
    private readonly ISurfacePointerInjector? _injector;

    /// <summary>缺省等待预算（ms）：覆盖 16ms 合并窗口 + 一帧 Compose 的观测上界（约 51–66ms）并留余量。</summary>
    private const int DefaultSettleMs = 200;

    public PointerMoveSystem(EntityManager entityManager)
        : base(entityManager, "pointer-move", "mousemove")
    {
        _controlFinder = AppServiceProvider.Resolve<IControlFinder>();
        _injector = AppServiceProvider.Resolve<ISurfacePointerInjector>();
    }

    public override void Execute(Entity entity, CommandMetaComponent meta)
    {
        var target = meta.Target;
        if (string.IsNullOrWhiteSpace(target))
        {
            SetFailure(entity, $"{meta.Action}: 缺少目标控件名");
            return;
        }

        if (_controlFinder is null)
        {
            SetFailure(entity, $"{meta.Action}: IControlFinder 未注册（控件寻址不可用）");
            return;
        }

        if (_injector is null || !_injector.IsAvailable)
        {
            SetFailure(entity, $"{meta.Action}: ISurfacePointerInjector 未注册/未挂载（{(_injector is null ? "not-registered" : "not-attached")}）");
            return;
        }

        var control = _controlFinder.FindByName<Control>(target);
        if (control is null)
        {
            SetFailure(entity, $"{meta.Action}: 未找到控件 '{target}'");
            return;
        }

        var form = control.FindForm();
        if (form is null)
        {
            SetFailure(entity, $"{meta.Action}: 控件 '{target}' 未挂进窗体（无法注入窗口客户区坐标）");
            return;
        }

        try
        {
            // DPI 归一口径唯一 = UiScale（≤0 ⇒ 96）。
            var ui = UiScale.FromDpi(form.DeviceDpi);
            var clientSize = control.ClientSize;
            var dipWidth = ui.PxToDip(clientSize.Width);
            var dipHeight = ui.PxToDip(clientSize.Height);

            // 缺省 = 控件客户区中心；显式 x/y 为相对控件客户区的 DIP。
            var dipX = CommandParameters.Contains(meta.Parameters, "x")
                ? CommandParameters.GetInt(meta.Parameters, "x", 0)
                : (int)Math.Round(dipWidth / 2);
            var dipY = CommandParameters.Contains(meta.Parameters, "y")
                ? CommandParameters.GetInt(meta.Parameters, "y", 0)
                : (int)Math.Round(dipHeight / 2);
            var settle = CommandParameters.GetInt(meta.Parameters, "settle", DefaultSettleMs);
            var output = CommandParameters.GetString(meta.Parameters, "output");

            // DIP（控件客户区）→ 物理像素（控件客户区）→ 屏幕 → 窗口客户区物理像素。
            var physicalX = ui.DipToPxRound(dipX);
            var physicalY = ui.DipToPxRound(dipY);
            var screen = control.PointToScreen(new System.Drawing.Point(physicalX, physicalY));
            var windowClient = form.PointToClient(screen);

            if (!_injector.TryMoveTo(windowClient.X, windowClient.Y, settle, out var evidence))
            {
                SetFailure(entity, $"{meta.Action} '{target}' 注入失败: {evidence}");
                return;
            }

            var result = $"control={target} dip={dipX},{dipY} screen={screen.X},{screen.Y} window={windowClient.X},{windowClient.Y} {evidence}";
            BackEndLog.Log("Command_PointerMove", new { target, dipX, dipY, window = $"{windowClient.X},{windowClient.Y}", evidence });

            if (!string.IsNullOrWhiteSpace(output))
            {
                var stateAccessor = AppServiceProvider.Resolve<IEcsStateAccessor>();
                if (stateAccessor is not null) OutputTargetWriter.Write(stateAccessor, output, result);
            }

            SetSuccess(entity, result);
        }
        catch (Exception ex)
        {
            SetFailure(entity, $"{meta.Action} '{target}' 失败: {ex.Message}");
        }
    }
}
