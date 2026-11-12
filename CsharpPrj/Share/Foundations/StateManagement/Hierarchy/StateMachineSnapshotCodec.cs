using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Modules.StateMachine;
using Modules.StateMachine.Hierarchy;

namespace Share.StateManagement.Hierarchy
{
    /// <summary>HSM 快照编解码（hsm-snapshot-v1）。只承载路径/区域/历史/序列，不复制业务对象。</summary>
    public static class StateMachineSnapshotCodec
    {
        private const string Schema = "hsm-snapshot-v1";

        public static string Serialize(StateSnapshot snapshot)
            => JsonSerializer.Serialize(SnapshotDto.From(snapshot));

        public static StateSnapshot Deserialize(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                throw new StateMachineConfigurationException("HSM 快照为空");
            var dto = JsonSerializer.Deserialize<SnapshotDto>(json)
                      ?? throw new StateMachineConfigurationException("HSM 快照反序列化失败");
            if (!string.Equals(dto.Schema, Schema, StringComparison.Ordinal))
                throw new StateMachineConfigurationException($"HSM 快照 schema 不匹配: {dto.Schema}");
            return dto.ToSnapshot();
        }

        private sealed class SnapshotDto
        {
            public string Schema { get; set; } = StateMachineSnapshotCodec.Schema;
            public string Root { get; set; } = string.Empty;
            public string[] Path { get; set; } = Array.Empty<string>();
            public Dictionary<string, SnapshotDto> Regions { get; set; } = new(StringComparer.Ordinal);
            public Dictionary<string, string> History { get; set; } = new(StringComparer.Ordinal);
            public long Sequence { get; set; }
            public string? LastTrigger { get; set; }
            public string? LastRegion { get; set; }
            public string? LastPayload { get; set; }
            public bool IsTerminal { get; set; }
            public string? LastError { get; set; }

            public static SnapshotDto From(StateSnapshot snapshot) => new()
            {
                Root = snapshot.Root.Name,
                Path = snapshot.Path.Select(p => p.Name).ToArray(),
                Regions = snapshot.Regions.ToDictionary(
                    pair => pair.Key, pair => From(pair.Value), StringComparer.Ordinal),
                History = snapshot.History.ToDictionary(
                    pair => pair.Key, pair => pair.Value.Name, StringComparer.Ordinal),
                Sequence = snapshot.Sequence,
                LastTrigger = snapshot.LastEvent?.Trigger,
                LastRegion = snapshot.LastEvent?.TargetRegion,
                LastPayload = snapshot.LastEvent?.Payload?.ToString(),
                IsTerminal = snapshot.IsTerminal,
                LastError = snapshot.LastError,
            };

            public StateSnapshot ToSnapshot()
            {
                var root = new StateId(string.Empty, Root);
                var path = Path.Select(p => new StateId(string.Empty, p)).ToArray();
                var regions = Regions.ToDictionary(
                    pair => pair.Key, pair => pair.Value.ToSnapshot(), StringComparer.Ordinal);
                var history = History.ToDictionary(
                    pair => pair.Key, pair => new StateId(string.Empty, pair.Value), StringComparer.Ordinal);
                var lastEvent = LastTrigger is null ? null : new StateEvent(LastTrigger, LastPayload, LastRegion);
                return new StateSnapshot(root, path, regions, history, Sequence, lastEvent, IsTerminal, LastError);
            }
        }
    }
}
