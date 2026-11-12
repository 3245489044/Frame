using System;

namespace Modules.Hardware.Graphics;

/// <summary>
/// 渲染目标形状（宽/高/格式标识/采样数）。
/// <para>「命中同形状即只重绑、不重建」是两条 MSAA 路径（交换链后缓冲 / 离屏目标）共用的判据，
/// 因此以值类型承载：比较即判据，不允许各调用点自行拼字段。</para>
/// </summary>
public readonly record struct RenderTargetShape(int Width, int Height, int FormatId, int SampleCount)
{
    public bool CanReuse(in RenderTargetShape existing) => existing == this;
}

/// <summary>
/// MSAA 解析的顺序约束：解绑输出 → 解析 → 重绑。
/// <para>三步不可换序、不可重复；解析后由下一次绑定接管输出时，<see cref="Rebind"/> 可省略。
/// 顺序由类型推进强制，调用点不再各自复述「源不能同时绑为 RTV」这条不变量。</para>
/// </summary>
public ref struct MultisampleResolveSequence
{
    private bool _unbound;
    private bool _resolved;

    /// <summary>解析前必须解绑全部输出视图。</summary>
    public void Unbind()
    {
        if (_resolved)
        {
            throw new InvalidOperationException("[msaa] 解析已发生，不能再解绑");
        }

        if (_unbound)
        {
            throw new InvalidOperationException("[msaa] 已解绑，不能重复解绑");
        }

        _unbound = true;
    }

    /// <summary>解绑之后才能解析；同一次解析只执行一次。</summary>
    public void Resolve()
    {
        if (!_unbound)
        {
            throw new InvalidOperationException("[msaa] 解析前必须先解绑输出");
        }

        if (_resolved)
        {
            throw new InvalidOperationException("[msaa] 同一次解析不能重复执行");
        }

        _resolved = true;
    }

    /// <summary>重绑只能发生在解析之后。</summary>
    public void Rebind()
    {
        if (!_resolved)
        {
            throw new InvalidOperationException("[msaa] 重绑必须在解析之后");
        }
    }
}
