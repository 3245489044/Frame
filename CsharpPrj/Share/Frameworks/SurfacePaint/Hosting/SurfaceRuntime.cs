#nullable enable

using System;
using System.Linq;
using Share.Conversation.Rendering.Surface;
using Share.Conversation.Rendering.Surface.Contract;
using UiBackend;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 表面运行时（**组合根**）：声明装载 → 材质表 / 档位上限表 → 生命周期/开关的唯一持有者。
/// <para>本类只持有数据；装配动作仍由 <c>SkinAppearanceInstaller</c> 执行，避免把绘制依赖反向拉进本类。</para>
/// </summary>
public sealed class SurfaceRuntime : IDisposable
{
    private static readonly object Gate = new();

    /// <summary>进程内唯一实例（null = 未启动/已释放）。</summary>
    public static SurfaceRuntime? Current { get; private set; }

    private SurfaceRuntime(SurfaceDeclarationSnapshot declaration)
    {
        Declaration = declaration;
        Materials = declaration.MaterialTable;
        Backends = new Share.Conversation.Rendering.Surface.Contract.Backends.SurfaceMaterialBackendCatalog(Materials);
    }

    /// <summary>声明快照（唯一装载产物）。</summary>
    public SurfaceDeclarationSnapshot Declaration { get; }

    /// <summary>材质表（声明 → 材质/档位/能力格）。</summary>
    public SurfaceMaterialTable Materials { get; }

    /// <summary>载体后端目录（按 (carrier, channel) 取后端；未装配 ⇒ 空目录）。</summary>
    public Share.Conversation.Rendering.Surface.Contract.Backends.SurfaceMaterialBackendCatalog Backends { get; }

    /// <summary>强类型程序（未装载 ⇒ Empty，不伪造）。</summary>
    public SurfaceProgramDeclaration Program => Declaration.Program ?? SurfaceProgramDeclaration.Empty;

    /// <summary>owner-draw 是否启用（取代可写静态开关的唯一读取面）。</summary>
    public bool OwnerDrawEnabled { get; private set; }

    /// <summary>按生成物路径启动（指纹不一致 ⇒ null，调用方必须显式降级）。</summary>
    /// <param name="declarationPath">生成物路径。</param>
    /// <param name="committedFingerprint">已提交指纹（null = 不校验）。</param>
    public static SurfaceRuntime? Start(string? declarationPath, string? committedFingerprint = null)
    {
        var result = SurfaceDeclarationLoader.Load(declarationPath, committedFingerprint);
        return result.Accepted ? Publish(result.Snapshot) : null;
    }

    /// <summary>发布一份已装载快照（唯一写入口；替换旧实例并释放它）。</summary>
    /// <param name="snapshot">声明快照。</param>
    public static SurfaceRuntime Publish(SurfaceDeclarationSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var runtime = new SurfaceRuntime(snapshot);
        SurfaceRuntime? previous;
        lock (Gate)
        {
            previous = Current;
            Current = runtime;
        }

        // 旧实例必须释放（订阅/资源），否则每次换档都会悬挂一份。
        previous?.Dispose();
        // 档位上限表与声明同源发布：三处宿主（预算/合成/背板）只读这一份。
        SurfaceTierCapTable.Publish(SurfaceTierCapTable.FromSettings(snapshot.Settings));
        return runtime;
    }

    /// <summary>从已解析程序发布（装配期无文件路径时使用）。</summary>
    /// <param name="program">表面程序。</param>
    /// <param name="fingerprint">声明指纹。</param>
    public static SurfaceRuntime Publish(SurfaceProgramDeclaration program, string? fingerprint = null)
    {
        ArgumentNullException.ThrowIfNull(program);
        // 必须把 Program 派生视图（Settings/ActiveProfile/Profiles）一并带入快照：
        // 用 Empty with { Program = ... } 会丢 settings ⇒ 档位上限表读不到 tier_cap_*，声明形同未接。
        return Publish(new SurfaceDeclarationSnapshot(
            fingerprint ?? program.Fingerprint,
            program.ActiveProfile,
            program.Settings,
            program.Profiles.Keys.ToArray())
        {
            Program = program,
        });
    }

    /// <summary>设置 owner-draw 开关（唯一写点；调用方仍负责标脏）。</summary>
    /// <param name="enabled">是否启用。</param>
    public void MarkOwnerDraw(bool enabled) => OwnerDrawEnabled = enabled;

    /// <summary>重挂通知（装配方订阅后执行真实重挂；本类不反向依赖绘制）。</summary>
    public event Action? Attached;

    /// <summary>通知重挂（不重建表；订阅方按新表重挂已挂控件）。</summary>
    public void RefreshAttached() => Attached?.Invoke();

    /// <summary>释放当前实例（不触碰绘制目录，目录清理仍由装配方负责）。</summary>
    public void Dispose()
    {
        lock (Gate)
        {
            if (ReferenceEquals(Current, this)) Current = null;
        }
    }

    /// <summary>清空当前实例（卸载/测试隔离）；旧实例一并释放。</summary>
    public static void Reset()
    {
        SurfaceRuntime? previous;
        lock (Gate)
        {
            previous = Current;
            Current = null;
        }

        previous?.Dispose();
        SurfaceTierCapTable.Reset();
    }
}
