using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using CargoHub.Api.Monitoring;
using Microsoft.Extensions.Options;

namespace CargoHub.Api.Auditing;

// One request under /api, as one JSON line in access-dd-mm-yyyy.log. Account and role are
// null when the request had no valid API key. The status code shows whether access was
// granted or refused (401/403), as ISO 27001 asks for both.
public sealed record AccessEntry(
    [property: JsonPropertyName("endpoint")] string Endpoint,
    [property: JsonPropertyName("method")] string Method,
    [property: JsonPropertyName("account")] int? Account,
    [property: JsonPropertyName("role")] string? Role,
    [property: JsonPropertyName("status_code")] int StatusCode,
    [property: JsonPropertyName("timestamp")] string Timestamp);

// Settings for the access log (NFR-3), from the "AccessLog" section in appsettings.json.
public sealed class AccessLogOptions
{
    public const string SectionName = "AccessLog";

    // Folder for the access-dd-mm-yyyy.log files. Relative paths start at the app folder
    // (/app in the container, where a volume is mounted on /app/logs).
    [Required]
    public string LogDirectory { get; set; } = "logs";
}

// Writes and reads the access log, access-dd-mm-yyyy.log (see DailyJsonLog): who called
// which endpoint when, for the ISO 27001 audit trail. Lines are only ever appended.
public sealed class AccessLog(
    IOptions<AccessLogOptions> options,
    IHostEnvironment environment,
    ILogger<AccessLog> logger)
    : DailyJsonLog<AccessEntry>(
        Path.GetFullPath(options.Value.LogDirectory, environment.ContentRootPath), Prefix, logger)
{
    private const string Prefix = "access";

    public static string FileName(DateOnly day) => FileName(Prefix, day);

    protected override string TimestampOf(AccessEntry entry) => entry.Timestamp;
}
