#nullable enable

namespace Modules.Frameworks.BaseMaintenance;

/// <summary>维护域注册表：域插件启动或按需注册，按声明顺序去重排列。</summary>
public static class MaintenanceDomainRegistry
{
    private static readonly object Gate = new();
    private static readonly List<IMaintenanceDomain> Domains = new();

    public static void Register(IMaintenanceDomain domain)
    {
        ArgumentNullException.ThrowIfNull(domain);
        var descriptor = domain.Descriptor;
        if (descriptor is null) throw new ArgumentException("maintenance-domain-descriptor-null", nameof(domain));
        descriptor.Validate();
        lock (Gate)
        {
            if (Domains.Any(d => string.Equals(d.Descriptor.DomainId, descriptor.DomainId, StringComparison.Ordinal)))
                throw new InvalidOperationException("maintenance-domain-duplicate:" + descriptor.DomainId);
            Domains.Add(domain);
            Domains.Sort(static (a, b) =>
            {
                var order = a.Descriptor.Order.CompareTo(b.Descriptor.Order);
                return order != 0
                    ? order
                    : StringComparer.Ordinal.Compare(a.Descriptor.DomainId, b.Descriptor.DomainId);
            });
        }
    }

    public static IReadOnlyList<IMaintenanceDomain> Snapshot()
    {
        lock (Gate) return Domains.ToArray();
    }
}
