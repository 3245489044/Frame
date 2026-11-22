using Modules.Node.Identity;
using Modules.Node.Placement;

namespace Share.NodeIo;

public sealed partial class NodeScopeResolver
{
    /// <summary>
    /// 键 → 作用域（**消灭裸行写入口**）：按键模板反解身份值，再由 loc 反解表回找 loc。
    /// 未命中任何声明位置 ⇒ false + 原因（禁回退默认载体）。
    /// </summary>
    public bool TryResolveByKey(string domain, string key, out NodeDocumentScope scope, out string reason)
    {
        scope = new NodeDocumentScope(domain, string.Empty, key);
        reason = string.Empty;
        if (string.IsNullOrWhiteSpace(domain) || string.IsNullOrWhiteSpace(key))
        {
            reason = NodeDocumentReasons.KeyContextMissing;
            return false;
        }

        foreach (var spec in _framework.Placements.ByDomain(domain))
        {
            if (!KeyTemplateEvaluator.TryParsePlacementValues(_framework, spec.PlacementId, key, out var values, out _))
            {
                continue;
            }

            var identityKey = KeyTemplateEvaluator.TryEvaluate(_framework.Identity.Template, values, out var rebuilt, out _)
                ? rebuilt
                : values.TryGetValue("container", out var container) ? container : key;
            var loc = LocOf(spec.PlacementId);
            if (loc is null)
            {
                // 单位置反解失败不得中断整键反查：其余位置仍可能命中。
                reason = NodeDocumentReasons.LocUnresolved + ":" + spec.PlacementId;
                continue;
            }

            var candidate = new NodeDocumentScope(domain, loc, identityKey);
            // 命中位置 ≠ 命中该域的键：身份模板必须能反解同一 KeyContext（与 Resolve 同一判据）。
            // 否则 catch-all / legacy 位置（如 {container}）会吞掉任意裸键，随后在 TryValues 处失败，
            // 且调用方不会再尝试其它域/兜底域（D2）。
            if (!TryValues(candidate, out _, out _)) continue;

            scope = candidate;
            return true;
        }

        reason = NodeDocumentReasons.PlacementUnresolved + ":" + key;
        return false;
    }

    private string? LocOf(string placementId)
    {
        if (_framework.PlacementResolver is not DeclaredPlacementResolver declared)
        {
            return null;
        }

        foreach (var loc in declared.DeclaredLocs)
        {
            var resolution = declared.Resolve(loc, string.Empty);
            if (resolution.Resolved &&
                resolution.Placements.Any(p => string.Equals(p.PlacementId, placementId, StringComparison.Ordinal)))
            {
                return loc;
            }
        }

        return null;
    }
}
