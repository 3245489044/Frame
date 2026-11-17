#nullable enable

using System;
using System.Collections.Generic;
using Card.Contract.Ports;
using Card.Visual;
using FrontEndDriven.WinForms.Paint.Kernel;

namespace FrontEndDriven.WinForms.Paint.Carrier.UiPorts;

/// <summary>
/// WinForms 用户态端口（<see cref="IUserPreferencePort"/> 的唯一实现）：只把**已在 Card 声明白名单内**的
/// 已提交选择交给组合根，解析/值域/默认值全部留在 Card。
/// <para>为什么只给 <c>active_profile</c>：当前 Card 声明只登记了该键的覆盖；把未登记键塞进计划会在
/// <c>UiPlanResolver</c> 处 fail-fast（未列出 ≠ 允许）。壁纸/alpha 覆盖随材质声明批次一起迁移。</para>
/// </summary>
internal sealed class WinFormsUserPreferencePort : IUserPreferencePort
{
    /// <summary>进程唯一实例（只读已提交状态，无生命周期）。</summary>
    internal static WinFormsUserPreferencePort Instance { get; } = new();

    private WinFormsUserPreferencePort() { }

    /// <inheritdoc />
    public string? Read(string key) => ReadAll().TryGetValue(key, out var value) ? value : null;

    /// <inheritdoc />
    public IReadOnlyDictionary<string, string> ReadAll()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);

        // 启动装配的唯一依据 = 已提交档（surface.selection）；未提交 ⇒ 不给覆盖，Card 回落到声明 active_profile。
        var profile = SurfaceQualitySettings.CommittedProfile();
        if (!string.IsNullOrWhiteSpace(profile))
        {
            map[UiDeclarationVocabulary.PipelineKey.ActiveProfile] = profile.Trim();
        }

        return map;
    }
}
