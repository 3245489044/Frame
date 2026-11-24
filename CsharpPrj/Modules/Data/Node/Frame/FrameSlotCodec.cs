using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Modules.Node.Frame;

/// <summary>
/// 帧文本槽文法（**唯一编解码实现**）：<c>f{seq}.{slot}</c> ↔ (seq, slot)，
/// 以及「帧身份 → 文档路径」(<c>/parts/{index}/{slot}</c>)。
/// <para>
/// 合法槽集合由 <see cref="FrameEditPolicy.Slots"/> 注入（声明驱动）；本类不含槽名/字段名字面量。
/// 渲染侧与提交侧共用本类（禁各写一套解析）。
/// </para>
/// </summary>
public sealed class FrameSlotCodec
{
    private static readonly Regex Grammar =
        new(@"^f(?<seq>[1-9][0-9]*)\.(?<slot>[A-Za-z][A-Za-z0-9_-]*)$", RegexOptions.CultureInvariant);

    private readonly IReadOnlyList<string> _slots;

    /// <param name="slots">合法槽集合（声明驱动；空 ⇒ 任何槽都非法，fail-closed）。</param>
    public FrameSlotCodec(IReadOnlyList<string> slots)
        => _slots = slots ?? throw new ArgumentNullException(nameof(slots));

    /// <summary>编码槽名（seq ≥ 1）。</summary>
    public string Encode(long seq, string slot)
    {
        if (seq < 1) throw new ArgumentOutOfRangeException(nameof(seq), seq, "帧序须 ≥ 1");
        if (string.IsNullOrWhiteSpace(slot)) throw new ArgumentException("槽名不可为空", nameof(slot));
        return "f" + seq.ToString(CultureInfo.InvariantCulture) + "." + slot;
    }

    /// <summary>解码槽名；非法/未声明槽 ⇒ <c>false</c>（不猜）。</summary>
    public bool TryDecode(string? field, out long seq, out string slot)
    {
        seq = 0;
        slot = string.Empty;
        if (string.IsNullOrWhiteSpace(field)) return false;
        var match = Grammar.Match(field!.Trim());
        if (!match.Success) return false;
        if (!long.TryParse(match.Groups["seq"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out seq) || seq < 1)
            return false;
        slot = match.Groups["slot"].Value;
        return IsSlot(slot);
    }

    /// <summary>槽是否已声明（fail-closed）。</summary>
    public bool IsSlot(string? slot)
    {
        if (string.IsNullOrWhiteSpace(slot)) return false;
        foreach (var declared in _slots)
        {
            if (string.Equals(declared, slot, StringComparison.Ordinal)) return true;
        }

        return false;
    }

    /// <summary>帧下标 + 槽 → 文档路径（JSON Pointer 子集；唯一拼法）。</summary>
    public bool TryBuildDocumentPath(int frameIndex, string? slot, out string path)
    {
        path = string.Empty;
        if (frameIndex < 0 || !IsSlot(slot)) return false;
        path = "/parts/" + frameIndex.ToString(CultureInfo.InvariantCulture) + "/" + slot;
        return true;
    }
}

