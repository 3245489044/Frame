#nullable enable

using System.Drawing;
using System.Runtime.CompilerServices;
using FrameworkAbstractions.ComponentRegistry;
using FrontEndDriven.Abstractions;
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
            values.PointerEnabled);
    }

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
    public bool OwnerDrawEnabled
    {
        get => SkinDecorator.Enabled;
        set => SkinDecorator.Enabled = value;
    }

    /// <inheritdoc />
    public void SetEngineLight(SurfaceLightLook look) => SurfaceLightPump.Look = look;

    /// <inheritdoc />
    public void RefreshAttached() => SkinDecorator.RefreshAttached();

    /// <inheritdoc />
    public void DisableOwnerDraw() => SkinDecorator.Disable();
}

/// <summary>
/// 外观端口的组合根登记（程序集级一次）：Share 侧只认端口，本程序集负责给出实现。
/// <para>为什么在模块初始化：切档/装配的首次调用可能发生在任何宿主步骤之前，登记必须先于它；
/// 处理器只做两次静态引用赋值与端口宿主自接线（幂等、不抛，不产生 CLR 级初始化故障）。</para>
/// </summary>
internal static class WinFormsSurfaceAppearancePorts
{
    [ModuleInitializer]
    internal static void Register()
    {
        SurfaceAppearancePorts.Preferences = WinFormsSurfacePreferenceStore.Instance;
        SurfaceAppearancePorts.InstallTarget = WinFormsSurfaceInstallTarget.Instance;
        // 兼容层日志/字体缺省的唯一注入点仍是端口宿主静态构造；装配器不再兼任组合根（R8）。
        WinFormsSurfacePorts.Configure();
    }
}
