using System;
using System.Collections.Generic;
using System.Linq;

namespace Modules.Frameworks.ToolCommand;

/// <summary>
/// 动作型命令的集中声明：动作集合、默认动作与动作参数别名。
/// 动作解析与「声明 ≡ 绑定」校验的唯一实现（调用方只提供参数读取器与绑定动作集合）。
/// </summary>
public sealed record ActionCommandDefinition(
    string Command,
    IReadOnlyList<string>? Actions = null,
    string? DefaultAction = null,
    IReadOnlyList<string>? ActionArguments = null)
{
    public bool IsActionBased => Actions is { Count: > 0 };

    public string ActionArgument => ActionArguments is { Count: > 0 } ? ActionArguments[0] : "action";

    public string ActionSupport => Actions is { Count: > 0 } ? string.Join("|", Actions) : string.Empty;

    public string ResolveAction(Func<string, string?> readArgument, string? positionalAction = null)
    {
        if (!IsActionBased || string.IsNullOrWhiteSpace(DefaultAction))
            return string.Empty;

        var candidates = new List<string?>();
        if (ActionArguments is { Count: > 0 })
        {
            foreach (var name in ActionArguments)
                candidates.Add(readArgument(name));
        }
        else
        {
            candidates.Add(readArgument(ActionArgument));
        }
        candidates.Add(positionalAction);

        var action = ArgumentValues.FindFirstNotEmpty(candidates.ToArray());
        return (string.IsNullOrWhiteSpace(action) ? DefaultAction : action!.Trim()).ToLowerInvariant();
    }

    public bool SupportsAction(string action)
        => Actions is not null && Actions.Contains(action, StringComparer.OrdinalIgnoreCase);

    /// <summary>校验绑定动作集合与声明完全一致；不一致即装配期失败（禁静默漂移）。</summary>
    public void EnsureActionBinding(IEnumerable<string> boundActions, string label = "命令")
    {
        if (!IsActionBased)
            throw new InvalidOperationException($"{label} {Command} 未声明为动作工作流。");

        var declared = Actions!.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var bound = boundActions.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!declared.SetEquals(bound))
        {
            throw new InvalidOperationException(
                $"{label} {Command} 的动作绑定与集中声明不一致：声明=[{string.Join(",", Actions)}] 绑定=[{string.Join(",", bound)}]");
        }
    }
}
