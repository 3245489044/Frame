
using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Common.Diagnostics;
using TConfig;

namespace Modules.Registry;

    /// <summary>
    /// 函数库装载结果三态（A-1）：失败不再只有「灰态一行」——可选库失败 = <c>Degraded</c>，
    /// 必需库失败 = <c>Unavailable</c>，被幂等门跳过 = <c>Skipped</c>，其余 <c>Ready</c>。
    /// 判据载体 = <c>Success/Required/Skipped</c> 三事实，不引入执行者叙述。
    /// </summary>
    public enum FunctionLibraryStatus
    {
        Ready,

        Skipped,

        Degraded,

        Unavailable
    }

    public static class FunctionLibraryLoader
    {
        /// <summary>域函数库清单文件名约定（每域自产，随构建部署于其扩展清单 deps.json 同目录）；
        /// 宿主按扩展清单目录合并 —— 宿主只认目录+文件名约定，不认域内类型，扩展域内重构不波及宿主。
        /// 权威: 函数库注册 IoC 解耦（宿主 config 仅留宿主域）。</summary>
        public const string DomainManifestFileName = "function-libraries.domain.json";

        /// <summary>进程级注册世代：宿主函数库（<see cref="Load"/>）的唯一作用域键。</summary>
        private static readonly object ProcessScope = new();

        /// <summary>
        /// 幂等门唯一实现：库类型 × 注册世代（作用域）。<see cref="Load"/> 用进程作用域；
        /// <see cref="LoadInto"/> 用目标函数表实例作世代，一次换代一份，旧表随 ALC 弃引用后自动失效。
        /// </summary>
        private static readonly ConditionalWeakTable<object, HashSet<string>> _registeredByScope = new();

        private static int _registeredTypeCount;
        private static int _skippedDuplicateCount;

        private static readonly ILogger _log = LoggingSetup.CreateLogger("FunctionLibraryLoader");

        /// <summary>已执行注册的函数库类型数（库 × 世代；诊断口径）。</summary>
        public static int RegisteredTypeCount => Volatile.Read(ref _registeredTypeCount);

        /// <summary>被幂等门跳过重复注册的次数（库 × 世代；诊断口径）。</summary>
        public static int SkippedDuplicateCount => Volatile.Read(ref _skippedDuplicateCount);

        /// <summary>
        /// 域就绪事实（A-6）：插件级函数库装载完成即发一次，载荷 = 该域清单绝对路径。
        /// <para>为什么要事件而不是轮询：宿主的工作流步骤校验只在 PostInit 跑一次，而插件域库在装配阶段
        /// （约 4s 后）才注册；没有「域就绪」事实时，校验只能把「未到相位」误判成「未注册」。</para>
        /// <para>载荷是文件路径（结构事实），调用方按目录名派生域键，不读执行者叙述。</para>
        /// </summary>
        public static event Action<string>? LibraryLoaded;

        /// <summary>插件级装载的函数名（进程级只增集合）：工作流步骤校验据此区分「未注册」与「域未就绪」。</summary>
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _loadedNames
            = new(StringComparer.Ordinal);

        /// <summary>该函数名是否已由插件级函数库装载（A-6 消费面；空名 ⇒ false）。</summary>
        public static bool IsKnownFunction(string? name)
            => !string.IsNullOrWhiteSpace(name) && _loadedNames.ContainsKey(name);

        /// <summary>反射调用失败时解包 <see cref="TargetInvocationException"/>，把库内真实异常（含堆栈）抛给调用方，
        /// 避免只留下 "Target of an invocation" 这类无法定位根因的外层黑盒。</summary>
        private static string DescribeInvocationError(Exception ex)
        {
            var inner = ex is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : ex;
            var text = inner.Message;
            if (inner.StackTrace != null)
                text += "\n" + inner.StackTrace;
            return text;
        }

        public sealed class LoadEntryResult
        {
            public string Name { get; init; } = "";

            public bool Success { get; init; }

            /// <summary>该条目被幂等门跳过（同一库类型已在本世代注册）；<see cref="Success"/> 仍为 true。</summary>
            public bool Skipped { get; init; }

            public string? Error { get; init; }

            public bool Required { get; init; }

            /// <summary>装载三态（派生，不另存字段）：成功且被跳过 ⇒ Skipped；失败且必需 ⇒ Unavailable；失败且可选 ⇒ Degraded。</summary>
            public FunctionLibraryStatus Status
                => Success
                    ? (Skipped ? FunctionLibraryStatus.Skipped : FunctionLibraryStatus.Ready)
                    : (Required ? FunctionLibraryStatus.Unavailable : FunctionLibraryStatus.Degraded);

            public string? ManifestPath { get; init; }

            public string? ConfigPath { get; init; }

            public string? AssemblyPath { get; init; }

            public IReadOnlyList<string> SearchedCandidates { get; init; } = Array.Empty<string>();
        }

        public static IReadOnlyList<LoadEntryResult> Load(
            FunctionRegistry registry,
            string? configPath = null,
            bool autoDiscover = false,
            IEnumerable<string>? domainManifestPaths = null,
            FunctionLibraryEnvironment? environment = null)
        {
            ArgumentNullException.ThrowIfNull(registry);

            var results = new List<LoadEntryResult>();

            var nameTracker = new DuplicateNameTracker();

            if (configPath != null)
            {
                LoadFromConfig(registry, configPath, nameTracker, results, environment, defaultRequired: true);
            }

            // 域清单合并（方案A IoC）：各扩展域自产清单经宿主发现后按同一装载路径注册；
            // 缺失（域未部署/未构建）静默跳过，不阻断宿主（灰态降级约定）。
            if (domainManifestPaths != null)
            {
                foreach (var manifestPath in domainManifestPaths)
                {
                    if (string.IsNullOrWhiteSpace(manifestPath) || !File.Exists(manifestPath))
                        continue;
                    LoadFromConfig(registry, manifestPath, nameTracker, results, environment, defaultRequired: false);
                }
            }

            if (autoDiscover)
            {
                LoadFromAutoDiscovery(registry, nameTracker, results);
            }

            nameTracker.AssertNoDuplicates();

            return results.AsReadOnly();
        }

        /// <summary>
        /// P2：把域函数库清单装载到**插件级函数表**（不触碰全局 FunctionRegistry，不按类型名排斥换代重注册）。
        /// 每代由 PluginHost 传入独立 table；旧 table 随旧 ALC 弃引用。
        /// 以委托注入写入器而非直接依赖插件契约类型，避免 Registry 反向依赖 PluginHost。
        /// </summary>
        public static IReadOnlyList<LoadEntryResult> LoadInto(
            Action<string, Delegate> registerFunction,
            string configPath,
            Func<string, Type?>? resolveType = null,
            FunctionLibraryEnvironment? environment = null)
        {
            ArgumentNullException.ThrowIfNull(registerFunction);
            if (!File.Exists(configPath))
                throw new FileNotFoundException($"函数库配置文件不存在: {configPath}", configPath);

            var manifestPath = Path.GetFullPath(configPath);
            var results = new List<LoadEntryResult>();
            // 惰性构建：全部条目被幂等门跳过时，临时函数表与遍历都不发生。
            FunctionRegistry? registry = null;
            var nameTracker = new DuplicateNameTracker();
            // 幂等世代 = 本代函数表：同一表重复进入按「库 × 世代」跳过并计数；新表即新世代，照常注册。
            var registrationScope = (object?)registerFunction.Target ?? registerFunction;

            using var doc = JsonDocument.Parse(File.ReadAllText(configPath));
            if (!doc.RootElement.TryGetProperty("libraries", out var libraries))
                return results;

            foreach (var lib in libraries.EnumerateArray())
            {
                var descriptor = ParseDescriptor(lib, defaultRequired: false);
                if (!descriptor.Enabled || string.IsNullOrWhiteSpace(descriptor.Name) || string.IsNullOrWhiteSpace(descriptor.TypeName))
                    continue;

                IFunctionLibraryContext? context = null;
                if (environment != null)
                    context = environment.CreateContext(descriptor, manifestPath);

                try
                {
                    var type = (resolveType ?? ResolveTypeFromQualifiedName)(descriptor.TypeName);
                    if (type == null)
                    {
                        results.Add(new LoadEntryResult
                        {
                            Name = descriptor.Name,
                            Success = false,
                            Required = descriptor.Required,
                            ManifestPath = manifestPath,
                            ConfigPath = context?.ResolveOptionalResource(descriptor.ConfigPath),
                            Error = $"无法加载类型 '{descriptor.TypeName}'"
                        });
                        continue;
                    }

                    var registered = RegisterType(
                        () => registry ??= new FunctionRegistry(),
                        type,
                        descriptor.MethodName,
                        nameTracker,
                        registrationScope,
                        context);
                    results.Add(new LoadEntryResult
                    {
                        Name = descriptor.Name,
                        Success = true,
                        Skipped = !registered,
                        Required = descriptor.Required,
                        ManifestPath = manifestPath,
                        ConfigPath = context?.ResolveOptionalResource(descriptor.ConfigPath)
                    });
                }
                catch (Exception ex) when (ex is not InvalidOperationException)
                {
                    results.Add(new LoadEntryResult
                    {
                        Name = descriptor.Name,
                        Success = false,
                        Required = descriptor.Required,
                        ManifestPath = manifestPath,
                        ConfigPath = context?.ResolveOptionalResource(descriptor.ConfigPath),
                        Error = DescribeInvocationError(ex)
                    });
                }
            }

            nameTracker.AssertNoDuplicates();

            if (registry is not null)
            {
                foreach (var name in registry.GetRegisteredNames())
                {
                    if (registry.TryGetDelegate(name, out var handler) && handler is not null)
                    {
                        registerFunction(name, handler);
                        _loadedNames.TryAdd(name, 0);
                    }
                }
            }

            // 域就绪（A-6）：本清单的全部库已装载（含幂等跳过），此后按域重算工作流步骤校验。
            LibraryLoaded?.Invoke(manifestPath);

            return results.AsReadOnly();
        }

        /// <summary>
        /// 由扩展层装配清单（各产品 <c>*.deps.json</c>，见 <c>ExtensionGenerationFactory.Current.Manifests</c>）
        /// 所在目录推导域函数库清单路径（存在者，去重）。宿主不认域内类型，只按目录+文件名约定发现。
        /// </summary>
        public static IReadOnlyList<string> DiscoverDomainManifests(IEnumerable<string>? extensionManifestPaths)
        {
            var found = new List<string>();
            if (extensionManifestPaths is null)
                return found;

            foreach (var manifestPath in extensionManifestPaths)
            {
                if (string.IsNullOrWhiteSpace(manifestPath))
                    continue;

                var dir = Path.GetDirectoryName(manifestPath);
                if (string.IsNullOrEmpty(dir))
                    continue;

                var candidate = Path.Combine(dir, DomainManifestFileName);
                if (File.Exists(candidate) && !found.Contains(candidate, StringComparer.OrdinalIgnoreCase))
                    found.Add(candidate);
            }

            return found;
        }

        /// <summary>在指定目录内发现域函数库清单（存在者返回绝对路径，否则 null）。供无扩展清单上下文的宿主（如 MCP 宿主）按自身输出目录发现。</summary>
        public static string? FindDomainManifest(string? directory)
        {
            if (string.IsNullOrEmpty(directory))
                return null;

            var candidate = Path.Combine(directory, DomainManifestFileName);
            return File.Exists(candidate) ? candidate : null;
        }


    private static void LoadFromConfig(
        FunctionRegistry registry,
        string configPath,
        DuplicateNameTracker nameTracker,
        List<LoadEntryResult> results,
        FunctionLibraryEnvironment? environment,
        bool defaultRequired)
    {
        if (!File.Exists(configPath))
            throw new FileNotFoundException($"函数库配置文件不存在: {configPath}", configPath);

        var manifestPath = Path.GetFullPath(configPath);
        var json = File.ReadAllText(configPath);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (!root.TryGetProperty("libraries", out var libraries))
            return;

        foreach (var lib in libraries.EnumerateArray())
        {
            var descriptor = ParseDescriptor(lib, defaultRequired);
            if (!descriptor.Enabled || string.IsNullOrWhiteSpace(descriptor.Name) || string.IsNullOrWhiteSpace(descriptor.TypeName))
                continue;

            IFunctionLibraryContext? context = null;
            if (environment != null)
                context = environment.CreateContext(descriptor, manifestPath);

            try
            {
                var type = ResolveTypeFromQualifiedName(descriptor.TypeName);
                if (type == null)
                {
                    results.Add(new LoadEntryResult
                    {
                        Name = descriptor.Name,
                        Success = false,
                        Required = descriptor.Required,
                        ManifestPath = manifestPath,
                        ConfigPath = context?.ResolveOptionalResource(descriptor.ConfigPath),
                        Error = $"无法加载类型 '{descriptor.TypeName}'"
                    });
                    continue;
                }

                var registered = RegisterType(() => registry, type, descriptor.MethodName, nameTracker, ProcessScope, context: context);
                results.Add(new LoadEntryResult
                {
                    Name = descriptor.Name,
                    Success = true,
                    Skipped = !registered,
                    Required = descriptor.Required,
                    ManifestPath = manifestPath,
                    ConfigPath = context?.ResolveOptionalResource(descriptor.ConfigPath)
                });
            }
            catch (Exception ex) when (ex is not InvalidOperationException)
            {
                results.Add(new LoadEntryResult
                {
                    Name = descriptor.Name,
                    Success = false,
                    Required = descriptor.Required,
                    ManifestPath = manifestPath,
                    ConfigPath = context?.ResolveOptionalResource(descriptor.ConfigPath),
                    Error = DescribeInvocationError(ex)
                });
            }
        }
    }

    private static FunctionLibraryDescriptor ParseDescriptor(JsonElement lib, bool defaultRequired)
    {
        static string? ReadString(JsonElement node, string name)
            => node.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;

        static bool ReadBool(JsonElement node, string name, bool fallback)
            => node.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? value.GetBoolean()
                : fallback;

        static IReadOnlyList<string> ReadStringArray(JsonElement node, string name)
        {
            if (!node.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
                return Array.Empty<string>();

            return value.EnumerateArray()
                .Where(e => e.ValueKind == JsonValueKind.String)
                .Select(e => e.GetString())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Cast<string>()
                .ToList();
        }

        return new FunctionLibraryDescriptor
        {
            Name = ReadString(lib, "name") ?? string.Empty,
            TypeName = ReadString(lib, "type") ?? string.Empty,
            MethodName = ReadString(lib, "method"),
            Enabled = ReadBool(lib, "enabled", true),
            Required = ReadBool(lib, "required", defaultRequired),
            ResourceRoot = ReadString(lib, "resourceRoot"),
            ConfigPath = ReadString(lib, "config"),
            ExpectedPath = ReadString(lib, "expected"),
            Assemblies = ReadStringArray(lib, "assemblies"),
            AssemblySearchRoots = ReadStringArray(lib, "assemblySearchRoots")
        };
    }

    /// <summary>
    /// 按程序集限定名解析函数库类型。
    /// 两段式：① 默认 ALC（deps.json 已登记的正常库，如 FileDriven.Business/FrontEndDriven）用 Type.GetType；
    /// ② 默认 ALC 失败时交扩展代数工厂（当前代数的 scoped ALC）显式发现（扩展层 Agent.* / GameEditor.*）。
    /// 不再依赖全局 AssemblyLoadContext.Default.Resolving 隐式兜底。
    /// </summary>
    private static Type? ResolveTypeFromQualifiedName(string typeStr)
    {
        var type = Type.GetType(typeStr, throwOnError: false);
        if (type != null)
            return type;

        return ExtensionGenerationFactory.ResolveType(typeStr);
    }

    private static void LoadFromAutoDiscovery(
        FunctionRegistry registry,
        DuplicateNameTracker nameTracker,
        List<LoadEntryResult> results)
    {
        var libraryTypes = AppDomain.CurrentDomain.GetAssemblies()
            .Where(asm => !asm.IsDynamic && !asm.ReflectionOnly)
            .SelectMany(asm =>
            {
                try { return asm.GetExportedTypes(); }
                catch { return Type.EmptyTypes; }
            })
            .Where(t => t is { IsClass: true, IsAbstract: true, IsPublic: true }
                        && t.GetCustomAttribute<FunctionLibraryAttribute>() != null)
            .ToList();

        foreach (var type in libraryTypes)
        {
            var attr = type.GetCustomAttribute<FunctionLibraryAttribute>()!;
            if (!attr.AutoDiscover)
                continue;

            try
            {
                if (!RegisterType(() => registry, type, methodName: null, nameTracker, ProcessScope))
                {
                    // 自动发现与清单装载共用同一道门：重复发现按「库 × 世代」跳过并计数，不再静默 continue。
                    results.Add(new LoadEntryResult { Name = type.Name, Success = true, Skipped = true });
                    continue;
                }

                results.Add(new LoadEntryResult
                {
                    Name = type.Name,
                    Success = true
                });
            }
            catch (Exception ex) when (ex is not InvalidOperationException)
            {
                results.Add(new LoadEntryResult
                {
                    Name = type.Name,
                    Success = false,
                    Error = DescribeInvocationError(ex)
                });
            }
        }
    }

    /// <summary>
    /// 幂等门唯一判定点：库类型 × 注册世代。命中已注册 ⇒ 计数 + Info 可见化后返回 false（调用方记 Skipped）。
    /// </summary>
    private static bool TryEnterScope(object registrationScope, string typeKey)
    {
        var registered = _registeredByScope.GetOrCreateValue(registrationScope);
        lock (registered)
        {
            if (!registered.Add(typeKey))
            {
                Interlocked.Increment(ref _skippedDuplicateCount);
                _log.Info(
                    "Registry",
                    $"跳过重复注册: type={typeKey}, scope={ScopeLabel(registrationScope)}（同一库在同一世代只注册一次）");
                return false;
            }
        }

        Interlocked.Increment(ref _registeredTypeCount);
        return true;
    }

    private static string ScopeLabel(object registrationScope)
        => ReferenceEquals(registrationScope, ProcessScope)
            ? "process"
            : $"{registrationScope.GetType().Name}@{RuntimeHelpers.GetHashCode(registrationScope):X8}";

    /// <param name="registry">函数表供给器：<see cref="LoadInto"/> 借此在全部条目被幂等门跳过时不构建临时表。</param>
    private static bool RegisterType(
        Func<FunctionRegistry> registry,
        Type type,
        string? methodName,
        DuplicateNameTracker nameTracker,
        object registrationScope,
        IFunctionLibraryContext? context = null)
    {
        var typeKey = type.FullName ?? type.Name;
        if (!TryEnterScope(registrationScope, typeKey))
            return false;

        InvokeRegistration(registry(), type, methodName, nameTracker, context);
        return true;
    }

    private static void InvokeRegistration(
        FunctionRegistry registry,
        Type type,
        string? methodName,
        DuplicateNameTracker nameTracker,
        IFunctionLibraryContext? context = null)
    {

        MethodInfo? method = null;

        if (!string.IsNullOrEmpty(methodName))
        {
            method = type.GetMethod(methodName, BindingFlags.Public | BindingFlags.Static);
        }

        if (method == null)
        {
            method = type.GetMethod("RegisterAll", BindingFlags.Public | BindingFlags.Static,
                new[] { typeof(ITrConfigRegistry), typeof(IFunctionLibraryContext) });
        }

        if (method == null)
        {
            method = type.GetMethod("RegisterAll", BindingFlags.Public | BindingFlags.Static,
                new[] { typeof(ITrConfigRegistry) });
        }

        if (method == null)
        {
            method = type.GetMethod("Register", BindingFlags.Public | BindingFlags.Static, Type.EmptyTypes);
        }

        if (method == null)
        {
            throw new InvalidOperationException(
                $"类型 '{type.FullName}' 没有可用的注册方法。需要 RegisterAll(ITrConfigRegistry, IFunctionLibraryContext)、" +
                "RegisterAll(ITrConfigRegistry) 或 Register()。");
        }

        var parameters = method.GetParameters();
        if (parameters.Length == 2
            && typeof(ITrConfigRegistry).IsAssignableFrom(parameters[0].ParameterType)
            && typeof(IFunctionLibraryContext).IsAssignableFrom(parameters[1].ParameterType))
        {
            if (context == null)
            {
                throw new InvalidOperationException(
                    $"'{type.FullName}.{method.Name}' 需要 IFunctionLibraryContext，但当前调用未提供 FunctionLibraryEnvironment。");
            }

            var wrappingRegistry = new ConflictDetectingRegistry(registry, nameTracker);
            method.Invoke(null, new object[] { wrappingRegistry, context });
        }
        else if (parameters.Length == 1 && typeof(ITrConfigRegistry).IsAssignableFrom(parameters[0].ParameterType))
        {
            var wrappingRegistry = new ConflictDetectingRegistry(registry, nameTracker);
            method.Invoke(null, new object[] { wrappingRegistry });
        }
        else if (parameters.Length == 0)
        {
            method.Invoke(null, null);
        }
        else
        {
            throw new InvalidOperationException(
                $"'{type.FullName}.{method.Name}' 的签名不兼容。支持 RegisterAll(ITrConfigRegistry, IFunctionLibraryContext)、" +
                "RegisterAll(ITrConfigRegistry) 或 Register()。");
        }
    }


    private sealed class DuplicateNameTracker
    {
        private readonly HashSet<string> _registered = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<(string Name, string Source1, string Source2)> _collisions = new();

        public bool TryRegister(string name, out string? existingSource)
        {
            if (_registered.Contains(name))
            {
                existingSource = "先前已注册";
                _collisions.Add((name, "先前已注册", "本次注册"));
                return false;
            }

            _registered.Add(name);
            existingSource = null;
            return true;
        }

        public void AssertNoDuplicates()
        {
            if (_collisions.Count == 0)
                return;

            var details = string.Join("; ", _collisions.Select(c =>
                $"'{c.Name}'"));
            throw new InvalidOperationException(
                $"检测到重复注册的函数名: [{details}]。每个函数名只允许注册一次。" +
                "请检查 function-libraries.json 以及各个 Library 的 RegisterAll 方法，确保没有重复注册。");
        }
    }


    private sealed class ConflictDetectingRegistry : ITrConfigRegistry
    {
        private readonly FunctionRegistry _inner;
        private readonly DuplicateNameTracker _tracker;

        public ConflictDetectingRegistry(FunctionRegistry inner, DuplicateNameTracker tracker)
        {
            _inner = inner;
            _tracker = tracker;
        }

        public void Register(string name, Delegate function, string? description = null)
        {
            if (!_tracker.TryRegister(name, out _))
            {
                throw new InvalidOperationException(
                    $"函数名 '{name}' 被重复注册。每个函数名在 FunctionRegistry 中必须唯一。");
            }
            _inner.Register(name, function, description);
        }

        public void Register(string name, Delegate function, IReadOnlyList<IParamConfig> parameters, string? description = null)
        {
            if (!_tracker.TryRegister(name, out _))
            {
                throw new InvalidOperationException(
                    $"函数名 '{name}' 被重复注册。每个函数名在 FunctionRegistry 中必须唯一。");
            }
            _inner.Register(name, function, parameters, description);
        }


        public void Register(string name, ITrConfig config)
            => _inner.Register(name, config);

        public void Unregister(string name)
            => _inner.Unregister(name);

        public bool TryGetConfig(string name, out ITrConfig config)
            => _inner.TryGetConfig(name, out config);

        public bool Contains(string name)
            => _inner.Contains(name);

        public IEnumerable<string> GetRegisteredNames()
            => _inner.GetRegisteredNames();

        public void Clear()
            => _inner.Clear();

        public Delegate? Find(string functionName)
            => _inner.Find(functionName);

        public bool TryGetDescriptor(string name, out IFunctionDescriptor? descriptor)
            => _inner.TryGetDescriptor(name, out descriptor);

        public bool TryGetDelegate(string name, out Delegate? function)
            => _inner.TryGetDelegate(name, out function);
    }
}