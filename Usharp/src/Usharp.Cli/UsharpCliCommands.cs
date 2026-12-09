using System.Globalization;
using System.Text.Json;
using Plate.DslMethod;
using Plate.DslMethod.Schema;
using Share.HostAssembly.Commands;
using Plate.ComputeCore;
using Usharp.Adapters.Observability;
using Usharp.Compute;
using Usharp.Matrix;
using Usharp.Semantics;

namespace Usharp.Cli;

/// <summary>
/// Usharp 四命令（<c>build</c> / <c>lint</c> / <c>graph</c> / <c>matrix</c>）：只做编排 ——
/// 编译、闸A、引用即边、图能力、矩阵装配一律复用语言核心的单一实现，不另写第二份判据。
/// <para>逻辑与 IO 分离（<see cref="TextWriter"/> 注入），便于测试直接驱动；退出码：
/// <see cref="ExitOk"/> 通过 / <see cref="ExitFailed"/> 有 error / <see cref="ExitUsage"/> 用法错误。</para>
/// </summary>
public static class UsharpCliCommands
{
    public const int ExitOk = ConsoleCommandHost.ExitOk;
    public const int ExitFailed = ConsoleCommandHost.ExitFailed;
    public const int ExitUsage = ConsoleCommandHost.ExitUsage;

    /// <summary>用法文本（单一真源：--help 与用法错误共用）。</summary>
    public const string Usage = """
        Usharp CLI —— 以矩阵为框架、引用关系为核心的逻辑语言工具链
          build  <file|dir>                                         编译取数（空间/坐标/矩阵/流/引用/边 + 诊断）
          lint   <file|dir>                                         四检：悬空 / 废弃 / 循环 / 反向引用
          graph  <file|dir> [--reachable <n>] [--path <a> <b>]       引用图查询（环检测 / 影响域 / 两点路径）
          matrix <file|dir>                                         矩阵装配取数（值域矩阵 / 转移表）
          compute <file|dir>                                        计算清单（[Compute] → compute.manifest.json）
          compute <file|dir> --run <calcId> [--seed N] [--arg k=v]… [--json] 执行计算（默认注入命名作用域随机端口；--json 只落取值 JSON）
          obs    <file|dir>                                         观测取数（[Obs] 闸A + manifest；未装配后端 → US9002）
          relation-plan <file|dir>                                  关系计划发射（operations / invariants / derivations）
          verify <file|dir> [--emit-flows]                         框架一致性审计（码表/严重度/重复 id/前缀表；--emit-flows 追加发射期诊断）
          verify --suite <dir>                                     回归套件（按 expected.tsv 逐文件断言 code/severity/line/exit）
        """;

    /// <summary>命令入口。</summary>
    /// <remarks>
    /// 子命令路由 / 位置参数个数 / 用法回显 / 退出码 / 异常边界统一由
    /// <see cref="ConsoleCommandHost"/> 承载；本方法只做命令注册与后端注入。
    /// </remarks>
    public static int Run(
        IReadOnlyList<string> args, TextWriter output,
        IUsharpGraphBackend? backend = null, IUsharpObservabilityBackend? obsBackend = null)
    {
        ArgumentNullException.ThrowIfNull(output);

        var host = new ConsoleCommandHost(Usage)
            .Register(new CommandSpec("build", "<file|dir>", 1, (rest, writer) => Build(rest[0], writer)) { MaxArgs = 1 })
            .Register(new CommandSpec("matrix", "<file|dir>", 1, (rest, writer) => Matrix(rest[0], writer)) { MaxArgs = 1 })
            .Register(new CommandSpec("lint", "<file|dir>", 1, (rest, writer) => Lint(rest[0], writer, backend)) { MaxArgs = 1 })
            .Register(new CommandSpec("graph", "<file|dir> [--reachable <n>] [--path <a> <b>]", 0,
                (rest, writer) => RunGraph(rest, writer, backend)))
            .Register(new CommandSpec("obs", "<file|dir>", 1, (rest, writer) => Obs(rest[0], writer, obsBackend)) { MaxArgs = 1 })
            .Register(new CommandSpec("relation-plan", "<file|dir>", 1, (rest, writer) => RelationPlan(rest[0], writer)) { MaxArgs = 1 })
            .Register(new CommandSpec("compute", "<file|dir> [--run <calcId>] [--seed N] [--arg k=v]…", 1,
                (rest, writer) => ComputeCommand(rest, writer)))
            .Register(new CommandSpec("verify", "<file|dir> | --suite <dir>", 0,
                (rest, writer) => RunVerify(rest, writer)));

        // 单流：本工具的历史协议把用法回显写标准输出（测试只看 writer），故 error 与 output 同流。
        return host.Run(args, output, output);
    }

    /// <summary>编译取数：规模快照 + 诊断报表（有 error → 退出码 1）。</summary>
    public static int Build(string path, TextWriter output)
    {
        var compilation = Compile(path, output, out var failure);
        if (compilation is null) return failure;

        var s = compilation.Snapshot();
        output.WriteLine($"空间 {s.Spaces} / 坐标 {s.Coordinates} / 矩阵 {s.Matrices} / 流 {s.Flows} / "
                         + $"引用 {s.Refs} / 边 {s.Edges} / 错误 {s.Errors} / 警告 {s.Warnings}");
        WriteDiagnostics(compilation.Diagnostics, output);

        return compilation.HasErrors ? ExitFailed : ExitOk;
    }

    /// <summary>
    /// 四检：① 悬空引用（<c>[CR]</c> 不可解析，US2001）② 废弃指向（仍被引用的 <c>dep</c> 声明，US2002）
    /// ③ 循环引用（经图后端，US4001；未装配 → US9001 可见化）④ 反向引用（报表，不产生诊断）。
    /// </summary>
    public static int Lint(string path, TextWriter output, IUsharpGraphBackend? backend = null)
    {
        var compilation = Compile(path, output, out var failure);
        if (compilation is null) return failure;

        var errors = 0;

        ReportSection("① 悬空引用", compilation.Diagnostics.Where(d => d.Code == UsharpCodes.CrDangling).ToList(),
            output, ref errors);
        ReportSection("② 废弃指向", DeprecatedReferenced(compilation), output, ref errors);

        var graph = new UsharpGraphService(backend).Analyze(compilation);
        ReportSection("③ 循环引用", graph.Where(d => d.Code == UsharpCodes.CircularReference).ToList(), output, ref errors);
        foreach (var notice in graph.Where(d => d.Code == UsharpCodes.GraphBackendUnavailable))
            output.WriteLine($"   · {notice.Code}: {notice.Message}");

        WriteReverseReferences(compilation, output);

        return Finish(compilation, errors);
    }

    /// <summary>引用图查询：环检测 / 流完整性 / 影响域（--reachable）/ 两点路径（--path）。</summary>
    public static int Graph(
        string path, TextWriter output, IUsharpGraphBackend? backend = null,
        string? reachable = null, string? from = null, string? to = null)
    {
        var compilation = Compile(path, output, out var failure);
        if (compilation is null) return failure;

        var edges = UsharpEdgeSelection.GraphEdges(compilation);
        output.WriteLine($"引用图：节点 {UsharpEdgeSelection.Nodes(edges).Count} / 边 {edges.Count}"
                         + "（落图子集：不含 Over / RowRef）");

        var service = new UsharpGraphService(backend);
        var diagnostics = service.Analyze(compilation);
        var errors = 0;

        ReportSection("环检测", diagnostics.Where(d => d.Code == UsharpCodes.CircularReference).ToList(), output, ref errors);
        foreach (var notice in diagnostics.Where(d => d.Code == UsharpCodes.GraphBackendUnavailable))
            output.WriteLine($"   · {notice.Code}: {notice.Message}");
        ReportSection("流完整性", diagnostics.Where(d => d.Code == UsharpCodes.FlowIntegrityViolation).ToList(), output, ref errors);

        if (!string.IsNullOrWhiteSpace(reachable))
        {
            var set = service.Reachable(compilation, reachable!);
            output.WriteLine($"影响域（可达集）({reachable})：{set.Count} 个");
            output.WriteLine($"   {string.Join(", ", set.OrderBy(n => n, StringComparer.Ordinal))}");
        }

        if (!string.IsNullOrWhiteSpace(from) && !string.IsNullOrWhiteSpace(to))
            output.WriteLine($"两点可达 {from} → {to}：{(service.HasPath(compilation, from!, to!) ? "是" : "否")}");

        return Finish(compilation, errors);
    }

    /// <summary>矩阵装配取数：绑定（值域矩阵 / 转移表）+ 装配诊断。</summary>
    public static int Matrix(string path, TextWriter output)
    {
        var compilation = Compile(path, output, out var failure);
        if (compilation is null) return failure;

        var result = UsharpMatrixEmitter.Emit(compilation);
        output.WriteLine($"矩阵绑定 {result.Bindings.Count} 个 / 装配诊断 {result.Diagnostics.Count}");
        foreach (var b in result.Bindings)
            output.WriteLine($"   · {b.MatrixId}（{KindLabel(b.Kind)}"
                             + $"，over={b.OverSpaceId}，行 {b.RowCount}）");
        WriteDiagnostics(result.Diagnostics, output);

        return Finish(compilation, result.HasErrors ? 1 : 0);
    }

    /// <summary>矩阵读法标签（<c>matrix</c> 取数可读性；读法集合权威 = <see cref="UsharpMatrixKind"/>）。</summary>
    private static string KindLabel(UsharpMatrixKind kind) => kind switch
    {
        UsharpMatrixKind.Parameter => "值域矩阵",
        UsharpMatrixKind.Decision => "判据矩阵",
        _ => "转移矩阵",
    };

    /// <summary>
    /// 观测取数（批 O5）：<c>[Obs]</c> 闸A 诊断 + 契约登记 + manifest 产出。
    /// 未装配观测后端（默认）→ 观测面产出跳过并可见化 <see cref="UsharpCodes.ObsBackendUnavailable"/>（不假装产出）。
    /// </summary>
    public static int Obs(string path, TextWriter output, IUsharpObservabilityBackend? backend = null)
    {
        var compilation = Compile(path, output, out var failure);
        if (compilation is null) return failure;

        output.WriteLine($"[Obs] 作用域 {compilation.Obs.Scopes.Count} / 实体 {compilation.Obs.Entities.Count} / "
                         + $"事件 {compilation.Obs.Events.Count} / version={(compilation.Obs.FileVersion ?? "(未声明)")}");

        var service = new UsharpObsService(backend);
        foreach (var notice in service.Analyze(compilation))
            output.WriteLine($"   · {notice.Code}: {notice.Message}");

        // R04：消费 RegistrationResult/RegistrationDiagnostics；成功项不重复登记或输出。
        var registrationConflictCount = 0;
        if (backend is UsharpObservabilityBackend observability)
        {
            var conflicts = observability.Registrations.Count(r => !r.Registered);
            foreach (var diagnostic in observability.RegistrationDiagnostics)
            {
                registrationConflictCount++;
                output.WriteLine($"   ✗ {diagnostic.Code}: {diagnostic.Message}");
            }

            if (conflicts != registrationConflictCount)
                output.WriteLine($"   ! 登记台账含 {conflicts} 条冲突记录（同键重复已合并显示）。");
        }

        output.WriteLine(service.RenderManifest(compilation));
        return compilation.HasErrors || registrationConflictCount > 0 ? ExitFailed : ExitOk;
    }

    /// <summary>
    /// 框架一致性审计（R-4/R-12 护栏）：码表唯一性 / 严重度与码表一致 / 重复 id / 前缀表一致；
    /// <c>emitFlows</c> 为真时追加全部 <c>[Flow]</c> 的发射期诊断（US0018/US5002 等可回归）。
    /// </summary>
    /// <param name="path">源文件或目录。</param>
    /// <param name="output">输出。</param>
    /// <param name="emitFlows">是否追加发射期诊断。</param>
    public static int Verify(string path, TextWriter output, bool emitFlows = false)
    {
        var compilation = Compile(path, output, out var failure);
        if (compilation is null) return failure;

        var s = compilation.Snapshot();
        output.WriteLine($"verify：空间 {s.Spaces} / 矩阵 {s.Matrices} / 流 {s.Flows} / 错误 {s.Errors} / 警告 {s.Warnings}");

        var issues = UsharpFrameworkAudit.Run(compilation);
        output.WriteLine($"框架审计：{(issues.Count == 0 ? "通过" : issues.Count + " 项")}");
        foreach (var issue in issues) output.WriteLine($"   · {issue}");

        WriteDiagnostics(compilation.Diagnostics, output);

        var emitErrors = 0;
        if (emitFlows)
        {
            var emitDiagnostics = EmitFlowDiagnostics(compilation);
            output.WriteLine($"发射审计：流 {compilation.Flows.Count} / 诊断 {emitDiagnostics.Count}");
            WriteDiagnostics(emitDiagnostics, output);
            emitErrors = emitDiagnostics.Count(d => d.Severity == UsharpSeverity.Error);
        }

        return compilation.HasErrors || issues.Count > 0 || emitErrors > 0 ? ExitFailed : ExitOk;
    }

    /// <summary>verify 参数解析：<c>[--emit-flows] &lt;path&gt;</c> 或 <c>--suite &lt;dir&gt;</c>。</summary>
    private static int RunVerify(IReadOnlyList<string> args, TextWriter output)
    {
        string? path = null;
        var suite = false;
        var emitFlows = false;

        foreach (var arg in args)
        {
            switch (arg)
            {
                case "--suite":
                    suite = true;
                    break;
                case "--emit-flows":
                    emitFlows = true;
                    break;
                default:
                    if (path is not null)
                    {
                        output.WriteLine($"用法错误：verify 只接受一个 <file|dir>（多余参数 '{arg}'）。");
                        output.WriteLine(Usage);
                        return ExitUsage;
                    }
                    path = arg;
                    break;
            }
        }

        if (string.IsNullOrWhiteSpace(path))
        {
            output.WriteLine("用法错误：verify 需要 <file|dir> 或 --suite <dir>。");
            output.WriteLine(Usage);
            return ExitUsage;
        }

        return suite ? VerifySuite(path, output, emitFlows) : Verify(path, output, emitFlows);
    }

    /// <summary>
    /// 回归套件：按 <c>&lt;dir&gt;/expected.tsv</c> 逐文件独立编译，断言
    /// <c>(code, severity, line, exit)</c>；可选第 6 列 <c>emit</c> 追加发射期诊断（E-18）。
    /// <para>行格式：<c>file|code|severity|line|exit[|emit]</c>；<c>#</c> 注释；line 支持 <c>*</c>。</para>
    /// <para>同一文件的多条预期共同构成诊断白名单：每条预期仍须命中，且每个 error 都必须被某条预期覆盖；
    /// warning/info 允许额外存在，避免把既有“附加提醒”用例全部改红。空套件、非法 exit/severity/emit 均失败。</para>
    /// </summary>
    public static int VerifySuite(string directory, TextWriter output)
        => VerifySuite(directory, output, forceEmitFlows: false);

    /// <summary>支持 <c>--emit-flows</c> 的套件重载；强制给所有文件追加发射期诊断。</summary>
    public static int VerifySuite(string directory, TextWriter output, bool forceEmitFlows)
    {
        var manifest = Path.Combine(directory, "expected.tsv");
        if (!File.Exists(manifest))
        {
            output.WriteLine($"回归套件：缺少清单 {manifest}（行格式 file|code|severity|line|exit[|emit]）");
            return ExitUsage;
        }

        var failures = 0;
        var validRows = 0;
        // 一个文件可能有多条预期；按文件合并白名单后只编译一次，并统一检查额外 error。
        var groups = new Dictionary<string, SuiteFileExpectation>(StringComparer.OrdinalIgnoreCase);
        var lineNumber = 0;

        foreach (var raw in File.ReadAllLines(manifest))
        {
            lineNumber++;
            var text = raw.Trim();
            if (text.Length == 0 || text.StartsWith('#')) continue;

            var parts = text.Split('|', StringSplitOptions.TrimEntries);
            if (parts.Length is < 5 or > 6 || parts.Any(string.IsNullOrWhiteSpace))
            {
                output.WriteLine($"   ✗ 清单第 {lineNumber} 行格式非法：{text}");
                failures++;
                continue;
            }

            var file = parts[0];
            var severity = parts[2].ToLowerInvariant() switch
            {
                "error" => "error",
                "warn" or "warning" => "warn",
                "info" => "info",
                _ => null,
            };
            if (severity is null || !int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out _)
                && parts[3] != "*")
            {
                output.WriteLine($"   ✗ 清单第 {lineNumber} 行 severity/line 非法：{text}");
                failures++;
                continue;
            }

            if (!int.TryParse(parts[4], NumberStyles.None, CultureInfo.InvariantCulture, out var expectedExit)
                || expectedExit is not (ExitOk or ExitFailed))
            {
                output.WriteLine($"   ✗ 清单第 {lineNumber} 行 exit 非法（只允许 0/1）：{text}");
                failures++;
                continue;
            }

            var expectEmit = forceEmitFlows;
            if (parts.Length == 6)
            {
                if (!string.Equals(parts[5], "emit", StringComparison.OrdinalIgnoreCase))
                {
                    output.WriteLine($"   ✗ 清单第 {lineNumber} 行第 6 列只允许 emit：{text}");
                    failures++;
                    continue;
                }

                expectEmit = true;
            }

            if (!groups.TryGetValue(file, out var group))
            {
                group = new SuiteFileExpectation(file);
                groups.Add(file, group);
            }

            group.Expectations.Add(new SuiteDiagnosticExpectation(
                parts[1], severity, parts[3], expectedExit, lineNumber));
            group.ExpectEmit |= expectEmit;
            validRows++;
        }

        if (validRows == 0)
        {
            output.WriteLine("回归套件：清单没有任何有效用例（空/全注释/全非法均不得通过）。");
            return ExitFailed;
        }

        var cases = groups.Count;
        foreach (var group in groups.Values)
        {
            var file = Path.Combine(directory, group.File);
            if (!File.Exists(file))
            {
                failures++;
                output.WriteLine($"   ✗ {group.File}: 文件不存在");
                continue;
            }

            var compilation = UsharpCompilation.CompileSources(
                UsharpSourceLoader.FromPath(file), ImplFactsPath(file));
            var diagnostics = compilation.Diagnostics.ToList();
            if (group.ExpectEmit) diagnostics.AddRange(EmitFlowDiagnostics(compilation));

            var covered = new bool[diagnostics.Count];
            foreach (var expected in group.Expectations)
            {
                var matchIndex = -1;
                for (var i = 0; i < diagnostics.Count; i++)
                {
                    var d = diagnostics[i];
                    if (!covered[i]
                        && string.Equals(d.Code, expected.Code, StringComparison.Ordinal)
                        && string.Equals(SeverityText(d.Severity), expected.Severity, StringComparison.OrdinalIgnoreCase)
                        && (expected.Line == "*" || d.LineNumber.ToString(CultureInfo.InvariantCulture) == expected.Line))
                    {
                        // 每条预期消费一条独立诊断，避免同一事实满足多行预期。
                        matchIndex = i;
                        break;
                    }
                }

                if (matchIndex < 0)
                {
                    failures++;
                    output.WriteLine(
                        $"   ✗ {group.File}:{expected.ManifestLine}: 未命中 {expected.Code}/{expected.Severity}@{expected.Line}"
                        + $"（实得：{Describe(diagnostics)}）");
                }
                else
                {
                    covered[matchIndex] = true;
                }
            }

            // 严格防止额外 error（例如未预期的 US0013）；warning/info 不要求逐行登记。
            for (var i = 0; i < diagnostics.Count; i++)
            {
                if (covered[i] || diagnostics[i].Severity != UsharpSeverity.Error) continue;
                failures++;
                output.WriteLine($"   ✗ {group.File}: 未预期 error {Describe(new[] { diagnostics[i] })}");
            }

            var exits = group.Expectations.Select(e => e.ExpectedExit).Distinct().ToArray();
            if (exits.Length > 1)
            {
                failures++;
                output.WriteLine($"   ✗ {group.File}: 同一文件存在互相矛盾的 exit 预期 {string.Join("/", exits)}");
                continue;
            }

            var actualExit = compilation.HasErrors || diagnostics.Any(d => d.Severity == UsharpSeverity.Error)
                ? ExitFailed
                : ExitOk;
            if (actualExit != exits[0])
            {
                failures++;
                output.WriteLine($"   ✗ {group.File}: 退出码期望 {exits[0]}，实得 {actualExit}");
            }
        }

        output.WriteLine($"回归套件：{validRows} 条预期 / {cases} 个文件 / {(failures == 0 ? "通过" : failures + " 项失败")}");
        return failures == 0 ? ExitOk : ExitFailed;
    }

    private sealed class SuiteFileExpectation
    {
        public SuiteFileExpectation(string file) => File = file;

        public string File { get; }
        public bool ExpectEmit { get; set; }
        public List<SuiteDiagnosticExpectation> Expectations { get; } = new();
    }

    private sealed record SuiteDiagnosticExpectation(
        string Code, string Severity, string Line, int ExpectedExit, int ManifestLine);

    /// <summary>全部 <c>[Flow]</c> 的发射期诊断（去重；E-18/E-4 回归用）。</summary>
    private static IReadOnlyList<UsharpDiagnostic> EmitFlowDiagnostics(UsharpCompilation compilation)
    {
        var bag = new UsharpDiagnosticBag();
        foreach (var flow in compilation.Flows)
        {
            var result = Usharp.Emit.UsharpRoundSpecEmitter.Emit(compilation, flow.FlowId);
            bag.AddRange(result.Diagnostics);
        }

        bag.AddRange(Usharp.Emit.UsharpDeclarationLoaderSelfCheck.Run()
            .Select(issue => UsharpDiagnostic.Error(UsharpCodes.DeclarationLoadFailure, issue, "(selfcheck)", 0)));
        return bag.Items;
    }

    private static string SeverityText(UsharpSeverity severity) => severity switch
    {
        UsharpSeverity.Error => "error",
        UsharpSeverity.Warning => "warn",
        _ => "info",
    };

    private static string Describe(IReadOnlyList<UsharpDiagnostic> diagnostics)
        => diagnostics.Count == 0
            ? "(无诊断)"
            : string.Join(", ", diagnostics.Select(d => $"{d.Code}/{SeverityText(d.Severity)}@{d.LineNumber}"));

    // ---------- 内部：解析与报表 ----------

    /// <summary>统一收尾：编译期 error + 本节错误（E-2；禁止只看本节）。</summary>
    private static int Finish(UsharpCompilation compilation, int sectionErrors)
        => compilation.HasErrors || sectionErrors > 0 ? ExitFailed : ExitOk;

    private static int RunGraph(IReadOnlyList<string> args, TextWriter output, IUsharpGraphBackend? backend)
    {
        if (args.Count == 0 || string.IsNullOrWhiteSpace(args[0]))
        {
            output.WriteLine("用法错误：graph 需要 <file|dir> 参数。");
            output.WriteLine(Usage);
            return ExitUsage;
        }

        string? reachable = null, from = null, to = null;
        for (var i = 1; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--reachable" when i + 1 < args.Count:
                    reachable = args[++i];
                    break;
                case "--path" when i + 2 < args.Count:
                    from = args[++i];
                    to = args[++i];
                    break;
                default:
                    output.WriteLine($"用法错误：未知或参数不足的选项 '{args[i]}'。");
                    output.WriteLine(Usage);
                    return ExitUsage;
            }
        }

        return Graph(args[0], output, backend, reachable, from, to);
    }

    /// <summary>
    /// 关系计划发射：<c>[Relation]/[Invariant]/[Derive]</c> → <c>relation.plan.generated.json</c>（stdout）。
    /// <para>无声明 ⇒ <c>US8122</c>（不产出空计划）；编译有 error ⇒ 只打印诊断，不产出计划。</para>
    /// </summary>
    public static int RelationPlan(string path, TextWriter output)
    {
        var compilation = Compile(path, output, out var failure);
        if (compilation is null) return failure;

        WriteDiagnostics(compilation.Diagnostics, output);
        if (compilation.HasErrors) return ExitFailed;

        var result = Usharp.Emit.UsharpRelationPlanEmitter.Emit(compilation);
        WriteDiagnostics(result.Diagnostics, output);
        if (result.Json is null) return ExitFailed;

        output.WriteLine(result.Json);
        return ExitOk;
    }

    /// <summary>
    /// 计算清单发射：<c>[Compute]</c> → 规范化 <c>compute.manifest.json</c>（stdout）。
    /// <para>计算包在此命令内显式装载（其余命令保持默认包，纯声明零差异）；有计算诊断 ⇒ 退出码 1，不产出清单。</para>
    /// </summary>
    public static int Compute(string path, TextWriter output)
    {
        if (string.IsNullOrWhiteSpace(path) || !UsharpSourceLoader.Exists(path))
        {
            output.WriteLine($"路径不存在：{path}");
            return ExitUsage;
        }

        var packs = new IUsharpDomainPack[] { UsharpDomainPack.Instance, UsharpComputePack.Instance };
        var compilation = UsharpCompilation.CompileSources(UsharpSourceLoader.FromPath(path), packs);
        WriteDiagnostics(compilation.Diagnostics, output);
        if (compilation.HasErrors) return ExitFailed;

        var result = UsharpComputeCompiler.Compile(compilation.Documents);
        output.WriteLine($"计算单元 {result.Units.Count} / 程序 {result.Programs.Count} / 诊断 {result.Diagnostics.Count}");
        foreach (var diagnostic in result.Diagnostics) output.WriteLine($"   · {diagnostic}");
        if (result.Diagnostics.Count > 0) return ExitFailed;

        output.WriteLine(ComputeManifest.ToCanonicalJson(compilation.Documents, result));
        return ExitOk;
    }

    /// <summary>
    /// 计算执行：<c>compute &lt;file|dir&gt; --run &lt;calcId&gt; [--seed N] [--arg k=v]… [--json]</c>
    /// <para>执行期默认注入 <see cref="StochasticComputePort"/>（命名作用域随机，同种子恒等）；
    /// 键空间 / 发射 / 时钟端口不注入 —— 未声明效果或缺少端口时由 VM 显式拒绝，不静默降级。</para>
    /// <para>与 <see cref="Compute"/> 共用同一编译入口（<see cref="UsharpComputeCompiler"/>），不另写第二份判据。</para>
    /// </summary>
    public static int ComputeRun(
        string path, string calcId, TextWriter output, int seed = 0,
        IReadOnlyDictionary<string, string>? arguments = null, bool json = false)
    {
        if (string.IsNullOrWhiteSpace(path) || !UsharpSourceLoader.Exists(path))
        {
            output.WriteLine($"路径不存在：{path}");
            return ExitUsage;
        }

        var packs = new IUsharpDomainPack[] { UsharpDomainPack.Instance, UsharpComputePack.Instance };
        var compilation = UsharpCompilation.CompileSources(UsharpSourceLoader.FromPath(path), packs);
        // 取值模式成功时 stdout 只留 JSON；有诊断（尤其 error）仍照常回显，便于重定向产物时定位。
        if (!json || compilation.Diagnostics.Count > 0) WriteDiagnostics(compilation.Diagnostics, output);
        if (compilation.HasErrors) return ExitFailed;

        var result = UsharpComputeCompiler.Compile(compilation.Documents);
        if (!json || result.Diagnostics.Count > 0)
        {
            foreach (var diagnostic in result.Diagnostics) output.WriteLine($"   · {diagnostic}");
        }

        if (result.Diagnostics.Count > 0) return ExitFailed;

        var program = result.FindProgram(calcId);
        if (program is null)
        {
            var available = string.Join(", ", result.Programs
                .Select(p => p.RootId)
                .OrderBy(id => id, StringComparer.Ordinal));
            output.WriteLine($"未找到计算程序：{calcId}（可用：{(available.Length == 0 ? "无" : available)}）");
            return ExitFailed;
        }

        var root = program.FindUnit(program.RootId)!;
        var rootArguments = root.Arguments.Select(a => a.Name).ToList();
        if (arguments is not null)
        {
            var unknown = arguments.Keys.FirstOrDefault(k => !rootArguments.Contains(k, StringComparer.Ordinal));
            if (unknown is not null)
            {
                output.WriteLine($"用法错误：计算单元 '{calcId}' 没有参数 '{unknown}'（参数："
                                 + $"{(rootArguments.Count == 0 ? "无" : string.Join(", ", rootArguments))}）。");
                return ExitUsage;
            }
        }

        var values = new List<ComputeValue>(rootArguments.Count);
        foreach (var argument in root.Arguments)
        {
            if (arguments is null || !arguments.TryGetValue(argument.Name, out var raw))
            {
                output.WriteLine($"用法错误：缺少参数 '{argument.Name}'（{argument.Type.Display}）。");
                return ExitUsage;
            }

            values.Add(ParseArgumentValue(raw));
        }

        var host = new ComputeHost { Stochastic = new StochasticComputePort(seed) };
        var vm = new ComputeVm(program, host, values);
        var run = vm.Run();

        // 仅取值模式：stdout 只落规范化 JSON（可直接重定向为配置产物），诊断仍走同一编译入口。
        if (json)
        {
            if (run.Status != ComputeStatus.Completed)
            {
                output.WriteLine($"失败 {run.Code}：{run.Message}");
                return ExitFailed;
            }

            output.WriteLine(ToJson(run.Output!));
            return ExitOk;
        }

        output.WriteLine($"计算执行 {calcId}：状态 {run.Status} / 步数 {run.Steps} / seed {seed}");
        if (run.Output is not null) output.WriteLine($"输出 {KindText(run.Output.Kind)}：{run.Output.CanonicalText()}");

        output.WriteLine($"效果 {vm.Effects.Count} 条");
        foreach (var effect in vm.Effects)
        {
            var note = string.IsNullOrEmpty(effect.Note) ? "" : $" ({effect.Note})";
            output.WriteLine($"   · {effect.Kind} {effect.Target} = {effect.Value}{note}");
        }

        if (vm.Conversions.Count > 0)
        {
            output.WriteLine($"转换 {vm.Conversions.Count} 条");
            foreach (var conversion in vm.Conversions)
                output.WriteLine($"   · {conversion.From}→{conversion.To} scale={conversion.Scale} {conversion.Rounding}");
        }

        if (run.Status != ComputeStatus.Completed)
        {
            output.WriteLine($"失败 {run.Code}：{run.Message}");
            return ExitFailed;
        }

        return ExitOk;
    }

    /// <summary>命令行字面量 → 计算值：bool → int → decimal → string（其余按原文本）。</summary>
    private static ComputeValue ParseArgumentValue(string raw)
    {
        if (bool.TryParse(raw, out var flag)) return ComputeValue.Bool(flag);
        if (long.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var integer))
            return ComputeValue.Int(integer);
        if (decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var number))
            return ComputeValue.Decimal(ComputeHostBoundary.Quantize(number));
        return ComputeValue.String(raw);
    }

    private static string KindText(ComputeValueKind kind) => kind switch
    {
        ComputeValueKind.Int => "int",
        ComputeValueKind.Decimal => "decimal",
        ComputeValueKind.Bool => "bool",
        ComputeValueKind.String => "string",
        ComputeValueKind.List => "list",
        ComputeValueKind.Map => "map",
        ComputeValueKind.Host => "host",
        _ => "unit",
    };

    /// <summary>计算值 → 规范化 JSON（map 键已由 VM 按 Ordinal 排序；decimal 用 invariant 最短文本）。</summary>
    private static string ToJson(ComputeValue value) => value.Kind switch
    {
        ComputeValueKind.Int => value.IntValue.ToString(CultureInfo.InvariantCulture),
        ComputeValueKind.Decimal => value.DecimalValue.ToString(CultureInfo.InvariantCulture),
        ComputeValueKind.Bool => value.BoolValue ? "true" : "false",
        ComputeValueKind.String => JsonSerializer.Serialize(value.Text),
        ComputeValueKind.List => "[" + string.Join(",", value.Items.Select(ToJson)) + "]",
        ComputeValueKind.Map => "{" + string.Join(",", value.Entries
            .Select(e => JsonSerializer.Serialize(e.Key) + ":" + ToJson(e.Value))) + "}",
        _ => "null",
    };

    /// <summary><c>compute</c> 参数分派：无 <c>--run</c> ⇒ 清单；有 ⇒ 执行（选项在 handler 内校验）。</summary>
    private static int ComputeCommand(IReadOnlyList<string> rest, TextWriter output)
    {
        var path = rest[0];
        string? calcId = null;
        var seed = 0;
        var json = false;
        var arguments = new Dictionary<string, string>(StringComparer.Ordinal);

        for (var i = 1; i < rest.Count; i++)
        {
            var arg = rest[i];
            if (string.Equals(arg, "--run", StringComparison.Ordinal))
            {
                if (i + 1 >= rest.Count || calcId is not null)
                {
                    output.WriteLine("用法错误：--run 需要一个 <calcId>。");
                    output.WriteLine(Usage);
                    return ExitUsage;
                }

                calcId = rest[++i];
            }
            else if (string.Equals(arg, "--seed", StringComparison.Ordinal))
            {
                if (i + 1 >= rest.Count
                    || !int.TryParse(rest[i + 1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture,
                        out seed))
                {
                    output.WriteLine("用法错误：--seed 需要一个 int 值。");
                    output.WriteLine(Usage);
                    return ExitUsage;
                }

                i++;
            }
            else if (string.Equals(arg, "--arg", StringComparison.Ordinal))
            {
                if (i + 1 >= rest.Count || rest[i + 1].IndexOf('=') <= 0)
                {
                    output.WriteLine("用法错误：--arg 需要 <name>=<value>。");
                    output.WriteLine(Usage);
                    return ExitUsage;
                }

                var pair = rest[++i];
                var separator = pair.IndexOf('=');
                arguments[pair[..separator]] = pair[(separator + 1)..];
            }
            else if (string.Equals(arg, "--json", StringComparison.Ordinal))
            {
                json = true;
            }
            else
            {
                output.WriteLine($"用法错误：compute 不接受多余参数 '{arg}'。");
                output.WriteLine(Usage);
                return ExitUsage;
            }
        }

        if (calcId is null)
        {
            if (rest.Count > 1)
            {
                output.WriteLine("用法错误：执行计算需要 --run <calcId>。");
                output.WriteLine(Usage);
                return ExitUsage;
            }

            return Compute(path, output);
        }

        return ComputeRun(path, calcId, output, seed, arguments, json);
    }

    private static UsharpCompilation? Compile(string path, TextWriter output, out int exitCode)
    {
        exitCode = ExitOk;
        if (string.IsNullOrWhiteSpace(path) || !UsharpSourceLoader.Exists(path))
        {
            output.WriteLine($"路径不存在：{path}");
            exitCode = ExitUsage;
            return null;
        }
        return UsharpCompilation.CompileSources(UsharpSourceLoader.FromPath(path), ImplFactsPath(path));
    }

    /// <summary>
    /// 实现面事实文件的定位口径（**单点**）：环境变量 <c>USHARP_IMPL_FACTS</c> 优先（门禁/CI 显式指向，
    /// 不落进运行期配置树）；否则取编译目录根 <c>functions.facts.json</c>，单文件编译取同目录同名文件；
    /// 都不存在 ⇒ null（交叉判据跳过，不报错）。
    /// <para>事实源 = <c>Usharp.Facts</c> 抽取器产出；本类只定位不解析（解析单一实现 = <c>StaticImplFacts</c>）。</para>
    /// </summary>
    private static string? ImplFactsPath(string path)
    {
        var fromEnvironment = Environment.GetEnvironmentVariable("USHARP_IMPL_FACTS");
        if (!string.IsNullOrWhiteSpace(fromEnvironment) && File.Exists(fromEnvironment)) return fromEnvironment;

        var directory = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
        if (string.IsNullOrWhiteSpace(directory)) return null;
        var candidate = Path.Combine(directory, StaticImplFacts.FileName);
        return File.Exists(candidate) ? candidate : null;
    }

    private static void ReportSection(string title, IReadOnlyList<UsharpDiagnostic> items, TextWriter output, ref int errors)
    {
        output.WriteLine($"{title}：{(items.Count == 0 ? "通过" : items.Count + " 项")}");
        foreach (var d in items)
        {
            output.WriteLine($"   {d}");
            if (d.Severity == UsharpSeverity.Error) errors++;
        }
    }

    private static void WriteDiagnostics(IReadOnlyList<UsharpDiagnostic> diagnostics, TextWriter output)
    {
        if (diagnostics.Count == 0)
        {
            output.WriteLine(UsharpDiagnosticRenderer.Empty);
            return;
        }
        foreach (var line in UsharpDiagnosticRenderer.Lines(diagnostics)) output.WriteLine(line);
    }

    /// <summary>④ 反向引用报表（谁引用了谁；<c>DslIndex.Reverse</c> 单一来源）。</summary>
    private static void WriteReverseReferences(UsharpCompilation compilation, TextWriter output)
    {
        var reverse = compilation.Index.Reverse;
        output.WriteLine($"④ 反向引用：{reverse.Count} 个符号被 [CR] 引用");
        foreach (var entry in reverse.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            output.WriteLine($"   · {entry.Key} ← {string.Join(", ", entry.Value.Select(r => r.Raw))}");
    }

    /// <summary>② 废弃指向：标记 <c>dep</c> 的 <c>[Node]</c>/<c>[Edge]</c> 声明仍被流步骤 / 引用边使用。</summary>
    public static IReadOnlyList<UsharpDiagnostic> DeprecatedReferenced(UsharpCompilation compilation)
    {
        ArgumentNullException.ThrowIfNull(compilation);

        var issues = new List<UsharpDiagnostic>();
        var stepKeys = new HashSet<string>(
            compilation.Flows.SelectMany(f => f.Steps).Select(s => s.Key), StringComparer.Ordinal);
        var edgeTypes = new HashSet<string>(
            UsharpEdgeSelection.GraphEdges(compilation).Select(e => e.Type), StringComparer.Ordinal);

        foreach (var decl in compilation.Declarations.Nodes)
        {
            if (ResourceNodeType.From(decl) is { Deprecated: true } node && stepKeys.Contains(node.Name))
            {
                issues.Add(UsharpDiagnostic.Warn(UsharpCodes.DeprecatedReferenced,
                    $"[Node] {node.Name} 已废弃（replaced-by={(string.IsNullOrWhiteSpace(node.ReplacedBy) ? "(未声明)" : node.ReplacedBy)}），"
                    + "仍被流步骤引用 —— 请迁移到替代节点",
                    node.SourceFile, node.LineNumber));
            }
        }

        foreach (var decl in compilation.Declarations.Edges)
        {
            if (ReferenceEdgeType.From(decl) is { Deprecated: true } edge && edgeTypes.Contains(edge.Name))
            {
                issues.Add(UsharpDiagnostic.Warn(UsharpCodes.DeprecatedReferenced,
                    $"[Edge] {edge.Name} 已废弃（replaced-by={(string.IsNullOrWhiteSpace(edge.ReplacedBy) ? "(未声明)" : edge.ReplacedBy)}），"
                    + "仍被引用边使用 —— 请迁移到替代边类型",
                    edge.SourceFile, edge.LineNumber));
            }
        }

        return issues;
    }
}
