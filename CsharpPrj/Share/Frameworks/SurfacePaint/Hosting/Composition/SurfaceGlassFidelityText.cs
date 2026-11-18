#nullable enable

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 玻璃兑现等级的**唯一词表**：<c>exact</c> / <c>emulated</c> / <c>opaque</c> / <c>none</c> / <c>unknown</c>。
/// <para>为什么单列：这五个词同时出现在日志、健康快照与用例断言里；此前只在合成器内联拼写，
/// 一处改词另一处不跟（2026-11-18 现场同进程出现 unknown / emulated / none 三个结论）。</para>
/// <para>语义边界：<c>unknown</c> = 从未合成 / 缺交付表（无证据）；<c>none</c> = 合成过但本帧没有玻璃像素。
/// 二者不可合并，否则「没跑过」与「跑了但没兑现」同形，断言只能读到默认值。</para>
/// </summary>
public static class SurfaceGlassFidelityText
{
    /// <summary>声明光学全兑现。</summary>
    public const string Exact = "exact";

    /// <summary>只能近似（含 CPU 回退 / 部分光学缺项）。</summary>
    public const string Emulated = "emulated";

    /// <summary>没有玻璃像素（规格不支持或缺算路）。</summary>
    public const string Opaque = "opaque";

    /// <summary>合成过但本帧没有可产面卡 / 失败拍。</summary>
    public const string None = "none";

    /// <summary>从未合成 / 缺交付表（无证据）。</summary>
    public const string Unknown = "unknown";
}
