using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;

namespace Modules.Registry;

/// <summary>
/// 扩展代数宿主（S4-1 / G7.2）—— <b>一个代数 = 一个可收集 scoped ALC + 其装配清单</b>。
/// 取代原 <c>static ExtensionAssemblyHost</c>：运行状态不再由静态类持有，而随代数实例创建/释放，
/// 使换代（热更新带数据）后旧 ALC 具备被 GC 回收的能力（跨 ALC 类型失效面收敛）。
/// <para>
/// 装载语义（与原实现一致）：扩展层（Agent.* / GameEditor.* / PrjBridge.dll 等）不在 FileDriven 的 deps.json，
/// 由各产品经 DeploySelfToRuntime 聚合输出整体部署到运行目录，并携带各自的 deps.json（扩展闭包清单）；
/// 启动期用 AssemblyDependencyResolver 定位这些清单，建专属 scoped ALC 按 .NET 原生语义装载
/// （传递依赖/版本/native 均由平台处理）。缺失清单时保持空 ALC，降级（契合 TryRegister* 约定）。
/// </para>
/// <para>
/// 诚实边界：可收集（<c>isCollectible: true</c>）≠ 必然回收 —— 默认 ALC 侧若长期持有扩展类型
/// （反射注册的回调/委托/句柄），旧代数仍会存活；故换代须 Drain + **不跨代数复用句柄/委托**（文档 D5）。
/// 本类只保证「代数实例化 + ALC 可收集」。
/// </para>
/// 权威: Frame\DataCenter\Doc\DataCenter-Agent运行时数据接入-设计与实施.md §4（S4-1）、
///      DataCenter-通用化重构与实施计划.md G7.2。
/// </summary>
public sealed class ExtensionGenerationHost
{
    private const string DefaultManifest = "PrjBridge.deps.json";
    private const string IndexFileName = "ExtensionLoaderConfig.json";

    private readonly ExtensionLoadContext? _context;
    private readonly ExtensionTopology _topology;
    private readonly Lazy<DeploymentReport> _deployment;

    /// <summary>创建一代扩展宿主（装配清单解析：显式路径 → 索引文件 → 默认回退；全缺 = 降级空 ALC）。</summary>
    /// <param name="generation">代数号（进程级单调序列；0 = 首个代数）。</param>
    /// <param name="depsJsonPaths">显式 deps.json 清单（按名可相对运行目录）；空 = 按索引文件/默认回退解析。</param>
    /// <param name="topology">部署拓扑（共享面/宿主根）；null = 空拓扑（仅 resolver + AppContext.BaseDirectory）。</param>
    public ExtensionGenerationHost(int generation, IEnumerable<string> depsJsonPaths, ExtensionTopology? topology = null)
    {
        ArgumentNullException.ThrowIfNull(depsJsonPaths);

        Generation = generation;
        Manifests = ResolveManifests(depsJsonPaths.ToArray());
        _topology = topology ?? ExtensionTopology.Empty;
        // 未部署 → 降级（无 scoped ALC；消费方带 null 护栏）
        _context = Manifests.Count > 0
            ? new ExtensionLoadContext(Manifests, $"ExtensionContext#{generation}", _topology.AllProbeDirs())
            : null;
        _deployment = new Lazy<DeploymentReport>(
            () => DeploymentContractBuilder.Build(Generation, Manifests, _topology, _context));
    }

    /// <summary>代数号（进程级单调序列）。</summary>
    public int Generation { get; }

    /// <summary>本代数装载的全部扩展 deps.json 清单（绝对路径；未部署时为空）。</summary>
    public IReadOnlyList<string> Manifests { get; }

    /// <summary>主扩展 deps.json（首个清单；未部署时为空串）。兼容旧取用方。</summary>
    public string DepsJsonPath => Manifests.Count > 0 ? Manifests[0] : "";

    /// <summary>本代数是否已装载 scoped ALC（false = 未部署降级）。</summary>
    public bool IsLoaded => _context is not null;

    /// <summary>
    /// 装载上下文弱引用（<b>换代回收判据</b>：<see cref="Unload"/> 且外部引用释放后 <c>IsAlive == false</c>；
    /// 未装载时为 null）。
    /// </summary>
    public WeakReference? ContextReference => _context is null ? null : new WeakReference(_context);

    /// <summary>按程序集限定名在本代数的 scoped ALC 里解析类型（显式发现，不撞 Type.GetType 运气）。</summary>
    public Type? ResolveType(string typeStr)
    {
        if (_context == null)
            return null;

        var comma = typeStr.IndexOf(',');
        if (comma < 0)
            return null;

        var fullTypeName = typeStr.Substring(0, comma).Trim();
        var asmName = typeStr.Substring(comma + 1).Trim();
        var nextComma = asmName.IndexOf(',');
        if (nextComma >= 0)
            asmName = asmName.Substring(0, nextComma).Trim();

        if (fullTypeName.Length == 0 || asmName.Length == 0)
            return null;

        try
        {
            var asm = _context.LoadFromAssemblyName(new AssemblyName(asmName));
            return asm.GetType(fullTypeName, throwOnError: false);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>按程序集简单名在本代数的 scoped ALC 里加载（供 PrjBridgeWiringHook 等反射装载用）。</summary>
    public Assembly? Load(string simpleName)
    {
        if (_context == null)
            return null;

        try
        {
            return _context.LoadFromAssemblyName(new AssemblyName(simpleName));
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 共享边界副本检测：本代数各扩展清单目录内**不得**出现共享边界程序集副本。
    /// 副本 = 版本偏斜面（<c>AssemblyVersion</c> 恒 1.0.0.0 ⇒ <see cref="ExtensionLoadContext.Load"/> 的
    /// "默认 ALC 同名优先复用"会选中较旧一方 ⇒ 调用新成员即 MissingMethodException）。
    /// 仅诊断，不抛异常；运行期硬判在 <see cref="ExtensionLoadContext.Load"/>（fail-fast 带诊断）。
    /// </summary>
    public IReadOnlyList<string> FindSharedBoundaryCopies()
    {
        var copies = new List<string>();
        foreach (var manifest in Manifests)
        {
            var dir = Path.GetDirectoryName(manifest);
            if (string.IsNullOrEmpty(dir))
                continue;

            foreach (var name in SharedBoundaryCatalog.Names)
            {
                var candidate = Path.Combine(dir, name + ".dll");
                if (File.Exists(candidate))
                    copies.Add(candidate);
            }
        }

        return copies;
    }

    /// <summary>
    /// 单清单部署校验结果（<c>Manifest</c> = 该清单自身绝对路径；<c>Missing</c> = 其 runtime 资产磁盘缺失项）。
    /// </summary>
    public sealed record ManifestValidation(string Manifest, IReadOnlyList<string> Missing)
    {
        /// <summary>本清单闭包齐备。</summary>
        public bool IsComplete => Missing.Count == 0;
    }

    /// <summary>
    /// 部署报告（本代唯一快照）—— <b>唯一</b>部署事实来源；按简单名跨清单去重，
    /// 解析语义 = <see cref="ExtensionLoadContext"/> resolver 联合投影。
    /// </summary>
    public DeploymentReport GetDeploymentReport() => _deployment.Value;

    /// <summary>
    /// 兼容视图：逐清单归因（同一缺失资产只在该清单声明项中出现；全局解析成功则不计缺失）。
    /// 新代码请直接用 <see cref="GetDeploymentReport"/>。
    /// </summary>
    public IReadOnlyList<ManifestValidation> ValidateDeploymentReport()
    {
        var report = GetDeploymentReport();
        var result = new List<ManifestValidation>(Manifests.Count);
        foreach (var depsPath in Manifests)
        {
            var missing = report.Assets
                .Where(a => !a.Resolved
                    && a.DeclaredByManifests.Contains(depsPath, StringComparer.OrdinalIgnoreCase))
                .Select(a => a.Name)
                .ToArray();
            result.Add(new ManifestValidation(depsPath, missing));
        }
        return result;
    }

    /// <summary>兼容视图：唯一缺失资产简单名（跨清单去重）。</summary>
    public IReadOnlyList<string> ValidateDeployment()
        => GetDeploymentReport().MissingAssets.Select(a => a.Name).ToArray();

    /// <summary>
    /// 卸载本代数的 scoped ALC（换代调用：Drain 后、确认无跨代引用时调用）。
    /// 卸载不阻塞 GC；回收由运行时决定（判据见 <see cref="ContextReference"/>）。
    /// </summary>
    public void Unload() => _context?.Unload();

    /// <summary>解析装配清单集合：显式路径 → 索引文件 → 默认回退。</summary>
    private static List<string> ResolveManifests(string[] explicitPaths)
    {
        var result = new List<string>();

        foreach (var p in explicitPaths)
        {
            if (string.IsNullOrWhiteSpace(p))
                continue;
            var full = Path.IsPathRooted(p) ? p : Path.Combine(AppContext.BaseDirectory, p);
            if (File.Exists(full) && !result.Contains(full, StringComparer.OrdinalIgnoreCase))
                result.Add(full);
        }
        if (result.Count > 0)
            return result;

        var index = Path.Combine(AppContext.BaseDirectory, IndexFileName);
        if (File.Exists(index))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(index));
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                    foreach (var item in doc.RootElement.EnumerateArray())
                    {
                        var name = item.GetString();
                        if (string.IsNullOrWhiteSpace(name))
                            continue;
                        var full = Path.IsPathRooted(name) ? name : Path.Combine(AppContext.BaseDirectory, name);
                        if (File.Exists(full) && !result.Contains(full, StringComparer.OrdinalIgnoreCase))
                            result.Add(full);
                    }
            }
            catch
            {
                // 索引解析失败 → 落入默认回退
            }
        }

        if (result.Count == 0)
        {
            var fallback = Path.Combine(AppContext.BaseDirectory, DefaultManifest);
            if (File.Exists(fallback))
                result.Add(fallback);
        }

        return result;
    }
}

/// <summary>
/// 扩展代数工厂（S4-1）—— 进程级代数序列 + <b>当前代数的唯一持有者</b>。
/// 业务侧经本工厂取当前代数（<b>不自行持有</b> ALC/代数实例，否则旧代数无法回收）；
/// 换代 = <see cref="Swap"/>（新代数就位、返回旧代数）→ 调用方 Drain 后 <see cref="ExtensionGenerationHost.Unload"/>。
/// <para>
/// 迁移说明：本类取代原 <c>static ExtensionAssemblyHost</c> 的全部静态面 ——
/// <see cref="Initialize"/>（启动期注册清单，幂等首调生效）、<see cref="ResolveType"/>/<see cref="Load"/>
/// （装载期解析；未初始化时惰性初始化，语义同原实现）、<see cref="ValidateDeployment"/>（诊断）。
/// </para>
/// </summary>
public static class ExtensionGenerationFactory
{
    private static readonly object Gate = new();
    private static ExtensionGenerationHost? _current;
    private static int _generation;
    private static bool _initialized;
    private static ExtensionTopology _topology = ExtensionTopology.Empty;

    /// <summary>当前代数（未初始化 → 惰性按默认清单来源创建首个代数；线程安全）。</summary>
    public static ExtensionGenerationHost Current
    {
        get
        {
            lock (Gate)
            {
                if (!_initialized)
                {
                    _current = new ExtensionGenerationHost(_generation, Array.Empty<string>(), _topology);
                    _initialized = true;
                }
                return _current!;
            }
        }
    }

    /// <summary>当前代数号（0 = 首个代数）。</summary>
    public static int Generation { get { lock (Gate) return _generation; } }

    /// <summary>是否已创建首个代数。</summary>
    public static bool IsInitialized { get { lock (Gate) return _initialized; } }

    /// <summary>启动期创建首个代数（幂等：首调生效，与原 <c>Initialize</c> 语义一致）。</summary>
    public static ExtensionGenerationHost Initialize(params string[] depsJsonPaths)
    {
        ArgumentNullException.ThrowIfNull(depsJsonPaths);

        lock (Gate)
        {
            if (!_initialized)
            {
                _current = new ExtensionGenerationHost(_generation, depsJsonPaths, _topology);
                _initialized = true;
            }
            return _current!;
        }
    }

    /// <summary>启动期创建首个代数（显式部署拓扑；拓扑只影响部署校验，不改变 ALC 清单顺序）。</summary>
    public static ExtensionGenerationHost Initialize(ExtensionTopology topology, params string[] depsJsonPaths)
    {
        ArgumentNullException.ThrowIfNull(topology);
        ArgumentNullException.ThrowIfNull(depsJsonPaths);

        lock (Gate)
        {
            _topology = topology;
            if (!_initialized)
            {
                _current = new ExtensionGenerationHost(_generation, depsJsonPaths, topology);
                _initialized = true;
            }
            return _current!;
        }
    }

    /// <summary>
    /// 换代：创建 <c>generation+1</c> 的新代数并交换当前指向；返回旧代数（调用方 Drain 后 Unload）。
    /// 失败语义：新代数构造异常 → 当前指向不变（旧代数继续可用，不半迁）。
    /// </summary>
    public static ExtensionGenerationHost? Swap(params string[] depsJsonPaths)
    {
        ArgumentNullException.ThrowIfNull(depsJsonPaths);

        lock (Gate)
        {
            var next = new ExtensionGenerationHost(_generation + 1, depsJsonPaths, _topology);
            var previous = _current;
            _current = next;
            _generation = next.Generation;
            _initialized = true;
            return previous;
        }
    }

    /// <summary>换代（显式部署拓扑；热更新态把 gen 目录/共享根一并注入）。</summary>
    public static ExtensionGenerationHost? Swap(ExtensionTopology topology, params string[] depsJsonPaths)
    {
        ArgumentNullException.ThrowIfNull(topology);
        ArgumentNullException.ThrowIfNull(depsJsonPaths);

        lock (Gate)
        {
            _topology = topology;
            var next = new ExtensionGenerationHost(_generation + 1, depsJsonPaths, topology);
            var previous = _current;
            _current = next;
            _generation = next.Generation;
            _initialized = true;
            return previous;
        }
    }

    /// <summary>测试隔离：清空当前代数与序列（不 Unload，便于断言旧代数回收）。</summary>
    public static void ResetForTesting()
    {
        lock (Gate)
        {
            _current = null;
            _generation = 0;
            _initialized = false;
            _topology = ExtensionTopology.Empty;
        }
    }

    /// <summary>按程序集限定名在当前代数解析类型（未部署 → null）。</summary>
    public static Type? ResolveType(string typeStr) => Current.ResolveType(typeStr);

    /// <summary>按程序集简单名在当前代数加载（未部署 → null）。</summary>
    public static Assembly? Load(string simpleName) => Current.Load(simpleName);

    /// <summary>部署报告（当前代数唯一快照；未装载 = 空报告）。</summary>
    public static DeploymentReport GetDeploymentReport() => Current.GetDeploymentReport();

    /// <summary>部署校验（当前代数；未装载 = 空清单）。</summary>
    public static IReadOnlyList<string> ValidateDeployment() => Current.ValidateDeployment();

    /// <summary>部署校验报告（当前代数；带清单来源，未装载 = 空报告）。</summary>
    public static IReadOnlyList<ExtensionGenerationHost.ManifestValidation> ValidateDeploymentReport()
        => Current.ValidateDeploymentReport();

    /// <summary>
    /// 共享边界副本检测（当前代数；未装载 = 空清单）。
    /// 非空即缺陷：共享边界程序集必须全进程唯一物理副本（详见 <see cref="SharedBoundaryCatalog"/>）。
    /// </summary>
    public static IReadOnlyList<string> FindSharedBoundaryCopies() => Current.FindSharedBoundaryCopies();
}

/// <summary>
/// 专属扩展装载上下文：以多个 AssemblyDependencyResolver（一个清单一个）解析。<b>可收集</b>（S4-1：换代回收前提）。
/// Load 覆写先复用默认 ALC 已加载的同名程序集（防 FileDriven.Abstractions 等类型身份分裂），
/// 再按清单顺序 fallback 定位 DLL；所有清单找不到返回 null → 交还默认 ALC。
/// </summary>
public sealed class ExtensionLoadContext : AssemblyLoadContext
{
    /// <summary>跨 ALC 共享契约程序集（Agent 就绪面 <c>AgentCapabilityState</c> 的宿主侧唯一副本）。</summary>
    private const string SharedContractAssembly = "FileDriven.Abstractions";

    private readonly List<AssemblyDependencyResolver> _resolvers;
    private readonly List<string> _probeDirs;

    /// <summary>共享契约签名探针状态（0=未探测, 1=已探测；每代仅探一次，不进热路径、不重复反射）。</summary>
    private int _contractSurfaceProbed;

    /// <param name="depsJsonPaths">扩展 deps.json 清单集合。</param>
    /// <param name="name">ALC 名称（诊断用；默认 "ExtensionContext"，代数宿主按代数号命名）。</param>
    /// <param name="probeDirs">额外探测根（共享面/宿主根；部署校验用，不改变 Load 的 resolver 顺序）。</param>
    public ExtensionLoadContext(
        IEnumerable<string> depsJsonPaths,
        string name = "ExtensionContext",
        IEnumerable<string>? probeDirs = null)
        : base(name, isCollectible: true)
    {
        _resolvers = depsJsonPaths
            .Where(File.Exists)
            .Select(p => new AssemblyDependencyResolver(p))
            .ToList();
        _probeDirs = (probeDirs ?? Enumerable.Empty<string>())
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// 部署校验专用：按 <see cref="Load"/> 的同源顺序解析资产路径，但**不触发装载**。
    /// 解析顺序 = 默认 ALC 已装载 → resolver[] → 拓扑根 → App 根。
    /// </summary>
    public bool TryResolveAsset(string simpleName, out string? path, out string? via)
    {
        path = null;
        via = null;
        if (string.IsNullOrWhiteSpace(simpleName))
            return false;

        foreach (var loaded in AssemblyLoadContext.Default.Assemblies)
        {
            if (string.Equals(loaded.GetName().Name, simpleName, StringComparison.OrdinalIgnoreCase))
            {
                path = string.IsNullOrEmpty(loaded.Location) ? simpleName : loaded.Location;
                via = "default-alc";
                return true;
            }
        }

        foreach (var resolver in _resolvers)
        {
            try
            {
                var resolved = resolver.ResolveAssemblyToPath(new AssemblyName(simpleName));
                if (resolved is not null && File.Exists(resolved))
                {
                    path = resolved;
                    via = "resolver";
                    return true;
                }
            }
            catch
            {
                // 单个 resolver 异常不影响其他 resolver（与 Load 的容错语义一致）
            }
        }

        foreach (var dir in _probeDirs)
        {
            var candidate = Path.Combine(dir, simpleName + ".dll");
            if (File.Exists(candidate))
            {
                path = candidate;
                via = "topology";
                return true;
            }
        }

        var appCandidate = Path.Combine(AppContext.BaseDirectory, simpleName + ".dll");
        if (File.Exists(appCandidate))
        {
            path = appCandidate;
            via = "app";
            return true;
        }

        return false;
    }

    /// <summary>
    /// 共享契约跨边界签名探针（<b>每代一次</b>，仅在扩展请求复用默认 ALC 的 <see cref="SharedContractAssembly"/> 时触发）。
    /// <para>
    /// 动机：共享契约程序集 <c>AssemblyVersion</c> 恒 1.0.0.0，CLR 无法区分新旧副本 ⇒ 扩展按新签名编译、
    /// 宿主副本仍是旧签名时，调用点要到深处才以 <c>MissingMethodException</c> 爆出（真因被上层折叠）。
    /// 此处按成员**存在性**（至少 <c>Ready</c> / <c>IsAvailable</c>）对账，失配即 fail-fast 并给出重编处置。
    /// </para>
    /// <para>成本：非共享契约程序集只做一次名称比较；命中后仅首代首次做一次反射（<see cref="_contractSurfaceProbed"/> 闸门）。</para>
    /// </summary>
    private void VerifySharedContractSurface(Assembly loaded)
    {
        if (!string.Equals(loaded.GetName().Name, SharedContractAssembly, StringComparison.OrdinalIgnoreCase))
            return;
        if (Interlocked.Exchange(ref _contractSurfaceProbed, 1) != 0)
            return;

        var stateType = loaded.GetType("FileDriven.Abstractions.Ports.Agent.AgentCapabilityState", throwOnError: false);
        var missing = new List<string>();
        if (stateType is null)
        {
            missing.Add("FileDriven.Abstractions.Ports.Agent.AgentCapabilityState");
        }
        else
        {
            if (stateType.GetProperty("IsAvailable") is null)
                missing.Add("AgentCapabilityState.IsAvailable");

            // 跨边界稳定面 = 前 3 参形态 Ready(capabilities, phase, failedModules[, attemptState, summary])：
            // 追加可选尾参不改调用语义；按精确元数判定会把新契约误判为旧副本（探针自身失效 ⇒ 全扩展被拒装）。
            if (!stateType.GetMethods().Any(m => IsReadyContractShape(m)))
                missing.Add("AgentCapabilityState.Ready(capabilities, phase, failedModules)");
        }

        if (missing.Count == 0)
            return;

        throw new FileLoadException(
            $"[共享契约] '{SharedContractAssembly}' 的跨边界成员缺失（{string.Join("; ", missing)}）："
            + "扩展程序集与宿主共享契约不同批（AssemblyVersion 恒 1.0.0.0，CLR 不区分版本）⇒ 跨 ALC 调用必然 MissingMethodException。 "
            + @"处置：重编扩展（dotnet build Projects\PrjBridge\PrjBridge.sln）与宿主共享面（dotnet build Projects\FileDriven\FileDriven.sln）后重启。",
            SharedContractAssembly);
    }

    /// <summary>Ready 契约形态：名称 + 前 3 参类型（可选尾参不计，向后兼容追加参数）。</summary>
    private static bool IsReadyContractShape(MethodInfo method)
    {
        if (!string.Equals(method.Name, "Ready", StringComparison.Ordinal))
            return false;
        var parameters = method.GetParameters();
        return parameters.Length >= 3
            && IsReadOnlyListOf(parameters[0].ParameterType)
            && parameters[1].ParameterType == typeof(string)
            && IsReadOnlyListOf(parameters[2].ParameterType);
    }

    private static bool IsReadOnlyListOf(Type type)
        => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>);

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        if (assemblyName.Name == null)
            return null;

        // 默认 ALC 已加载同名程序集则复用，避免同一类型两份身份
        foreach (var loaded in AssemblyLoadContext.Default.Assemblies)
        {
            if (string.Equals(loaded.GetName().Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase))
            {
                VerifySharedContractSurface(loaded);
                return loaded;
            }
        }

        // 反共享程序集双副本分裂（根治 Method not found / Entry point was not found）：
        // FileDriven 宿主引擎与 Agent 扩展共享几乎整条引擎/UI 栈（WorkFlowMethod/Share.*/Plate.*/HtmlViewer 等）。
        // 若此处按 deps.json 自装，宿主(默认 ALC)与 Agent(scoped ALC)各持一份 → 跨边界类型身份分裂 → 成员签名不相容。
        // 故：凡默认 ALC **可解析**（即 FileDriven 依赖链能装载的共享程序集）一律复用默认副本（单一身份）；
        // 仅 Agent-only / 扩展专属（默认解析不到）才落到本 scoped ALC 自装。
        Assembly? byDefault = null;
        try
        {
            byDefault = AssemblyLoadContext.Default.LoadFromAssemblyName(assemblyName);
        }
        catch (FileNotFoundException) { /* 默认 ALC 无法解析 = Agent-only/扩展专属，落入下方自装 */ }
        catch (BadImageFormatException) { /* 交由下方自装（按 deps.json 定位）兜底 */ }
        // F-23：装载期还可能抛 FileLoadException/IOException（文件占用/损坏/权限/依赖缺失）——
        // 原仅捕前两类会让异常从 ALC 装载路径（AssemblyResolve）冒泡；统一交下方自装兜底。
        catch (FileLoadException) { /* 交下方自装兜底 */ }
        catch (IOException) { /* 交下方自装兜底 */ }

        // 探针在异常边界**之外**执行：契约失配必须冒泡为 fail-fast，不得被上方装载容错吞掉。
        if (byDefault != null)
        {
            VerifySharedContractSurface(byDefault);
            return byDefault;
        }

        // ★ 共享边界程序集（宿主默认 ALC 与扩展 scoped ALC 的共用面）：唯一合法来源 = 宿主默认 ALC
        //   （权威目录 $(CsharpBuildOutputDir)，经 LauncherBootstrap 的 Default.Resolving 探针就地解析）。
        //   走到此处 = 默认 ALC 解析失败 ⇒ 宿主未接线/权威目录缺失；**禁止**落入下方 scoped 自装：
        //   自装既造跨 ALC 类型身份分裂，又（若扩展目录恰带副本）形成版本偏斜面 —— 且故障会以
        //   MissingMethodException 在深处静默爆出、被上层 catch 折叠成"（会话初始化失败）…"，真因被掩盖。
        //   装配点缺失即缺陷：此处 fail-fast 并给出可核对的处置命令。
        if (SharedBoundaryCatalog.Contains(assemblyName.Name))
        {
            var localCopy = _resolvers
                .Select(r => r.ResolveAssemblyToPath(assemblyName))
                .FirstOrDefault(p => p is not null);
            var diagnosis = localCopy is null
                ? "扩展清单未解析到该程序集，且宿主默认 ALC 亦不可解析（宿主未装载共享面/权威烘焙目录缺失）。"
                : $"扩展输出目录自带副本（{localCopy}）—— 共享边界程序集必须全进程唯一物理副本，该副本即版本偏斜面（应 Private=false 不复制）。";
            throw new FileLoadException(
                $"[共享边界] 程序集 '{assemblyName.Name}' 必须由宿主默认 ALC 解析（唯一权威副本 = 权威烘焙目录 Frame\\CsharpPrj\\BuildOutput\\<Config>\\{assemblyName.Name}.dll）。{diagnosis} " +
                @"处置：确认真实权威副本存在并重建宿主（dotnet build Frame\CsharpPrj\MainProj.sln → dotnet build Projects\FileDriven\FileDriven.sln）。",
                assemblyName.Name);
        }

        foreach (var resolver in _resolvers)
        {
            var path = resolver.ResolveAssemblyToPath(assemblyName);
            if (path != null)
                return LoadFromAssemblyPath(path);
        }

        return null;
    }

    protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
    {
        foreach (var resolver in _resolvers)
        {
            var path = resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
            if (path != null)
                return LoadUnmanagedDllFromPath(path);
        }

        return IntPtr.Zero;
    }
}

/// <summary>
/// 共享边界程序集目录（唯一定义点）—— 宿主默认 ALC 与扩展 scoped ALC 的**共用面**。
///
/// <para>
/// 不变式：共享边界程序集在进程内**唯一物理副本**，落宿主可解析目录（<c>$(CsharpBuildOutputDir)</c>，
/// 经 <c>LauncherBootstrap.InitModule</c> 的 <c>Default.Resolving</c> 探针就地解析）；
/// 扩展侧一律 <c>Private=false</c>，既不自带副本、也不源码重编译。
/// </para>
/// <para>
/// <b>两阶段权威（B · 统一装载面，2026-10-14）</b>：CsharpPrj 核心域全族（Share.* / Plate.* / WorkFlowMethod 等）
/// 事实上亦属本共用面（<see cref="ExtensionLoadContext.Load"/> 对「默认 ALC 可解析」者一律复用默认副本）。
/// 其**运行期**权威来源 = 生效代目录 <c>gen-&lt;n&gt;</c>（探针优先解析，与 Agent.* 同批构建的自洽闭包）；
/// **构建期**权威仍为 <c>$(CsharpBuildOutputDir)</c>（探针回落链）。两来源不同批的静默混载由此在结构上消除。
/// </para>
/// <para>
/// 违反后果（2026-09-27 实测）：两份副本因 <c>AssemblyVersion</c> 恒 1.0.0.0 而无法被 CLR 区分 ⇒
/// <see cref="ExtensionLoadContext.Load"/> 的"默认 ALC 同名优先复用"选中较旧副本 ⇒
/// 调用新成员 <c>MissingMethodException</c>（表现为"（会话初始化失败）Method not found: …"）。
/// </para>
/// <para>
/// 名称清单须与 <c>Projects\BuildFramework\SharedBoundaryRefs.props</c> 的 <c>SharedBoundaryAssembly</c>
/// 一致，由构建门禁 <c>Projects\BuildFramework\Check-BakeFramework.ps1</c> #7–#9 对账。
/// </para>
/// </summary>
internal static class SharedBoundaryCatalog
{
    /// <summary>共享边界程序集名清单（唯一人工维护点之一；改动须同步 SharedBoundaryRefs.props）。</summary>
    public static readonly string[] Names =
    [
        "Route", "PluginHost",
        // 表面栈跨宿主/扩展共享同一接口与记录签名（ISurfaceInstallTarget.SurfaceDecisions 等）：
        // 未登记时扩展 ALC 会按 deps.json 自装副本，与宿主默认 ALC 形成双身份，
        // 表现为 TypeLoadException「does not have an implementation」。登记后默认 ALC 不可解析即 fail-fast。
        "Card.Contract", "Share.SurfacePaint", "Share.Conversation", "FrontEndDriven",
    ];

    /// <summary>是否为共享边界程序集（大小写不敏感）。</summary>
    public static bool Contains(string? simpleName) =>
        !string.IsNullOrEmpty(simpleName)
        && Array.Exists(Names, n => string.Equals(n, simpleName, StringComparison.OrdinalIgnoreCase));
}
