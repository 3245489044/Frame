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
                _path.Clear();
                _path.AddRange(targetPath);
            }

            for (var i = lca + 1; i < targetPath.Count; i++)
                await EntryAsync(targetPath[i], ctx, ct).ConfigureAwait(false);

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
