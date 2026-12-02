#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Share.Conversation.Rendering.Surface;

namespace Share.Conversation.Rendering.Surface.Contract;

/// <summary>
/// 声明快照（**已校验声明的唯一载体**）：一次读盘得到的只读视图。
/// <para>构造器为 <c>internal</c> ⇒ 只有本程序集内的 <see cref="SurfaceDeclarationLoader"/> 能产出快照；
/// 任何旁路（<c>SurfaceProgramDeclaration.Parse</c> / 文本解析）都拿不到可发布实例。
/// 「未校验不可发布」由类型保证，而不是靠逐个堵调用点。</para>
/// <para>解析单源：正文只由装载器严格解析一次，本快照只持强类型 <see cref="Program"/> 与派生只读视图。</para>
/// </summary>
/// <param name="Fingerprint">产物正文自哈希（空 = 文件未声明指纹）。</param>
/// <param name="ActiveProfile">当前生效档。</param>
/// <param name="Settings">程序级设置（键 = 声明键，值 = 原文字符串）。</param>
/// <param name="Profiles">已声明档名（有序，声明序）。</param>
public sealed class SurfaceDeclarationSnapshot
{
    internal SurfaceDeclarationSnapshot(
        string fingerprint,
        string activeProfile,
        IReadOnlyDictionary<string, string> settings,
        IReadOnlyList<string> profiles)
    {
        Fingerprint = fingerprint ?? string.Empty;
        ActiveProfile = activeProfile ?? string.Empty;
        Settings = settings ?? new Dictionary<string, string>(StringComparer.Ordinal);
        Profiles = profiles ?? Array.Empty<string>();
    }

    /// <summary>空快照（缺失时的显式值；**不是**「声明为空」）。</summary>
    public static readonly SurfaceDeclarationSnapshot Empty = new(
        string.Empty,
        string.Empty,
        new Dictionary<string, string>(StringComparer.Ordinal),
        Array.Empty<string>());

    /// <summary>是否有指纹可校验（无指纹 ⇒ 不能声称「声明一致」）。</summary>
    public bool HasFingerprint => Fingerprint.Length > 0;

    /// <summary>正文自哈希（生成器写入 = 文字自洽；**不证明新鲜**，新鲜度见 provenance）。</summary>
    public string Fingerprint { get; }

    /// <summary>当前生效档。</summary>
    public string ActiveProfile { get; }

    /// <summary>程序级设置。</summary>
    public IReadOnlyDictionary<string, string> Settings { get; }

    /// <summary>已声明档名。</summary>
    public IReadOnlyList<string> Profiles { get; }

    /// <summary>同一份文本的强类型声明（唯一解析产物；null = 装载失败/旧快照）。</summary>
    public SurfaceProgramDeclaration? Program { get; init; }

    private SurfaceMaterialTable? _materialTable;

    /// <summary>材质表（从 <see cref="Program"/> 构建一次并缓存；未装配 ⇒ 空表）。</summary>
    public SurfaceMaterialTable MaterialTable
        => _materialTable ??= SurfaceMaterialTable.From(Program ?? SurfaceProgramDeclaration.Empty);

    /// <summary>测试专用构造（受 <c>InternalsVisibleTo</c> 约束；生产唯一入口 = <see cref="SurfaceDeclarationLoader"/>）。</summary>
    internal static SurfaceDeclarationSnapshot CreateForTests(SurfaceProgramDeclaration program)
    {
        ArgumentNullException.ThrowIfNull(program);
        return new SurfaceDeclarationSnapshot(
            program.Fingerprint,
            program.ActiveProfile,
            program.Settings,
            program.Profiles.Keys.ToArray())
        {
            Program = program,
        };
    }
}

/// <summary>装载结果（**三态显式**：接受 / 缺失 / 拒绝，禁静默返回旧档）。</summary>
/// <param name="Snapshot">快照（缺失时 = <see cref="SurfaceDeclarationSnapshot.Empty"/>）。</param>
/// <param name="Accepted">是否可用于放行。</param>
/// <param name="Reason">原因码（接受时为空串；其余含 <c>code[:detail]</c>）。</param>
public sealed record SurfaceDeclarationLoadResult(
    SurfaceDeclarationSnapshot Snapshot,
    bool Accepted,
    string Reason)
{
    /// <summary>唯一信任分类（宿主只读它，不再解释原因字符串）。</summary>
    public SurfaceDeclarationDisposition Disposition => SurfaceDeclarationPolicy.Classify(Accepted, Reason);

    /// <summary>是否缺失（分发态未带声明；不阻断但必须可见降级）。</summary>
    public bool IsAbsent => Disposition == SurfaceDeclarationDisposition.Absent;

    /// <summary>是否拒绝（存在但不可信；必须阻断）。</summary>
    public bool IsRejected => SurfaceDeclarationPolicy.IsFatal(Disposition);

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
