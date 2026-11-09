#nullable enable

using System;
using UiPathManager = FrontEndDriven.Shared.Utils.PathManager;

namespace FrontEndDriven.Shared.Catalog;

/// <summary>
/// 模板目录根策略（唯一可覆盖入口）：把此前散落的「AgentRun 模板库根」直取点收敛到一处。
/// 宿主通过 <see cref="FrontEndDriven.UiCatalogLibrary.DefaultRootProvider"/> 覆盖；
/// 列表（TemplateCatalogSource）、加载（FileCatalogService）、命令（UiCommandLibrary）共用本策略，
/// 避免「列表能列出、加载找不到」。业务目录名（AgentRun）只在此处出现，不下沉到路径基础设施。
/// </summary>
internal static class CatalogRootPolicy
{
    /// <summary>默认根提供者（宿主装配期可覆盖）。</summary>
    internal static Func<string> DefaultRootProvider { get; set; } = static () => UiPathManager.GetAgentRunTemplatesRoot();

    /// <summary>解析目录根：显式传入优先，空则取默认根。</summary>
    internal static string Resolve(string? dir)
        => string.IsNullOrWhiteSpace(dir) ? DefaultRootProvider() : dir!;
}
