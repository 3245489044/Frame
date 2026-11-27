#nullable enable

using System;

namespace UiBackend.Html;

/// <summary>
/// 键冲突处置档的**声明读取单点**（TODO-13）——把「翻档」从改代码变为一行运行期声明。
/// <para>判据载体 = 环境变量声明（唯一字面量）；未声明 ⇒ Enforce（fail-closed）；未知值 ⇒ 显式异常（禁静默回落影子档）。</para>
/// <para>未知值的可见化由装配期 <c>Describe</c> 单发日志承担（见 <see cref="HtmlWriteRuntimeOptionsFactory.Describe"/>）。</para>
/// </summary>
public static class HtmlKeyConflictPolicy
{
    /// <summary>处置档声明变量名（唯一字面量；值域 <c>shadow</c> | <c>enforce</c>）。</summary>
    public const string ModeEnvironmentVariable = "WF_UI_KEY_CONFLICT_MODE";

    /// <summary>解析生效处置档（缺省 Enforce；未知值 ⇒ 抛；<paramref name="setting"/> 供测试注入，null ⇒ 读环境变量）。</summary>
    public static KeyConflictPolicy Resolve(Func<string?>? setting = null)
    {
        var configured = (setting ?? ReadEnvironment)();
        if (string.IsNullOrWhiteSpace(configured)) return KeyConflictPolicy.Enforce;

        var token = configured.Trim();
        if (token.Equals("enforce", StringComparison.OrdinalIgnoreCase)) return KeyConflictPolicy.Enforce;
        if (token.Equals("shadow", StringComparison.OrdinalIgnoreCase)) return KeyConflictPolicy.Shadow;
        throw new ArgumentException(
            $"未知键冲突处置档：'{configured}'（值域 enforce|shadow）", nameof(setting));
    }

    private static string? ReadEnvironment() => Environment.GetEnvironmentVariable(ModeEnvironmentVariable);
}
