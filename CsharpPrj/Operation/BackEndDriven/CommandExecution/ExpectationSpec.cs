#nullable enable

using System;
using System.Collections.Generic;

namespace BackEndDriven.CommandExecution;

/// <summary>
/// 期望判据的单一解析实现（D2/E3）：别名 → 值；空期望 → 统一拒绝。
/// <para>
/// 各命令只声明自己的别名集合，不在此处合并语义：<c>exec</c> 是结果断言（无探针），
/// <c>wait-until</c> 是轮询判据（额外受恒真守卫约束）。统一的是「解析 + 空拒绝 + 文案」，
/// 不是「所有命令接受同一批键」。
/// </para>
/// </summary>
public static class ExpectationSpec
{
    /// <summary>wait-until 合法期望键（按优先级；与 <see cref="WaitUntilSystem"/> 解析顺序一致）。</summary>
    public static readonly IReadOnlyList<string> WaitUntilKeys = new[] { "expectedContains", "contains", "expectedStatus" };

    /// <summary>exec 合法期望键（只有结果断言，不接受状态别名）。</summary>
    public static readonly IReadOnlyList<string> ExecKeys = new[] { "expectedContains" };

    /// <summary>expect-json 合法键（文法为 field=value / field!=value / field in (a,b)）。</summary>
    public static readonly IReadOnlyList<string> ExpectJsonKeys = new[] { "expect-json", "expectJson" };

    /// <summary>
    /// JSON 脚本路径可传输的期望键（与 <c>ScriptCommand</c> 属性 + <c>MetaCommandExtensions</c> 映射同源；
    /// 门禁 <c>Check-WaitProbeEcho.ps1</c> 的 W4 从源码提取同一集合，禁手写第二份）。
    /// </summary>
    public static readonly IReadOnlyList<string> CarriedKeys = new[] { "expectedContains", "expectedStatus" };

    /// <summary>按别名优先级取期望值并从入参集合移除命中键（其余键保持给探针函数）。</summary>
    public static bool TryResolve(
        IDictionary<string, object?> parameters,
        IReadOnlyList<string> aliases,
        out string value)
    {
        value = string.Empty;
        foreach (var key in aliases)
        {
            if (!parameters.TryGetValue(key, out var raw) || raw is null)
                continue;

            value = raw.ToString() ?? string.Empty;
            parameters.Remove(key);
            return true;
        }

        return false;
    }

    /// <summary>
    /// 空期望拒绝（唯一文案；列出本命令接受的键 + JSON 路径可传输的键，避免把「通道缺失」误读成「脚本没写」）。
    /// 返回 true 表示应拒绝。
    /// </summary>
    public static bool TryRejectEmpty(
        string? value,
        IReadOnlyList<string> aliases,
        out string error)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            error = string.Empty;
            return false;
        }

        error = "期望判据为空（空期望恒真，拒绝静默通过）："
            + $"本命令接受 {string.Join("/", aliases)}；"
            + $"JSON 脚本可传输 {string.Join("/", CarriedKeys)}";
        return true;
    }
}
