namespace MathematicalAlgorithms.Foundation;

/// <summary>
/// 长度（cm）的边界类型：只用于公开 API 与配置边界，内层循环仍用裸 <c>float</c>（cm）。
/// 不要把它传进每帧热路径——多一层包装不换来精度。
/// </summary>
public readonly record struct LengthCm(float Value)
{
    public float ToMeters() => Units.CmToMeters(Value);

    public static LengthCm FromMeters(float meters) => Units.Meters(meters);
}

/// <summary>角度（rad）的边界类型：只用于公开 API 与配置边界。</summary>
public readonly record struct AngleRad(float Value)
{
    private const float DegreesPerRadian = 180f / MathF.PI;

    public float ToDegrees() => Value * DegreesPerRadian;

    public static AngleRad FromDegrees(float degrees) => new(degrees / DegreesPerRadian);
}

/// <summary>
/// 单位契约（L0 唯一换算点）：内部世界单位为厘米，1 格 = 1 cm；米只出现在配置与 UI。
/// <para>业务代码禁写 <c>* 100</c> / <c>/ 100</c> 字面量；换算一律经本类。</para>
/// </summary>
public static class Units
{
    /// <summary>1 米 = 100 厘米（内部世界单位）。</summary>
    public const int CmPerMeter = 100;

    public static LengthCm Meters(float meters) => new(meters * CmPerMeter);

    public static float MetersToCm(float meters) => meters * CmPerMeter;

    public static float CmToMeters(float cm) => cm / CmPerMeter;

    public static float ToMeters(in LengthCm value) => CmToMeters(value.Value);
}
