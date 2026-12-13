using System.Globalization;
using System.Text;

namespace WinState.App;

public sealed record FleetObservation(string DeviceId, long Revision, string Contact, string Assessment,
    DateTimeOffset? LastHeartbeatAt, DateTimeOffset? LastReportAt, int ActiveReports, int ArchivedReports);
public sealed record FleetOverview(int SchemaVersion, DateTimeOffset GeneratedAt, int FreshnessSeconds,
    int Devices, int Recent, int Stale, int UnknownContact, int Revoked,
    int Compliant, int Violation, int Incomplete, int Invalid, int UnknownAssessment,
    long ActiveReports, long ArchivedReports, IReadOnlyList<FleetObservation> Observations);

/// <summary>Local operator-only snapshot; contact freshness is not proof of connectivity.</summary>
public static class FleetObservability
{
    public const int MaxDevices = 1000;
    public const int MaxQueryResults = 1000;

    internal static readonly IComparer<FleetJournalEntry> NewestFirst = Comparer<FleetJournalEntry>.Create((a, b) =>
    {
        var date = b.Receipt.ReceivedAt.CompareTo(a.Receipt.ReceivedAt);
        return date != 0 ? date : StringComparer.Ordinal.Compare(a.Receipt.ReportId, b.Receipt.ReportId);
    });

    public static void ValidateFreshness(int seconds)
    {
        if (seconds is < 10 or > 604800) throw new ArgumentException("Freshness must be 10..604800 seconds.");
    }

    internal static void ValidateQuery(string status, int limit)
    {
        if (status is not ("all" or "compliant" or "violation" or "incomplete" or "invalid") ||
            limit is < 1 or > MaxQueryResults) throw new ArgumentException("Invalid report query.");
    }

    internal static void ValidateEntry(FleetJournalEntry entry)
    {
        var s = entry.Submission;
        if (s.Status is not ("compliant" or "violation" or "incomplete" or "invalid") ||
            s.PolicySha256 is not { Length: 64 } || !s.PolicySha256.All(char.IsAsciiHexDigit) ||
            new[] { s.Matched, s.Drift, s.Blocked, s.Unknown }.Any(n => n is < 0 or > 1000000))
            throw new InvalidDataException("Invalid fleet journal observation.");
    }

    public static FleetObservation Classify(FleetDeviceStatus state, FleetJournalEntry? latest,
        DateTimeOffset now, int freshnessSeconds)
    {
        ValidateFreshness(freshnessSeconds);
        var threshold = now.AddSeconds(-freshnessSeconds);
        var heartbeat = state.LastHeartbeatAt;
        var contact = state.Revoked ? "revoked" : !heartbeat.HasValue || heartbeat.Value > now ? "unknown" :
            heartbeat.Value >= threshold ? "recent" : "stale";
        var eligible = latest is not null && latest.Receipt.DeviceId == state.DeviceId &&
            latest.Submission.Revision == state.Revision && latest.Submission.PolicySha256 == state.PolicySha256;
        if (eligible) ValidateEntry(latest!);
        var reportTime = eligible ? latest!.Receipt.ReceivedAt : (DateTimeOffset?)null;
        var assessment = !state.Revoked && reportTime.HasValue && reportTime.Value >= threshold &&
            reportTime.Value <= now ? latest!.Submission.Status : "unknown";
        return new(state.DeviceId, state.Revision, contact, assessment, heartbeat, reportTime,
            state.ActiveReports, state.ArchivedReports);
    }

    internal static FleetOverview Summarize(IReadOnlyList<FleetObservation> rows, DateTimeOffset now, int freshness)
        => new(1, now, freshness, rows.Count, rows.Count(r => r.Contact == "recent"),
            rows.Count(r => r.Contact == "stale"), rows.Count(r => r.Contact == "unknown"),
            rows.Count(r => r.Contact == "revoked"), rows.Count(r => r.Assessment == "compliant"),
            rows.Count(r => r.Assessment == "violation"), rows.Count(r => r.Assessment == "incomplete"),
            rows.Count(r => r.Assessment == "invalid"), rows.Count(r => r.Assessment == "unknown"),
            rows.Sum(r => (long)r.ActiveReports), rows.Sum(r => (long)r.ArchivedReports), rows);

    /// <summary>Prometheus text exposition for a node_exporter textfile collector; aggregate gauges only.</summary>
    public static string Metrics(FleetOverview overview)
    {
        var text = new StringBuilder();
        void Line(string value) => text.Append(value).Append('\n');
        void Gauge(string name, string help, long value)
        {
            Line("# HELP " + name + " " + help);
            Line("# TYPE " + name + " gauge");
            Line(name + " " + value.ToString(CultureInfo.InvariantCulture));
        }
        void Label(string metric, string status, long value) =>
            Line(metric + "{status=\"" + status + "\"} " + value.ToString(CultureInfo.InvariantCulture));
        Gauge("winstate_fleet_devices", "Registered devices in snapshot.", overview.Devices);
        Line("# HELP winstate_fleet_contact_devices Device count by heartbeat freshness.");
        Line("# TYPE winstate_fleet_contact_devices gauge");
        Label("winstate_fleet_contact_devices", "recent", overview.Recent);
        Label("winstate_fleet_contact_devices", "stale", overview.Stale);
        Label("winstate_fleet_contact_devices", "unknown", overview.UnknownContact);
        Label("winstate_fleet_contact_devices", "revoked", overview.Revoked);
        Line("# HELP winstate_fleet_assessment_devices Device count by fresh current-revision active observation.");
        Line("# TYPE winstate_fleet_assessment_devices gauge");
        Label("winstate_fleet_assessment_devices", "compliant", overview.Compliant);
        Label("winstate_fleet_assessment_devices", "violation", overview.Violation);
        Label("winstate_fleet_assessment_devices", "incomplete", overview.Incomplete);
        Label("winstate_fleet_assessment_devices", "invalid", overview.Invalid);
        Label("winstate_fleet_assessment_devices", "unknown", overview.UnknownAssessment);
        Gauge("winstate_fleet_active_reports", "Active reports retained.", overview.ActiveReports);
        Gauge("winstate_fleet_archived_reports", "Archived reports retained.", overview.ArchivedReports);
        Gauge("winstate_fleet_freshness_seconds", "Freshness threshold.", overview.FreshnessSeconds);
        Gauge("winstate_fleet_snapshot_timestamp_seconds", "UTC timestamp of snapshot generation.", overview.GeneratedAt.ToUnixTimeSeconds());
        return text.ToString();
    }
}
