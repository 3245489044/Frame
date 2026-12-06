using System.Globalization;
using Share.DataSlice;
using UniversalWorkflowFramework.StorageFramework.Sqlite;

namespace DataCenter.Slice;

/// <summary>
/// SQL 载体（覆盖缺口段）：未入账事项的独立登记簿。
/// <para>与 <c>slice_gap</c> 严格分离：本表不写 seq，故不会在序列里制造洞；同 (源,表,执行) 只保留一行开放记录。</para>
/// </summary>
internal sealed partial class SqlSliceStore
{
    /// <inheritdoc />
    public void UpsertCoverageGap(CoverageGapRecord gap)
    {
        ArgumentNullException.ThrowIfNull(gap);
        EnsureSchema();
        using var command = _commands.CreateCommand(
            "INSERT INTO slice_coverage_gap(src,tbl,run_id,first_seen_at,last_seen_at,commit_id,cause,occurrence_count,status) " +
            "VALUES(@s,@t,@r,@f,@l,@c,@cause,1,@st) " +
            "ON CONFLICT(src,tbl,run_id) DO UPDATE SET " +
            "last_seen_at=excluded.last_seen_at, commit_id=excluded.commit_id, cause=excluded.cause, " +
            "occurrence_count=slice_coverage_gap.occurrence_count+1;");
        command.Add("@s", gap.Source);
        command.Add("@t", gap.Table);
        command.Add("@r", gap.RunId ?? string.Empty);
        command.Add("@f", gap.FirstSeenAt.ToString("O"));
        command.Add("@l", gap.LastSeenAt.ToString("O"));
        command.Add("@c", gap.CommitId);
        command.Add("@cause", gap.Cause);
        command.Add("@st", (int)gap.Status);
        command.ExecuteNonQuery();
    }

    /// <inheritdoc />
    public IReadOnlyList<CoverageGapRecord> GetCoverageGaps()
    {
        using var command = _commands.CreateCommand(
            "SELECT src,tbl,run_id,first_seen_at,last_seen_at,commit_id,cause,occurrence_count,status " +
            "FROM slice_coverage_gap ORDER BY src,tbl;");
        using var reader = command.ExecuteReader();
        var gaps = new List<CoverageGapRecord>();
        while (reader.Read())
        {
            var runId = reader.GetString(2);
            gaps.Add(new CoverageGapRecord(
                reader.GetString(0),
                reader.GetString(1),
                ParseAt(reader.GetString(3)),
                ParseAt(reader.GetString(4)),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                string.IsNullOrEmpty(runId) ? null : runId,
                reader.GetString(6),
                Convert.ToInt32(reader.GetValue(7), CultureInfo.InvariantCulture),
                (CoverageGapStatus)Convert.ToInt32(reader.GetValue(8), CultureInfo.InvariantCulture)));
        }

        return gaps;
    }

    private static DateTimeOffset ParseAt(string value)
        => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
