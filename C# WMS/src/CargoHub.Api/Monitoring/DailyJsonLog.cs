using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace CargoHub.Api.Monitoring;

// Writes and reads a log with one JSON line per entry, in one file per day:
// {prefix}-dd-mm-yyyy.log. Used by the performance log (NFR-2) and the access log (NFR-3).
//
// Requests only put their entry in a queue; this background service writes the queue to
// disk, so a request never waits for the disk and lines never interleave within one
// container. Each container writes to its own subfolder (named after its host name), so
// api-a and api-b never write to the same file. Reading combines all subfolders.
// Files are only appended to, never changed or deleted: there is no fixed retention period.
public abstract class DailyJsonLog<TEntry>(string directory, string prefix, ILogger logger)
    : BackgroundService where TEntry : class
{
    public const string TimestampFormat = "yyyy-MM-ddTHH:mm:ss";

    private readonly Channel<TEntry> queue = Channel.CreateUnbounded<TEntry>(new UnboundedChannelOptions());

    // ExecuteAsync and StopAsync can both write; one line at a time keeps lines whole.
    private readonly SemaphoreSlim writeLock = new(1, 1);

    // Absolute folder that holds one subfolder per container.
    public string Directory { get; } = directory;

    private string OwnDirectory => Path.Combine(Directory, Environment.MachineName);

    protected static string FileName(string prefix, DateOnly day) =>
        $"{prefix}-{day.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture)}.log";

    // The timestamp of an entry, in TimestampFormat; decides the file it goes to.
    protected abstract string TimestampOf(TEntry entry);

    public void Add(TEntry entry) => queue.Writer.TryWrite(entry);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Keep writing what is still queued when the app stops.
        await foreach (var entry in queue.Reader.ReadAllAsync(CancellationToken.None))
            await WriteAsync(entry);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        queue.Writer.TryComplete();
        await base.StopAsync(cancellationToken);

        // When the app stops right after starting, ExecuteAsync may never have run;
        // write what is left so no entry is lost.
        while (queue.Reader.TryRead(out var entry))
            await WriteAsync(entry);
    }

    private async Task WriteAsync(TEntry entry)
    {
        await writeLock.WaitAsync();
        try
        {
            System.IO.Directory.CreateDirectory(OwnDirectory);
            var day = DateOnly.FromDateTime(
                DateTime.ParseExact(TimestampOf(entry), TimestampFormat, CultureInfo.InvariantCulture));
            var line = JsonSerializer.Serialize(entry) + "\n";

            await using var file = new FileStream(Path.Combine(OwnDirectory, FileName(prefix, day)),
                FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            await file.WriteAsync(Encoding.UTF8.GetBytes(line), CancellationToken.None);
        }
        catch (Exception exception)
        {
            // A full or read-only disk must not stop the API.
            logger.LogError(exception, "Could not write the {Prefix} log.", prefix);
        }
        finally
        {
            writeLock.Release();
        }
    }

    // All entries from `from` up to and including `to`, from every container, oldest first.
    public async Task<List<TEntry>> ReadAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var entries = new List<TEntry>();
        if (!System.IO.Directory.Exists(Directory))
            return entries;

        var folders = System.IO.Directory.GetDirectories(Directory);
        for (var day = from; day <= to; day = day.AddDays(1))
        {
            foreach (var folder in folders)
            {
                var path = Path.Combine(folder, FileName(prefix, day));
                if (!File.Exists(path))
                    continue;

                await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(file);
                while (await reader.ReadLineAsync(cancellationToken) is { } line)
                {
                    var entry = Parse(line);
                    if (entry is not null)
                        entries.Add(entry);
                }
            }
        }

        // The fixed timestamp format sorts correctly as text.
        entries.Sort((a, b) => string.CompareOrdinal(TimestampOf(a), TimestampOf(b)));
        return entries;
    }

    // Skips empty, half-written or otherwise broken lines instead of failing the report.
    private static TEntry? Parse(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return null;
        try
        {
            return JsonSerializer.Deserialize<TEntry>(line);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
