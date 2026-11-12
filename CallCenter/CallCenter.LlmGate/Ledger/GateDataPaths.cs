namespace CallCenter.LlmGate.Ledger;

/// <summary>LlmGate 数据根/配置路径解析（单一真源；不读 Agent 环境变量）。</summary>
public static class GateDataPaths
{
    public const string DataSubDir = "llm-gate";
    public const string DataRootEnv = "LLM_GATE_DATA_ROOT";
    public const string RepoRootEnv = "WF_REPO_ROOT";
    /// <summary>仓库数据根环境变量（与 Agent 侧同源；仅作 gate 数据根的次级回退）。</summary>
    public const string RepoDataRootEnv = "WF_DATA_ROOT";

    /// <summary>仓库根（Frame + Projects 同时存在；向上回溯，避免硬编码盘符）。</summary>
    public static string? TryFindRepoRoot()
    {
        var env = Environment.GetEnvironmentVariable(RepoRootEnv);
        if (!string.IsNullOrWhiteSpace(env) && Directory.Exists(env))
        {
            return Path.GetFullPath(env);
        }

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "Frame"))
                && Directory.Exists(Path.Combine(dir.FullName, "Projects")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        return null;
    }

    /// <summary>数据根：显式 &gt; LLM_GATE_DATA_ROOT &gt; WF_DATA_ROOT &gt; 仓库 Data &gt; 输出目录回退。</summary>
    public static string ResolveDataRoot(string? explicitRoot = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitRoot))
        {
            return Path.GetFullPath(explicitRoot);
        }

        var env = Environment.GetEnvironmentVariable(DataRootEnv);
        if (!string.IsNullOrWhiteSpace(env))
        {
            return Path.GetFullPath(env);
        }

        var repoData = Environment.GetEnvironmentVariable(RepoDataRootEnv);
        if (!string.IsNullOrWhiteSpace(repoData))
        {
            return Path.GetFullPath(repoData);
        }

        var repo = TryFindRepoRoot();
        return repo is null
            ? Path.Combine(AppContext.BaseDirectory, "llm-gate-data")
            : Path.Combine(repo, "Data");
    }

    /// <summary>调用账本目录（&lt;dataRoot&gt;/llm-gate）。</summary>
    public static string ResolveCallDirectory(string? explicitRoot = null)
        => Path.Combine(ResolveDataRoot(explicitRoot), DataSubDir);

    /// <summary>声明文件默认落点（仓库跟踪，只读；不放 key）。</summary>
    public static string DefaultConfigPath()
    {
        var repo = TryFindRepoRoot();
        return repo is null
            ? Path.Combine(AppContext.BaseDirectory, "llm-gate", "gate.json")
            : Path.Combine(repo, "Config", "llm-gate", "gate.json");
    }

    /// <summary>覆盖层声明文件（唯一可写落点；/Data 已 gitignore）。</summary>
    public static string ResolveWritableConfigPath(string? explicitDataRoot = null)
        => Path.Combine(ResolveDataRoot(explicitDataRoot), DataSubDir, "gate.json");

    /// <summary>生效配置：显式路径 &gt; 覆盖层（存在即用）&gt; 仓库默认声明文件。</summary>
    public static string ResolveConfigPath(string? explicitPath = null, string? explicitDataRoot = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            return Path.GetFullPath(explicitPath);
        }

        var writable = ResolveWritableConfigPath(explicitDataRoot);
        return File.Exists(writable) ? writable : DefaultConfigPath();
    }

    /// <summary>默认价格表（Config/llm-gate/pricing.json）。</summary>
    public static string DefaultPricingPath()
    {
        var repo = TryFindRepoRoot();
        return repo is null
            ? Path.Combine(AppContext.BaseDirectory, "llm-gate", "pricing.json")
            : Path.Combine(repo, "Config", "llm-gate", "pricing.json");
    }
}
