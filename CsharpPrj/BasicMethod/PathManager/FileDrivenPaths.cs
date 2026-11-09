
using System.Text.Json;

namespace PathManager;

/// <summary>
/// FileDriven 路径基础设施（L7 下沉）：消除 Modules/BasicMethod 对 Operation 层
/// FrontEndDriven.Shared.Utils.PathManager 的反射依赖（[CR: axioms:AX-CORE.AxiomHierarchyStructure@align] 单向依赖）。
/// 核心逻辑从 FrontEndDriven.PathManager 提取：ProjectRoot 定位 + framework.config.json paths 覆盖 + 缓存。
/// FrontEndDriven.Shared.Utils.PathManager 已退化为本类薄转发，路径推导在此单点维护。
/// </summary>
public static class FileDrivenPaths
{
    private static string? _cachedProjectRoot;
    private static PathOverrides? _cachedOverrides;
    private static readonly object _lock = new();

    private sealed class PathOverrides
    {
        public string? ProjectRoot;
        public string? FileDrivenRoot;
        public string? DrivenConfig;
        public string? JsonConfig;
        public string? Scripts;
        public string? Workflow;
        public string? TempletConfig;
        public string? Templates;
        public string? Configs;
        public string? Usings;
        public string? LogMessages;
        public string? LogFilterConfig;
        public string? FrameworkConfig;
        public string? BuildOutput;
        public string? DiagnosticsConfig;
    }

    public static string GetProjectRoot()
    {
        if (_cachedProjectRoot != null) return _cachedProjectRoot;

        lock (_lock)
        {
            if (_cachedProjectRoot != null) return _cachedProjectRoot;

            // Published 模式：Runtime 根即逻辑根（禁止回退源码仓）。
            var publishedRoot = RuntimeLayout.TryGetPublishedRoot();
            if (publishedRoot != null)
            {
                _cachedProjectRoot = publishedRoot;
                return _cachedProjectRoot;
            }

            var overrides = LoadOverrides();
            if (!string.IsNullOrEmpty(overrides?.ProjectRoot) && Directory.Exists(overrides.ProjectRoot))
            {
                _cachedProjectRoot = overrides.ProjectRoot;
                return _cachedProjectRoot;
            }

            // 与既有 FrontEndDriven.PathManager 同优先级：先按本程序集所在目录向上回溯 Main，
            // 再交给 ProjectPathManager 的目录特征 / .git 兜底（Published 判据在其内部优先处理）。
            var startDir = AppContext.BaseDirectory;
            try
            {
                var location = typeof(FileDrivenPaths).Assembly.Location;
                if (!string.IsNullOrEmpty(location))
                    startDir = Path.GetDirectoryName(location) ?? startDir;
            }
            catch
            {
                // 单文件/裁剪场景可能无 Location；沿用 BaseDirectory
            }

            _cachedProjectRoot = ProjectPathManager.FindProjectRoot(startDir);
            return _cachedProjectRoot;
        }
    }

    // 缺省兜底路径一律以 Main 逻辑根（GetProjectRoot 已按目录特征定位 Main）为基，
    // 段序与 framework.config.json 的 paths（Main 相对）逐字一致，避免两套根约定。
    public static string GetJsonConfigDir()
        => ResolveAbsolute(LoadOverrides()?.JsonConfig ?? DefaultPath("Projects/Information/DrivenConfig/JsonConfig", "Config/DrivenConfig/JsonConfig"));

    public static string GetLogMessagesFilePath()
        => ResolveAbsolute(LoadOverrides()?.LogMessages ?? DefaultPath("Projects/FileDriven/filedriven_log_messages.json", "Config/LogMessages/filedriven_log_messages.json"));

    public static string GetLogFilterConfigPath()
        => ResolveAbsolute(LoadOverrides()?.LogFilterConfig ?? DefaultPath("Projects/FileDriven/LogFilterConfig.json", "Config/LogFilterConfig.json"));

    public static string GetDiagnosticsConfigDir()
        => ResolveAbsolute(LoadOverrides()?.DiagnosticsConfig ?? DefaultPath("Projects/FileDriven/DiagnosticsConfig", "Config/DiagnosticsConfig"));

    /// <summary>缺省路径按发布/开发两种布局取值；其余相对段由 <c>RuntimeLayout.ResolveToken</c> 统一解释。</summary>
    private static string DefaultPath(string devRelative, string publishedRelative)
        => RuntimeLayout.IsPublished ? publishedRelative : devRelative;

    public static string GetDiagnosticsSettingsPath()
        => Path.Combine(GetDiagnosticsConfigDir(), "diagnostics-settings.json");

    public static string GetFileDrivenRoot()
        => ResolveAbsolute(LoadOverrides()?.FileDrivenRoot ?? DefaultPath("Projects/FileDriven", "FileDriven"));

    public static string GetDrivenConfigDir()
        => ResolveAbsolute(LoadOverrides()?.DrivenConfig ?? DefaultPath("Projects/Information/DrivenConfig", "Config/DrivenConfig"));

    public static string GetScriptsDir()
        => ResolveAbsolute(LoadOverrides()?.Scripts ?? DefaultPath("Projects/Information/DrivenConfig/Scripts", "Config/DrivenConfig/Scripts"));

    public static string GetWorkFlowDir()
        => ResolveAbsolute(LoadOverrides()?.Workflow ?? DefaultPath("Projects/Information/DrivenConfig/WorkFlow", "Config/DrivenConfig/WorkFlow"));

    public static string GetTempletConfigDir()
        => ResolveAbsolute(LoadOverrides()?.TempletConfig ?? DefaultPath("Projects/Information/DrivenConfig/TempletConfig", "Config/DrivenConfig/TempletConfig"));

    public static string GetTemplatesRoot()
        => ResolveAbsolute(LoadOverrides()?.Templates ?? DefaultPath("Projects/Information/DrivenConfig/Templates", "Config/DrivenConfig/Templates"));

    public static string GetConfigsDir()
        => ResolveAbsolute(LoadOverrides()?.Configs ?? DefaultPath("Projects/Information/DrivenConfig/Configs", "Config/DrivenConfig/Configs"));

    public static string GetUsingsDir()
        => ResolveAbsolute(LoadOverrides()?.Usings ?? DefaultPath("Projects/Information/DrivenConfig/Usings", "Config/DrivenConfig/Usings"));

    public static string GetFrameworkConfigPath()
        => ResolveAbsolute(LoadOverrides()?.FrameworkConfig ?? DefaultPath("Projects/FileDriven/framework.config.json", "Config/framework.config.json"));

    public static string GetBuildOutputRoot()
        => ResolveAbsolute(LoadOverrides()?.BuildOutput ?? DefaultPath("Projects/FileDriven/BuildOutput", "BuildOutput"));

    public static void ResetCache()
    {
        lock (_lock)
        {
            _cachedProjectRoot = null;
            _cachedOverrides = null;
        }

        ProjectPathManager.ResetCache();
    }

    private static string ResolveAbsolute(string relativePath)
    {
        var resolved = RuntimeLayout.ResolveToken(relativePath);
        if (Path.IsPathRooted(resolved))
            return resolved;

        return Path.GetFullPath(Path.Combine(GetProjectRoot(), resolved.Replace('/', Path.DirectorySeparatorChar)));
    }

    private static PathOverrides? LoadOverrides()
    {
        if (_cachedOverrides != null)
            return _cachedOverrides;

        lock (_lock)
        {
            if (_cachedOverrides != null)
                return _cachedOverrides;

            try
            {
                var configPath = RuntimeLayout.IsPublished
                    ? RuntimeLayout.FrameworkConfigPath
                    : FindFileUpward("framework.config.json");
                if (string.IsNullOrEmpty(configPath) || !File.Exists(configPath))
                    return null;

                var json = File.ReadAllText(configPath);
                using var doc = JsonDocument.Parse(json);
                var pathsElement = doc.RootElement.TryGetProperty("paths", out var p) ? p : default;
                if (pathsElement.ValueKind != JsonValueKind.Object)
                    return null;

                var overrides = new PathOverrides();
                if (pathsElement.TryGetProperty("projectRoot", out var pr) && pr.ValueKind == JsonValueKind.String)
                    overrides.ProjectRoot = RuntimeLayout.ResolveToken(pr.GetString() ?? string.Empty);
                if (pathsElement.TryGetProperty("fileDrivenRoot", out var fd) && fd.ValueKind == JsonValueKind.String)
                    overrides.FileDrivenRoot = fd.GetString();
                if (pathsElement.TryGetProperty("drivenConfig", out var dc) && dc.ValueKind == JsonValueKind.String)
                    overrides.DrivenConfig = dc.GetString();
                if (pathsElement.TryGetProperty("jsonConfig", out var jc) && jc.ValueKind == JsonValueKind.String)
                    overrides.JsonConfig = jc.GetString();
                if (pathsElement.TryGetProperty("scripts", out var sc) && sc.ValueKind == JsonValueKind.String)
                    overrides.Scripts = sc.GetString();
                if (pathsElement.TryGetProperty("workflow", out var wf) && wf.ValueKind == JsonValueKind.String)
                    overrides.Workflow = wf.GetString();
                if (pathsElement.TryGetProperty("templetConfig", out var tc) && tc.ValueKind == JsonValueKind.String)
                    overrides.TempletConfig = tc.GetString();
                if (pathsElement.TryGetProperty("templates", out var tp) && tp.ValueKind == JsonValueKind.String)
                    overrides.Templates = tp.GetString();
                if (pathsElement.TryGetProperty("configs", out var cf) && cf.ValueKind == JsonValueKind.String)
                    overrides.Configs = cf.GetString();
                if (pathsElement.TryGetProperty("usings", out var us) && us.ValueKind == JsonValueKind.String)
                    overrides.Usings = us.GetString();
                if (pathsElement.TryGetProperty("logMessages", out var lm) && lm.ValueKind == JsonValueKind.String)
                    overrides.LogMessages = lm.GetString();
                if (pathsElement.TryGetProperty("logFilterConfig", out var lf) && lf.ValueKind == JsonValueKind.String)
                    overrides.LogFilterConfig = lf.GetString();
                if (pathsElement.TryGetProperty("frameworkConfig", out var fc) && fc.ValueKind == JsonValueKind.String)
                    overrides.FrameworkConfig = fc.GetString();
                if (pathsElement.TryGetProperty("buildOutput", out var bo) && bo.ValueKind == JsonValueKind.String)
                    overrides.BuildOutput = bo.GetString();
                if (pathsElement.TryGetProperty("diagnosticsConfig", out var dg) && dg.ValueKind == JsonValueKind.String)
                    overrides.DiagnosticsConfig = dg.GetString();

                _cachedOverrides = overrides;
                return overrides;
            }
            catch
            {
                return null;
            }
        }
    }

    private static string? FindFileUpward(string fileName)
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            var current = start;
            while (!string.IsNullOrEmpty(current))
            {
                var candidate = Path.Combine(current, fileName);
                if (File.Exists(candidate))
                    return candidate;

                var parent = Path.GetDirectoryName(current);
                if (parent == current || parent == null) break;
                current = parent;
            }
        }

        return null;
    }
}
