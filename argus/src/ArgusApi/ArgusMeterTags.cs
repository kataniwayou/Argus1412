namespace ArgusApi;

/// <summary>
/// Meter-level tags for ArgusMeter (argus_api).
/// These tags are attached to argus_heartbeat and argus_exception metrics only.
/// Used for alert configuration in Argus NOC.
/// </summary>
public class ArgusMeterTags
{
    /// <summary>
    /// When true, alerts triggered by this service are sent to NOC.
    /// </summary>
    public bool SendToNoc { get; set; } = false;

    /// <summary>
    /// Metadata payload included in alert annotations.
    /// Example: "team-alpha-oncall"
    /// </summary>
    public string Payload { get; set; } = "default_payload";

    /// <summary>
    /// Duration to suppress duplicate alerts.
    /// Examples: "5m", "15m", "1h".
    /// </summary>
    public string SuppressWindow { get; set; } = "1m";

    /// <summary>
    /// Converts the tags to a dictionary for meter creation.
    /// </summary>
    public Dictionary<string, object> ToDictionary()
    {
        return new Dictionary<string, object>
        {
            ["send_to_noc"] = SendToNoc.ToString().ToLower(),
            ["payload"] = Payload,
            ["suppress_window"] = SuppressWindow
        };
    }
}

