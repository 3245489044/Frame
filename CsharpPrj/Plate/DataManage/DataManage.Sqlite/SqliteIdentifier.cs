using System;
using System.Text;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

/// <summary>
/// SQLite 标识符守卫：动态表名/列名必须通过白名单字符校验或由声明引用携带，
/// 提供安全引用（双引号转义），不包含任何业务表名/列名。
/// </summary>
public static class SqliteIdentifier
{
    public static bool IsValid(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var text = value!;
        if (!(char.IsLetter(text[0]) || text[0] == '_')) return false;
        for (var i = 1; i < text.Length; i++)
        {
            var c = text[i];
            if (!(char.IsLetterOrDigit(c) || c == '_')) return false;
        }
        return true;
    }

    public static string Require(string? value, string paramName = "identifier")
    {
        if (!IsValid(value))
            throw new ArgumentException($"非法 SQL 标识符：{value ?? "<null>"}", paramName);
        return value!;
    }

    public static string Quote(string value)
    {
        var name = Require(value);
        return "\"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    public static string? RequireOrNull(string? value, string paramName = "identifier")
        => value is null ? null : Require(value, paramName);
}
