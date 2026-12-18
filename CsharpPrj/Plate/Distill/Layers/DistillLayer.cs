using System.Collections.Generic;

namespace Plate.Distill;

/// <summary>管道阶段层（数据形态，固定）：Raw → Normalized → Fact → Pattern → Curated。</summary>
public enum DistillLayer
{
    Raw = 0,
    Normalized = 1,
    Fact = 2,
    Pattern = 3,
    Curated = 4,
}

/// <summary>价值层级（与教师/学生角色、管道层正交，禁止混写）。</summary>
public enum ValueTier
{
    Raw = 0,
    Derived = 1,
    Observed = 2,
    Verified = 3,
    Curated = 4,
}

public sealed record LayerRule(DistillLayer Layer, string Description);

/// <summary>层定义与方向文本（写入提示词，由 LLM 按词表判定层归属）。</summary>
public sealed record LayerPolicy(
    string PolicyVersion,
    IReadOnlyList<LayerRule> Layers,
    string? DirectionText = null);

/// <summary>LLM 返回的层归属判定（框架只记录，不重算）。</summary>
public sealed record LayerDecision(
    string RecordId,
    DistillLayer Layer,
    string Reason,
    string PolicyVersion);

