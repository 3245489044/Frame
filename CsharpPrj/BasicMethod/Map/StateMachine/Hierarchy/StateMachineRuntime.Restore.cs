using System;
using System.Collections.Generic;

namespace Modules.StateMachine.Hierarchy
{
    public sealed partial class StateMachineRuntime
    {
        /// <summary>按快照恢复（路径/历史/序列；区域由再次进入时重建）。</summary>
        public void Restore(StateSnapshot snapshot)
        {
            ArgumentNullException.ThrowIfNull(snapshot);
            lock (_sync)
            {
                _path.Clear();
                _path.AddRange(snapshot.Path);
                _history.Clear();
                foreach (var pair in snapshot.History) _history[pair.Key] = pair.Value;
                _sequence = snapshot.Sequence;
                _lastEvent = snapshot.LastEvent;
                _lastError = snapshot.LastError;
                _started = _path.Count > 0;
                _terminalRaised = snapshot.IsTerminal;
            }
        }
    }
}
