using System;
using System.IO;

namespace DataManage.PathManager;

/// <summary>
/// 通用本地存储布局：以一个状态数据库文件所在目录为根，派生指定布局目录下的库/运行日志/claim/审计等路径。
/// 框架不内置任何业务目录名，布局名与子目录名全部由宿主注入。
/// </summary>
public sealed record DataStorageLayout(
    string LayoutName,
    string StateDatabaseFileName = "state.db",
    string ControlPlaneFileName = "controlplane.db",
    string RunsDirectoryName = "runs",
    string ClaimsDirectoryName = "claims",
    string FindingsDirectoryName = "findings",
    string ProposalsDirectoryName = "proposals",
    string AuditDirectoryName = "audit",
    string DataRootDirectoryName = "Data")
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(LayoutName)) throw new ArgumentException("layout-name-empty", nameof(LayoutName));
        if (string.IsNullOrWhiteSpace(StateDatabaseFileName)) throw new ArgumentException("state-db-name-empty", nameof(StateDatabaseFileName));
        if (string.IsNullOrWhiteSpace(ControlPlaneFileName)) throw new ArgumentException("control-plane-name-empty", nameof(ControlPlaneFileName));
    }

    public string StateRootForDb(string? databasePath)
    {
        if (string.IsNullOrWhiteSpace(databasePath)) return string.Empty;
        return StoragePathHelper.GetDirectoryName(StoragePathHelper.GetFullPath(databasePath!));
    }

    public string LayoutRoot(string stateRoot)
        => StoragePathHelper.CombinePaths(StoragePathHelper.GetFullPath(stateRoot), LayoutName);

    public string LayoutRootForDb(string? databasePath)
    {
        var root = StateRootForDb(databasePath);
        return string.IsNullOrWhiteSpace(root) ? string.Empty : LayoutRoot(root);
    }

    public string StateDatabasePath(string stateRoot)
        => StoragePathHelper.CombinePaths(StoragePathHelper.GetFullPath(stateRoot), StateDatabaseFileName);

    public string ControlPlanePath(string stateRoot)
        => StoragePathHelper.CombinePaths(LayoutRoot(stateRoot), ControlPlaneFileName);

    public string ControlPlanePathForDb(string? databasePath)
        => SubPathForDb(databasePath, ControlPlaneFileName);

    public string RunsRoot(string stateRoot)
        => SubPath(stateRoot, RunsDirectoryName);

    public string RunsRootForDb(string? databasePath)
        => SubPathForDb(databasePath, RunsDirectoryName);

    public string ClaimsRoot(string stateRoot)
        => SubPath(stateRoot, ClaimsDirectoryName);

    public string ClaimsRootForDb(string? databasePath)
        => SubPathForDb(databasePath, ClaimsDirectoryName);

    public string FindingsRoot(string stateRoot)
        => SubPath(stateRoot, FindingsDirectoryName);

    public string FindingsRootForDb(string? databasePath)
        => SubPathForDb(databasePath, FindingsDirectoryName);

    public string ProposalsRoot(string stateRoot)
        => SubPath(stateRoot, ProposalsDirectoryName);

    public string ProposalsRootForDb(string? databasePath)
        => SubPathForDb(databasePath, ProposalsDirectoryName);

    public string AuditRoot(string stateRoot)
        => SubPath(stateRoot, AuditDirectoryName);

    public string AuditRootForDb(string? databasePath)
        => SubPathForDb(databasePath, AuditDirectoryName);

    public string SubPath(string stateRoot, params string[] parts)
    {
        var layout = LayoutRoot(stateRoot);
        foreach (var part in parts)
        {
            if (string.IsNullOrWhiteSpace(part)) continue;
            layout = StoragePathHelper.CombinePaths(layout, part);
        }
        return layout;
    }

    public string SubPathForDb(string? databasePath, params string[] parts)
    {
        var root = StateRootForDb(databasePath);
        return string.IsNullOrWhiteSpace(root) ? string.Empty : SubPath(root, parts);
    }

    public string DataRootForRepo(string repoRoot)
        => StoragePathHelper.CombinePaths(StoragePathHelper.GetFullPath(repoRoot), DataRootDirectoryName);

    public string StateDatabaseForRepo(string repoRoot)
        => StateDatabasePath(DataRootForRepo(repoRoot));

    public string LayoutRootForRepo(string repoRoot)
        => LayoutRoot(DataRootForRepo(repoRoot));

    public string ControlPlanePathForRepo(string repoRoot)
        => ControlPlanePath(DataRootForRepo(repoRoot));

    public string RunsRootForRepo(string repoRoot)
        => RunsRoot(DataRootForRepo(repoRoot));

    public string FileForDb(string? databasePath, string fileName)
        => SubPathForDb(databasePath, fileName);
}
