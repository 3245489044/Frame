namespace Modules.Hardware.Shader;

/// <summary>
/// 顶点 + 像素两阶段的唯一装配点。
/// <para>
/// 设备创建需要三样东西：VS 文本、PS 文本、布局门禁的期望集。三者在这里一次性从
/// <see cref="ShaderStage"/> 派生，因此「声明了什么」与「门禁期望什么」不会漂移。
/// </para>
/// </summary>
public sealed class ShaderProgram
{
    public ShaderProgram(ShaderStage vertex, ShaderStage pixel)
    {
        ArgumentNullException.ThrowIfNull(vertex);
        ArgumentNullException.ThrowIfNull(pixel);

        Vertex = vertex;
        Pixel = pixel;

        // 文本只生成一次：同一程序对象被复用时，逐字节相同。
        VertexSource = vertex.Emit();
        PixelSource = pixel.Emit();

        // 空源码必须在装配点拒绝：空模块会被下游编译成"全 null 着色器"却仍返回成功，
        // 症状要到某一帧画不出东西才暴露（D3D11 侧只看到 0 字节输入，不是它的错）。
        if (string.IsNullOrWhiteSpace(VertexSource) || string.IsNullOrWhiteSpace(PixelSource))
        {
            throw new InvalidOperationException(
                "着色器程序源码为空："
                + $"vertex={(string.IsNullOrWhiteSpace(VertexSource) ? "empty" : "ok")}, "
                + $"pixel={(string.IsNullOrWhiteSpace(PixelSource) ? "empty" : "ok")}；"
                + "空模块不得构造出“成功”的程序");
        }

        Layouts = Union(vertex.Consumes, pixel.Consumes);
    }

    public ShaderStage Vertex { get; }
    public ShaderStage Pixel { get; }
    public string VertexSource { get; }
    public string PixelSource { get; }

    /// <summary>两阶段消费缓冲的并集（按首次出现顺序去重），用作布局门禁的期望集。</summary>
    public IReadOnlyList<ConstantBufferLayout> Layouts { get; }

    private static ConstantBufferLayout[] Union(
        IReadOnlyList<ConstantBufferLayout> vertex, IReadOnlyList<ConstantBufferLayout> pixel)
    {
        var seen = new Dictionary<string, ConstantBufferLayout>(StringComparer.Ordinal);
        var result = new List<ConstantBufferLayout>(vertex.Count + pixel.Count);

        foreach (var layout in vertex.Concat(pixel))
        {
            if (seen.TryGetValue(layout.Name, out var prior))
            {
                if (!prior.HasSameShape(layout))
                {
                    throw new ArgumentException(
                        $"跨阶段缓冲 '{layout.Name}' 结构不一致（register={prior.Register}/size={prior.Size} "
                        + $"与 register={layout.Register}/size={layout.Size}）");
                }

                continue;
            }

            seen.Add(layout.Name, layout);
            result.Add(layout);
        }

        return result.ToArray();
    }
}
