using System;
using System.Collections.Generic;
using System.Linq;

namespace Modules.Frameworks.Terms;

/// <summary>
/// 框架自测（T1–T8）：返回违规描述清单，空表 = 全部通过。
/// 供任意宿主（如 Agent.Tool 自测命令）调用；不依赖测试框架，纯内存、可复算。
/// </summary>
public static class TermCatalogSelfCheck
{
    private const string ScopePrefix = "Projects\\Plug\\";

    public static IReadOnlyList<string> Run()
    {
        var failures = new List<string>();
        Check(failures, "T1 反射桥按键名升序得全部 const", T1);
        Check(failures, "T2 域内 id 重复构筑期抛", T2);
        Check(failures, "T3 同值异义已登记 cross-ref ⇒ 无违规", T3);
        Check(failures, "T4 同值未登记 cross-ref ⇒ 显式暴露", T4);
        Check(failures, "T5 守卫命中未登记字面量", T5);
        Check(failures, "T6 守卫不约束未登记路径", T6);
        Check(failures, "T7 空目录不产出 finding 且不抛", T7);
        Check(failures, "T8 非 const 字段显式计入 skipped", T8);
        return failures;
    }

    private static void Check(List<string> failures, string name, Action<string> body)
    {
        try
        {
            body(name);
        }
        catch (Exception ex)
        {
            failures.Add($"{name}：抛异常 {ex.GetType().Name}：{ex.Message}");
        }
    }

    private static void Fail(string name, string detail) => throw new InvalidOperationException($"{name}：{detail}");

    private static void T1(string name)
    {
        var domain = TermCatalogBridge.FromConstType(typeof(FixtureConstants), "selftest.const");
        if (domain.Terms.Count != 2)
            Fail(name, $"期望 2 项，实测 {domain.Terms.Count}");
        if (domain.Terms[0].Id != "Alpha" || domain.Terms[1].Id != "Beta")
            Fail(name, $"期望按字段名升序 Alpha,Beta，实测 {string.Join(",", domain.Terms.Select(t => t.Id))}");
    }

    private static void T2(string name)
    {
        var domain = new TermDomain("selftest.dup-id", new[]
        {
            new Term("Same", "a"),
            new Term("Same", "b"),
        });
        try
        {
            _ = new TermCatalog(new[] { domain });
            Fail(name, "构造未抛 InvalidOperationException");
        }
        catch (InvalidOperationException)
        {
        }
    }

    private static void T3(string name)
    {
        var domain = new TermDomain("selftest.explained", new[]
        {
            new Term("Left", "shared", CrossRefs: new[] { "Right" }),
            new Term("Right", "shared", CrossRefs: new[] { "Left" }),
        });
        var catalog = new TermCatalog(new[] { domain });
        var duplicates = catalog.FindUnexplainedDuplicates("selftest.explained");
        if (duplicates.Count != 0)
            Fail(name, $"期望 0 条违规，实测 {duplicates.Count}：{duplicates[0]}");
        if (catalog.FindByValue("selftest.explained", "shared").Count != 2)
            Fail(name, "FindByValue 未能返回同值两项");
    }

    private static void T4(string name)
    {
        var domain = new TermDomain("selftest.unexplained", new[]
        {
            new Term("Left", "shared"),
            new Term("Right", "shared"),
        });
        var catalog = new TermCatalog(new[] { domain });
        if (catalog.FindUnexplainedDuplicates("selftest.unexplained").Count != 1)
            Fail(name, "期望 1 条未登记同值违规，实测 0");
    }

    private static void T5(string name)
    {
        var catalog = BuildFixtureCatalog();
        var sites = new[]
        {
            new LiteralSite(ScopePrefix + "x.cs", 12, "not-in-vocabulary"),
        };
        var findings = TermGuard.Check(sites, catalog, BuildFixtureScopes());
        if (findings.Count != 1)
            Fail(name, $"期望 1 条 finding，实测 {findings.Count}");
        if (findings[0].Kind != TermGuard.UnregisteredLiteral || findings[0].Line != 12)
            Fail(name, $"finding 形态不符：{findings[0].Kind}@{findings[0].Line}");
    }

    private static void T6(string name)
    {
        var catalog = BuildFixtureCatalog();
        var sites = new[]
        {
            new LiteralSite("Other\\elsewhere.cs", 3, "not-in-vocabulary"),
        };
        var findings = TermGuard.Check(sites, catalog, BuildFixtureScopes());
        if (findings.Count != 0)
            Fail(name, $"期望 0 条 finding，实测 {findings.Count}");
    }

    private static void T7(string name)
    {
        var sites = new[] { new LiteralSite(ScopePrefix + "x.cs", 1, "anything") };
        var findings = TermGuard.Check(sites, TermCatalog.Empty, BuildFixtureScopes());
        if (findings.Count != 0)
            Fail(name, $"期望 0 条 finding，实测 {findings.Count}");
    }

    private static void T8(string name)
    {
        _ = TermCatalogBridge.FromConstType(typeof(FixtureWithStaticReadonly), "selftest.skipped", out var skipped);
        if (skipped != 1)
            Fail(name, $"期望 skipped=1，实测 {skipped}");
    }

    private static TermCatalog BuildFixtureCatalog()
        => new(new[]
        {
            TermCatalogBridge.FromConstType(typeof(FixtureConstants), "selftest.const"),
        });

    private static IReadOnlyList<TermScope> BuildFixtureScopes()
        => new[]
        {
            new TermScope("selftest.const", new[] { ScopePrefix }),
        };

    private static class FixtureConstants
    {
        public const string Beta = "beta";
        public const string Alpha = "alpha";
    }

    private static class FixtureWithStaticReadonly
    {
        public const string ConstField = "const-value";
        public static readonly string StaticField = "static-value";
    }
}
