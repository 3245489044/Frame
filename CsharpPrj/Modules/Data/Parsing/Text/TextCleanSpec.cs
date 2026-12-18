using System;
using System.Collections.Generic;

namespace Modules.Parsing.Text;

/// <summary>文本清洗参数（输入上限、输出截头尾策略与标记文案）。</summary>
public sealed record TextCleanSpec
{
    public int MaxInputChars { get; init; } = 262144;
    public int MaxOutputChars { get; init; } = 8192;
    public double HeadRatio { get; init; } = 0.6;
    public int TruncateReserve { get; init; } = 64;
    public bool StripLineEndWhitespace { get; init; } = true;
    public bool CollapseBlankLines { get; init; } = true;
    public bool DropConsecutiveDuplicates { get; init; } = true;
    public bool TrimResult { get; init; } = true;
    public string EmptyFlag { get; init; } = "empty";
    public string InputTruncatedFlag { get; init; } = "input-truncated";
    public string TruncatedFlag { get; init; } = "truncated";
    public string RedactedFlag { get; init; } = "redacted";

    public void Validate()
    {
        if (MaxInputChars <= 0) throw new ArgumentOutOfRangeException(nameof(MaxInputChars));
        if (MaxOutputChars <= 0) throw new ArgumentOutOfRangeException(nameof(MaxOutputChars));
        if (HeadRatio <= 0 || HeadRatio > 1) throw new ArgumentOutOfRangeException(nameof(HeadRatio));
        if (TruncateReserve < 0) throw new ArgumentOutOfRangeException(nameof(TruncateReserve));
    }

    public TextCleanSpec WithMaxOutputChars(int maxOutputChars) => this with { MaxOutputChars = maxOutputChars };
}

public sealed class TextCleanResult
{
    public string Text { get; init; } = string.Empty;
    public int InputChars { get; init; }
    public int OutputChars { get; init; }
    public int DroppedLines { get; init; }
    public int Redactions { get; init; }
    public bool Truncated { get; init; }
    public bool InputTruncated { get; init; }
    public List<string> Flags { get; init; } = new();
}
