using System.Collections.Generic;

namespace Modules.KeySpace.Contract;

/// <summary>违规（稳定码 + 空间 + 键 + 载荷）。Code 必须 ∈ KeyReasonCodes。</summary>
public sealed record KeyContractViolation(
    string Code,
    KeySpaceId? Space,
    string Key,
    string Detail);

/// <summary>不可判定项（⊥）：缺面或缺补充证据。不得计为 pass，也不得静默丢弃。</summary>
public sealed record KeyContractUndecidable(
    string Code,
    KeySpaceId? Space,
    string Detail);

/// <summary>闭合判定结果：违规清单 + 不可判定清单（两份都为空才叫 clean）。</summary>
public sealed record KeyContractVerification(
    IReadOnlyList<KeyContractViolation> Violations,
    IReadOnlyList<KeyContractUndecidable> Undecidable)
{
    public bool IsDecidable => Undecidable.Count == 0;

    public bool IsClean => IsDecidable && Violations.Count == 0;
}
