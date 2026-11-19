namespace Accounts.Diagnostics;

public sealed class DiagnosticOptions
{
    public const string SectionName = "Diagnostics";

    public bool Enabled { get; set; } = true;

    /// <summary>Fast requests stay on Server-Timing only. Auth and health are always durable.</summary>
    public bool TraceAllRequests { get; set; }

    public int SlowRequestMilliseconds { get; set; } = 1_000;

    public int HangMilliseconds { get; set; } = 15_000;

    public int QueueCapacity { get; set; } = 2_000;

    /// <summary>
    /// Absolute folder outside the published site. When this drive is missing, the
    /// process uses LocalAppData\LTMS-Diagnostics and does not create D:\LTMS-Diagnostics.
    /// </summary>
    public string Directory { get; set; } = DiagnosticLayout.ProductionRoot;

    public long MaxFileBytes { get; set; } = 20L * 1024 * 1024;

    public int RetentionDays { get; set; } = 7;

    /// <summary>Incident and alert files are kept at least this long, even when the byte budget is exceeded.</summary>
    public int IncidentRetentionDays { get; set; } = 90;

    /// <summary>
    /// Total bytes for the whole diagnostic root, shared with the external monitor.
    /// Incident files, alert files, incident-state.json, and its quarantine copies
    /// are not deleted to get back under this budget. They are removed only after
    /// IncidentRetentionDays. The API and the monitor take turns with
    /// .retention.lock so only one cleanup runs. A file written within
    /// ActiveFileGraceSeconds is treated as open by the other process and is kept.
    /// </summary>
    public long MaxDirectoryBytes { get; set; } = 200L * 1024 * 1024;

    /// <summary>How often the background cleaner runs. Writes do not scan the tree.</summary>
    public int RetentionIntervalSeconds { get; set; } = 300;

    /// <summary>Files touched this recently are left for the process that has them open.</summary>
    public int ActiveFileGraceSeconds { get; set; } = 120;

    /// <summary>Shutdown drains the queue for at most this long. Anything still queued is then dropped.</summary>
    public int FlushSeconds { get; set; } = 5;

    /// <summary>HMAC key for subject hashes. Set Diagnostics__SubjectKey in the IIS environment. Do not commit a real key.</summary>
    public string SubjectKey { get; set; } = "";
}
