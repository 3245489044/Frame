using System;
using System.Collections.Generic;
using System.Linq;

namespace Modules.StateMachine.Hierarchy.Declaration
{
    /// <summary>
    /// 声明面校验器（数据层）：schema / 状态闭包 / 迁移唯一 / 终态封闭 / 可达 / 层级路径禁用。
    /// <para>
    /// 唯一实现 = <see cref="StateMachineDeclarationDiagnostics.Diagnose"/>；本类只做「诊断 → 错误字符串」投影
    /// （禁在此重写第二套判据）。
    /// </para>
    /// </summary>
    public static class StateMachineDeclarationValidator
    {
        public static IReadOnlyList<string> Validate(StateMachineDeclaration declaration)
            => StateMachineDeclarationDiagnostics.Diagnose(declaration)
                .Select(static diagnostic => diagnostic.Message)
                .ToList();

        public static void ValidateAndThrow(StateMachineDeclaration declaration)
        {
            var diagnostics = StateMachineDeclarationDiagnostics.Diagnose(declaration);
            if (diagnostics.Count == 0) return;
            throw new StateMachineConfigurationException(
                $"状态机声明校验失败 '{declaration?.Id}': " +
                string.Join(" | ", diagnostics.Select(static diagnostic => diagnostic.Message)));
        }
    }
}

