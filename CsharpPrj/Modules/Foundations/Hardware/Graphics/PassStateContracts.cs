using System;
using System.Collections.Generic;

namespace Modules.Hardware.Graphics;

/// <summary>
/// 一个 pass 需要的管线状态：深度/混合/剔除/采样四维必须同时给出。
/// <para>拆成逐维 setter 会让「某项状态由哪个 pass 决定」重新退化成执行序的副产品，
/// 因此本类型只承载一份完整声明，不提供逐维写入入口。</para>
/// <para>状态值以整型码承载：深度/混合/采样枚举仍属产品工程，Frame 不复制第二份枚举值；
/// 非法码由 sink 实现侧的枚举转换显式抛出，不静默降级。</para>
/// </summary>
public readonly record struct PassState(
    int DepthMode,
    int BlendMode,
    bool BackfaceCulling,
    int SamplerMode);

/// <summary>
/// pass 状态的应用出口：四个方法逐项对应帧录制面<b>已有</b>的 setter，不新增能力。
/// </summary>
public interface IPassStateSink
{
    void SetDepthMode(int mode);

    void SetBlendMode(int mode);

    void SetBackfaceCulling(bool enabled);

    void SetSampler(int slot, int mode);
}

/// <summary>
/// pass 状态声明表：pass 身份 → <see cref="PassState"/>。执行期在 pass 之前按声明应用，
/// 使「不透明 pass 的状态」不再来自「天空 pass 尾部顺手复位」这类跨 pass 副作用。
/// <para>未声明的 pass 一应用即抛：静默沿用上一 pass 的状态正是本机制要消除的耦合。</para>
/// <para>状态写法只有一份来源 = 本表；应用只有一处 = <see cref="Apply"/>。</para>
/// </summary>
public sealed class PassStatePlan
{
    /// <summary>采样语义槽位：声明面只覆盖槽 0（帧录制面的单采样槽）。</summary>
    public const int SamplerSlot = 0;

    private readonly Dictionary<PassKey, PassState> _passes = new();

    /// <summary>用复位状态（= 帧上下文默认）构造空声明表。</summary>
    public PassStatePlan(in PassState resetState) => ResetState = resetState;

    /// <summary>资源复位边界应用的状态（上下文默认）。</summary>
    public PassState ResetState { get; }

    /// <summary>声明一个 pass 的状态（注册期完成，执行期不再改；重复声明以后者为准）。</summary>
    public PassStatePlan Declare(PassKey pass, in PassState state)
    {
        _passes[pass] = state;
        return this;
    }

    public bool IsDeclared(PassKey pass) => _passes.ContainsKey(pass);

    /// <summary>读取声明；未声明即抛（调用方不得用「沿用上一状态」兜底）。</summary>
    public PassState StateOf(PassKey pass)
        => _passes.TryGetValue(pass, out var state)
            ? state
            : throw new InvalidOperationException(
                $"pass '{pass.Name}' 未声明管线状态；已声明=[{string.Join(",", _passes.Keys)}]");

    /// <summary>执行 pass 之前应用它的声明状态。</summary>
    public void Apply(IPassStateSink sink, PassKey pass)
    {
        ArgumentNullException.ThrowIfNull(sink);
        Write(sink, StateOf(pass));
    }

    /// <summary>资源复位边界：应用上下文默认状态。</summary>
    public void ApplyReset(IPassStateSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        Write(sink, ResetState);
    }

    private static void Write(IPassStateSink sink, in PassState state)
    {
        sink.SetDepthMode(state.DepthMode);
        sink.SetBlendMode(state.BlendMode);
        sink.SetBackfaceCulling(state.BackfaceCulling);
        sink.SetSampler(SamplerSlot, state.SamplerMode);
    }
}
