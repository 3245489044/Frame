using System;
using System.Collections.Generic;

namespace Modules.Hardware.Graphics;

/// <summary>一帧提交顺序中的一步种类。</summary>
public enum PassStepKind
{
    /// <summary>一个渲染 pass。</summary>
    Pass = 0,

    /// <summary>pass 之间的资源复位边界（解绑视图/恢复采样器等），不携带 pass 身份。</summary>
    ResourceReset = 1,
}

/// <summary>顺序中的一步。pass 身份直接复用 <see cref="PassKey"/>，不另立标识。</summary>
public readonly record struct PassStep(PassStepKind Kind, PassKey Pass)
{
    /// <summary>构造一个 pass 步骤。</summary>
    public static PassStep For(PassKey pass) => new(PassStepKind.Pass, pass);

    /// <summary>资源复位边界（不携带 pass 身份）。</summary>
    public static PassStep ResetBoundary => new(PassStepKind.ResourceReset, default);

    public override string ToString() => Kind == PassStepKind.Pass ? Pass.Name : nameof(PassStepKind.ResourceReset);
}

/// <summary>顺序违规：编号与说明由宿主策略给出，Frame 只透传、不解释语义。</summary>
public readonly record struct PassOrderViolation(string Id, string Description);

/// <summary>
/// 顺序求值视图。注册期传入已注册步骤，执行期传入已执行步骤——同一份策略因此同时覆盖两个时点。
/// </summary>
public readonly struct PassOrderView
{
    private readonly IReadOnlyList<PassStep>? _steps;

    public PassOrderView(IReadOnlyList<PassStep>? steps, bool resourceResetSeen)
    {
        _steps = steps;
        ResourceResetSeen = resourceResetSeen;
    }

    public IReadOnlyList<PassStep> Steps => _steps ?? Array.Empty<PassStep>();

    /// <summary>当前视图下是否已出现资源复位边界。</summary>
    public bool ResourceResetSeen { get; }

    public bool Contains(PassKey pass)
    {
        var steps = Steps;
        for (var i = 0; i < steps.Count; i++)
        {
            if (steps[i].Kind == PassStepKind.Pass && steps[i].Pass == pass)
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// 顺序策略：宿主声明顺序不变量（编号 + 说明），Frame 只求值。
/// <para>注册期与执行期共用同一实现，避免两套条件表达式漂移。</para>
/// </summary>
public interface IPassOrderPolicy
{
    /// <summary>候选 pass 是否可落在当前视图之后；返回 null 表示合法。</summary>
    PassOrderViolation? CheckPass(PassKey candidate, in PassOrderView view);

    /// <summary>资源复位边界是否可落在当前视图之后；返回 null 表示合法。</summary>
    PassOrderViolation? CheckResourceReset(in PassOrderView view);
}

/// <summary>
/// 一帧 pass 顺序的声明：注册期求值策略，注册后不可重排。
/// <para>不抛异常：违规以返回值交给宿主，文案由宿主决定（Frame 不含领域词）。</para>
/// </summary>
public sealed class PassSequence
{
    private readonly IPassOrderPolicy _policy;
    private readonly List<PassStep> _steps = new(6);
    private readonly HashSet<PassKey> _registered = new();
    private bool _resetRegistered;

    /// <summary>用宿主策略构造顺序声明。</summary>
    public PassSequence(IPassOrderPolicy policy)
    {
        _policy = policy ?? throw new ArgumentNullException(nameof(policy));
    }

    /// <summary>注册顺序即执行顺序（顺序真源）。</summary>
    public IReadOnlyList<PassStep> Steps => _steps;

    /// <summary>已注册 pass 数（资源复位边界不计入）。</summary>
    public int PassCount => _registered.Count;

    internal IPassOrderPolicy Policy => _policy;

    public bool Contains(PassKey pass) => _registered.Contains(pass);

    /// <summary>尝试注册一个 pass；违规时不改状态。</summary>
    public PassOrderViolation? TryRegister(PassKey pass)
    {
        var view = new PassOrderView(_steps, _resetRegistered);
        if (_policy.CheckPass(pass, in view) is { } violation)
        {
            return violation;
        }

        _registered.Add(pass);
        _steps.Add(PassStep.For(pass));
        return null;
    }

    /// <summary>尝试注册资源复位边界；违规时不改状态。</summary>
    public PassOrderViolation? TryRegisterResourceReset()
    {
        var view = new PassOrderView(_steps, _resetRegistered);
        if (_policy.CheckResourceReset(in view) is { } violation)
        {
            return violation;
        }

        _resetRegistered = true;
        _steps.Add(PassStep.ResetBoundary);
        return null;
    }
}
