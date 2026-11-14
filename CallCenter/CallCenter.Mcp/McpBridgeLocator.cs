using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace CallCenter.Mcp;

/// <summary>
/// MCPBridge 入口脚本（Node stdio MCP server）的仓库相对路径与定位单一权威（SingleImplementation / TH-12）。
/// 收敛此前散在 CallCenter.Host 的 <c>LocateMcpBridgeScript</c>（自写相对路径+逐级上溯）与 Agent.Axioms
/// 中同名重复常量的两份定义；Host 与 Agent（McpBridgeClient）一律经本类解析，禁止各自写死路径。
/// </summary>
public static class McpBridgeLocator
{
    /// <summary>入口脚本相对 <c>TypeScriptPrj</c> 根的路径（node 构建产出 build/index.js）。</summary>
    public const string BridgeScriptRelativeToTsRoot = @"TsWorkspace\MCPBridge\build\index.js";

    /// <summary>
    /// <c>TypeScriptPrj</c> 根相对「某一层祖先目录」的**封闭枚举**候选：本仓 TypeScriptPrj 位于 <c>Frame\</c> 下，
    /// 扁平部署形态下直接位于仓库根。定位器逐层上溯时对每个祖先目录试完这两项才继续上溯，
    /// 因此「产物存在但报未定位」不再可能来自少写一层前缀（2026-11-14 实证：报错串只含
    /// <c>TypeScriptPrj\…</c>，实际产物在 <c>Frame\TypeScriptPrj\…</c>）。
    /// </summary>
    public static readonly IReadOnlyList<string> TsRootRelativeCandidates = new[]
    {
        @"Frame\TypeScriptPrj",
        @"TypeScriptPrj",
    };

    /// <summary>报错/文档用的基准形态（= 本仓实际布局；用于"应在此处"的定位提示，不参与查找）。</summary>
    public const string BridgeScriptRelativePath = @"Frame\TypeScriptPrj\TsWorkspace\MCPBridge\build\index.js";

    /// <summary>
    /// 从 <paramref name="searchStart"/>（缺省当前程序输出目录）逐级上溯，按 <see cref="TsRootRelativeCandidates"/>
    /// 的封闭枚举逐个祖先目录求值，返回第一个真实存在的 <c>build/index.js</c> 绝对路径；未找到返回 null。
    /// <para>顺序即优先级（数组序），未命中不猜、不回退常量路径。</para>
    /// </summary>
    public static string? ResolveScriptPath(string? searchStart = null)
    {
        var dir = new DirectoryInfo(searchStart ?? AppContext.BaseDirectory);
        while (dir is not null)
        {
            foreach (var tsRoot in TsRootRelativeCandidates)
            {
                var candidate = Path.Combine(dir.FullName, tsRoot, BridgeScriptRelativeToTsRoot);
                if (File.Exists(candidate)) return candidate;
            }

            dir = dir.Parent;
        }

        return null;
    }

    /// <summary>候选路径全集（只读展示用：错误文本据此说明"找过哪里"，避免只报一条不代表实际的相对路径）。</summary>
    public static string DescribeCandidates()
        => string.Join(" | ", TsRootRelativeCandidates.Select(root => root + "\\" + BridgeScriptRelativeToTsRoot));

    /// <summary>
    /// 解析 MCPBridge 本地工具定义目录（tools-definitions/*.json，name 字段 = 桥自带本地工具名单真源），
    /// 供分类器动态读取（B4：避免 C# 侧硬编码与 TS 定义双份维护）。以定位到的入口脚本同层推导；
    /// 目录不存在返回 null。
    /// </summary>
    public static string? ResolveToolsDefinitionsDirectory(string? scriptPath = null)
    {
        var script = scriptPath ?? ResolveScriptPath();
        if (script is null) return null;

        var buildDir = Path.GetDirectoryName(script);      // .../MCPBridge/build
        var mcpBridgeDir = Path.GetDirectoryName(buildDir); // .../MCPBridge
        if (string.IsNullOrEmpty(mcpBridgeDir)) return null;

        var toolsDefs = Path.Combine(mcpBridgeDir, "tools-definitions");
        return Directory.Exists(toolsDefs) ? toolsDefs : null;
    }
}
