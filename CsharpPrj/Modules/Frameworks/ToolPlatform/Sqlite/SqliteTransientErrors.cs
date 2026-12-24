using System;
using UniversalWorkflowFramework.StorageFramework.Sqlite;

namespace Modules.Frameworks.ToolPlatform;

/// <summary>SQLite 瞬时故障判定宿主门面：判定单源位于 Frame Plate DataManage.Sqlite。</summary>
public static class SqliteTransientErrors
{
    public static bool IsTransient(Exception exception)
        => SqliteErrorClassifier.IsTransient(exception);
}
