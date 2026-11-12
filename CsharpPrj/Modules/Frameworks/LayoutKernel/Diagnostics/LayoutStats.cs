#nullable enable

namespace Modules.Frameworks.LayoutKernel.Diagnostics;

/// <summary>单次布局工作的度量（脏块大小、趟数、扫描量、是否收敛）。</summary>
public readonly record struct LayoutWorkStats(
    int DirtyEntities,
    int Passes,
    bool Converged,
    int RemainingPending,
    int ReconcileScans,
    int ComputeAttempts,
    int ReportScans)
{
    public static readonly LayoutWorkStats Empty = new(0, 0, true, 0, 0, 0, 0);
}

/// <summary>单次投影的度量（遍数、目标数、变更数、是否收敛）。</summary>
public readonly record struct LayoutProjectionStats(
    int Passes,
    int Targets,
    int Splitters,
    int TotalChanged,
    int ChangedLastPass,
    bool Converged)
{
    public static readonly LayoutProjectionStats Empty = new(0, 0, 0, 0, 0, true);
}
