using System;
using System.Collections.Generic;
using System.IO;

namespace DataManage.PathManager
{
    /// <summary>仓库根向上探测唯一实现：从起点目录向上查找同时含所需锚目录的根（默认 Frame + Projects）。</summary>
    public static class RepoRootLocator
    {
        public static readonly string[] DefaultAnchors = { "Frame", "Projects" };

        public static string? FindFrom(string? startDirectory, int maxDepth = 12, params string[] anchors)
        {
            if (string.IsNullOrWhiteSpace(startDirectory)) return null;
            var required = anchors is { Length: > 0 } ? anchors : DefaultAnchors;
            string candidate;
            try
            {
                candidate = Path.GetFullPath(startDirectory);
            }
            catch
            {
                return null;
            }
            for (var i = 0; i <= maxDepth && !string.IsNullOrWhiteSpace(candidate); i++)
            {
                if (Matches(candidate, required)) return candidate;
                candidate = Path.GetDirectoryName(candidate) ?? string.Empty;
            }
            return null;
        }

        public static string? FindFromStarts(IEnumerable<string?>? starts, int maxDepth = 12, params string[] anchors)
        {
            if (starts is null) return null;
            foreach (var start in starts)
            {
                var found = FindFrom(start, maxDepth, anchors);
                if (found is not null) return found;
            }
            return null;
        }

        public static bool Matches(string directory, params string[] anchors)
        {
            if (string.IsNullOrWhiteSpace(directory)) return false;
            var required = anchors is { Length: > 0 } ? anchors : DefaultAnchors;
            foreach (var anchor in required)
            {
                if (string.IsNullOrWhiteSpace(anchor)) continue;
                if (!Directory.Exists(Path.Combine(directory, anchor))) return false;
            }
            return true;
        }
    }
}
