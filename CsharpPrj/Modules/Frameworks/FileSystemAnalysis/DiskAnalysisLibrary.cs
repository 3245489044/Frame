using Modules.Registry;
using TConfig;

namespace Modules.Frameworks.FileSystemAnalysis;

/// <summary>
/// 磁盘分析函数库（注册门面）：把 <see cref="DiskAnalysis"/> 的只读分析能力登记为 Disk_* 命令。
/// <para>由 FunctionLibraryLoader 经 function-libraries.json 装载（[FunctionLibrary] 自动发现 / 显式清单）。</para>
/// <para>消费方：JsonConfig/DiskUsageUI.json 的按钮事件 → 命令名 → 本库委托 → 结果字符串写回 viewer。</para>
/// </summary>
[FunctionLibrary]
public static class DiskAnalysisLibrary
{
    public static void RegisterAll(ITrConfigRegistry registry)
    {
        registry.Register("Disk_Overview",
            (Func<string>)(DiskAnalysis.DriveOverview),
            "磁盘概览：列出各驱动器盘符/类型/容量/可用/已用/使用率（Markdown 表格，只读）");

        registry.Register("Disk_ScanFolder",
            (Func<string, int, int, double, string, string>)(DiskAnalysis.ScanFolder),
            new IParamConfig[]
            {
                P("path", typeof(string), ""),
                P("level", typeof(int), 1),
                P("topN", typeof(int), 100),
                P("minSizeMB", typeof(double), 100d),
                P("pattern", typeof(string), "")
            },
            "通用文件夹扫描：手动指定任意文件夹 path（支持环境变量，留空=用户目录），按 level 逐层展开，" +
            "列出展示层容器的直接子项；子文件夹整体聚合为一条记录。minSizeMB 为大小阈值，pattern 为逗号/分号分隔的通配符(* ?)，" +
            "按大小降序取前 topN；返回 HTML 表格（只读）。不区分桌面/文档等特殊目录，一切位置都是普通文件夹。");
    }

    private static IParamConfig P(string name, Type type, object? def) =>
        new ParameterDescriptor { Name = name, Type = type, IsOptional = true, DefaultValue = def };
}
