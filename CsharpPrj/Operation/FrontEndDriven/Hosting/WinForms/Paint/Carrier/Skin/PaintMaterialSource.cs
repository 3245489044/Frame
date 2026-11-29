#nullable enable

using System;
using System.Collections.Generic;
using System.Windows.Forms;
using FrontEndDriven.Kernel;
using Share.SurfacePaint.Compat;

namespace FrontEndDriven.WinForms.Paint.Carrier.Skin;

/// <summary>
/// 帧内核材质/降级来源的唯一实现：把装饰器（材质与面档）与光样诊断（进程级降级原因）
/// 读成内核可用的结构事实。
/// <para>Kernel 只持有 <see cref="IUiMaterialSource"/>；本类是它在宿主侧的唯一适配器，
/// 不含判定（判定单源 = <c>SkinDecorator.DescribeDegradation</c>）。</para>
/// </summary>
internal sealed class PaintMaterialSource : IUiMaterialSource
{
    internal static readonly PaintMaterialSource Instance = new();

    public bool TryGet(Control control, out UiMaterialBinding binding)
    {
        binding = default;
        var material = SkinDecorator.MaterialOf(control);
        if (material is null)
            return false;

        SkinDecorator.TryGetDegradation(control, material, out var step, out var reason);
        binding = new UiMaterialBinding(material.MaterialId, step, reason);
        return true;
    }

    public IReadOnlyDictionary<string, int> LightDegradedByReason()
    {
        var counts = SkinDiagnostics.LightDegradedCounts;
        if (counts.Count == 0)
            return EmptyCounts;

        var byReason = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var entry in counts.Values)
        {
            if (string.IsNullOrEmpty(entry.Reason)) continue;
            byReason.TryGetValue(entry.Reason, out var existing);
            byReason[entry.Reason] = existing + entry.Count;
        }

        return byReason;
    }

    private static readonly IReadOnlyDictionary<string, int> EmptyCounts =
        new Dictionary<string, int>(StringComparer.Ordinal);
}
