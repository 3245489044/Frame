#nullable enable

using System;
using System.Collections.Generic;

namespace Modules.Leveling;

/// <summary>
/// 一条级别声明：目录前缀或 glob 模式 → 级别。
/// <para>两者恰选其一：<see cref="Directory"/>（段前缀语义）或 <see cref="Glob"/>（段通配语义）。</para>
/// <para><see cref="Id"/> 是违规里出现的"哪条规则"；<see cref="Origin"/> 记录载体来源
/// （自有声明文件 / 外部登记表键），用于审计"这条级别是谁说的"。</para>
/// </summary>
public sealed record LevelRule(
    string Id,
    Level Level,
    string? Directory = null,
    string? Glob = null,
    string? Origin = null)
{
    /// <summary>规则目标文本（诊断用）。</summary>
    public string Target => Directory ?? Glob ?? string.Empty;
}

/// <summary>
/// 分级声明（<c>leveling.json</c> 的强类型视图）—— **唯一**级别真源。
/// <para><see cref="Root"/> 是所有相对路径的解析基准（通常 = 仓库根）。</para>
/// <para><see cref="Levels"/> 是**多层定义**（可选）：未声明 ⇒ <see cref="LevelTable.BuiltIn"/>（core/semi-core/other）。
/// 声明后，规则与 external 的 <c>level</c> 必须取自该表（禁隐式新增级别名）。</para>
/// <para><see cref="External"/> 只是**续读**既有登记表（如 ConstraintWall.settings.psd1），
/// 不复制其内容：外部表仍是那份目录清单的唯一作者。</para>
/// </summary>
public sealed record LevelSpec(
    string Schema,
    string Root,
    IReadOnlyList<LevelRule> Rules,
    LevelPolicy? Policy = null,
    IReadOnlyList<ExternalRegistry>? External = null,
    string? Origin = null,
    IReadOnlyList<ReferenceWaiver>? Waivers = null,
    LevelTable? Levels = null)
{
    /// <summary>唯一受支持的声明 schema。</summary>
    public const string SupportedSchema = "leveling-spec-v1";

    /// <summary>生效策略（未声明时用 fail-closed 默认）。</summary>
    public LevelPolicy EffectivePolicy => Policy ?? LevelPolicy.Default;

    /// <summary>生效级别表（未声明 <c>levels</c> 时用内置三级）。</summary>
    public LevelTable EffectiveLevels => Levels ?? LevelTable.BuiltIn;

    /// <summary>外部登记表引用（空集合而非 null，便于遍历）。</summary>
    public IReadOnlyList<ExternalRegistry> ExternalRegistries => External ?? Array.Empty<ExternalRegistry>();

    /// <summary>按边豁免表（空集合而非 null）。</summary>
    public IReadOnlyList<ReferenceWaiver> EffectiveWaivers => Waivers ?? Array.Empty<ReferenceWaiver>();
}

/// <summary>
/// 对既有登记表的**续读**声明：从 <paramref name="File"/> 的 <paramref name="Key"/> 数组读取目录清单，
/// 并赋予 <paramref name="Level"/>。原表不被修改，也不产生第二份目录清单。
/// </summary>
/// <param name="Id">引用标识（同时作为展开规则的 Origin 前缀）。</param>
/// <param name="File">登记表路径（相对 <see cref="LevelSpec.Root"/>）。</param>
/// <param name="Key">要读取的数组键（如 <c>CoreDirs</c> / <c>ImplScopeDirs</c>）。</param>
/// <param name="Level">该键下目录被赋予的级别。</param>
public sealed record ExternalRegistry(
    string Id,
    string File,
    string Key,
    Level Level);
