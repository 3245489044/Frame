using System.Collections.Generic;
using Usharp.Syntax;

namespace Usharp.Adapters.Agent;

/// <summary>
/// 冻结清单 <c>prompt</c> 段的**单一形态**（生产侧 = <see cref="PromptSectionCodec.Write"/>，
/// 消费侧 = <see cref="PromptSectionCodec.Read"/>；两侧同一类型 ⇒ 字段无漂移）。
/// <para>
/// 段内的声明类型直接复用 facet 记录（<see cref="UsharpSkillDecl"/> / <see cref="UsharpProfileDecl"/> /
/// <see cref="UsharpSegmentDecl"/> / <see cref="UsharpLlmDecl"/>）：运行期不再自解析声明，也不再另立 DTO 副本。
/// </para>
/// </summary>
public sealed record PromptSection(
    IReadOnlyList<UsharpSkillDecl> Skills,
    IReadOnlyList<UsharpProfileDecl> Profiles,
    IReadOnlyList<UsharpSegmentDecl> Segments,
    IReadOnlyList<UsharpLlmDecl> LlmDecls,
    string Fingerprint);
