using System;
using System.Data.SQLite;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

/// <summary>在一次 <see cref="SQLiteDataReader"/> 生命周期内按序号读取；不得在读取结束后保留实例。</summary>
public readonly struct SqliteRow
{
    private readonly SQLiteDataReader _reader;

    public SqliteRow(SQLiteDataReader reader)
        => _reader = reader ?? throw new ArgumentNullException(nameof(reader));

    public bool IsNull(int index) => _reader.IsDBNull(index);

    /// <summary>结果集列数（供映射器校验列数与声明一致）。</summary>
    public int FieldCount => _reader.FieldCount;

    public long Long(int index) => SqliteValue.Long(_reader.GetValue(index));

    public int Int32(int index) => (int)Long(index);

    public double Double(int index) => SqliteValue.Double(_reader.GetValue(index));

    public string Text(int index) => SqliteValue.Text(_reader.GetValue(index));

    public string? NullableText(int index)
        => _reader.IsDBNull(index) ? null : _reader.GetString(index);

    public byte[]? Bytes(int index) => SqliteValue.Bytes(_reader.GetValue(index));

    public DateTimeOffset DateTimeOffset(int index)
        => SqliteValue.DateTimeOffset(_reader.GetValue(index));
}
