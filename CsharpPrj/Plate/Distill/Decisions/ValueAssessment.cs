using System.Collections.Generic;

namespace Plate.Distill;

public enum ValueClass
{
    Discarded = 0,
    Valuable = 1,
}

/// <summary>LLM 对单条数据的价值划分结果；框架只解析、记录，不改写、不重算。</summary>
public sealed record ValueAssessment(
    ValueClass Class,
    ValueTier Tier,
    double Score,
    string Reason,
    IReadOnlyList<string> QualityFlags,
    string PolicyVersion);
