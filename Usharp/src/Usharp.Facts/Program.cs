using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Usharp.Facts;

/// <summary>
/// 实现面事实抽取器（**只产事实，不判据**）：把 C# 实现体的「每个 return 分支的产出键集」
/// 抽成 <c>functions.facts.json</c>，供 <c>Usharp.Semantics</c> 的静态契约规则消费。
/// <para>
/// 口径（四条，全部为了「宁可少覆盖，也不许假绿」）：
/// ① 只读语法树，不做语义绑定 —— 无 MSBuild / 无 restore 也能跑；
/// ② 抽不出键集的分支 **显式报出并拒绝输出该函数**（不用空键集冒充事实：空键集会让下游判据假绿）；
/// ③ 返回辅助方法时取**分支键交集**（该调用点可能落到任一分支 ⇒ 只有每条分支都有的键才算保证有）；
/// ④ 输出 schema 归 Usharp.Semantics 的 <c>StaticImplFacts</c> 所有，本工程只写同构 JSON。
/// </para>
/// <para>
/// 用法：<c>dotnet run --project src/Usharp.Facts -- &lt;源码根&gt; [--out &lt;文件&gt;] [--descriptor &lt;类型名&gt;]</c>
/// </para>
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help")
        {
            Console.WriteLine("用法：Usharp.Facts <源码根> [--out <文件>] [--descriptor <类型名>]");
            Console.WriteLine("  --out        输出文件（缺省打印到 stdout）");
            Console.WriteLine("  --descriptor 函数描述符类型名（缺省 NamedWorkflowFunction）");
            return args.Length == 0 ? 2 : 0;
        }

        var root = Path.GetFullPath(args[0]);
        if (!Directory.Exists(root))
        {
            Console.Error.WriteLine($"源码根不存在：{root}");
            return 2;
        }

        string? output = null;
        var descriptor = "NamedWorkflowFunction";
        for (var i = 1; i < args.Length - 1; i++)
        {
            if (args[i] == "--out") output = Path.GetFullPath(args[i + 1]);
            else if (args[i] == "--descriptor") descriptor = args[i + 1];
        }

        var sources = LoadSources(root);
        var constants = CollectStringConstants(sources);
        var extractor = new Extractor(sources);
        var skipped = new List<Skip>();
        var functions = new List<FactsFunction>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var call in FindDescriptors(sources, descriptor))
        {
            var nameText = NameExpressionText(call.Arguments[0].Expression);
            var fnName = ResolveName(nameText, constants);
            if (fnName is not { } name)
            {
                skipped.Add(new Skip(null, Relative(root, call.File), Line(call.Node),
                    $"函数名表达式 '{nameText}' 无法解析为字符串（常量未收集到）"));
                continue;
            }

            if (!seen.Add(name))
            {
                skipped.Add(new Skip(name, Relative(root, call.File), Line(call.Node),
                    $"函数 '{name}' 被多次登记（同名多实现，须人工裁决后再抽）"));
                continue;
            }

            var methodName = SimpleName(call.Arguments[1].Expression);
            if (methodName is null)
            {
                skipped.Add(new Skip(name, Relative(root, call.File), Line(call.Node),
                    $"函数 '{name}' 的处理器不是方法组（lambda/委托 ⇒ 无方法体可抽）"));
                continue;
            }

            var owner = call.Node.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText;
            var target = extractor.FindMethod(owner, methodName, call.File);
            if (target is null)
            {
                skipped.Add(new Skip(name, Relative(root, call.File), Line(call.Node),
                    $"函数 '{name}' 的方法 '{methodName}' 不可唯一确定（跨类型/跨文件同名 ⇒ 不猜）"));
                continue;
            }

            var branches = extractor.Branches(target, out var why);
            if (branches is null)
            {
                skipped.Add(new Skip(name, Relative(root, call.File), Line(target),
                    $"函数 '{name}' 因分支不可判而未输出（{why}）"));
                continue;
            }

            functions.Add(new FactsFunction(
                name,
                methodName,
                Relative(root, call.File),
                Line(target),
                branches.Any(b => b.IsRejection),
                branches,
                Produced(call, constants)));
        }

        var manifest = new FactsManifest(root, Sources(sources, root), skipped);
        var json = Render(functions, manifest);
        if (output is null)
        {
            Console.WriteLine(json);
        }
        else
        {
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            File.WriteAllText(output, json, new UTF8Encoding(false));
            Console.WriteLine($"已写出：{output}（函数 {functions.Count} 个 / 分支 {functions.Sum(f => f.Branches.Count)} 条 / 盲区 {skipped.Count} 项）");
        }

        foreach (var item in skipped)
            Console.Error.WriteLine($"  ! {item.File}:{item.Line}: {item.Reason}" + (item.Fn is null ? "" : $"（fn={item.Fn}）"));
        return 0;
    }

    // ── 装载与索引 ───────────────────────────────────────────────────────

    private sealed record ParsedFile(string File, SyntaxTree Tree);

    private static List<ParsedFile> LoadSources(string root)
    {
        var list = new List<ParsedFile>();
        foreach (var path in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
                     .OrderBy(p => p, StringComparer.Ordinal))
        {
            // obj/bin 除外的口径：生成物由上游负责，重抽会污染归因。
            if (path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                || path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                continue;

            list.Add(new ParsedFile(path, CSharpSyntaxTree.ParseText(File.ReadAllText(path), path: path)));
        }

        return list;
    }

    /// <summary>收集 <c>const string</c> 常量（函数名常量的唯一来源；只收字面量，表达式常量不猜）。</summary>
    private static Dictionary<string, string> CollectStringConstants(List<ParsedFile> sources)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var source in sources)
        {
            foreach (var field in source.Tree.GetRoot().DescendantNodes().OfType<FieldDeclarationSyntax>())
            {
                if (!field.Modifiers.Any(m => m.IsKind(SyntaxKind.ConstKeyword))) continue;
                foreach (var variable in field.Declaration.Variables)
                {
                    if (variable.Initializer?.Value is not LiteralExpressionSyntax literal
                        || !literal.IsKind(SyntaxKind.StringLiteralExpression))
                        continue;

                    var owner = field.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault();
                    var value = literal.Token.ValueText;
                    var simple = variable.Identifier.ValueText;
                    map.TryAdd(simple, value);
                    if (owner is not null) map[$"{owner.Identifier.ValueText}.{simple}"] = value;
                }
            }
        }

        return map;
    }

    private static IEnumerable<DescriptorCall> FindDescriptors(List<ParsedFile> sources, string descriptor)
        => sources.SelectMany(s => s.Tree.GetRoot().DescendantNodes()
            .OfType<ObjectCreationExpressionSyntax>()
            .Where(o => o.ArgumentList is { } args
                        && args.Arguments.Count >= 2
                        && string.Equals(TypeName(o.Type), descriptor, StringComparison.Ordinal))
            .Select(o => new DescriptorCall(o, s.File)));

    /// <summary>函数描述符调用点（<c>new NamedWorkflowFunction(名字表达式, 方法组[, 产出端口])</c>）。</summary>
    private sealed record DescriptorCall(ObjectCreationExpressionSyntax Node, string File)
    {
        public SeparatedSyntaxList<ArgumentSyntax> Arguments => Node.ArgumentList!.Arguments;
    }

    private static string TypeName(TypeSyntax type)
        => type switch
        {
            GenericNameSyntax g => g.Identifier.ValueText,
            IdentifierNameSyntax i => i.Identifier.ValueText,
            QualifiedNameSyntax q => q.Right.Identifier.ValueText,
            _ => type.ToString(),
        };

    private static string NameExpressionText(ExpressionSyntax expression)
        => expression is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.StringLiteralExpression)
            ? literal.Token.ValueText
            : expression.ToString();

    private static string? ResolveName(string expressionText, IReadOnlyDictionary<string, string> constants)
    {
        if (constants.TryGetValue(expressionText, out var exact)) return exact;
        var last = expressionText.Split('.').LastOrDefault();
        return last is not null && constants.TryGetValue(last, out var bySimple) ? bySimple : null;
    }

    private static string? SimpleName(ExpressionSyntax expression)
        => expression switch
        {
            IdentifierNameSyntax i => i.Identifier.ValueText,
            ParenthesizedExpressionSyntax p => SimpleName(p.Expression),
            _ => null,
        };

    /// <summary>
    /// 描述符第三参 <c>producedPorts</c>（实现自述产出）。只认「数组字面量 / 常量引用」两种形状；
    /// 其余形状（方法调用、变量、条件表达式）一律返回空表 —— 猜错会把承诺判成不存在，比不判更危险。
    /// 未传第三参（绝大多数描述符只传两参）同样返回空表。
    /// </summary>
    private static List<string> Produced(DescriptorCall call, IReadOnlyDictionary<string, string> constants)
    {
        if (call.Arguments.Count < 3) return new List<string>();

        var argument = call.Arguments[2].Expression;
        var items = argument switch
        {
            ArrayCreationExpressionSyntax creation => creation.Initializer?.Expressions,
            ImplicitArrayCreationExpressionSyntax implicitArray => implicitArray.Initializer.Expressions,
            _ => null,
        };

        if (items is null) return new List<string>();

        var produced = new List<string>();
        foreach (var item in items)
        {
            var text = NameExpressionText(item);
            var value = item is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.StringLiteralExpression)
                ? literal.Token.ValueText
                : ResolveName(text, constants);
            if (value is not null && !string.IsNullOrWhiteSpace(value)) produced.Add(value);
        }

        return produced;
    }

    // ── 分支抽取（含辅助方法传递）─────────────────────────────────────────

    /// <summary>
    /// 键集求解器：一个 return 分支的键 = 该表达式的信封键；表达式是方法调用时，
    /// 取被调方法**全部分支的键交集**（该调用点可能落到任一分支）。
    /// </summary>
    private sealed class Extractor
    {
        private const int MaxDepth = 5;
        private const int MaxSolveSteps = 4000;

        private readonly Dictionary<string, List<MethodEntry>> _byName = new(StringComparer.Ordinal);
        private readonly Dictionary<MethodDeclarationSyntax, List<FactsBranch>?> _cache = new();
        private readonly HashSet<MethodDeclarationSyntax> _visiting = new();
        private int _steps = MaxSolveSteps;

        public Extractor(List<ParsedFile> sources)
        {
            var methods = sources
                .SelectMany(s => s.Tree.GetRoot().DescendantNodes()
                    .OfType<MethodDeclarationSyntax>()
                    .Select(m => new MethodEntry(m, s.File)))
                .ToList();

            foreach (var entry in methods)
            {
                var name = entry.Method.Identifier.ValueText;
                if (!_byName.TryGetValue(name, out var bucket))
                    _byName[name] = bucket = new List<MethodEntry>();
                bucket.Add(entry);
            }
        }

        /// <summary>描述符同类型优先、同文件优先，最后才接受全局唯一；歧义 ⇒ null（不猜）。</summary>
        public MethodDeclarationSyntax? FindMethod(string? ownerType, string methodName, string declaringFile)
        {
            if (!_byName.TryGetValue(methodName, out var candidates) || candidates.Count == 0) return null;
            if (candidates.Count == 1) return candidates[0].Method;

            var sameType = candidates.Where(c => OwnerType(c.Method) == ownerType).ToList();
            if (sameType.Count == 1) return sameType[0].Method;

            var sameFile = candidates.Where(c => c.File == declaringFile).ToList();
            if (sameFile.Count == 1) return sameFile[0].Method;

            return null;
        }

        /// <summary>某方法的全部分支（null = 不可判；结果已缓存）。</summary>
        public List<FactsBranch>? Branches(MethodDeclarationSyntax method, out string? why)
        {
            why = null;
            if (_cache.TryGetValue(method, out var cached))
            {
                if (cached is null) why = "此前已判为不可判（分支不可判或存在环）";
                return cached;
            }

            if (!_visiting.Add(method))
            {
                why = $"递归引用自身（{method.Identifier.ValueText}）";
                return null;
            }

            try
            {
                var expressions = BranchExpressions(method);
                if (expressions.Count == 0)
                {
                    why = "方法体没有任何 return 分支";
                    _cache[method] = null;
                    return null;
                }

                var result = new List<FactsBranch>();
                foreach (var (expression, line, index) in expressions)
                {
                    var keys = Keys(expression, 0, out var reason);
                    if (keys is null)
                    {
                        why = $"{method.Identifier.ValueText}:{line}: {reason}";
                        _cache[method] = null;
                        return null;
                    }

                    result.Add(new FactsBranch($"b{index}", line, keys, IsRejection(expression)));
                }

                _cache[method] = result;
                return result;
            }
            finally
            {
                _visiting.Remove(method);
            }
        }

        private List<(ExpressionSyntax Expression, int Line, int Index)> BranchExpressions(MethodDeclarationSyntax method)
        {
            if (method.ExpressionBody is { } body)
                return new List<(ExpressionSyntax, int, int)> { (body.Expression, Line(method), 1) };

            return method.DescendantNodes()
                .OfType<ReturnStatementSyntax>()
                // 局部函数/lambda 里的 return 不属本方法信封（混进来会把无关键算进分支）。
                .Where(r => !r.Ancestors().OfType<LocalFunctionStatementSyntax>().Any())
                .Where(r => !r.Ancestors().OfType<AnonymousFunctionExpressionSyntax>().Any())
                .Where(r => r.Expression is not null)
                .OrderBy(Line)
                .Select((r, i) => (r.Expression!, Line(r), i + 1))
                .ToList();
        }

        private List<string>? Keys(ExpressionSyntax expression, int depth, out string? why)
        {
            why = null;
            if (depth > MaxDepth)
            {
                why = $"辅助方法传递超过 {MaxDepth} 层";
                return null;
            }

            if (--_steps <= 0)
            {
                why = "求解步数超限（源码规模异常，禁止无限传递）";
                return null;
            }

            switch (expression)
            {
                case ParenthesizedExpressionSyntax p:
                    return Keys(p.Expression, depth + 1, out why);

                case AwaitExpressionSyntax a:
                    return Keys(a.Expression, depth + 1, out why);

                case ConditionalExpressionSyntax conditional:
                {
                    // 三元：两侧都必须是可判信封，取交集（调用点无法保证只走一侧）。
                    var whenTrue = Keys(conditional.WhenTrue, depth + 1, out var whyTrue);
                    var whenFalse = Keys(conditional.WhenFalse, depth + 1, out var whyFalse);
                    if (whenTrue is null || whenFalse is null)
                    {
                        why = whyTrue ?? whyFalse;
                        return null;
                    }

                    var both = whenTrue.Intersect(whenFalse, StringComparer.Ordinal).ToList();
                    if (both.Count == 0)
                    {
                        why = "三元两侧信封无共同键（该表达式无法保证任何出参）";
                        return null;
                    }

                    return both;
                }

                case AnonymousObjectCreationExpressionSyntax anonymous:
                {
                    var keys = new List<string>();
                    foreach (var member in anonymous.Initializers)
                        keys.Add(member.NameEquals?.Name.Identifier.ValueText ?? member.Expression.ToString());
                    if (keys.Count == 0) why = "匿名对象未读到任何键";
                    return keys.Count == 0 ? null : keys;
                }

                case ObjectCreationExpressionSyntax creation when creation.Initializer is not null:
                {
                    var keys = new List<string>();
                    foreach (var assignment in creation.Initializer.Expressions.OfType<AssignmentExpressionSyntax>())
                        if (assignment.Left is IdentifierNameSyntax left)
                            keys.Add(left.Identifier.ValueText);
                    if (keys.Count == 0) why = "对象初始化器未读到任何键";
                    return keys.Count == 0 ? null : keys;
                }

                case InvocationExpressionSyntax invocation when IsPassThroughWrapper(invocation, out var inner):
                    return Keys(inner!, depth + 1, out why);

                case InvocationExpressionSyntax invocation:
                    return KeysOfInvocation(invocation, depth, out why);

                default:
                    why = $"信封形状不可判（{expression.Kind()}）";
                    return null;
            }
        }

        /// <summary>
        /// 调用表达式：定位被调方法（同类型优先），取它所有分支的键交集。
        /// 定位不唯一 / 被调方法不可判 ⇒ 本表达式不可判（不猜、不用空集代）。
        /// </summary>
        private List<string>? KeysOfInvocation(InvocationExpressionSyntax invocation, int depth, out string? why)
        {
            why = null;
            var name = invocation.Expression switch
            {
                IdentifierNameSyntax i => i.Identifier.ValueText,
                MemberAccessExpressionSyntax m => m.Name.Identifier.ValueText,
                GenericNameSyntax g => g.Identifier.ValueText,
                _ => null,
            };

            if (name is null)
            {
                why = "调用目标不是简单名（复合表达式不解析）";
                return null;
            }

            var owner = invocation.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText;
            var target = FindMethod(owner, name, invocation.SyntaxTree?.FilePath ?? string.Empty);
            if (target is null)
            {
                why = $"被调方法 '{name}' 不可唯一确定（跨类型/跨文件同名 ⇒ 不猜）";
                return null;
            }

            var branches = Branches(target, out var inner);
            if (branches is null)
            {
                why = $"被调方法 '{name}' 不可判：{inner}";
                return null;
            }

            var intersection = branches
                .Select(b => (IEnumerable<string>)b.Keys)
                .Aggregate((left, right) => left.Intersect(right, StringComparer.Ordinal))
                .ToList();
            if (intersection.Count == 0)
            {
                why = $"被调方法 '{name}' 的各分支无共同键（调用点无法保证任何出参）";
                return null;
            }

            return intersection;
        }

        private static string? OwnerType(MethodDeclarationSyntax method)
            => method.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText;

        /// <summary>
        /// 透明包装器（<c>Task.FromResult(x)</c> 类）：不改变信封键集，直接穿透到实参。
        /// 只认白名单名字，不做泛化推断 —— 猜错包装器会造出假事实。
        /// </summary>
        private static bool IsPassThroughWrapper(InvocationExpressionSyntax invocation, out ExpressionSyntax? argument)
        {
            argument = null;
            var name = invocation.Expression switch
            {
                MemberAccessExpressionSyntax m => m.Name.Identifier.ValueText,
                IdentifierNameSyntax i => i.Identifier.ValueText,
                _ => null,
            };

            if (name is not ("FromResult" or "CompletedTask")) return false;
            if (invocation.ArgumentList.Arguments.Count != 1) return false;
            argument = invocation.ArgumentList.Arguments[0].Expression;
            return true;
        }

        private sealed record MethodEntry(MethodDeclarationSyntax Method, string File);
    }

    /// <summary>领域拒绝通道的语法近似：<c>ok = false</c> 字面量。语义精确判定属 P2（需绑定）。</summary>
    private static bool IsRejection(ExpressionSyntax expression)
        => expression.DescendantNodesAndSelf().OfType<AssignmentExpressionSyntax>()
            .Any(a => a.Left.ToString() == "ok"
                      && a.Right is LiteralExpressionSyntax l
                      && l.IsKind(SyntaxKind.FalseLiteralExpression))
           || expression.ToString().Contains("ok = false", StringComparison.Ordinal);

    // ── 输出 ─────────────────────────────────────────────────────────────

    private sealed record FactsFunction(
        string Fn, string Method, string File, int Line, bool Rejection, List<FactsBranch> Branches, List<string> Produced);

    /// <summary>抽取盲区（看见描述符但未产出分支事实）：与事实一起落盘，让门禁能把它报出来。</summary>
    private sealed record Skip(string? Fn, string File, int Line, string Reason);

    /// <summary>源文件清单条目（新鲜度校验用；哈希口径 = SHA-256(UTF8 文本) 前 16 位小写十六进制）。</summary>
    private sealed record SourceEntry(string File, string Hash);

    private sealed record FactsManifest(string Root, List<SourceEntry> Sources, List<Skip> Skipped);

    /// <summary>
    /// 源文件清单：**与 Semantics 侧新鲜度校验逐字同口径**（<c>*.cs</c>、排除 obj/bin、相对根正斜杠路径）。
    /// 两侧一旦口径不同，就会互相误报「有过期」——这是本契约最脆的一处，改动须同步。
    /// </summary>
    private static List<SourceEntry> Sources(List<ParsedFile> sources, string root)
        => sources
            .Select(s => new SourceEntry(Relative(root, s.File).Replace('\\', '/'), Hash(File.ReadAllText(s.File))))
            .OrderBy(s => s.File, StringComparer.Ordinal)
            .ToList();

    private static string Hash(string text)
    {
        var digest = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(digest).ToLowerInvariant()[..16];
    }

    private sealed record FactsBranch(string Id, int Line, List<string> Keys, bool IsRejection);

    private static string Render(List<FactsFunction> functions, FactsManifest manifest)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", 1);
            writer.WriteString("generatedBy", "Usharp.Facts");
            writer.WriteString("generatedAt", DateTime.UtcNow.ToString("O"));
            writer.WriteStartArray("functions");
            foreach (var fn in functions.OrderBy(f => f.Fn, StringComparer.Ordinal))
            {
                writer.WriteStartObject();
                writer.WriteString("fn", fn.Fn);
                writer.WriteString("method", fn.Method);
                writer.WriteString("file", fn.File);
                writer.WriteNumber("line", fn.Line);
                writer.WriteBoolean("rejection", fn.Rejection);
                writer.WriteStartArray("produced");
                foreach (var port in fn.Produced.Distinct(StringComparer.Ordinal))
                    writer.WriteStringValue(port);
                writer.WriteEndArray();
                writer.WriteStartArray("branches");
                foreach (var branch in fn.Branches)
                {
                    writer.WriteStartObject();
                    writer.WriteString("id", branch.Id);
                    writer.WriteNumber("line", branch.Line);
                    writer.WriteBoolean("rejection", branch.IsRejection);
                    writer.WriteStartArray("keys");
                    foreach (var key in branch.Keys.Distinct(StringComparer.Ordinal))
                        writer.WriteStringValue(key);
                    writer.WriteEndArray();
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();

            // manifest：源码根 + 每文件内容哈希 + 抽调盲区。
            // 没有它，「事实是否对应当前代码」「哪些函数根本没抽」两件事都不可判 ⇒ 静默假绿。
            writer.WriteStartObject("manifest");
            writer.WriteString("root", manifest.Root.Replace('\\', '/'));
            writer.WriteStartArray("sources");
            foreach (var source in manifest.Sources)
            {
                writer.WriteStartObject();
                writer.WriteString("file", source.File);
                writer.WriteString("hash", source.Hash);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteStartArray("skipped");
            foreach (var skip in manifest.Skipped)
            {
                writer.WriteStartObject();
                if (skip.Fn is not null) writer.WriteString("fn", skip.Fn);
                writer.WriteString("file", skip.File);
                writer.WriteNumber("line", skip.Line);
                writer.WriteString("reason", skip.Reason);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray()) + Environment.NewLine;
    }

    // ── 归因辅助 ─────────────────────────────────────────────────────────

    private static int Line(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

    private static string Where(SyntaxNode node) => $"{node.SyntaxTree.FilePath}:{Line(node)}";

    private static string Relative(string root, string path)
    {
        var prefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.Ordinal) ? path[prefix.Length..] : path;
    }
}
