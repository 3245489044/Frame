using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Modules.StateMachine.Hierarchy
{
    public sealed partial class StateMachineRuntime
    {
        private async Task ApplyAsync(TransitionDefinition transition, StateEvent evt, CancellationToken ct)
        {
            var before = Snapshot;
            var ctx = new TransitionContext(before.Leaf, transition.To, evt, before);

            if (transition.Internal)
            {
                await InvokeActionAsync(transition, ctx, ct).ConfigureAwait(false);
                Bump();
                return;
            }

            var targetPath = BuildTargetPath(transition.To);
            var current = new List<StateId>(before.Path);
            var lca = CommonPrefix(current, targetPath);

            lock (_sync)
            {
                for (var i = current.Count - 1; i > lca; i--)
                {
                    if (!_definition.TryGet(current[i], out var node)) continue;
                    if (!node.IsComposite || node.History == HistoryMode.None) continue;
                    var restore = node.History == HistoryMode.Deep
                        ? current[^1]
                        : (i + 1 < current.Count ? current[i + 1] : current[^1]);
                    _history[node.Id.Name] = restore;
                }

                // LCA 本身是复合态（如 Running）时，离开其子态也必须记录历史（恢复点 = 离开前叶子）。
                if (lca >= 0 && lca + 1 < current.Count
                    && _definition.TryGet(current[lca], out var lcaNode)
                    && lcaNode.IsComposite && lcaNode.History != HistoryMode.None)
                {
                    _history[lcaNode.Id.Name] = lcaNode.History == HistoryMode.Deep
                        ? current[^1]
                        : current[lca + 1];
                }
            }

            for (var i = current.Count - 1; i > lca; i--)
                await ExitAsync(current[i], ctx, ct).ConfigureAwait(false);

            lock (_sync)
            {
                for (var i = current.Count - 1; i > lca; i--)
                {
                    if (!_definition.TryGet(current[i], out var node) || node.Regions is null) continue;
                    foreach (var region in node.Regions) _regions.Remove(region.Id);
                }
            }

            // 提交点后移：入口动作全部成功后才写入 _path（失败 ⇒ 路径保持原值，禁「已进入未完成」）。
            // 限制（结构事实）：Exit 侧副作用无法回滚；本层只保证路径/区域与入口成功一致。
            var createdRegions = new List<string>();
            try
            {
                for (var i = lca + 1; i < targetPath.Count; i++)
                    await EntryAsync(targetPath[i], ctx, ct, createdRegions).ConfigureAwait(false);
            }
            catch
            {
                lock (_sync)
                {
                    foreach (var regionId in createdRegions) _regions.Remove(regionId);
                }
                throw;
            }

            lock (_sync)
            {
                _path.Clear();
                _path.AddRange(targetPath);
            }

            await InvokeActionAsync(transition, ctx, ct).ConfigureAwait(false);
            Bump();

            bool terminal;
            lock (_sync)
                terminal = _path.Count > 0
                           && _definition.TryGet(_path[^1], out var leaf)
                           && leaf.IsTerminal
                           && !_terminalRaised;
            if (!terminal) return;

            _terminalRaised = true;
            if (OnTerminal is not null) await OnTerminal(Snapshot, ct).ConfigureAwait(false);
        }
    }
}
