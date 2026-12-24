using System.Globalization;

namespace Modules.Frameworks.BaseContextKernel;

/// <summary>指标字典的安全复制：数值合法性过滤与对象转 double 的容错单源，宿主只负责提供来源键。</summary>
public static class MetricMapCopier
{
    public static void CopyDouble(
        Dictionary<string, double> target,
        string key,
        IReadOnlyDictionary<string, double> source,
        string sourceKey)
    {
        if (source.TryGetValue(sourceKey, out var value) && !double.IsNaN(value) && !double.IsInfinity(value))
            target[key] = value;
    }

    public static void CopyLong(
        Dictionary<string, double> target,
        string key,
        IReadOnlyDictionary<string, long> source,
        string sourceKey)
    {
        if (source.TryGetValue(sourceKey, out var value)) target[key] = value;
    }

    public static void CopyObject(
        Dictionary<string, double> target,
        string key,
        IReadOnlyDictionary<string, object?> source,
        string sourceKey)
    {
        if (!source.TryGetValue(sourceKey, out var value) || value is null) return;
        try
        {
            target[key] = Convert.ToDouble(value, CultureInfo.InvariantCulture);
        }
        catch
        {
            // 非数值统计项不进入指标；缺键由规则显式报 missing-metric。
        }
    }
}
