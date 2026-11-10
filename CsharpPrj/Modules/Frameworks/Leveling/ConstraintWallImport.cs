#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Modules.Leveling;

/// <summary>
/// 既有 <c>ConstraintWall.settings.psd1</c> 的**只读续读器**（不引入 PowerShell 运行时、不改原表）。
/// <para>
/// 只解析形如 <c>Key = @( 'a' 'b' )</c> 的字符串数组键——这正是该登记表承载
/// <c>DeclarationDirs / ImplScopeDirs / CoreDirs / PlatformDirs</c> 的形态。
/// 其余键（标量/布尔/注释）一律忽略：本类型不承担 PowerShell DataFile 的通用解析。
/// </para>
/// <para>失败姿态：文件缺失、键缺失或数组为空 ⇒ 抛（与 Gather 的"缺失即抛"同纪律，禁静默空集）。</para>
/// </summary>
public static class ConstraintWallRegistry
{
    /// <summary>读取指定键的字符串数组（目录清单）。</summary>
    /// <param name="path">登记表路径。</param>
    /// <param name="key">数组键名（大小写不敏感）。</param>
    public static IReadOnlyList<string> ReadArray(string path, string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        if (!File.Exists(path))
        {
            throw new FileNotFoundException(
                $"分级声明引用的既有登记表不存在：{path}（缺失即抛，禁静默空集）", path);
        }

        return ReadArrayFromText(File.ReadAllText(path), key, path);
    }

    /// <summary>由文本读取指定键的字符串数组（唯一解析实现；<paramref name="origin"/> 仅用于诊断）。</summary>
    public static IReadOnlyList<string> ReadArrayFromText(string text, string key, string origin)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var start = -1;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = StripComment(lines[i]).Trim();
            if (!line.StartsWith(key, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var rest = line[key.Length..].TrimStart();
            if (!rest.StartsWith('='))
            {
                continue;
            }

            rest = rest[1..].TrimStart();
            if (!rest.StartsWith("@(", StringComparison.Ordinal))
            {
                continue;
            }

            start = i;
            break;
        }

        if (start < 0)
        {
            throw new InvalidOperationException(
                $"登记表 '{origin}' 缺数组键 '{key}'（分级声明不得引用不存在的键）");
        }

        var values = new List<string>();
        var buffer = new StringBuilder();
        var inSingle = false;
        var inDouble = false;
        var closed = false;

        for (var i = start; i < lines.Length; i++)
        {
            var textLine = StripComment(lines[i]);
            for (var c = 0; c < textLine.Length; c++)
            {
                var ch = textLine[c];

                if (inSingle)
                {
                    if (ch == '\'')
                    {
                        // PowerShell 转义：'' 表示一个单引号。
                        if (c + 1 < textLine.Length && textLine[c + 1] == '\'')
                        {
                            buffer.Append('\'');
                            c++;
                            continue;
                        }

                        inSingle = false;
                        values.Add(buffer.ToString());
                        buffer.Clear();
                        continue;
                    }

                    buffer.Append(ch);
                    continue;
                }

                if (inDouble)
                {
                    if (ch == '"')
                    {
                        inDouble = false;
                        values.Add(buffer.ToString());
                        buffer.Clear();
                        continue;
                    }

                    buffer.Append(ch);
                    continue;
                }

                if (ch == '\'')
                {
                    inSingle = true;
                    continue;
                }

                if (ch == '"')
                {
                    inDouble = true;
                    continue;
                }

                if (ch == ')')
                {
                    closed = true;
                    break;
                }
            }

            if (closed)
            {
                break;
            }
        }

        if (!closed)
        {
            throw new InvalidOperationException(
                $"登记表 '{origin}' 的数组键 '{key}' 未闭合（找不到 ')'）");
        }

        if (values.Count == 0)
        {
            throw new InvalidOperationException(
                $"登记表 '{origin}' 的数组键 '{key}' 为空（空清单不可作为分级依据）");
        }

        return values;
    }

    private static string StripComment(string line)
    {
        var index = line.IndexOf('#');
        return index < 0 ? line : line[..index];
    }
}
