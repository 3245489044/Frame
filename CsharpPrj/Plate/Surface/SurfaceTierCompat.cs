#nullable enable

using System;
using System.Collections.Generic;

namespace UiBackend;

/// <summary>
/// 档位兼容桥（**唯一档位序常量点**）。
/// <para>目标形态是声明 <c>materials[].tiers[].order</c>；在声明表可用之前，生产代码不得再写
/// 档位枚举字面量，只能经本桥换算。删除本类的条件：所有调用方改为读
/// <c>SurfaceTierRef.Order</c>，且 <see cref="GlassTier"/> 只剩用户输入解析器使用。</para>
/// </summary>
public static class SurfaceTierCompat
{
    /// <summary>最低可达档的序（未达层 = -1）。</summary>
    public const int MinSupportedOrder = 0;

    /// <summary>当前枚举的最高档序。</summary>
    public const int MaxSupportedOrder = 4;

    /// <summary>是否已达某个玻璃档（<c>Order &gt;= 0</c>）。</summary>
    /// <param name="tier">档位。</param>
    public static bool IsSupported(GlassTier tier) => (int)tier >= MinSupportedOrder;

    /// <summary>是否为显式未达层。</summary>
    /// <param name="tier">档位。</param>
    public static bool IsUnsupported(GlassTier tier) => tier == GlassTier.Unsupported;

    /// <summary>档位 → 序（未达层 = -1）。</summary>
    /// <param name="tier">档位。</param>
    public static int OrderOf(GlassTier tier) => (int)tier;

    /// <summary>序 → 档位（越过枚举域 ⇒ <see cref="GlassTier.Unsupported"/>，**不再静默夹到最高档**）。</summary>
    /// <param name="order">档位序。</param>
    public static GlassTier FromOrder(int order)
        => order < MinSupportedOrder || order > MaxSupportedOrder ? GlassTier.Unsupported : (GlassTier)order;

    /// <summary>档位 id（<c>tN</c>，N ≥ 0；非法/缺省 = -1）。新增档位不需要改本方法。</summary>
    /// <param name="tierId">档位 id。</param>
    public static int OrderOfId(string? tierId)
    {
        if (string.IsNullOrWhiteSpace(tierId)) return -1;
        var text = tierId.Trim();
        if (text.Length < 2 || (text[0] != 't' && text[0] != 'T')) return -1;
        return int.TryParse(text.AsSpan(1), out var order) && order >= MinSupportedOrder ? order : -1;
    }

    /// <summary>全部可达档（升序；供遍历，禁止在各调用点各写一遍 <c>T0..T4</c> 数组）。</summary>
    public static IReadOnlyList<GlassTier> SupportedTiers { get; } = CreateSupportedTiers();

    private static IReadOnlyList<GlassTier> CreateSupportedTiers()
    {
        var tiers = new GlassTier[MaxSupportedOrder - MinSupportedOrder + 1];
        for (var i = 0; i < tiers.Length; i++) tiers[i] = (GlassTier)(MinSupportedOrder + i);
        return tiers;
    }
}
