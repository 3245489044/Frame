
#nullable enable

using System.Runtime.Versioning;
using System.Windows.Forms;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.Shared.Utils;

namespace FrontEndDriven.WinForms.Utils
{
    [SupportedOSPlatform("windows")]
    public static class UILogger
    {
        /// <summary>
        /// UI 线程封送（保留 public 签名做兼容薄壳）：实际封送唯一权威 = <see cref="UiDispatcherCore"/>，
        /// 不再自建 BeginInvoke（原实现无超时/无异常回传，与 dispatcher 策略漂移）。
        /// </summary>
        public static void InvokeOnUI(Control? control, Action action)
        {
            if (control == null || control.IsDisposed)
            {
                action();
                return;
            }

            UiDispatcherCore.DispatchIfNeeded(control, action);
        }

        public static void LogMessage(TextBox? textBox, string message)
        {
            FrontEndDrivenLog.Log("UILogger_LogMessage", new { message });

            if (textBox != null && !textBox.IsDisposed)
            {
                AppendTextSafe(textBox, message);
            }
        }

        public static void AppendTextSafe(TextBox? textBox, string text)
        {
            if (textBox == null || textBox.IsDisposed)
                return;

            InvokeOnUI(textBox, () =>
            {
                textBox.AppendText(text + Environment.NewLine);
            });
        }
    }
}
