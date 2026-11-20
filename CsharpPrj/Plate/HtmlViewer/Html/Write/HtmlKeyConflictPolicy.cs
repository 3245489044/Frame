#nullable enable

using System;

namespace UiBackend.Html;

/// <summary>
/// 键冲突处置档的**声明读取单点**（TODO-13）——把「翻档」从改代码变为一行运行期声明。
/// <para>存在理由：<see cref="UiWriteRuntimeOptions.KeyConflictMode"/> 此前只有编译期缺省（Shadow），
/// 宿主没有任何注入点 ⇒ <see cref="KeyConflictPolicy.Enforce"/> 永远不可达（守卫永久停在影子期）。</para>
/// <para>判据载体 = 环境变量声明（唯一字面量）；未声明/未知值 ⇒ Shadow（现状等价，零回归）。
/// 未知值的可见化由装配期 <c>Describe</c> 单发日志承担（见 <see cref="HtmlWriteRuntimeOptionsFactory.Describe"/>）。</para>
/// </summary>
public static class HtmlKeyConflictPolicy
{
    /// <summary>处置档声明变量名（唯一字面量；值域 <c>shadow</c> | <c>enforce</c>）。</summary>
    public const string ModeEnvironmentVariable = "WF_UI_KEY_CONFLICT_MODE";

    /// <summary>解析生效处置档（缺省 Shadow；<paramref name="setting"/> 供测试注入，null ⇒ 读环境变量）。</summary>
    public static KeyConflictPolicy Resolve(Func<string?>? setting = null)
    {
        var configured = (setting ?? ReadEnvironment)();
        if (string.IsNullOrWhiteSpace(configured)) return KeyConflictPolicy.Shadow;

        return configured.Trim().Equals("enforce", StringComparison.OrdinalIgnoreCase)
            ? KeyConflictPolicy.Enforce
            : KeyConflictPolicy.Shadow;
    }

    private static string? ReadEnvironment() => Environment.GetEnvironmentVariable(ModeEnvironmentVariable);
}
