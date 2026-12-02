using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace CargoHub.Api.Monitoring;

// One measured request, as one JSON line in perf-dd-mm-yyyy.log.
public sealed record PerformanceEntry(
    [property: JsonPropertyName("endpoint")] string Endpoint,
    [property: JsonPropertyName("duration_ms")] long DurationMs,
    [property: JsonPropertyName("timestamp")] string Timestamp,
    [property: JsonPropertyName("status_code")] int StatusCode);

// Writes and reads the performance log, perf-dd-mm-yyyy.log (see DailyJsonLog).
public sealed class PerformanceLog(
    IOptions<PerformanceOptions> options,
    IHostEnvironment environment,
    ILogger<PerformanceLog> logger)
    : DailyJsonLog<PerformanceEntry>(
        Path.GetFullPath(options.Value.LogDirectory, environment.ContentRootPath), Prefix, logger)
{
    private const string Prefix = "perf";

    public static string FileName(DateOnly day) => FileName(Prefix, day);

    protected override string TimestampOf(PerformanceEntry entry) => entry.Timestamp;
}
