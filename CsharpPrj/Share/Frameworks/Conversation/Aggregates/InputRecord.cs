using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Share.Conversation.Aggregates;

/// <summary>
/// 输入作用域（层级实体定位）：<c>(LevelId, Id, Scope)</c>。
/// <para>纪律：本类型是**定位**，不是层级规则；LevelId 取值由声明面给出（框架内零领域词）。</para>
/// </summary>
public readonly record struct InputScope
{
    public InputScope(string levelId, string id, string scope)
    {
        LevelId = (levelId ?? string.Empty).Trim();
        Id = (id ?? string.Empty).Trim();
        Scope = (scope ?? string.Empty).Trim();
    }

    public string LevelId { get; }

    public string Id { get; }

    public string Scope { get; }

    public bool IsEmpty => string.IsNullOrWhiteSpace(LevelId) || string.IsNullOrWhiteSpace(Id);

    /// <summary>稳定作用域标记（键构造的唯一形态；只保留标识符安全字符）。</summary>
    public string Token => Sanitize(LevelId) + "." + Sanitize(Id) + "@" + Sanitize(Scope);

    public override string ToString() => LevelId + ":" + Id + "@" + Scope;

    /// <summary>解析 <see cref="ToString"/> 的稳定形态（用于跨层透传输入记录地址）。</summary>
    public static bool TryParse(string? text, out InputScope scope)
    {
        scope = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var at = text.LastIndexOf('@');
        if (at <= 0) return false;
        var head = text[..at];
        var tail = text[(at + 1)..];
        var colon = head.IndexOf(':');
        if (colon <= 0) return false;
        var levelId = head[..colon];
        var id = head[(colon + 1)..];
        if (string.IsNullOrWhiteSpace(levelId) || string.IsNullOrWhiteSpace(id)) return false;
        scope = new InputScope(levelId, id, tail);
        return true;
    }

    private static string Sanitize(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "_";
        var builder = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            builder.Append(char.IsLetterOrDigit(ch) || ch is '-' or '_' or '.' ? ch : '_');
        }

        return builder.ToString();
    }
}

/// <summary>输入记录键：作用域 + 单调序号（append-only 的地址）。</summary>
public readonly record struct InputRecordKey(InputScope Scope, long Seq)
{
    public bool IsEmpty => Scope.IsEmpty || Seq <= 0;

    public override string ToString() => Scope.ToString() + "#" + Seq.ToString("D18");
}

/// <summary>输入种类受控词（声明面 <c>Config/model/conversation/input-record.ushar</c> 的镜像）。</summary>
public static class InputKinds
{
    public const string Instruction = "instruction";
    public const string Answer = "answer";
    public const string Prompt = "prompt";
    public const string Note = "note";

    public static IReadOnlyList<string> All { get; } = new[] { Instruction, Answer, Prompt, Note };
}

/// <summary>输入来源受控词（C2 唯一文本：用户提供 / 生成）。</summary>
public static class InputOrigins
{
    public const string User = "user";
    public const string Generated = "generated";

    public static IReadOnlyList<string> All { get; } = new[] { User, Generated };
}

/// <summary>
/// 输入记录（<c>input-record-v1</c>）：运行期唯一文本的唯一载体。
/// <para>不变量：append-only（<see cref="InputRecordKey.Seq"/> 单调）、text 只存一次、<see cref="Digest"/> 可复算。</para>
/// </summary>
public sealed record InputRecord(
    InputRecordKey Key,
    string Kind,
    string Origin,
    string Text,
    string Digest,
    DateTimeOffset At)
{
    public const string Schema = "input-record-v1";

    /// <summary>唯一构造入口（digest 在构造内一次算定；同一输入 ⇒ 同一摘要）。</summary>
    public static InputRecord Create(InputScope scope, long seq, string kind, string origin, string text, DateTimeOffset at)
    {
        var normalizedKind = string.IsNullOrWhiteSpace(kind) ? InputKinds.Instruction : kind.Trim();
        var normalizedOrigin = string.IsNullOrWhiteSpace(origin) ? InputOrigins.User : origin.Trim();
        var body = text ?? string.Empty;
        return new InputRecord(
            new InputRecordKey(scope, seq),
            normalizedKind,
            normalizedOrigin,
            body,
            ComputeDigest(normalizedKind, normalizedOrigin, body),
            at);
    }

    /// <summary>内容摘要（kind + origin + text；稳定 UTF-8）。</summary>
    public static string ComputeDigest(string kind, string origin, string text)
    {
        var payload = (kind ?? string.Empty) + "\u001e" + (origin ?? string.Empty) + "\u001e" + (text ?? string.Empty);
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
        return "sha256:" + Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public void Validate()
    {
        if (Key.IsEmpty) throw new ArgumentException("InputRecord.Key 不可为空（键即地址）。", nameof(Key));
        if (!InputKinds.All.Contains(Kind, StringComparer.Ordinal))
        {
            throw new ArgumentException("InputRecord.Kind 未在受控词表内：" + Kind, nameof(Kind));
        }

        if (!InputOrigins.All.Contains(Origin, StringComparer.Ordinal))
        {
            throw new ArgumentException("InputRecord.Origin 未在受控词表内：" + Origin, nameof(Origin));
        }

        if (Text is null) throw new ArgumentException("InputRecord.Text 不可为 null（空文本请写空串）。", nameof(Text));
    }
}
