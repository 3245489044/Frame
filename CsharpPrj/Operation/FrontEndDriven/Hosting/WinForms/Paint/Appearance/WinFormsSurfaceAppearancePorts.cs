#nullable enable

using System.Drawing;
using System.Threading;
using FrameworkAbstractions.ComponentRegistry;
using FrontEndDriven.Abstractions;
using FrontEndDriven.WinForms.Paint.Carrier.Present;
using FrontEndDriven.WinForms.Paint.Carrier.Refresh;
using FrontEndDriven.WinForms.Paint.Carrier.Skin;
using FrontEndDriven.WinForms.Paint.Kernel;
using FrontEndDriven.WinForms.Paint.Ports;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Appearance;
using UiBackend;

namespace FrontEndDriven.WinForms.Paint.Appearance;

/// <summary>
/// <see cref="ISurfacePreferenceStore"/> 的 WinForms 实现：存储形状（<c>surface</c> 优先、旧 <c>panels</c> 兜底）
/// 与落盘仍由 <see cref="SurfaceQualitySettings"/> / <see cref="IUiLayoutStateStore"/> 承担，框架侧只拿已解析值。
/// </summary>
internal sealed class WinFormsSurfacePreferenceStore : ISurfacePreferenceStore
{
    internal static readonly WinFormsSurfacePreferenceStore Instance = new();

    private WinFormsSurfacePreferenceStore() { }

    /// <inheritdoc />
    public string? CommittedProfile() => SurfaceQualitySettings.CommittedProfile();

    /// <inheritdoc />
    public string? RequestedProfile() => SurfaceQualitySettings.RequestedProfile();

    /// <inheritdoc />
    public SurfaceQualityOverrides LoadOverrides()
    {
        var values = SurfaceQualitySettings.Load();
        return new SurfaceQualityOverrides(
            values.EngineEnabled,
            values.EngineQuality,
            values.Tier,
            values.AmbientEnabled,
            values.RadialAlpha,
            values.EdgeWidth,
            values.PointerEnabled)
        {
            WallpaperId = values.WallpaperId,
            FaceFillAlpha = values.FaceFillAlpha,
            ControlFillAlpha = values.ControlFillAlpha,
            CardFillAlpha = values.CardFillAlpha
        };
    }

    /// <inheritdoc />
    public string? WallpaperId() => SurfaceQualitySettings.ReadWallpaper();

    /// <inheritdoc />
    public void CommitWallpaper(string? id) => SurfaceQualitySettings.WriteWallpaper(id);

    /// <inheritdoc />
    public void CommitSelection(string profile, string fingerprint)
    {
        var store = AppServiceProvider.Resolve<IUiLayoutStateStore>();
        store?.SetSurfaceSelection(profile, fingerprint);
        store?.Flush();
    }
}

/// <summary>
/// <see cref="ISurfaceInstallTarget"/> 的 WinForms 实现（**owner-draw 开关的唯一写点**）。
/// <para>成员实现全部不抛：失败以 false/原因交回事务，回滚仍由 <see cref="SurfaceAppearanceSwitch"/> 负责。</para>
/// </summary>
internal sealed class WinFormsSurfaceInstallTarget : ISurfaceInstallTarget
{
    internal static readonly WinFormsSurfaceInstallTarget Instance = new();

    private WinFormsSurfaceInstallTarget() { }

    /// <inheritdoc />
    public string PropertyChannelId => WinFormsPropertyProjector.ChannelId;

    /// <inheritdoc />
    public int DefaultPageFillArgb => SystemColors.Control.ToArgb();

    /// <inheritdoc />
    public Card.Contract.Plan.IUiSurfaceDecisionSource? SurfaceDecisions
        => FrontEndDriven.WinForms.Paint.Carrier.Planning.UiSurfaceDecisionAccess.Current;

    /// <inheritdoc />
    public bool OwnerDrawEnabled
    {
        get => SkinDecorator.Enabled;
        set => SkinDecorator.SetEnabled(value);
    }

    /// <inheritdoc />
    public void SetEngineLight(SurfaceLightLook look) => SurfaceLightPump.Look = look;

    /// <inheritdoc />
    public void RefreshAttached()
    {
        SkinDecorator.RefreshAttached();
        // 换壁纸/换档后玻璃仍会折射旧背景：内容版本必须前移，下一拍必重采（不等 2s 节流）。
        SurfaceWindowBackdropSource.NotifyAllContentChanged();
    }

    /// <inheritdoc />
    public void DisableOwnerDraw() => SkinDecorator.Disable();
}

/// <summary>
/// 外观端口的组合根接线（**宿主装配期显式调用**，不再用程序集级 <c>[ModuleInitializer]</c>）。
/// <para>
/// 为什么必须是显式调用：端口定位是"绕不过去、顺序可控"的边界；模块初始化器会在任何引用本程序集的
/// 进程里、在任何宿主步骤之前自动执行，加载顺序不可控，且与端口的显式接线语义自相矛盾。
/// </para>
/// <para>
/// 调用契约：宿主组合根在**任何**外观装配/切档之前调用一次（幂等、不抛）。
/// 当前调用点：<c>FileDriven.Execution.FrameworkInitializer.Initialize</c> 顶部。
/// </para>
/// </summary>
public static class WinFormsSurfaceAppearancePorts
{
    private static int _registered;

    /// <summary>把本程序集的外观实现登记到 Share 侧端口（幂等）。</summary>
    public static void Register()
    {
        if (Interlocked.Exchange(ref _registered, 1) != 0) return;

        SurfaceAppearancePorts.Preferences = WinFormsSurfacePreferenceStore.Instance;
        SurfaceAppearancePorts.InstallTarget = WinFormsSurfaceInstallTarget.Instance;
        // 兼容层日志/字体缺省的唯一注入点仍是端口宿主静态构造；装配器不再兼任组合根（R8）。
        WinFormsSurfacePorts.Configure();
    }
}
