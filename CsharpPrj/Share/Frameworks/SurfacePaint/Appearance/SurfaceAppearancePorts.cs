#nullable enable

using System;

namespace Share.SurfacePaint.Appearance;

/// <summary>
/// 外观切档的两个端口（组合根注入一次；框架侧只读）。
/// <para>注入点 = 载体程序集的组合根；未注入 ⇒ 切档/装配显式失败（禁静默假装生效）。</para>
/// </summary>
public static class SurfaceAppearancePorts
{
    /// <summary>用户态偏好存储（档 / 覆盖项）。</summary>
    public static ISurfacePreferenceStore? Preferences { get; set; }

    /// <summary>载体安装目标（owner-draw / 重挂 / 卸载 / 载体能力）。</summary>
    public static ISurfaceInstallTarget? InstallTarget { get; set; }

    /// <summary>取偏好存储；未注入 ⇒ 抛（fail-fast，不静默）。</summary>
    internal static ISurfacePreferenceStore RequirePreferences()
        => Preferences ?? throw new InvalidOperationException(
            "ISurfacePreferenceStore 未注入：外观切档须由载体组合根先注册 SurfaceAppearancePorts.Preferences。");

    /// <summary>取安装目标；未注入 ⇒ 抛（fail-fast，不静默）。</summary>
    internal static ISurfaceInstallTarget RequireInstallTarget()
        => InstallTarget ?? throw new InvalidOperationException(
            "ISurfaceInstallTarget 未注入：外观装配须由载体组合根先注册 SurfaceAppearancePorts.InstallTarget。");
}
