using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Usharp.Semantics;

/// <summary>声明面逻辑名策略：物理目录如何投影为逻辑名（声明库键 / 诊断归因键）。</summary>
public enum DeclarationNaming
{
    /// <summary>逻辑名 = 根相对路径（去扩展名）；目录移动即改键（旧口径）。</summary>
    FullPath = 0,

    /// <summary>逻辑名 = <c>&lt;role&gt;/&lt;basename&gt;</c>；模块子目录不参与键（推荐）。</summary>
    RoleBasename = 1,
}

/// <summary>
/// 一个声明角色（role）的物理装载范围：目录集 / 递归口径 / 排除项 / 命名策略。
/// <para>角色是**稳定身份**（<c>workflows</c> / <c>nodes</c> / <c>llm</c>…），目录只是它的当前位置；
/// 角色与目录解耦后，模块化子目录不再改变逻辑名、库键与诊断键。</para>
/// </summary>
/// <param name="Role">角色名（逻辑名前缀，如 <c>workflows</c>）。</param>
/// <param name="Directories">相对配置根的目录集（缺失静默跳过）。</param>
/// <param name="Recursive">是否递归子目录。</param>
/// <param name="Exclude">排除项（按路径段匹配，如 <c>_deprecated</c>）。</param>
/// <param name="Naming">逻辑名策略。</param>
public sealed record DeclarationScope(
    string Role,
    IReadOnlyList<string> Directories,
    bool Recursive = false,
    IReadOnlyList<string>? Exclude = null,
    DeclarationNaming Naming = DeclarationNaming.FullPath);

/// <summary>一个闭包组成：参与的角色 + 根级文件（角色目录之外的单文件声明）。</summary>
/// <param name="Name">闭包号（<c>core</c> / <c>toolface</c> / <c>ui</c> / <c>gather</c>）。</param>
/// <param name="Roles">参与的角色名（按声明序）。</param>
/// <param name="RootFiles">根级文件名（相对配置根；逻辑名 = 去扩展名的相对路径）。</param>
public sealed record DeclarationBundle(
    string Name,
    IReadOnlyList<string> Roles,
    IReadOnlyList<string> RootFiles);

/// <summary>
/// 声明面布局（**数据驱动的单一布局真源**）：把「角色 → 目录/文件 → 命名策略 → 闭包组成」外置为可配置描述，
/// 取代 Frame 内按固定目录名硬编码的闭包工厂。
/// <para>
/// 缺省（<see cref="Default"/>）= 当前仓库既有形态的等价描述（行为零回归）；
/// 配置根存在 <c>declaration-layout.json</c> 时以其为准（模块化目录/新增角色只改数据，不改代码）。
/// </para>
/// <para>本类零领域逻辑：只做「描述 → 闭包规格 / 逻辑名」，编译与校验仍归 <see cref="UsharpCompilation"/>。</para>
/// </summary>
public sealed class DeclarationLayout
{
    /// <summary>布局描述文件名（位于配置根）。</summary>
    public const string FileName = "declaration-layout.json";

    /// <summary>布局描述 schema 哨兵（防手改/漂移）。</summary>
    public const string Schema = "declaration-layout-v1";

    private static readonly Lazy<DeclarationLayout> DefaultLazy = new(BuildDefault);

    /// <summary>内置缺省布局（等价当前仓库形态）。</summary>
    public static DeclarationLayout Default => DefaultLazy.Value;

    private readonly Dictionary<string, DeclarationBundle> _bundles;
    private readonly Dictionary<string, DeclarationScope> _scopes;

    /// <param name="scopes">角色范围集（按声明序；角色名不得重复）。</param>
    /// <param name="bundles">闭包组成（按声明序；闭包名不得重复）。</param>
    public DeclarationLayout(IReadOnlyList<DeclarationScope> scopes, IReadOnlyList<DeclarationBundle> bundles)
        : this(scopes, bundles, Array.Empty<UsharpDiagnostic>())
    {
    }

    private DeclarationLayout(
        IReadOnlyList<DeclarationScope> scopes,
        IReadOnlyList<DeclarationBundle> bundles,
        IReadOnlyList<UsharpDiagnostic> loadDiagnostics)
    {
        Scopes = scopes ?? throw new ArgumentNullException(nameof(scopes));
        Bundles = bundles ?? throw new ArgumentNullException(nameof(bundles));
        LoadDiagnostics = loadDiagnostics ?? Array.Empty<UsharpDiagnostic>();

        _bundles = new Dictionary<string, DeclarationBundle>(StringComparer.OrdinalIgnoreCase);
        foreach (var bundle in Bundles)
        {
            if (string.IsNullOrWhiteSpace(bundle.Name))
                throw new ArgumentException("declaration-layout: 闭包名不得为空。", nameof(bundles));
            if (!_bundles.TryAdd(bundle.Name, bundle))
                throw new ArgumentException($"declaration-layout: 重复 bundle '{bundle.Name}'。", nameof(bundles));
        }

        _scopes = new Dictionary<string, DeclarationScope>(StringComparer.OrdinalIgnoreCase);
        foreach (var scope in Scopes)
        {
            if (string.IsNullOrWhiteSpace(scope.Role))
                throw new ArgumentException("declaration-layout: 角色名不得为空。", nameof(scopes));
            if (!_scopes.TryAdd(scope.Role, scope))
                throw new ArgumentException($"declaration-layout: 重复 role '{scope.Role}'。", nameof(scopes));
        }
    }

    /// <summary>角色范围集（声明序）。</summary>
    public IReadOnlyList<DeclarationScope> Scopes { get; }

    /// <summary>闭包组成（声明序）。</summary>
    public IReadOnlyList<DeclarationBundle> Bundles { get; }

    /// <summary>
    /// 本次布局装载/路径校验诊断。文件不存在时为空；存在但非法并回退 <see cref="Default"/> 时，
    /// 返回的副本保留失败原因。调用方应把这些诊断并入编译/产物诊断，避免回退不可见。
    /// </summary>
    public IReadOnlyList<UsharpDiagnostic> LoadDiagnostics { get; }

    /// <summary>返回带本次装载诊断的布局副本（不改变全局 <see cref="Default"/> 单例）。</summary>
    public DeclarationLayout WithLoadDiagnostics(IReadOnlyList<UsharpDiagnostic> diagnostics)
        => new(Scopes, Bundles, diagnostics ?? Array.Empty<UsharpDiagnostic>());

    /// <summary>按配置根加载布局：存在 <c>declaration-layout.json</c> 即以其为准，缺失/非法回落 <see cref="Default"/>（诊断可见）。</summary>
    /// <param name="configRoot">配置根目录。</param>
    /// <param name="diagnostics">诊断文本（缺失/非法原因；正常为空），兼容旧调用方。</param>
    public static DeclarationLayout FromRoot(string configRoot, out IReadOnlyList<string> diagnostics)
    {
        var layout = FromRootWithDiagnostics(configRoot, out var structuredDiagnostics);
        diagnostics = structuredDiagnostics.Select(static d => d.Message).ToArray();
        return layout;
    }

    /// <summary>按配置根加载布局并返回结构化诊断；无 out 的 <see cref="FromRoot(string)"/> 也会在布局上保留同一组诊断。</summary>
    /// <param name="configRoot">配置根目录（合法绝对路径；不是待校验的布局项）。</param>
    /// <param name="diagnostics">结构化诊断，与返回布局的 <see cref="LoadDiagnostics"/> 相同。</param>
    public static DeclarationLayout FromRootWithDiagnostics(
        string configRoot, out IReadOnlyList<UsharpDiagnostic> diagnostics)
    {
        if (string.IsNullOrWhiteSpace(configRoot))
        {
            diagnostics = Array.Empty<UsharpDiagnostic>();
            return Default;
        }

        var fullRoot = Path.GetFullPath(configRoot);
        var path = Path.Combine(fullRoot, FileName);
        if (!File.Exists(path))
        {
            diagnostics = Array.Empty<UsharpDiagnostic>();
            return Default;
        }

        var loaded = TryLoadStructured(path, fullRoot, out diagnostics);
        return loaded ?? Default.WithLoadDiagnostics(diagnostics);
    }

    /// <summary>按配置根加载布局（便捷重载；诊断可从 <see cref="LoadDiagnostics"/> 读取）。</summary>
    /// <param name="configRoot">配置根目录。</param>
    public static DeclarationLayout FromRoot(string configRoot) => FromRootWithDiagnostics(configRoot, out _);

    /// <summary>读取布局描述（非法 ⇒ null + 诊断；不抛）。</summary>
    /// <param name="path">布局描述文件绝对路径。</param>
    /// <param name="diagnostics">诊断文本（非法原因）。</param>
    public static DeclarationLayout? TryLoad(string path, out IReadOnlyList<string> diagnostics)
        => TryLoad(path, null, out diagnostics);

    /// <summary>读取布局描述并校验 dirs/rootFiles 不越出 <paramref name="configRoot"/>。</summary>
    /// <param name="path">布局描述文件路径。</param>
    /// <param name="configRoot">配置根；null 时以 <paramref name="path"/> 所在目录为根进行边界校验。</param>
    /// <param name="diagnostics">诊断文本（非法原因）。</param>
    public static DeclarationLayout? TryLoad(
        string path, string? configRoot, out IReadOnlyList<string> diagnostics)
    {
        var layout = TryLoadStructured(path, ResolveConfigRoot(path, configRoot), out var structured);
        diagnostics = structured.Select(static d => d.Message).ToArray();
        return layout;
    }

    /// <summary>读取布局描述（非法 ⇒ null + 结构化诊断；不抛）。</summary>
    public static DeclarationLayout? TryLoadStructured(
        string path, string? configRoot, out IReadOnlyList<UsharpDiagnostic> diagnostics)
    {
        configRoot = ResolveConfigRoot(path, configRoot);
        var diag = new List<UsharpDiagnostic>();
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                AddDiagnostic(diag, path, "根节点不是对象");
                diagnostics = diag;
                return null;
            }

            if (doc.RootElement.TryGetProperty("schema", out var schema)
                && !string.Equals(schema.GetString(), Schema, StringComparison.Ordinal))
            {
                AddDiagnostic(diag, path, $"schema 不匹配（期望 {Schema}，实际 {schema.GetString()}）");
                diagnostics = diag;
                return null;
            }

            var scopes = new List<DeclarationScope>();
            var roleNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (doc.RootElement.TryGetProperty("roles", out var roles) && roles.ValueKind == JsonValueKind.Array)
            {
                foreach (var role in roles.EnumerateArray())
                {
                    var name = role.TryGetProperty("role", out var r) ? r.GetString() : null;
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    if (!roleNames.Add(name!))
                        AddDiagnostic(diag, path, $"重复 role '{name}'；拒绝歧义布局");

                    var dirs = ReadStringArray(role, "dirs");
                    if (configRoot is not null)
                        ValidatePathItems(diag, path, configRoot, $"role '{name}' dirs", dirs);

                    var recursive = role.TryGetProperty("recursive", out var rec) && rec.ValueKind == JsonValueKind.True;
                    var naming = role.TryGetProperty("naming", out var nm)
                        && string.Equals(nm.GetString(), "role-basename", StringComparison.OrdinalIgnoreCase)
                        ? DeclarationNaming.RoleBasename
                        : DeclarationNaming.FullPath;
                    var exclude = ReadStringArray(role, "exclude");
                    scopes.Add(new DeclarationScope(name!, dirs, recursive, exclude, naming));
                }
            }

            if (scopes.Count == 0)
                AddDiagnostic(diag, path, "roles 为空（判据无标的，回落内置布局）");

            var bundles = new List<DeclarationBundle>();
            var bundleNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (doc.RootElement.TryGetProperty("bundles", out var bundleNode) && bundleNode.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in bundleNode.EnumerateObject())
                {
                    if (!bundleNames.Add(property.Name))
                        AddDiagnostic(diag, path, $"重复 bundle '{property.Name}'；拒绝歧义布局");

                    var roleNamesInBundle = ReadStringArray(property.Value, "roles");
                    var rootFiles = ReadStringArray(property.Value, "rootFiles");
                    if (configRoot is not null)
                        ValidatePathItems(diag, path, configRoot, $"bundle '{property.Name}' rootFiles", rootFiles);
                    bundles.Add(new DeclarationBundle(property.Name, roleNamesInBundle, rootFiles));
                }
            }

            if (bundles.Count == 0)
                AddDiagnostic(diag, path, "bundles 为空（回落内置布局）");

            // 悬空角色检测：bundle 引用了未声明的角色 ⇒ 非法（禁静默跳过的空闭包）。
            foreach (var bundle in bundles)
            {
                foreach (var roleName in bundle.Roles)
                {
                    if (roleNames.Contains(roleName)) continue;
                    AddDiagnostic(diag, path, $"bundle '{bundle.Name}' 引用了未声明角色 '{roleName}'");
                }
            }

            diagnostics = diag;
            return diag.Count == 0 ? new DeclarationLayout(scopes, bundles) : null;
        }
        catch (Exception ex)
        {
            AddDiagnostic(diag, path, $"解析失败（{ex.Message}）");
            diagnostics = diag;
            return null;
        }
    }

    private static string? ResolveConfigRoot(string layoutPath, string? configRoot)
    {
        if (!string.IsNullOrWhiteSpace(configRoot)) return configRoot;
        if (string.IsNullOrWhiteSpace(layoutPath)) return null;

        try
        {
            return Path.GetDirectoryName(Path.GetFullPath(layoutPath));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static void AddDiagnostic(List<UsharpDiagnostic> diagnostics, string path, string reason)
        => diagnostics.Add(UsharpDiagnosticFactory.Create(
            UsharpDiagnosticCatalog.DeclarationLoadFailure,
            $"declaration-layout: {reason}（{path}）",
            path,
            0));

    private static void ValidatePathItems(
        List<UsharpDiagnostic> diagnostics, string layoutPath, string root, string owner, IEnumerable<string> items)
    {
        foreach (var item in items)
        {
            if (TryResolveWithinRoot(root, item, out _)) continue;
            AddDiagnostic(diagnostics, layoutPath, $"{owner} 含越出配置根的绝对路径或 '..'：'{item}'");
        }
    }

    /// <summary>
    /// 将布局中的相对路径解析到配置根内；拒绝 rooted 路径以及规范化后出现 <c>..</c> 越界。
    /// <paramref name="root"/> 自身允许为绝对路径；本方法校验的是配置项 <paramref name="relativeOrPath"/>。
    /// </summary>
    public static bool TryResolveWithinRoot(string root, string relativeOrPath, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(relativeOrPath)) return false;

        try
        {
            if (Path.IsPathRooted(relativeOrPath)) return false;
            var segments = relativeOrPath.Replace('\\', '/').Split('/');
            if (segments.Any(static segment => segment == "..")) return false;

            var fullRoot = Path.GetFullPath(root);
            var candidate = Path.GetFullPath(Path.Combine(fullRoot, relativeOrPath));
            var relative = Path.GetRelativePath(fullRoot, candidate);
            if (relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || Path.IsPathRooted(relative))
                return false;

            fullPath = candidate;
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (NotSupportedException)
        {
            return false;
        }
        catch (PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>取角色的装载范围（未声明 ⇒ null）。</summary>
    /// <param name="role">角色名。</param>
    public DeclarationScope? ScopeOf(string role)
        => !string.IsNullOrWhiteSpace(role) && _scopes.TryGetValue(role, out var scope) ? scope : null;

    /// <summary>按闭包号生成闭包规格（未声明 ⇒ 抛；闭包号拼错即缺陷）。</summary>
    /// <param name="bundleId">闭包号（<c>core</c> / <c>toolface</c> / <c>ui</c> / <c>gather</c>）。</param>
    /// <param name="root">配置根。</param>
    public DeclarationClosureSpec Spec(string bundleId, string root)
    {
        if (string.IsNullOrWhiteSpace(bundleId)) throw new ArgumentException("闭包号不得为空。", nameof(bundleId));
        if (!_bundles.TryGetValue(bundleId, out var bundle))
            throw new InvalidOperationException($"declaration-layout: 未登记闭包 '{bundleId}'。");

        var scopes = new List<DeclarationScope>(bundle.Roles.Count);
        foreach (var roleName in bundle.Roles)
        {
            var scope = ScopeOf(roleName);
            if (scope is null)
                throw new InvalidOperationException($"declaration-layout: 闭包 '{bundleId}' 引用的角色 '{roleName}' 未声明。");
            scopes.Add(scope);
        }

        return new DeclarationClosureSpec(
            root,
            bundle.Roles,
            bundle.RootFiles,
            Scopes: scopes,
            Naming: DeclarationNaming.FullPath,
            Exclude: null,
            Role: bundleId,
            LoadDiagnostics: LoadDiagnostics);
    }

    /// <summary>
    /// 物理路径 → 逻辑名（按命中的角色范围；未命中 ⇒ 根相对路径去扩展名）。
    /// <para>角色内 <c>RoleBasename</c> ⇒ <c>&lt;role&gt;/&lt;basename&gt;</c>（模块目录不参与）；根级文件 ⇒ 相对路径。</para>
    /// </summary>
    /// <param name="physicalPath">声明文件绝对路径。</param>
    /// <param name="root">配置根。</param>
    public string ToLogicalName(string physicalPath, string root)
    {
        if (string.IsNullOrWhiteSpace(physicalPath)) return string.Empty;

        var relative = NormalizeRelative(physicalPath, root);
        var withoutExt = StripExtension(relative);

        foreach (var scope in Scopes)
        {
            if (!ScopeContains(relative, scope)) continue;
            if (scope.Naming != DeclarationNaming.RoleBasename) return withoutExt;
            return scope.Role + "/" + Path.GetFileNameWithoutExtension(physicalPath);
        }

        return withoutExt;
    }

    /// <summary>路径是否落在角色范围内（供定位器/门禁复用）。</summary>
    /// <param name="physicalPath">声明文件绝对路径。</param>
    /// <param name="root">配置根。</param>
    /// <param name="role">命中的角色（未命中 ⇒ null）。</param>
    public bool TryGetRole(string physicalPath, string root, out string? role)
    {
        role = null;
        var relative = NormalizeRelative(physicalPath, root);
        foreach (var scope in Scopes)
        {
            if (!ScopeContains(relative, scope)) continue;
            role = scope.Role;
            return true;
        }
        return false;
    }

    /// <summary>
    /// 统一的「文件是否属于角色」判定：目录前缀、递归层级与排除段只有这一份实现，
    /// 供闭包枚举、逻辑名投影和角色定位共同使用。
    /// </summary>
    /// <param name="relativePath">相对配置根的文件路径（斜杠/反斜杠均可）。</param>
    /// <param name="scope">角色范围。</param>
    public static bool ScopeContains(string relativePath, DeclarationScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var relative = (relativePath ?? string.Empty).Replace('\\', '/').Trim('/');
        if (relative.Length == 0 || IsExcluded(relative, scope.Exclude)) return false;

        foreach (var dir in scope.Directories ?? Array.Empty<string>())
        {
            var normalized = (dir ?? string.Empty).Replace('\\', '/').Trim('/');
            if (normalized.Length == 0) continue;
            if (!relative.StartsWith(normalized + "/", StringComparison.OrdinalIgnoreCase)) continue;

            if (scope.Recursive) return true;
            var remainder = relative[(normalized.Length + 1)..];
            if (!remainder.Contains('/')) return true;
        }
        return false;
    }

    private static bool IsExcluded(string relativePath, IReadOnlyList<string>? exclude)
    {
        if (exclude is null || exclude.Count == 0) return false;
        var segments = relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (var item in exclude)
        {
            if (string.IsNullOrWhiteSpace(item)) continue;
            foreach (var segment in segments)
            {
                if (string.Equals(segment, item, StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
        return false;
    }

    private static string NormalizeRelative(string path, string root)
    {
        var relative = string.IsNullOrWhiteSpace(root)
            ? path
            : Path.GetRelativePath(root, path);
        return relative.Replace('\\', '/').TrimStart('/');
    }

    private static string StripExtension(string relative)
        => relative.EndsWith(UsharpSourceLoader.Extension, StringComparison.OrdinalIgnoreCase)
            ? relative[..^UsharpSourceLoader.Extension.Length]
            : relative;

    private static IReadOnlyList<string> ReadStringArray(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var node) || node.ValueKind != JsonValueKind.Array)
            return Array.Empty<string>();

        var result = new List<string>();
        foreach (var item in node.EnumerateArray())
        {
            var value = item.GetString();
            if (!string.IsNullOrWhiteSpace(value)) result.Add(value!);
        }
        return result;
    }

    private static DeclarationLayout BuildDefault()
    {
        // 与既有闭包工厂等价：六目录（递归 + 角色/基名命名 + 退役区排除）、UI/聚拢（顶层）、LLM（递归）、执行端画像（全路径）。
        var scopes = new List<DeclarationScope>
        {
            new("nodes", new[] { "nodes" }, true, new[] { "_deprecated" }, DeclarationNaming.RoleBasename),
            new("workflows", new[] { "workflows" }, true, new[] { "_deprecated" }, DeclarationNaming.RoleBasename),
            new("keyspaces", new[] { "keyspaces" }, true, new[] { "_deprecated" }, DeclarationNaming.RoleBasename),
            new("commands", new[] { "commands" }, true, new[] { "_deprecated" }, DeclarationNaming.RoleBasename),
            new("state", new[] { "state" }, true, new[] { "_deprecated" }, DeclarationNaming.RoleBasename),
            new("relations", new[] { "relations" }, true, new[] { "_deprecated" }, DeclarationNaming.RoleBasename),
            new("facts", new[] { "facts" }, true, new[] { "_deprecated" }, DeclarationNaming.RoleBasename),
            new("ui", new[] { "ui" }, false, new[] { "_deprecated" }, DeclarationNaming.FullPath),
            new("gather", new[] { "gather" }, false, new[] { "_deprecated" }, DeclarationNaming.FullPath),
            new("types", new[] { "types" }, false, new[] { "_deprecated" }, DeclarationNaming.FullPath),
            new("llm", new[] { "llm" }, true, new[] { "prompts", "_deprecated" }, DeclarationNaming.RoleBasename),
            new("agents", new[] { "agents" }, true, new[] { "_deprecated" }, DeclarationNaming.FullPath),
            new("model", new[] { "model" }, true, new[] { "_deprecated" }, DeclarationNaming.RoleBasename),
            new("prompt", new[] { "prompt" }, true, new[] { "_deprecated" }, DeclarationNaming.RoleBasename),
            new("policy", new[] { "policy" }, true, new[] { "_deprecated" }, DeclarationNaming.RoleBasename),
            new("toolface", new[] { "toolface" }, true, new[] { "_deprecated" }, DeclarationNaming.RoleBasename),
            new("rules", new[] { "rules" }, true, new[] { "_deprecated" }, DeclarationNaming.FullPath),
            new("decisions", new[] { "decisions" }, true, new[] { "_deprecated" }, DeclarationNaming.FullPath),
            new("runtime", new[] { "runtime" }, true, new[] { "_deprecated" }, DeclarationNaming.FullPath),
        };

        var bundles = new List<DeclarationBundle>
        {
            new("core", new[] { "nodes", "workflows", "keyspaces", "commands", "state", "relations", "facts", "prompt", "llm" },
                Array.Empty<string>()),
            new("toolface", new[] { "keyspaces", "toolface" }, Array.Empty<string>()),
            new("ui", new[] { "ui" }, Array.Empty<string>()),
            new("gather", new[] { "gather" }, Array.Empty<string>()),
            new("types", new[] { "types" }, Array.Empty<string>()),
        };

        return new DeclarationLayout(scopes, bundles);
    }
}
