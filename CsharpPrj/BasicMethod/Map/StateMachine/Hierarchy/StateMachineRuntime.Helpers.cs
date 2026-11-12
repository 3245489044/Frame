using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Modules.StateMachine.Hierarchy
{
    public sealed partial class StateMachineRuntime
    {
        private async Task EntryAsync(StateId id, TransitionContext ctx, CancellationToken ct)
        {
            if (!_definition.TryGet(id, out var node)) return;
            if (node.Regions is { Count: > 0 }) await EnsureRegionsAsync(node, ct).ConfigureAwait(false);
            if (node.OnEntry is null) return;
            try
            {
                await node.OnEntry(ctx, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                lock (_sync) _lastError = $"{id.Name}: {ex.GetType().Name}: {ex.Message}";
                throw;
            }
        }

        private async Task ExitAsync(StateId id, TransitionContext ctx, CancellationToken ct)
        {
            if (!_definition.TryGet(id, out var node) || node.OnExit is null) return;
            try
            {
                await node.OnExit(ctx, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                lock (_sync) _lastError = $"{id.Name}: {ex.GetType().Name}: {ex.Message}";
                throw;
            }
        }

        private async Task EnsureRegionsAsync(StateNode node, CancellationToken ct)
        {
            if (node.Regions is null) return;
            foreach (var definition in node.Regions)
            {
                if (_regions.ContainsKey(definition.Id)) continue;
                var runtime = new OrthogonalRegionRuntime(definition)
                {
                    RuntimeCompleted = (regionId, snapshot, _) =>
                    {
                        lock (_sync) _pendingCompletions.Enqueue((regionId, snapshot));
                        return Task.CompletedTask;
                    }
                };
                _regions[definition.Id] = runtime;
                await runtime.StartAsync(ct).ConfigureAwait(false);
            }
        }

        private static async Task InvokeActionAsync(
            TransitionDefinition transition, TransitionContext ctx, CancellationToken ct)
        {
            if (transition.Action is not null)
                await transition.Action(ctx, ct).ConfigureAwait(false);
        }

        private void Bump()
        {
            lock (_sync)
            {
                _sequence++;
                _lastError = null;
            }
        }

        private List<StateId> BuildTargetPath(StateId target)
        {
            List<StateId> path;
            try { path = new List<StateId>(_definition.PathTo(target)); }
            catch (StateMachineConfigurationException) { return new List<StateId> { target }; }

            var cur = target;
            var guard = 0;
            while (_definition.TryGet(cur, out var node) && node.IsComposite)
            {
                if (++guard > 64) break;
                StateId? next = null;
                if (node.History != HistoryMode.None && _history.TryGetValue(node.Id.Name, out var restored))
                    next = restored;
                else if (node.InitialChild is { } initial)
                    next = initial;
                if (next is null) break;

                try { path = new List<StateId>(_definition.PathTo(next.Value)); }
                catch (StateMachineConfigurationException) { break; }
                cur = next.Value;
            }

            return path;
        }

        private bool IsUnder(StateId state, StateId ancestor)
        {
            var cur = state;
            var guard = 0;
            while (++guard < 128)
            {
                if (string.Equals(cur.Name, ancestor.Name, StringComparison.Ordinal)) return true;
                if (!_definition.TryGet(cur, out var node) || node.Parent is not { } parent) return false;
                cur = parent;
            }
            return false;
        }

        private static int CommonPrefix(IReadOnlyList<StateId> left, IReadOnlyList<StateId> right)
        {
            var max = Math.Min(left.Count, right.Count);
            var i = 0;
            while (i < max && string.Equals(left[i].Name, right[i].Name, StringComparison.Ordinal)) i++;
            return i - 1;
        }
    }
}
