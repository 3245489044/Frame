namespace Modules.Frameworks.BaseContextKernel;

public enum AssetPromotionTarget
{
    None = 0,
    Task = 1,
    Object = 2,
    Module = 3,
    Project = 4,
}

public sealed record AssetPromotionPolicy(
    bool RequireSuccess = true,
    bool RequireVerificationWhenChanged = true,
    double MinConfidence = 0.6,
    int MinSubstantiveChars = 80);

public sealed record AssetPromotionDecision(
    AssetPromotionTarget Target,
    ContextAssetVisibility Visibility,
    ContextAssetStatus Status,
    string Reason);

/// <summary>
/// 资产晋升策略：成功且满足验证门槛的证据允许晋升到模块/对象级；partial/failed 保持候选或任务私有；
/// 低质量/smoke 内容不得进入跨任务复用池。
/// </summary>
public static class AssetPromotionPlanner
{
    public static AssetPromotionDecision Decide(
        RunStatus runStatus,
        bool verified,
        bool changed,
        bool substantive,
        bool hasModuleScope,
        bool hasObjectScope,
        double confidence,
        AssetPromotionPolicy? policy = null)
    {
        policy ??= new AssetPromotionPolicy();
        if (runStatus is RunStatus.Failed or RunStatus.Canceled)
            return new AssetPromotionDecision(AssetPromotionTarget.None, ContextAssetVisibility.Task, ContextAssetStatus.Stale, "run-not-succeeded");
        if (policy.RequireSuccess && runStatus != RunStatus.Succeeded)
            return new AssetPromotionDecision(AssetPromotionTarget.Task, ContextAssetVisibility.Task, ContextAssetStatus.Active, "run-partial");
        if (confidence < policy.MinConfidence)
            return new AssetPromotionDecision(AssetPromotionTarget.None, ContextAssetVisibility.Task, ContextAssetStatus.Stale, "low-confidence");
        if (!substantive)
            return new AssetPromotionDecision(AssetPromotionTarget.None, ContextAssetVisibility.Task, ContextAssetStatus.Stale, "not-substantive");
        if (policy.RequireVerificationWhenChanged && changed && !verified)
            return new AssetPromotionDecision(AssetPromotionTarget.Task, ContextAssetVisibility.Task, ContextAssetStatus.Active, "verification-required");

        if (hasObjectScope)
            return new AssetPromotionDecision(AssetPromotionTarget.Object, ContextAssetVisibility.Object, ContextAssetStatus.Active, "object-scope");
        if (hasModuleScope)
            return new AssetPromotionDecision(AssetPromotionTarget.Module, ContextAssetVisibility.Module, ContextAssetStatus.Active, "module-scope");
        return new AssetPromotionDecision(AssetPromotionTarget.Project, ContextAssetVisibility.Project, ContextAssetStatus.Active, "project-scope");
    }
}
