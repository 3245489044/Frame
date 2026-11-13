#nullable enable

namespace UiBackend;

/// <summary>
/// CSS 函数调用语法单点（**纯语法，零领域词**）：<c>name(arg1, arg2, …)</c>。
/// <para>只负责「函数名 + 参数序列」的文本形态；参数值由调用方按各自方言给出
/// （本件不含任何材质/主题词，也不含具体色值/尺寸）。</para>
/// </summary>
public static class CssFunction
{
    /// <summary>
    /// 组装函数调用文本。参数按位置保留（空参数留空位，禁静默丢参），分隔符固定 <c>", "</c>。
    /// </summary>
    /// <param name="name">函数名（如 <c>linear-gradient</c>；空白 ⇒ 空串）。</param>
    /// <param name="args">参数序列（每项只做首尾空白归一）。</param>
    public static string Call(string name, params string?[] args)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;
        if (args is null || args.Length == 0) return name + "()";

        var parts = new string[args.Length];
        for (var i = 0; i < args.Length; i++) parts[i] = (args[i] ?? string.Empty).Trim();
        return name + "(" + string.Join(", ", parts) + ")";
    }
}
