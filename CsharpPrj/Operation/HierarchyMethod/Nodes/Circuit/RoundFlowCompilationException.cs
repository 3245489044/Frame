using System;
using System.Collections.Generic;
using System.Linq;
using Share.CircuitFramework.Compiler;

namespace Operation.HierarchyMethod.Nodes.Circuit
{
    /// <summary>
    /// 轮骨架编译失败（装配期错误，非业务失败）：携带 workflow + 结构化诊断（<c>CFG-030</c> 等），
    /// 使上层可断言 <c>stage/code</c> 而不是解析中文异常串。
    /// <para>继承 <see cref="InvalidOperationException"/>：既有 <c>catch (InvalidOperationException)</c> 契约零改动。</para>
    /// </summary>
    public sealed class RoundFlowCompilationException : InvalidOperationException
    {
        public RoundFlowCompilationException(
            string workflow,
            IReadOnlyList<CircuitDiagnostic> diagnostics,
            IReadOnlyList<PortResolution>? trace = null)
            : base(BuildMessage(workflow, diagnostics))
        {
            Workflow = workflow ?? string.Empty;
            Diagnostics = diagnostics ?? Array.Empty<CircuitDiagnostic>();
            Trace = trace ?? Array.Empty<PortResolution>();
        }

        /// <summary>工作流名（<see cref="Operation.HierarchyMethod.Nodes.Workflows.RoundSpec.Name"/>）。</summary>
        public string Workflow { get; }

        /// <summary>结构化诊断（<c>Code/Message/NodeId</c>；失败信封只取 Code，不解析消息）。</summary>
        public IReadOnlyList<CircuitDiagnostic> Diagnostics { get; }

        /// <summary>端口解析 trace（投影期每条消费键的 Wire/Self/Entry 归因；失败信封按条转诊断）。</summary>
        public IReadOnlyList<PortResolution> Trace { get; }

        /// <summary>首个诊断码（无诊断 ⇒ 配方域缺省码 <see cref="CircuitCompiler.RecipeDiagnosticCode"/>）。</summary>
        public string Code => Diagnostics.Count > 0 ? Diagnostics[0].Code : CircuitCompiler.RecipeDiagnosticCode;

        private static string BuildMessage(string workflow, IReadOnlyList<CircuitDiagnostic>? diagnostics)
            => "[RoundFlow] 轮骨架编译失败（" + workflow + "）："
                + string.Join("；", (diagnostics ?? Array.Empty<CircuitDiagnostic>()).Select(d => d.Code + " " + d.Message));
    }
}