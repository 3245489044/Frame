
namespace WorkFlowMethod.Adapters;

public class WinFormsThreadDispatcher
{
    public static readonly WinFormsThreadDispatcher Default = new();

    private readonly bool _enabled;

    private readonly AsyncLocal<bool> _isDispatching = new();

    public WinFormsThreadDispatcher(bool enabled = true)
    {
        _enabled = enabled;
    }

    public bool IsInvokeRequired(object control)
    {
        if (!_enabled || control == null)
            return false;

        try
        {
            var invokeRequiredProp = control.GetType().GetProperty("InvokeRequired");
            return invokeRequiredProp != null && (bool)(invokeRequiredProp.GetValue(control) ?? false);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 尝试把动作投递到 UI 线程。
    /// 失败语义：返回 false 且**不在当前线程执行动作**（E-10：旧实现会降级为当前线程执行，
    /// 等于在错误的线程上改控件，故障被推迟到更难定位的地方）。
    /// </summary>
    public bool TryBeginInvoke(object control, Action action)
    {
        if (control == null || action == null)
            return false;

        if (!IsInvokeRequired(control))
            return false;

        if (_isDispatching.Value)
            return true;

        try
        {
            var beginInvokeMethod = control.GetType().GetMethod("BeginInvoke", new[] { typeof(Delegate) });
            if (beginInvokeMethod == null)
            {
                WorkFlowMethod.Diagnostics.WorkFlowMethodLog.Error(
                    "WinFormsThreadDispatcher",
                    $"目标控件 {control.GetType().FullName} 没有 BeginInvoke(Delegate)，无法跨线程投递，动作未执行");
                return false;
            }

            _isDispatching.Value = true;
            try
            {
                beginInvokeMethod.Invoke(control, new object[]
                {
                    new Action(() =>
                    {
                        _isDispatching.Value = false;
                        action();
                    })
                });
            }
            catch (Exception ex)
            {
                _isDispatching.Value = false;
                throw new InvalidOperationException(
                    $"跨线程投递 BeginInvoke 失败（控件 {control.GetType().FullName}），动作未执行", ex);
            }
            return true;
        }
        catch (Exception ex)
        {
            WorkFlowMethod.Diagnostics.WorkFlowMethodLog.Error(
                "WinFormsThreadDispatcher",
                $"跨线程投递失败（控件 {control.GetType().FullName}），动作未执行", ex);
            return false;
        }
    }

    /// <summary>投递到 UI 线程；失败返回 false 并记 Error，不在当前线程执行。</summary>
    public bool BeginInvoke(object control, Action action)
    {
        if (control == null || action == null)
            return false;

        try
        {
            var beginInvokeMethod = control.GetType().GetMethod("BeginInvoke", new[] { typeof(Delegate) });
            if (beginInvokeMethod == null)
            {
                WorkFlowMethod.Diagnostics.WorkFlowMethodLog.Error(
                    "WinFormsThreadDispatcher",
                    $"目标控件 {control.GetType().FullName} 没有 BeginInvoke(Delegate)，动作未执行");
                return false;
            }

            beginInvokeMethod.Invoke(control, new object[] { action });
            return true;
        }
        catch (Exception ex)
        {
            WorkFlowMethod.Diagnostics.WorkFlowMethodLog.Error(
                "WinFormsThreadDispatcher",
                $"BeginInvoke 投递失败（控件 {control.GetType().FullName}），动作未执行", ex);
            return false;
        }
    }

    /// <summary>同步投递到 UI 线程；失败返回 false 并记 Error，不在当前线程执行。</summary>
    public bool Invoke(object control, Action action)
    {
        if (control == null || action == null)
            return false;

        try
        {
            var invokeMethod = control.GetType().GetMethod("Invoke", new[] { typeof(Delegate) });
            if (invokeMethod == null)
            {
                WorkFlowMethod.Diagnostics.WorkFlowMethodLog.Error(
                    "WinFormsThreadDispatcher",
                    $"目标控件 {control.GetType().FullName} 没有 Invoke(Delegate)，动作未执行");
                return false;
            }

            invokeMethod.Invoke(control, new object[] { action });
            return true;
        }
        catch (Exception ex)
        {
            WorkFlowMethod.Diagnostics.WorkFlowMethodLog.Error(
                "WinFormsThreadDispatcher",
                $"Invoke 投递失败（控件 {control.GetType().FullName}），动作未执行", ex);
            return false;
        }
    }

    /// <summary>保证在 UI 线程执行；投递失败返回 false，不在错误线程上执行。</summary>
    public bool EnsureOnUIThread(object control, Action action)
    {
        if (action == null)
            return false;

        if (IsInvokeRequired(control))
            return BeginInvoke(control, action);

        action();
        return true;
    }
}
