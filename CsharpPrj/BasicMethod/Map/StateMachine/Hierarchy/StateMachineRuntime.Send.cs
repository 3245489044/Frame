using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Modules.StateMachine.Hierarchy
{
    public sealed partial class StateMachineRuntime
    {
        public async Task<bool> SendAsync(StateEvent evt, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(evt);
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (!_started) await StartCoreAsync(ct).ConfigureAwait(false);
                _lastEvent = evt;

                if (!string.IsNullOrWhiteSpace(evt.TargetRegion)
                    && _regions.TryGetValue(evt.TargetRegion!, out var region))
                {
                    var handled = await region.SendAsync(evt, ct).ConfigureAwait(false);
                    await DrainCompletionsAsync(ct).ConfigureAwait(false);
                    return handled;
                }

                var transition = Select(evt);
                if (transition is null) return false;

                await ApplyAsync(transition, evt, ct).ConfigureAwait(false);
                await DrainCompletionsAsync(ct).ConfigureAwait(false);
                return true;
            }
            finally
            {
                _gate.Release();
            }
        }

        private TransitionDefinition? Select(StateEvent evt)
        {
            var path = Snapshot.Path;
            TransitionDefinition? best = null;
            var bestDepth = -1;

            for (var i = path.Count - 1; i >= 0; i--)
            {
                var state = path[i];
                foreach (var t in _definition.Transitions)
                {
                    if (!IsUnder(state, t.From)) continue;
                    if (!string.Equals(t.Trigger, evt.Trigger, StringComparison.Ordinal)) continue;
                    if (t.TargetRegion is not null
                        && !string.Equals(t.TargetRegion, evt.TargetRegion, StringComparison.Ordinal)) continue;
                    if (t.TargetRegion is not null && string.IsNullOrWhiteSpace(evt.TargetRegion)) continue;
                    if (t.Guard is not null)
                    {
                        bool allowed;
                        try { allowed = t.Guard(new TransitionContext(path[^1], t.To, evt, Snapshot)); }
                        catch { allowed = false; }
                        if (!allowed) continue;
                    }

                    var depth = path.Count - i;
                    if (best is null
                        || depth > bestDepth
                        || (depth == bestDepth && t.Priority > best.Priority)
                        || (depth == bestDepth && t.Priority == best.Priority
                            && t.DeclarationIndex < best.DeclarationIndex))
                    {
                        best = t;
                        bestDepth = depth;
                    }
                }
            }

            return best;
        }

        private TransitionDefinition? SelectForRegion(string regionId, string trigger)
        {
            var path = Snapshot.Path;
            TransitionDefinition? best = null;
            for (var i = path.Count - 1; i >= 0; i--)
            {
                foreach (var t in _definition.Transitions)
                {
                    if (!IsUnder(path[i], t.From)) continue;
                    if (!string.Equals(t.Trigger, trigger, StringComparison.Ordinal)) continue;
                    if (!string.Equals(t.TargetRegion, regionId, StringComparison.Ordinal)) continue;
                    if (t.Guard is not null)
                    {
                        bool allowed;
                        try
                        {
                            allowed = t.Guard(new TransitionContext(
                                path[^1], t.To, new StateEvent(trigger), Snapshot));
                        }
                        catch { allowed = false; }
                        if (!allowed) continue;
                    }
                    if (best is null || t.Priority > best.Priority) best = t;
                }
            }
            return best;
        }

        private async Task DrainCompletionsAsync(CancellationToken ct)
        {
            while (true)
            {
                (string RegionId, StateSnapshot Snapshot) item;
                lock (_sync)
                {
                    if (_pendingCompletions.Count == 0) return;
                    item = _pendingCompletions.Dequeue();
                }

                var transition = SelectForRegion(item.RegionId, "completed");
                if (transition is not null)
                    await ApplyAsync(transition,
                        new StateEvent("completed", item.Snapshot, item.RegionId), ct).ConfigureAwait(false);
            }
        }
    }
}
