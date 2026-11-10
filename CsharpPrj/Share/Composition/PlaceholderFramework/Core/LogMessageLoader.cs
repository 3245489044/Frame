using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace Common.PlaceholderFramework.Core
{
    public class LogMessageDef
    {
        public string? Level { get; set; }
        public string? Category { get; set; }
        public string? Template { get; set; }
    }

    public class LogMessageLoader
    {
        private Dictionary<string, LogMessageDef>? _messages;
        private readonly object _loadLock = new();
        private bool _initialized;
        private string? _jsonFilePath;
        private Action<string>? _onError;

        public string? JsonFilePath => _jsonFilePath;

        public void Initialize(string jsonFilePath, Action<string>? onError = null)
        {
            if (string.IsNullOrEmpty(jsonFilePath))
                throw new ArgumentNullException(nameof(jsonFilePath));
            if (!File.Exists(jsonFilePath))
                throw new FileNotFoundException($"Log messages JSON not found: {jsonFilePath}");

            _jsonFilePath = jsonFilePath;
            _onError = onError;

            lock (_loadLock)
            {
                LoadInternal();
            }
        }

        public void Reload()
        {
            if (_jsonFilePath == null) return;

            lock (_loadLock)
            {
                LoadInternal();
            }
        }

        private void LoadInternal()
        {
            try
            {
                var json = File.ReadAllText(_jsonFilePath!);
                using var doc = JsonDocument.Parse(json);

                if (!doc.RootElement.TryGetProperty("messages", out var messagesNode)
                    || messagesNode.ValueKind != JsonValueKind.Object)
                {
                    _onError?.Invoke(
                        $"[LogMessageLoader] 词表缺少 messages 对象，整册不可用: file='{_jsonFilePath}'");
                    PublishIfNull();
                    _initialized = true;
                    return;
                }

                var messages = new Dictionary<string, LogMessageDef>();
                var skipped = 0;

                foreach (var prop in messagesNode.EnumerateObject())
                {
                    // 逐条校验：单条坏数据只让该条失效，绝不连坐整册（F9）。
                    var reason = Validate(prop.Value, out var def);
                    if (reason != null)
                    {
                        skipped++;
                        _onError?.Invoke(
                            $"[LogMessageLoader] 词表条目被跳过（仅该条失效，其余继续加载）: msgId='{prop.Name}', file='{_jsonFilePath}', reason={reason}");
                        continue;
                    }

                    messages[prop.Name] = def!;
                }

                Volatile.Write(ref _messages, messages);
                _initialized = true;

                if (skipped > 0)
                {
                    _onError?.Invoke(
                        $"[LogMessageLoader] 词表加载完成（存在坏条目但未连坐）: file='{_jsonFilePath}', 有效={messages.Count}, 跳过={skipped}");
                }
            }
            catch (Exception ex)
            {
                _onError?.Invoke($"[LogMessageLoader] Failed to initialize from '{_jsonFilePath}': {ex.Message}");
                PublishIfNull();
                _initialized = true;
            }
        }

        /// <summary>单条定义校验：level/category/template 均为非空字符串；返回 null 表示合法。</summary>
        private static string? Validate(JsonElement msg, out LogMessageDef? def)
        {
            def = null;
            if (msg.ValueKind != JsonValueKind.Object) return "条目不是 JSON 对象";

            if (!TryReadNonEmptyString(msg, "level", out var level)) return "缺 level（或不是非空字符串）";
            if (!TryReadNonEmptyString(msg, "category", out var category)) return "缺 category（或不是非空字符串）";
            if (!TryReadNonEmptyString(msg, "template", out var template)) return "缺 template（或不是非空字符串）";

            def = new LogMessageDef { Level = level, Category = category, Template = template };
            return null;
        }

        private static bool TryReadNonEmptyString(JsonElement msg, string name, out string value)
        {
            value = string.Empty;
            if (!msg.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.String) return false;
            var text = prop.GetString();
            if (string.IsNullOrWhiteSpace(text)) return false;
            value = text;
            return true;
        }

        private void PublishIfNull()
        {
            if (_messages == null)
            {
                Volatile.Write(ref _messages, new Dictionary<string, LogMessageDef>());
            }
        }

        public bool TryGetMessage(string msgId, [MaybeNullWhen(false)] out LogMessageDef msgDef)
        {
            EnsureLoaded();
            var messages = Volatile.Read(ref _messages);
            if (messages != null && messages.TryGetValue(msgId, out var def))
            {
                msgDef = def;
                return true;
            }
            msgDef = null;
            return false;
        }

        public IReadOnlyDictionary<string, LogMessageDef>? GetAllMessages()
        {
            EnsureLoaded();
            return Volatile.Read(ref _messages);
        }

        public bool IsInitialized => _initialized;

        public int Count
        {
            get
            {
                EnsureLoaded();
                return Volatile.Read(ref _messages)?.Count ?? 0;
            }
        }

        private void EnsureLoaded()
        {
            var messages = Volatile.Read(ref _messages);
            if (messages != null) return;

            if (!_initialized)
            {
                lock (_loadLock)
                {
                    if (Volatile.Read(ref _messages) == null)
                    {
                        Volatile.Write(ref _messages, new Dictionary<string, LogMessageDef>());
                    }
                }
                return;
            }

            lock (_loadLock)
            {
                if (Volatile.Read(ref _messages) == null)
                {
                    Volatile.Write(ref _messages, new Dictionary<string, LogMessageDef>());
                }
            }
        }
    }
}
