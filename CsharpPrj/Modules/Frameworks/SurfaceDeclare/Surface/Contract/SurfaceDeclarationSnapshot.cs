#nullable enable

using System;
using System.Collections.Generic;
using Share.Conversation.Rendering.Surface;

namespace Share.Conversation.Rendering.Surface.Contract;

/// <summary>
/// 声明快照（**唯一解析产物**）：一次读盘得到的只读视图。
/// <para>解析单源：正文只由 <see cref="SurfaceProgramDeclaration.Parse"/> 解析一次，本快照只持强类型
/// <see cref="Program"/> 与从它派生的少量只读视图；不再保留 <c>Materials/Containers/CarrierCaps/Slots</c>
/// 那套 raw 视图（零生产消费者，第二解析面已删）。</para>
/// </summary>
/// <param name="Fingerprint">生成物自哈希（空 = 文件未声明指纹）。</param>
/// <param name="ActiveProfile">当前生效档。</param>
/// <param name="Settings">程序级设置（键 = 声明键，值 = 原文字符串）。</param>
/// <param name="Profiles">已声明档名（有序，声明序）。</param>
public sealed record SurfaceDeclarationSnapshot(
    string Fingerprint,
    string ActiveProfile,
    IReadOnlyDictionary<string, string> Settings,
    IReadOnlyList<string> Profiles)
{
    /// <summary>空快照（装载失败时的显式值；**不是**「声明为空」）。</summary>
    public static readonly SurfaceDeclarationSnapshot Empty = new(
        string.Empty,
        string.Empty,
        new Dictionary<string, string>(StringComparer.Ordinal),
        Array.Empty<string>());

    /// <summary>是否有指纹可校验（无指纹 ⇒ 不能声称「声明一致」）。</summary>
    public bool HasFingerprint => Fingerprint.Length > 0;

    /// <summary>同一份文本的强类型声明（唯一解析产物；null = 装载失败/旧快照）。</summary>
    public SurfaceProgramDeclaration? Program { get; init; }

    private SurfaceMaterialTable? _materialTable;

    /// <summary>材质表（从 <see cref="Program"/> 构建一次并缓存；未装配 ⇒ 空表）。</summary>
    public SurfaceMaterialTable MaterialTable
        => _materialTable ??= SurfaceMaterialTable.From(Program ?? SurfaceProgramDeclaration.Empty);
}

/// <summary>装载结果（**三态显式**：接受 / 降级 / 缺失，禁静默返回旧档）。</summary>
/// <param name="Snapshot">快照（缺失时 = <see cref="SurfaceDeclarationSnapshot.Empty"/>）。</param>
/// <param name="Accepted">是否可用于放行（false ⇒ 调用方必须可见降级）。</param>
/// <param name="Reason">原因码；接受时为空串。</param>
public sealed record SurfaceDeclarationLoadResult(
    SurfaceDeclarationSnapshot Snapshot,
    bool Accepted,
    string Reason)
{
    /// <summary>接受（唯一成功构造）。</summary>
    /// <param name="snapshot">快照。</param>
    public static SurfaceDeclarationLoadResult Ok(SurfaceDeclarationSnapshot snapshot)
        => new(snapshot, true, string.Empty);

    /// <summary>失败（原因码必填，禁空串）。</summary>
    /// <param name="reason">原因码。</param>
    /// <param name="snapshot">可用部分（默认空快照）。</param>
    public static SurfaceDeclarationLoadResult Fail(string reason, SurfaceDeclarationSnapshot? snapshot = null)
        => new(snapshot ?? SurfaceDeclarationSnapshot.Empty, false,
            string.IsNullOrWhiteSpace(reason) ? "declaration-invalid" : reason);
}
