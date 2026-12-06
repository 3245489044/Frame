namespace Modules.Frameworks.SurfaceEffectivePlan;

/// <summary>带单调代次和输入指纹的不可变快照信封。</summary>
public sealed record SurfaceSnapshot<T>(long Revision, string? Fingerprint, T Value);
