using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;
using System.Text;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

/// <summary>Schema Catalog 中的表描述符：名、列清单、主键列。</summary>
public sealed record SqliteSchemaTable(
    string Name,
    IReadOnlyList<SqliteColumn> Columns,
    IReadOnlyList<string> KeyColumns)
{
    public IReadOnlyList<string> ColumnNames => Columns.Select(static c => c.Name).ToArray();

    public SqliteColumn? FindColumn(string name)
        => Columns.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

    public bool HasColumn(string name) => FindColumn(name) is not null;
}

/// <summary>
/// 通用 SQLite Schema Catalog：从迁移 DDL（CREATE TABLE / ALTER TABLE ADD COLUMN）派生表与列，
/// 提供表映射构造、迁移/数据库/Map 对账与声明查询；不包含任何业务表名。
/// </summary>
public sealed class SqliteSchemaCatalog
{
    private readonly Dictionary<string, SqliteSchemaTable> _tables;

    internal SqliteSchemaCatalog(IReadOnlyList<SqliteSchemaTable> tables)
    {
        Tables = tables ?? throw new ArgumentNullException(nameof(tables));
        _tables = new Dictionary<string, SqliteSchemaTable>(StringComparer.OrdinalIgnoreCase);
        foreach (var table in Tables)
        {
            if (!_tables.TryAdd(table.Name, table))
                throw new InvalidOperationException($"Schema Catalog 表名重复：{table.Name}");
        }
    }

    public IReadOnlyList<SqliteSchemaTable> Tables { get; }

    public int TableCount => Tables.Count;

    public static SqliteSchemaCatalog Parse(IEnumerable<string> sqlScripts)
    {
        ArgumentNullException.ThrowIfNull(sqlScripts);
        return SqliteDdlSchemaParser.Parse(sqlScripts);
    }

    public SqliteSchemaTable? FindTable(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        return _tables.TryGetValue(name.Trim(), out var table) ? table : null;
    }

    public SqliteSchemaTable RequireTable(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("表名不能为空", nameof(name));
        return _tables.TryGetValue(name.Trim(), out var table)
            ? table
            : throw new KeyNotFoundException($"Schema Catalog 未声明表：{name}");
    }

    public IReadOnlyList<string> ExpectedTables() => Tables.Select(static t => t.Name).ToArray();

    public SqliteTableMap CreateMap(
        string table,
        IEnumerable<string>? readColumns = null,
        IEnumerable<string>? keyColumns = null)
    {
        var schema = RequireTable(table);
        var keys = keyColumns?.Where(static k => !string.IsNullOrWhiteSpace(k)).Select(static k => k.Trim()).ToArray()
                   ?? schema.KeyColumns.ToArray();
        if (keys.Length == 0)
            throw new InvalidOperationException($"表 {schema.Name} 未声明主键列，无法构造 SqliteTableMap（请显式传入 keyColumns）");
        return new SqliteTableMap(
            schema.Name,
            keys,
            schema.Columns,
            readColumns?.ToArray());
    }

    public SqliteTableMap CreateMap(
        SqliteSchemaTable table,
        IEnumerable<string>? readColumns = null,
        IEnumerable<string>? keyColumns = null)
    {
        ArgumentNullException.ThrowIfNull(table);
        return CreateMap(table.Name, readColumns, keyColumns);
    }

    /// <summary>
    /// 三方对账：迁移 DDL 派生的期望 schema ↔ 实际数据库列 ↔ 可选显式 TableMap。
    /// 返回差异清单（空 = 一致）；不抛异常，便于诊断/自检汇总。
    /// </summary>
    public IReadOnlyList<string> Verify(
        SQLiteConnection connection,
        IEnumerable<SqliteTableMap>? maps = null,
        bool reportExtraColumns = true)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var differences = new List<string>();
        foreach (var table in Tables)
        {
            if (!SqliteSchemaProbe.TableExists(connection, table.Name))
            {
                differences.Add($"{table.Name}: 表不存在");
                continue;
            }

            var actual = ReadTableInfo(connection, table.Name);
            foreach (var column in table.Columns)
            {
                if (!actual.TryGetValue(column.Name, out var declaredType))
                {
                    differences.Add($"{table.Name}: 缺列 {column.Name}");
                    continue;
                }
                if (!string.IsNullOrWhiteSpace(declaredType) && !KindMatches(column.Kind, declaredType))
                    differences.Add($"{table.Name}.{column.Name}: 类型不符：声明 {column.Kind}，实际 {declaredType}");
            }
            if (reportExtraColumns)
            {
                foreach (var actualName in actual.Keys)
                {
                    if (!table.HasColumn(actualName))
                        differences.Add($"{table.Name}: 存在未声明列 {actualName}");
                }
            }
        }

        if (maps is not null)
        {
            var mapList = maps.Where(static m => m is not null).ToArray();
            if (mapList.Length > 0)
                differences.AddRange(SqliteTableMapVerifier.Verify(connection, mapList));
        }
        return differences;
    }

    private static Dictionary<string, string> ReadTableInfo(SQLiteConnection connection, string table)
    {
        var actual = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name, type FROM pragma_table_info(@table);";
        command.Parameters.AddWithValue("@table", table);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (reader.IsDBNull(0)) continue;
            actual[reader.GetString(0)] = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
        }
        return actual;
    }

    private static bool KindMatches(SqliteColumnKind kind, string declaredType)
    {
        var text = declaredType.ToUpperInvariant();
        return kind switch
        {
            SqliteColumnKind.Integer => text.Contains("INT"),
            SqliteColumnKind.Text => text.Contains("CHAR") || text.Contains("TEXT") || text.Contains("CLOB"),
            SqliteColumnKind.Real => text.Contains("REAL") || text.Contains("FLOA") || text.Contains("DOUB")
                                     || text.Contains("NUM") || text.Contains("DEC"),
            SqliteColumnKind.Blob => text.Contains("BLOB"),
            _ => false,
        };
    }
}

internal static class SqliteDdlSchemaParser
{
    private sealed class MutableTable
    {
        public MutableTable(string name) => Name = name;
        public string Name { get; }
        public List<SqliteColumn> Columns { get; } = new();
        public List<string> KeyColumns { get; } = new();
    }

    public static SqliteSchemaCatalog Parse(IEnumerable<string> sqlScripts)
    {
        var tables = new Dictionary<string, MutableTable>(StringComparer.OrdinalIgnoreCase);
        var order = new List<MutableTable>();
        foreach (var script in sqlScripts)
        {
            if (string.IsNullOrWhiteSpace(script)) continue;
            var stripped = StripComments(script);
            foreach (var statement in SplitStatements(stripped))
            {
                if (TryParseCreateTable(statement, tables, order)) continue;
                TryParseAlterTable(statement, tables);
            }
        }
        var result = order
            .Select(t => new SqliteSchemaTable(
                t.Name,
                t.Columns.ToArray(),
                t.KeyColumns.Distinct(StringComparer.OrdinalIgnoreCase).ToArray()))
            .ToList();
        return new SqliteSchemaCatalog(result);
    }

    private static bool TryParseCreateTable(
        string statement, Dictionary<string, MutableTable> tables, List<MutableTable> order)
    {
        var pos = 0;
        if (!ConsumeWord(statement, ref pos, "CREATE")) return false;
        if (!ConsumeWord(statement, ref pos, "TABLE")) return false;
        if (ConsumeWords(statement, ref pos, "IF", "NOT", "EXISTS")) { }
        SkipWhitespace(statement, ref pos);
        if (pos >= statement.Length) return false;
        var name = ReadIdentifier(statement, ref pos);
        SkipWhitespace(statement, ref pos);
        if (pos >= statement.Length || statement[pos] != '(') return false;
        var close = FindMatchingParen(statement, pos);
        if (close < 0) return false;
        var body = statement.Substring(pos + 1, close - pos - 1);
        if (!tables.TryGetValue(name, out var table))
        {
            table = new MutableTable(name);
            tables[name] = table;
            order.Add(table);
        }
        ParseColumnDefinitions(body, table);
        return true;
    }

    private static void TryParseAlterTable(string statement, Dictionary<string, MutableTable> tables)
    {
        var pos = 0;
        if (!ConsumeWord(statement, ref pos, "ALTER")) return;
        if (!ConsumeWord(statement, ref pos, "TABLE")) return;
        SkipWhitespace(statement, ref pos);
        if (pos >= statement.Length) return;
        var name = ReadIdentifier(statement, ref pos);
        if (!ConsumeWord(statement, ref pos, "ADD")) return;
        ConsumeWord(statement, ref pos, "COLUMN");
        SkipWhitespace(statement, ref pos);
        if (pos >= statement.Length) return;
        var remainder = statement[pos..].Trim();
        if (remainder.Length == 0) return;
        if (!tables.TryGetValue(name, out var table)) return;
        ParseColumnDefinitions(remainder, table);
    }

    private static void ParseColumnDefinitions(string body, MutableTable table)
    {
        foreach (var definition in SplitTopLevel(body, ','))
        {
            var tokens = TokenizeTopLevel(definition);
            if (tokens.Count == 0) continue;
            var first = tokens[0].ToUpperInvariant();
            if (first == "CONSTRAINT" || first.StartsWith("CONSTRAINT(", StringComparison.Ordinal)) continue;
            if (first == "PRIMARY" || first.StartsWith("PRIMARY(", StringComparison.Ordinal))
            {
                AddPrimaryKeyFromDefinition(definition, table);
                continue;
            }
            if ((first is "UNIQUE" or "CHECK" or "FOREIGN")
                || first.StartsWith("UNIQUE(", StringComparison.Ordinal)
                || first.StartsWith("CHECK(", StringComparison.Ordinal)
                || first.StartsWith("FOREIGN(", StringComparison.Ordinal)) continue;

            var columnName = UnquoteIdentifier(tokens[0]);
            var typeEnd = 1;
            while (typeEnd < tokens.Count && !IsColumnConstraintToken(tokens[typeEnd]))
                typeEnd++;
            var declaredType = typeEnd > 1 ? string.Join(" ", tokens.Skip(1).Take(typeEnd - 1)) : string.Empty;
            var rest = tokens.Skip(typeEnd).ToArray();
            var nullable = !ContainsWordPair(rest, "NOT", "NULL");
            var primaryKey = ContainsWordPair(rest, "PRIMARY", "KEY");
            var kind = KindFromDeclaredType(declaredType);
            if (!table.Columns.Any(c => string.Equals(c.Name, columnName, StringComparison.OrdinalIgnoreCase)))
                table.Columns.Add(new SqliteColumn(columnName, kind, Nullable: nullable));
            if (primaryKey && !table.KeyColumns.Contains(columnName, StringComparer.OrdinalIgnoreCase))
                table.KeyColumns.Add(columnName);
        }
    }

    private static void AddPrimaryKeyFromDefinition(string definition, MutableTable table)
    {
        var open = definition.IndexOf('(');
        if (open < 0) return;
        var close = FindMatchingParen(definition, open);
        if (close < 0) return;
        var body = definition.Substring(open + 1, close - open - 1);
        foreach (var part in SplitTopLevel(body, ','))
        {
            var tokens = TokenizeTopLevel(part);
            if (tokens.Count == 0) continue;
            var key = UnquoteIdentifier(tokens[0]);
            if (!table.KeyColumns.Contains(key, StringComparer.OrdinalIgnoreCase))
                table.KeyColumns.Add(key);
        }
    }

    private static bool IsColumnConstraintToken(string token)
        => token.ToUpperInvariant() is "NOT" or "NULL" or "PRIMARY" or "UNIQUE" or "CHECK"
            or "DEFAULT" or "COLLATE" or "REFERENCES" or "GENERATED" or "AS";

    private static SqliteColumnKind KindFromDeclaredType(string declaredType)
    {
        var text = declaredType.ToUpperInvariant();
        if (text.Contains("INT")) return SqliteColumnKind.Integer;
        if (text.Contains("CHAR") || text.Contains("TEXT") || text.Contains("CLOB")) return SqliteColumnKind.Text;
        if (text.Contains("REAL") || text.Contains("FLOA") || text.Contains("DOUB")
            || text.Contains("NUM") || text.Contains("DEC")) return SqliteColumnKind.Real;
        if (text.Contains("BLOB")) return SqliteColumnKind.Blob;
        return SqliteColumnKind.Text;
    }

    private static bool ContainsWordPair(IReadOnlyList<string> tokens, string first, string second)
    {
        for (var i = 0; i + 1 < tokens.Count; i++)
        {
            if (tokens[i].Equals(first, StringComparison.OrdinalIgnoreCase)
                && tokens[i + 1].Equals(second, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool ConsumeWord(string text, ref int pos, string word)
    {
        SkipWhitespace(text, ref pos);
        if (pos + word.Length > text.Length) return false;
        if (!text.AsSpan(pos, word.Length).Equals(word, StringComparison.OrdinalIgnoreCase)) return false;
        var next = pos + word.Length;
        if (next < text.Length && (char.IsLetterOrDigit(text[next]) || text[next] == '_')) return false;
        pos = next;
        return true;
    }

    private static bool ConsumeWords(string text, ref int pos, params string[] words)
    {
        var saved = pos;
        foreach (var word in words)
        {
            if (!ConsumeWord(text, ref pos, word))
            {
                pos = saved;
                return false;
            }
        }
        return true;
    }

    private static void SkipWhitespace(string text, ref int pos)
    {
        while (pos < text.Length && char.IsWhiteSpace(text[pos])) pos++;
    }

    private static string ReadIdentifier(string text, ref int pos)
    {
        SkipWhitespace(text, ref pos);
        if (pos >= text.Length) throw new InvalidOperationException("SQL 标识符缺失");
        var quote = text[pos];
        if (quote is '"' or '`' or '[')
        {
            var close = quote == '[' ? ']' : quote;
            pos++;
            var builder = new StringBuilder();
            while (pos < text.Length)
            {
                var c = text[pos++];
                if (c == close)
                {
                    if (close != ']' && pos < text.Length && text[pos] == close)
                    {
                        builder.Append(close);
                        pos++;
                        continue;
                    }
                    break;
                }
                builder.Append(c);
            }
            return builder.ToString().Trim();
        }
        var start = pos;
        while (pos < text.Length && !char.IsWhiteSpace(text[pos]) && text[pos] is not ('(' or ')' or ',' or ';'))
            pos++;
        return text[start..pos].Trim();
    }

    private static string UnquoteIdentifier(string token)
    {
        var text = token.Trim();
        if (text.Length >= 2)
        {
            if ((text[0] == '"' && text[^1] == '"')
                || (text[0] == '`' && text[^1] == '`')
                || (text[0] == '[' && text[^1] == ']'))
            {
                var quote = text[0];
                var inner = text[1..^1];
                if (quote is '"' or '`') inner = inner.Replace(new string(quote, 2), quote.ToString(), StringComparison.Ordinal);
                return inner.Trim();
            }
        }
        return text;
    }

    private static int FindMatchingParen(string text, int open)
    {
        var depth = 0;
        var quote = '\0';
        for (var i = open; i < text.Length; i++)
        {
            var c = text[i];
            if (quote != '\0')
            {
                if (quote == ']')
                {
                    if (c == ']') quote = '\0';
                }
                else if (c == quote)
                {
                    if (i + 1 < text.Length && text[i + 1] == quote)
                    {
                        i++;
                        continue;
                    }
                    quote = '\0';
                }
                continue;
            }
            if (c is '\'' or '"' or '`') quote = c;
            else if (c == '[') quote = ']';
            else if (c == '(') depth++;
            else if (c == ')')
            {
                depth--;
                if (depth == 0) return i;
            }
        }
        return -1;
    }

    private static IReadOnlyList<string> SplitTopLevel(string text, char delimiter)
    {
        var parts = new List<string>();
        var builder = new StringBuilder();
        var depth = 0;
        var quote = '\0';
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quote != '\0')
            {
                builder.Append(c);
                if (quote == ']')
                {
                    if (c == ']') quote = '\0';
                }
                else if (c == quote)
                {
                    if (i + 1 < text.Length && text[i + 1] == quote)
                    {
                        builder.Append(text[++i]);
                        continue;
                    }
                    quote = '\0';
                }
                continue;
            }
            if (c is '\'' or '"' or '`') { quote = c; builder.Append(c); }
            else if (c == '[') { quote = ']'; builder.Append(c); }
            else if (c == '(') { depth++; builder.Append(c); }
            else if (c == ')') { depth--; builder.Append(c); }
            else if (c == delimiter && depth == 0)
            {
                var part = builder.ToString().Trim();
                if (part.Length > 0) parts.Add(part);
                builder.Clear();
            }
            else builder.Append(c);
        }
        var tail = builder.ToString().Trim();
        if (tail.Length > 0) parts.Add(tail);
        return parts;
    }

    private static IReadOnlyList<string> TokenizeTopLevel(string text)
    {
        var tokens = new List<string>();
        var builder = new StringBuilder();
        var depth = 0;
        var quote = '\0';
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quote != '\0')
            {
                builder.Append(c);
                if (quote == ']')
                {
                    if (c == ']') quote = '\0';
                }
                else if (c == quote)
                {
                    if (i + 1 < text.Length && text[i + 1] == quote)
                    {
                        builder.Append(text[++i]);
                        continue;
                    }
                    quote = '\0';
                }
                continue;
            }
            if (c is '\'' or '"' or '`') { quote = c; builder.Append(c); }
            else if (c == '[') { quote = ']'; builder.Append(c); }
            else if (c == '(') { depth++; builder.Append(c); }
            else if (c == ')') { depth--; builder.Append(c); }
            else if (char.IsWhiteSpace(c) && depth == 0)
            {
                if (builder.Length > 0)
                {
                    tokens.Add(builder.ToString());
                    builder.Clear();
                }
            }
            else builder.Append(c);
        }
        if (builder.Length > 0) tokens.Add(builder.ToString());
        return tokens;
    }

    private static IReadOnlyList<string> SplitStatements(string sql)
    {
        var list = new List<string>();
        var builder = new StringBuilder();
        var quote = '\0';
        for (var i = 0; i < sql.Length; i++)
        {
            var c = sql[i];
            if (quote != '\0')
            {
                builder.Append(c);
                if (quote == ']')
                {
                    if (c == ']') quote = '\0';
                }
                else if (c == quote)
                {
                    if (i + 1 < sql.Length && sql[i + 1] == quote)
                    {
                        builder.Append(sql[++i]);
                        continue;
                    }
                    quote = '\0';
                }
                continue;
            }
            if (c is '\'' or '"' or '`') { quote = c; builder.Append(c); }
            else if (c == '[') { quote = ']'; builder.Append(c); }
            else if (c == ';')
            {
                var statement = builder.ToString().Trim();
                if (statement.Length > 0) list.Add(statement);
                builder.Clear();
            }
            else builder.Append(c);
        }
        var tail = builder.ToString().Trim();
        if (tail.Length > 0) list.Add(tail);
        return list;
    }

    private static string StripComments(string sql)
    {
        var builder = new StringBuilder(sql.Length);
        var quote = '\0';
        for (var i = 0; i < sql.Length; i++)
        {
            var c = sql[i];
            if (quote != '\0')
            {
                builder.Append(c);
                if (quote == ']')
                {
                    if (c == ']') quote = '\0';
                }
                else if (c == quote)
                {
                    if (i + 1 < sql.Length && sql[i + 1] == quote)
                    {
                        builder.Append(sql[++i]);
                        continue;
                    }
                    quote = '\0';
                }
                continue;
            }
            if (c is '\'' or '"' or '`') { quote = c; builder.Append(c); continue; }
            if (c == '[') { quote = ']'; builder.Append(c); continue; }
            if (c == '-' && i + 1 < sql.Length && sql[i + 1] == '-')
            {
                while (i < sql.Length && sql[i] != '\n') i++;
                builder.Append('\n');
                continue;
            }
            if (c == '/' && i + 1 < sql.Length && sql[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < sql.Length && !(sql[i] == '*' && sql[i + 1] == '/')) i++;
                i++;
                builder.Append(' ');
                continue;
            }
            builder.Append(c);
        }
        return builder.ToString();
    }
}
