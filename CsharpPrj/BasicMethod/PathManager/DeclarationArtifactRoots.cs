namespace PathManager;

/// <summary>
/// 声明生成物「补充搜索根」的单源（禁工作目录）：
/// 环境变量覆盖根优先，调用方默认根由各自语义决定（Artifact 目录 vs 基目录）。
/// </summary>
public static class DeclarationArtifactRoots
{
    /// <summary>生成物根覆盖（测试/探针/发布运维；与定位器同一变量名，禁第二套）。</summary>
    public const string OverrideEnvironmentVariable = DeclarationArtifactLocator.RootEnvironmentVariable;

    /// <summary>环境变量覆盖根；未设置返回 null。</summary>
    public static string? OverrideRoot
    {
        get
        {
            var value = Environment.GetEnvironmentVariable(OverrideEnvironmentVariable);
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
    }

    /// <summary>把覆盖根追加到调用方根序（保留调用方既有优先序）。</summary>
    public static void AddOverride(List<string> roots)
    {
        ArgumentNullException.ThrowIfNull(roots);
        var overridden = OverrideRoot;
        if (overridden is not null) roots.Add(overridden);
    }
}