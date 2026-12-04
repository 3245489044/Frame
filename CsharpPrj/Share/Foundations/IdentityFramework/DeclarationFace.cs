#nullable enable

using System;
using System.Collections.Generic;

namespace Share.IdentityFramework;

/// <summary>
/// 声明面的一个分节（声明来源的直投影）。
/// <para><c>Digest</c> 的口径由 <see cref="DeclarationFace.AlgorithmId"/> 决定；本类型不解释算法。</para>
/// </summary>
/// <param name="Path">仓库相对路径（统一 '/'）。</param>
/// <param name="Roles">声明来源已标注的角色（受控词表见 <see cref="DeclarationFacePurity"/> 的注入参数）。</param>
/// <param name="Optional">是否允许不存在。</param>
/// <param name="Exists">当前是否存在。</param>
/// <param name="Digest">该分节内容摘要（口径由算法 id 决定；'missing' 表示缺失占位）。</param>
/// <param name="Bytes">字节数（缺失为 0）。</param>
public sealed record DeclarationSection(
    string Path,
    IReadOnlyList<string> Roles,
    bool Optional,
    bool Exists,
    string Digest,
    int Bytes);

/// <summary>
/// 声明面（DeclarationFace）：一个入口 + 一组声明分节 + 一个指纹 + 一个算法 id。
/// <para>不变量由 <see cref="DeclarationFacePurity.Violations"/> 判定；本类型只承载数据。</para>
/// </summary>
/// <param name="FaceId">注册名（ui.bundle / agent.declared / card.surface ...）。</param>
/// <param name="EntryPath">唯一手写入口（仓库相对路径）。</param>
/// <param name="AlgorithmId">指纹编码口径的注册名（见 <see cref="DeclarationFaceAlgorithmIds"/>）。</param>
/// <param name="Sections">声明分节（按 path ordinal 升序；运行角色不得出现）。</param>
/// <param name="Fingerprint">对 (entry + 声明分节) 复算得到的声明指纹。</param>
/// <param name="Scope">人可读的参与规则（写进产品与配置，便于复核）。</param>
public sealed record DeclarationFace(
    string FaceId,
    string EntryPath,
    string AlgorithmId,
    IReadOnlyList<DeclarationSection> Sections,
    string Fingerprint,
    string Scope)
{
    /// <summary>入口内容摘要（与 sections 同口径）。</summary>
    public string EntryDigest { get; init; } = string.Empty;

    /// <summary>运行态外部引用：只登记 path/roles/exists，永不参与指纹（DF2）。</summary>
    public IReadOnlyList<DeclarationSection> ExternalRefs { get; init; } = Array.Empty<DeclarationSection>();
}
