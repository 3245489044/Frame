using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Share.Frameworks.Operations;

/// <summary>
/// JSONL 影子账写者：每操作一行，落 <c>Data\Tests\operations\&lt;batch&gt;.jsonl</c>。
/// <para>B0 阶段只记账、不参与判定（shadow）；翻档由 <see cref="OperationsOptions"/> 决定。</para>
/// </summary>
public sealed class JsonlOperationLedgerWriter : IOperationLedgerWriter, IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    private readonly object _gate = new();
    private readonly string _path;
    private bool _disposed;

    public JsonlOperationLedgerWriter(string directory, string batch)
    {
        if (string.IsNullOrWhiteSpace(directory)) throw new ArgumentException("账本目录不能为空。", nameof(directory));
        var file = string.IsNullOrWhiteSpace(batch) ? "adhoc" : batch.Trim();
        _path = System.IO.Path.Combine(directory, $"{file}.jsonl");
    }

    public string FilePath => _path;

    public void Write(OperationEvent evt)
    {
        ArgumentNullException.ThrowIfNull(evt);
        if (_disposed) throw new ObjectDisposedException(nameof(JsonlOperationLedgerWriter));

        var payload = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["schema"] = OperationEvent.SchemaName,
            ["operationId"] = evt.OperationId,
            ["seq"] = evt.Seq,
            ["at"] = evt.At,
            ["kind"] = evt.Kind,
            ["event"] = evt.Event,
            ["scopeKey"] = evt.ScopeKey,
            ["stage"] = evt.Stage,
            ["detail"] = evt.Detail,
            ["counts"] = evt.Counts,
        };

        var line = JsonSerializer.Serialize(payload, JsonOptions);
        var directory = System.IO.Path.GetDirectoryName(_path);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);

        lock (_gate)
        {
            using var stream = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            writer.WriteLine(line);
        }
    }

    public void Dispose() => _disposed = true;
}
