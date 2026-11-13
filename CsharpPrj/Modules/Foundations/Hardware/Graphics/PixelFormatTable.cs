using System;
using System.Collections.Generic;

namespace Modules.Hardware.Graphics;

/// <summary>像素/资源格式的用途位：表按「格式 × 用途」判定是否可用，后端不再各自写格式分支。</summary>
[Flags]
public enum PixelFormatUse
{
    None = 0,

    /// <summary>顶点输入布局（Input Assembler 读顶点属性）。</summary>
    VertexInput = 1 << 0,

    /// <summary>着色器资源视图（可被着色器采样）。</summary>
    ShaderResourceView = 1 << 1,

    /// <summary>纹理上传（CPU 初始数据 / 动态 Map 写入）。</summary>
    TextureUpload = 1 << 2,

    /// <summary>交换链后缓冲。</summary>
    SwapChain = 1 << 3,

    /// <summary>渲染目标视图。</summary>
    RenderTarget = 1 << 4,
}

/// <summary>平台中立的像素格式标识：后端负责把它编码成自家原生格式，不在本层出现后端枚举。</summary>
public enum PixelFormatId
{
    R32Float,
    R32G32Float,
    R32G32B32Float,
    Rgba32Float,
    Rgba8UNorm,
}

/// <summary>格式表的一行：某格式允许的用途集合。</summary>
public readonly record struct PixelFormatCapability(PixelFormatId Format, PixelFormatUse Supported)
{
    /// <summary>该行是否允许 <paramref name="use"/>（多用途按合取判定）。</summary>
    public bool Supports(PixelFormatUse use) => (Supported & use) == use;

    public override string ToString()
    {
        var supported = new List<string>();
        var unsupported = new List<string>();
        foreach (var (use, name) in PixelFormatTable.Columns)
        {
            (Supports(use) ? supported : unsupported).Add(name);
        }

        return $"{Format}[支持:{string.Join("/", supported)}; 不支持:{string.Join("/", unsupported)}]";
    }
}

/// <summary>
/// 格式能力的唯一判定表：每个后端消费者只查本表，不得再持有自己的格式 switch。
/// <para>表的行数 == 对外支持的格式数；新增格式 = 增一行，缺行即未知格式（显式抛出，不静默回落）。</para>
/// </summary>
public static class PixelFormatTable
{
    /// <summary>用途列（顺序即 <see cref="PixelFormatCapability.ToString"/> 的输出顺序）。</summary>
    public static IReadOnlyList<(PixelFormatUse Use, string Name)> Columns { get; } = new[]
    {
        (PixelFormatUse.VertexInput, "顶点输入"),
        (PixelFormatUse.ShaderResourceView, "着色器资源视图"),
        (PixelFormatUse.TextureUpload, "纹理上传"),
        (PixelFormatUse.SwapChain, "交换链"),
        (PixelFormatUse.RenderTarget, "渲染目标"),
    };

    private const PixelFormatUse All =
        PixelFormatUse.VertexInput | PixelFormatUse.ShaderResourceView | PixelFormatUse.TextureUpload |
        PixelFormatUse.SwapChain | PixelFormatUse.RenderTarget;

    // 能力事实：三通道 32 位格式只被图形 API 接受为顶点属性，不能创建纹理资源（采样/上传/渲染目标/交换链均不可）。
    private const PixelFormatUse Float32Texture =
        PixelFormatUse.VertexInput | PixelFormatUse.ShaderResourceView | PixelFormatUse.TextureUpload |
        PixelFormatUse.RenderTarget;

    private static readonly PixelFormatCapability[] Entries =
    {
        new(PixelFormatId.R32Float, Float32Texture),
        new(PixelFormatId.R32G32Float, Float32Texture),
        new(PixelFormatId.R32G32B32Float, PixelFormatUse.VertexInput),
        new(PixelFormatId.Rgba32Float, Float32Texture),
        new(PixelFormatId.Rgba8UNorm, All),
    };

    /// <summary>表行（供正对照与诊断枚举；行序即格式顺序）。</summary>
    public static IReadOnlyList<PixelFormatCapability> Rows => Entries;

    /// <summary>取格式行；表中没有该格式即抛（不回落默认行）。</summary>
    public static PixelFormatCapability Get(PixelFormatId format)
    {
        foreach (var row in Entries)
        {
            if (row.Format == format)
                return row;
        }

        throw new ArgumentOutOfRangeException(nameof(format), format, "格式表中没有该格式");
    }

    /// <summary>该格式是否允许某用途。</summary>
    public static bool Supports(PixelFormatId format, PixelFormatUse use) => Get(format).Supports(use);
}
