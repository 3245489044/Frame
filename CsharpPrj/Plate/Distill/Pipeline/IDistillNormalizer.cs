using System.Collections.Generic;

namespace Plate.Distill;

public sealed record DistillNormalizeResult(
    IReadOnlyList<DistillRecord> Records,
    IReadOnlyList<DistillWarning> Warnings);

/// <summary>宿主输入适配端口：TIn → DistillRecord[]（框架不解释 TIn 语义）。</summary>
public interface IDistillNormalizer<in TIn>
{
    DistillNormalizeResult Normalize(TIn input);
}
