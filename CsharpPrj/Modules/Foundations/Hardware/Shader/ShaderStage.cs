namespace Modules.Hardware.Shader;

/// <summary>
/// 一个着色器阶段的完整描述：<b>阶段正文 + 它消费的常量缓冲</b>。
/// <para>
/// 声明与消费同源：<see cref="Emit"/> 只从 <see cref="Consumes"/> 发射 <see cref="ConstantBufferLayout.EmitDeclaration"/>，
/// 不存在「第二个注入入口」。因此「正文可能引用某缓冲的字段」与「该阶段文本里存在该缓冲声明」
/// 由同一个对象承载——手工决定「注不注入」这件事在类型上无法表达。
/// </para>
/// <para>
/// 构造期校验：<see cref="Consumes"/> 里同名缓冲必须结构一致（寄存器/大小），否则同一段声明会产出两种形状。
/// </para>
/// </summary>
public sealed class ShaderStage
{
    public ShaderStage(string name, ShaderModule body, params ConstantBufferLayout[] consumes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(consumes);

        Name = name;
        Body = body;
        Consumes = Distinct(consumes);
    }

    /// <summary>阶段名（诊断用，如 <c>SurfaceVertex</c>）。</summary>
    public string Name { get; }

    /// <summary>阶段正文（不含任何常量缓冲声明）。</summary>
    public ShaderModule Body { get; }

    /// <summary>本阶段消费的常量缓冲布局，按声明顺序；声明文本由 <see cref="Emit"/> 统一注入。</summary>
    public IReadOnlyList<ConstantBufferLayout> Consumes { get; }

    /// <summary>
    /// 生成阶段源码：先按 <see cref="Consumes"/> 顺序注入声明，再拼正文。
    /// <para>调用方（设备创建）拿到的文本里，声明是否存在的唯一决定因素就是 <see cref="Consumes"/>。</para>
    /// </summary>
    public string Emit(bool lineDirectives = true)
    {
#if DEBUG
        // 零成本粗筛（仅 DEBUG，不进 Release）：正文自带 cbuffer 声明说明声明来源被绕开了。
        foreach (var section in Body.Sections)
        {
            if (section.Text.Contains("cbuffer", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"阶段 '{Name}' 正文自带 cbuffer 声明：声明必须由 ShaderStage.Consumes 注入");
            }
        }
#endif

        var module = new ShaderModule(Name);
        foreach (var layout in Consumes)
            module.Add(layout.Source, 1, layout.EmitDeclaration());

        foreach (var section in Body.Sections)
            module.Add(section.Origin, section.Line, section.Text);

        return module.Emit(lineDirectives);
    }

    private static ConstantBufferLayout[] Distinct(ConstantBufferLayout[] consumes)
    {
        var seen = new Dictionary<string, ConstantBufferLayout>(consumes.Length, StringComparer.Ordinal);
        var result = new List<ConstantBufferLayout>(consumes.Length);

        foreach (var layout in consumes)
        {
            ArgumentNullException.ThrowIfNull(layout, nameof(consumes));

            if (seen.TryGetValue(layout.Name, out var prior))
            {
                if (!prior.HasSameShape(layout))
                {
                    throw new ArgumentException(
                        $"阶段内缓冲 '{layout.Name}' 出现两种结构（register={prior.Register}/size={prior.Size} "
                        + $"与 register={layout.Register}/size={layout.Size}），无法确定唯一的 HLSL 声明",
                        nameof(consumes));
                }

                continue;
            }

            seen.Add(layout.Name, layout);
            result.Add(layout);
        }

        return result.ToArray();
    }
}
