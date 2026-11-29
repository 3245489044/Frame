using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Modules.Frameworks.ContextPlane;

/// <summary>
/// 胶囊组装单点：体积重算、哈希重算、引用原样（禁内联工具原文）。
/// <para>哈希 = sha256(规范化字段串)；同输入必同哈希。</para>
/// </summary>
public static class CapsuleAssembler
{
    public static ContextCapsuleV1 Build(
        string capsuleId,
        string? parentCapsuleId,
        string taskKey,
        int round,
        string fromStage,
        string toStage,
        IEnumerable<CapsuleEntry> entries,
        CapsuleRefs? refs,
        IEnumerable<CapsuleDrop>? drops,
        IEnumerable<string>? sourceMissing,
        int maxChars)
    {
        if (string.IsNullOrWhiteSpace(capsuleId)) throw new ArgumentException("capsule-id-empty", nameof(capsuleId));
        if (string.IsNullOrWhiteSpace(taskKey)) throw new ArgumentException("capsule-task-empty", nameof(taskKey));
        if (maxChars <= 0) throw new ArgumentOutOfRangeException(nameof(maxChars));

        var entryList = entries?.ToArray() ?? Array.Empty<CapsuleEntry>();
        foreach (var entry in entryList) entry.Validate();

        var dropList = drops?.ToArray() ?? Array.Empty<CapsuleDrop>();
        foreach (var drop in dropList) drop.Validate();

        var used = 0;
        foreach (var entry in entryList)
        {
            used += entry.Value?.Length ?? 0;
            used += entry.Ref?.Length ?? 0;
            used += entry.Summary?.Length ?? 0;
        }

        var capsule = new ContextCapsuleV1(
            ContextCapsuleV1.Schema,
            capsuleId,
            parentCapsuleId,
            taskKey,
            round,
            fromStage,
            toStage,
            entryList,
            refs ?? CapsuleRefs.Empty,
            dropList,
            new CapsuleBudget(maxChars, used),
            string.Empty,
            sourceMissing?.ToArray() ?? Array.Empty<string>());

        return capsule with { Hash = ComputeHash(capsule) };
    }

    /// <summary>哈希单点（禁第二份实现）。</summary>
    public static string ComputeHash(ContextCapsuleV1 capsule)
    {
        ArgumentNullException.ThrowIfNull(capsule);
        var canonical = Canonical(capsule);
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return "sha256:" + Convert.ToHexString(digest).ToLowerInvariant();
    }

    private static string Canonical(ContextCapsuleV1 capsule)
    {
        var builder = new StringBuilder();
        builder.Append(capsule.SchemaVersion).Append('\n');
        builder.Append(capsule.CapsuleId).Append('\n');
        builder.Append(capsule.ParentCapsuleId ?? string.Empty).Append('\n');
        builder.Append(capsule.TaskKey).Append('\n');
        builder.Append(capsule.Round.ToString(CultureInfo.InvariantCulture)).Append('\n');
        builder.Append(capsule.FromStage).Append('\n');
        builder.Append(capsule.ToStage).Append('\n');
        foreach (var entry in capsule.Entries)
        {
            builder.Append(entry.Class).Append('\u001f')
                .Append(entry.Key).Append('\u001f')
                .Append(entry.Value ?? string.Empty).Append('\u001f')
                .Append(entry.Ref ?? string.Empty).Append('\u001f')
                .Append(entry.Summary ?? string.Empty).Append('\n');
        }

        foreach (var node in capsule.Refs.Nodes) builder.Append("n:").Append(node).Append('\n');
        foreach (var frame in capsule.Refs.Frames) builder.Append("f:").Append(frame).Append('\n');
        foreach (var round in capsule.Refs.Rounds) builder.Append("r:").Append(round).Append('\n');
        foreach (var drop in capsule.Drops)
        {
            builder.Append("d:").Append(drop.Ref).Append('\u001f').Append(drop.Class).Append('\u001f').Append(drop.Reason).Append('\n');
        }

        builder.Append(capsule.Budget.MaxChars.ToString(CultureInfo.InvariantCulture)).Append('\n');
        builder.Append(capsule.Budget.UsedChars.ToString(CultureInfo.InvariantCulture)).Append('\n');
        return builder.ToString();
    }
}
