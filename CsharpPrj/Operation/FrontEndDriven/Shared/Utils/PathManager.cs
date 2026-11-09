
namespace FrontEndDriven.Shared.Utils;

/// <summary>
/// FrontEndDriven 侧路径门面（保留 public 签名）：项目根 / framework.config.json 路径覆盖 /
/// 日志与诊断路径一律转发 <see cref="global::PathManager.FileDrivenPaths"/>（唯一定义处）。
/// 本类只保留 FrontEndDriven 专属的派生路径（AgentRun 模板库、FDE 日志模板位置、构建输出子目录）。
/// </summary>
public static class PathManager
{
    // 兼容声明：PublicApiAdditive 门禁按「行」采集 public 访问器签名（不区分宿主类型可见性），
    // 该 DTO 的声明行已进入 Baselines\PublicApi.json。路径解析逻辑已全部下沉
    // FileDrivenPaths（本类不再读写此 DTO），仅保留签名以免制造假回归。
    private sealed class PathConfig
    {
        public string ProjectRoot { get; set; } = "";

        public string FileDrivenRoot { get; set; } = "Projects/FileDriven";

        public string DrivenConfig { get; set; } = "Projects/Information/DrivenConfig";

        public string JsonConfig { get; set; } = "Projects/Information/DrivenConfig/JsonConfig";

        public string Scripts { get; set; } = "Projects/Information/DrivenConfig/Scripts";

        public string Workflow { get; set; } = "Projects/Information/DrivenConfig/WorkFlow";

        public string TempletConfig { get; set; } = "Projects/Information/DrivenConfig/TempletConfig";

        public string Templates { get; set; } = "Projects/Information/DrivenConfig/Templates";

        public string Configs { get; set; } = "Projects/Information/DrivenConfig/Configs";

        public string Usings { get; set; } = "Projects/Information/DrivenConfig/Usings";

        public string LogMessages { get; set; } = "Projects/FileDriven/filedriven_log_messages.json";

        public string LogFilterConfig { get; set; } = "Projects/FileDriven/LogFilterConfig.json";

        public string FrameworkConfig { get; set; } = "Projects/FileDriven/framework.config.json";

        public string BuildOutput { get; set; } = "Projects/FileDriven/BuildOutput";

        public string DiagnosticsConfig { get; set; } = "Projects/FileDriven/DiagnosticsConfig";
    }

    public static string GetProjectRoot()
        => global::PathManager.FileDrivenPaths.GetProjectRoot();

    public static void ResetProjectRootCache()
        => global::PathManager.FileDrivenPaths.ResetCache();

    public static void ReloadConfig()
        => global::PathManager.FileDrivenPaths.ResetCache();

    public static string GetFileDrivenRoot()
        => global::PathManager.FileDrivenPaths.GetFileDrivenRoot();

    public static string GetDrivenConfigDir()
        => global::PathManager.FileDrivenPaths.GetDrivenConfigDir();

    public static string GetJsonConfigDir()
        => global::PathManager.FileDrivenPaths.GetJsonConfigDir();

    public static string GetScriptsDir()
        => global::PathManager.FileDrivenPaths.GetScriptsDir();

    public static string GetWorkFlowDir()
        => global::PathManager.FileDrivenPaths.GetWorkFlowDir();

    public static string GetTempletConfigDir()
        => global::PathManager.FileDrivenPaths.GetTempletConfigDir();

    public static string GetTemplatesRoot()
        => global::PathManager.FileDrivenPaths.GetTemplatesRoot();

    /// <summary>Agent 运行时请求体模板库根：Ui_*Catalog 的约定扫描根。模板按动作分类存放于
    /// AgentRun 子目录，id = 分类/文件名（Templates 根下仅此一个模板库目录，另含 styles.json 样式文件非模板）。</summary>
    public static string GetAgentRunTemplatesRoot()
        => Path.Combine(GetTemplatesRoot(), "AgentRun");

    public static string GetConfigsDir()
        => global::PathManager.FileDrivenPaths.GetConfigsDir();

    public static string GetUsingsDir()
        => global::PathManager.FileDrivenPaths.GetUsingsDir();

    public static string GetLogMessagesFilePath()
        => global::PathManager.FileDrivenPaths.GetLogMessagesFilePath();

    public static string GetLogFilterConfigPath()
        => global::PathManager.FileDrivenPaths.GetLogFilterConfigPath();

    public static string GetBuildOutputRoot()
        => global::PathManager.FileDrivenPaths.GetBuildOutputRoot();

    public static string GetProjectBuildOutput(string projectName, string configuration = "Debug")
        => Path.Combine(GetBuildOutputRoot(), configuration, projectName);

    public static string GetLauncherOutputDir()
    {
        var release = GetProjectBuildOutput("FileDriven.Launcher", "Release");
        var debug = GetProjectBuildOutput("FileDriven.Launcher", "Debug");

        if (File.Exists(Path.Combine(release, "FileDriven.Launcher.exe")))
            return release;

        return debug;
    }

    public static string GetLauncherExePath()
        => Path.Combine(GetLauncherOutputDir(), "FileDriven.Launcher.exe");

    public static string GetAbstractionsDir() =>
        Path.Combine(GetFileDrivenRoot(), "FileDriven.Abstractions");

    public static string GetBusinessDir() =>
        Path.Combine(GetFileDrivenRoot(), "FileDriven.Business");

    public static string GetExecutionDir() =>
        Path.Combine(GetFileDrivenRoot(), "FileDriven.Execution");

    public static string GetJsonReferDir() =>
        Path.Combine(GetFileDrivenRoot(), "FileDriven.JsonRefer");

    public static string GetLauncherDir() =>
        Path.Combine(GetFileDrivenRoot(), "FileDriven.Launcher");

    public static string GetLoggingDir() =>
        Path.Combine(GetFileDrivenRoot(), "FileDriven.Logging");

    public static string GetPipelineDir() =>
        Path.Combine(GetFileDrivenRoot(), "FileDriven.Pipeline");

    public static string GetUIDir() =>
        Path.Combine(GetFileDrivenRoot(), "FileDriven.UI");

    public static string GetUtilitiesDir() =>
        Path.Combine(GetFileDrivenRoot(), "FileDriven.Utilities");

    public static string GetFrameworkConfigPath()
        => global::PathManager.FileDrivenPaths.GetFrameworkConfigPath();

    public static string GetDiagnosticsConfigDir()
        => global::PathManager.FileDrivenPaths.GetDiagnosticsConfigDir();

    public static string GetCategoryAliasesPath()
        => Path.Combine(GetDiagnosticsConfigDir(), "category-aliases.json");

    public static string GetLogCategoriesPath()
        => Path.Combine(GetDiagnosticsConfigDir(), "log-categories.json");

    public static string GetDiagnosticsSettingsPath()
        => global::PathManager.FileDrivenPaths.GetDiagnosticsSettingsPath();

    public static string GetFrontEndDrivenLogMessagesPath()
    {
        if (global::PathManager.RuntimeLayout.IsPublished)
            return Path.Combine(global::PathManager.RuntimeLayout.SharedDir,
                "CsharpPrj", "Operation", "FrontEndDriven", "fde_log_messages.json");

        return Path.Combine(GetProjectRoot(), "CsharpPrj", "Operation", "FrontEndDriven", "fde_log_messages.json");
    }
}
