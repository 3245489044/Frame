
#nullable enable

using System.Runtime.ExceptionServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using FrontEndDriven.Finder;
using FrontEndDriven.Shared.Utils;
using Modules.Threading;
using UiBackend.Html;

namespace FrontEndDriven.Utils
{
    [SupportedOSPlatform("windows")]
    public static class UiThreadHelper
    {
        /// <summary>
        /// 写回/值投影链的封送放弃上界（毫秒）：唯一来源 = <see cref="UiThreadMarshaler.MarshalGiveUpMs"/>。
        /// <para>取值依据见该常量：实测 UI 线程最长**合法**阻塞 8141ms，取 10s 使合法长阻塞仍能完成；
        /// 实测卡死窗口是 70s 无界等待，10s 把"永不返回"压成可归因的放弃。</para>
        /// </summary>
        public static int WriteBackMarshalGiveUpMs => UiThreadMarshaler.MarshalGiveUpMs;

        /// <summary>写回/值投影链统一使用的封送上界（数值与节拍唯一来源 = <see cref="UiThreadMarshaler"/> 的公开常量）。</summary>
        public static WaitBound WriteBackMarshalBound
            => WaitBound.Bounded("ui.writeback.marshal", WriteBackMarshalGiveUpMs, UiThreadMarshaler.MarshalWarnAfterMs);

        /// <summary>
        /// UI 线程单次**合法**阻塞上界（毫秒）：2026-11-11 启动日志 <c>UiStallProbe_stall</c> 八次样本的单次峰值
        /// （370/1041/1675/2969/3661/3950/8141/8340）。超过它按「不合法（卡死）」处理，而不是继续等。
        /// <para>只此一处定义；结构写入上界与「从未尝试」判据各自按自己的语义组合它，不互相借用整值。</para>
        /// </summary>
        public const int MaxLegitUiStallMs = 8_340;

        /// <summary>
        /// 结构写入（<c>Controls.Add</c> / <c>TabPages.Add</c>）的封送放弃上界（毫秒）。
        /// <para>可复算：<c>CeilToSecond(2 × MaxLegitUiStallMs + 2 × CaptureMarshalTimeoutMs)</c>
        /// = CeilToSecond(2×8340 + 2×500) = <b>18000</b>（8141/8340 见 <see cref="MaxLegitUiStallMs"/>）。</para>
        /// <para>① 8340ms = 2026-11-11 启动日志 <c>UiStallProbe_stall</c> 8 次样本的单次峰值
        /// （370/1041/1675/2969/3661/3950/8141/8340）；② 队列窗口取 2 段：同步封送在最大阻塞期间入队，
        /// 须等当前段结束，最坏合法情形是「到达时一段最大阻塞在跑 + 队首还有一段」；
        /// ③ 执行段取 2×500ms：<c>SurfaceRefreshHost.CaptureMarshalTimeoutMs</c> 是既有「UI 线程遍历整窗控件树」的上界，
        /// 结构写入 = 挂载 + 布局 + 失效，量纲同族且多一步布局。</para>
        /// <para>为什么不复用写回 10s：放弃结构写入 ≠ 没执行（BeginInvoke 已入队，委托可能稍后执行并挂载），
        /// 调用方拿到「失败」时控件树仍可能被改；故结构写入必须是最后放弃的入口，上界严格大于写回上界。</para>
        /// </summary>
        public const int StructureWriteMarshalGiveUpMs = 18_000;

        /// <summary>结构写入链统一使用的封送上界。</summary>
        public static WaitBound StructureWriteMarshalBound
            => WaitBound.Bounded("ui.structure.marshal", StructureWriteMarshalGiveUpMs, UiThreadMarshaler.MarshalWarnAfterMs);

        /// <summary>
        /// 结构写入封送（<c>Controls.Add</c>/<c>TabPages.Add</c> 的唯一入口）：返回放弃/失败形态供调用方显式分支。
        /// <para><see cref="TimeoutOutcome.Abandoned"/> ⇒ 不得把该子树视为已挂载：委托可能仍在 UI 队列并稍后执行（迟到挂载），
        /// 调用方必须停止在其下继续写入，并落一条可归因失败事实。</para>
        /// </summary>
        public static TimeoutResult<bool> DispatchStructureWrite(Control control, Action action)
        {
            if (action == null) throw new ArgumentNullException(nameof(action));
            return UiDispatcherCore.DispatchIfNeeded(control, action, StructureWriteMarshalBound);
        }

        /// <summary>在 UI 线程同步执行并返回结果（任一线程，上界 = <see cref="WriteBackMarshalBound"/>）。</summary>
        public static T ExecuteOnUiThread<T>(Control control, Func<T> func)
        {
            return DispatchIfNeeded(control, func);
        }

        public static TResult DispatchIfNeeded<TResult>(object target, Func<TResult> func)
        {
            if (func == null)
                throw new ArgumentNullException(nameof(func));

            // 有界（写回上界）：放弃 ⇒ 抛 TimeoutException，不再无限期挂住调用线程。
            return Unwrap(UiDispatcherCore.DispatchIfNeeded(target as Control, func, WriteBackMarshalBound));
        }

        /// <summary>带上界的同步封送：放弃 = <see cref="TimeoutOutcome.Abandoned"/>（不抛，调用方须显式处理）。</summary>
        public static TimeoutResult<TResult> DispatchIfNeeded<TResult>(
            object target, Func<TResult> func, WaitBound bound, CancellationToken cancellationToken = default)
        {
            if (func == null)
                throw new ArgumentNullException(nameof(func));

            return UiDispatcherCore.DispatchIfNeeded(target as Control, func, bound, cancellationToken);
        }

        /// <summary>带上界的同步封送（无返回值）。</summary>
        public static TimeoutResult<bool> DispatchIfNeeded(
            object target, Action action, WaitBound bound, CancellationToken cancellationToken = default)
        {
            if (action == null)
                throw new ArgumentNullException(nameof(action));

            return UiDispatcherCore.DispatchIfNeeded(target as Control, action, bound, cancellationToken);
        }

        /// <summary>
        /// 异步在 UI 线程执行并返回结果（源兼容重载，全仓内部读点 = 0）：实现改走同一有界执行体，
        /// 不再是「无限 await」——上界 = <see cref="UiDispatcherCore.DefaultMarshalBound"/>，放弃 ⇒ <see cref="TimeoutException"/>。
        /// </summary>
        public static Task<TResult> DispatchIfNeededAsync<TResult>(object target, Func<TResult> func)
        {
            if (func == null)
                throw new ArgumentNullException(nameof(func));

            return UiDispatcherCore.DispatchIfNeededAsync(target as Control, func);
        }

        /// <summary>
        /// E5 修复：与 <see cref="DispatchIfNeeded{TResult}"/> 统一为同步语义（BeginInvoke + TCS），
        /// 消除「同名操作一个阻塞一个 fire-and-forget」的分裂（原 void 版无超时、UI 线程异常被吞）。
        /// <para>上界 = <see cref="WriteBackMarshalBound"/>；放弃 ⇒ 抛 <see cref="TimeoutException"/>（不再无界等待）。</para>
        /// </summary>
        public static void DispatchIfNeeded(object target, Action action)
        {
            if (action == null)
                throw new ArgumentNullException(nameof(action));

            Unwrap(UiDispatcherCore.DispatchIfNeeded(target as Control, action, WriteBackMarshalBound));
        }

        /// <summary>非 Completed ⇒ 按原异常形态回抛（放弃带 <see cref="TimeoutException"/>，禁把放弃静默当成功）。</summary>
        private static TResult Unwrap<TResult>(in TimeoutResult<TResult> result)
        {
            if (result.Outcome == TimeoutOutcome.Completed) return result.Value!;
            ExceptionDispatchInfo.Capture(
                result.Error ?? new TimeoutException($"[ui.dispatch] {result.Outcome}")).Throw();
            return default!;
        }

        public static Form? GetTargetForm()
        {
            Form? fallback = null;
            ControlFinder.ForEachOpenFormSafe(form =>
            {
                if (form.Visible)
                {
                    fallback = form;
                    return true;
                }
                if (fallback == null)
                    fallback = form;
                return false;
            });
            return fallback;
        }
    }
}
