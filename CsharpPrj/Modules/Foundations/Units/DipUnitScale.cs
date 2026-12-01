#nullable enable

using System;

namespace Modules.Foundations.Units;

/// <summary>
/// 取整策略：显式声明，禁止调用点各自写死 <see cref="Math.Round(double)"/> / <see cref="Math.Ceiling"/>。
/// </summary>
public enum DipRoundingPolicy
{
    /// <summary>最近整数，.5 取偶（渲染侧既有口径）。</summary>
    ToEven = 0,

    /// <summary>最近整数，.5 远离零（布局 DIP→像素既有口径）。</summary>
    AwayFromZero = 1,

    /// <summary>向上取整（布局 像素→DIP 既有口径，保证最小宽不被低估）。</summary>
    Ceiling = 2,
}

/// <summary>
/// DIP ↔ 设备像素的唯一比值与换算载体（BCL-only）。
/// <para>比值单源：<see cref="Scale"/> = <see cref="Dpi"/> / 96，<see cref="InverseScale"/> = 96 / <see cref="Dpi"/>；
/// 96 仅在 <see cref="ContractDpi"/> 声明，消费方禁再写 <c>dpi/96</c> / <c>96/dpi</c>。</para>
/// <para>换算单源：<see cref="DipToPx"/> / <see cref="PxToDip"/>（float 比例）与
/// <see cref="DipToPxExact"/> / <see cref="PxToDipExact"/>（double 精确比值）；整数换算一律经 <see cref="DipRoundingPolicy"/>。</para>
/// <para>为什么保留 float 与 double 两条通道：渲染侧既有实现以 float 比例计算，布局侧以 double 精确比值计算；
/// 为满足「消费方零改动」，比值与取整策略统一、中间精度按消费方既有口径保留，避免迁移期数值漂移。</para>
/// </summary>
public readonly record struct DipUnitScale
{
    /// <summary>DIP 基准 DPI（96 DIP = 1 逻辑英寸）。</summary>
    public const int ContractDpi = 96;

    private DipUnitScale(int dpi)
    {
        Dpi = dpi <= 0 ? ContractDpi : dpi;
        Scale = Dpi / (float)ContractDpi;
        InverseScale = ContractDpi / (float)Dpi;
    }

    /// <summary>归一化设备 DPI（≤0 ⇒ <see cref="ContractDpi"/>）。</summary>
    public int Dpi { get; }

    /// <summary>像素 / DIP（= <see cref="Dpi"/> / 96，float 比例）。</summary>
    public float Scale { get; }

    /// <summary>DIP / 像素（= 96 / <see cref="Dpi"/>，float 比例）。</summary>
    public float InverseScale { get; }

    /// <summary>按设备 DPI 构造（≤0 按 96）。</summary>
    public static DipUnitScale FromDpi(int dpi) => new(dpi);

    /// <summary>按设备 DPI 构造（浮点入参取最近整数；NaN/Inf/≤0 按 96）。</summary>
    public static DipUnitScale FromDpi(float dpi)
    {
        if (float.IsNaN(dpi) || float.IsInfinity(dpi) || dpi <= 0f) return new(ContractDpi);
        return new((int)Math.Round(dpi));
    }

    /// <summary>DIP → 像素（float 比例，不取整）。</summary>
    public float DipToPx(float dip) => dip * Scale;

    /// <summary>像素 → DIP（float 比例，不取整）。</summary>
    public float PxToDip(float px) => px * InverseScale;

    /// <summary>DIP → 整数像素（float 比例 + 显式取整策略）。</summary>
    public int DipToPxRounded(float dip, DipRoundingPolicy policy) => RoundToInt(dip * Scale, policy);

    /// <summary>像素 → 整数 DIP（float 比例 + 显式取整策略）。</summary>
    public int PxToDipRounded(float px, DipRoundingPolicy policy) => RoundToInt(px * InverseScale, policy);

    /// <summary>DIP → 像素（double 精确比值，不取整）。</summary>
    public double DipToPxExact(double dip) => dip * Dpi / (double)ContractDpi;

    /// <summary>像素 → DIP（double 精确比值，不取整）。</summary>
    public double PxToDipExact(double px) => px * ContractDpi / (double)Dpi;

    /// <summary>DIP → 整数像素（double 精确比值 + 显式取整策略）。</summary>
    public int DipToPxRoundedExact(double dip, DipRoundingPolicy policy) => RoundToInt(DipToPxExact(dip), policy);

    /// <summary>像素 → 整数 DIP（double 精确比值 + 显式取整策略）。</summary>
    public int PxToDipRoundedExact(double px, DipRoundingPolicy policy) => RoundToInt(PxToDipExact(px), policy);

    /// <summary>取整策略唯一实现：所有整数换算都经本方法。</summary>
    public static int RoundToInt(double value, DipRoundingPolicy policy) => policy switch
    {
        DipRoundingPolicy.Ceiling => (int)Math.Ceiling(value),
        DipRoundingPolicy.AwayFromZero => (int)Math.Round(value, MidpointRounding.AwayFromZero),
        _ => (int)Math.Round(value),
    };
}
