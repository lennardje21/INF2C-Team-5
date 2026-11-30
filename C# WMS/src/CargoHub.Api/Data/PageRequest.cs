namespace CargoHub.Api.Data;

public enum SortDirection
{
    Asc,
    Desc
}

/// <summary>
/// A From or To value: a point in time, or a whole UTC day when the caller gave a date without a time.
/// </summary>
public readonly record struct PageDate(DateTime Utc, bool WholeDay)
{
    // The database keeps microseconds; DateTime has 100-nanosecond ticks.
    private static readonly TimeSpan Microsecond = TimeSpan.FromTicks(TimeSpan.TicksPerMicrosecond);

    public static PageDate Day(DateOnly day) =>
        new(day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), true);

    public static PageDate At(DateTime utc) =>
        new(DateTime.SpecifyKind(utc, DateTimeKind.Utc), false);

    public static implicit operator PageDate(DateOnly day) => Day(day);

    // Start of the day, or the instant itself.
    public DateTime Start => Utc;

    // The first moment after this value counts: the start of the next day for a whole day, one
    // microsecond later for an instant (so the instant itself still counts). Null when the
    // calendar ends before that.
    public DateTime? End
    {
        get
        {
            var limit = WholeDay ? TimeSpan.FromDays(1) : Microsecond;
            var start = WholeDay ? Utc : Utc.AddTicks(-Utc.Ticks % TimeSpan.TicksPerMicrosecond);
            return DateTime.MaxValue - start < limit ? null : start + limit;
        }
    }
}

/// <summary>
/// Which page of a list to return. Page starts at 1; From and To filter on updated_at, both
/// inclusive, and a To without a time counts the whole day.
/// </summary>
public sealed record PageRequest(
    int Page = PageRequest.DefaultPage,
    int Size = PageRequest.DefaultSize,
    PageDate? From = null,
    PageDate? To = null,
    SortDirection Sort = SortDirection.Desc)
{
    public const int DefaultPage = 1;
    public const int DefaultSize = 50;
    public const int MaxSize = 100;

    // Rows from here on match.
    public DateTime? FromInclusive => From?.Start;

    // Rows from here on no longer match; null when there is no upper bound.
    public DateTime? ToExclusive => To?.End;

    public long Offset => (long)(Page - 1) * Size;

    /// <summary>Throws when the request is outside what the repository can serve.</summary>
    public void EnsureValid()
    {
        if (Page < 1)
            throw new ArgumentOutOfRangeException(nameof(Page), Page, "Page starts at 1.");
        if (Size is < 1 or > MaxSize)
            throw new ArgumentOutOfRangeException(nameof(Size), Size, $"Size must be between 1 and {MaxSize}.");
        if (FromInclusive >= ToExclusive)
            throw new ArgumentException("From must not be after To.", nameof(From));
    }

    /// <summary>
    /// Applies the same filter, sort and page to a list that is already in memory. Rows with the
    /// same updated_at are ordered by key, in the same direction, as the repository does.
    /// </summary>
    public PagedResult<T> Apply<T>(IEnumerable<T> source, Func<T, DateTime> updatedAt, Func<T, int> key)
    {
        EnsureValid();
        var rows = source.Where(row =>
            (FromInclusive is not { } from || updatedAt(row) >= from) &&
            (ToExclusive is not { } to || updatedAt(row) < to));
        var ordered = Sort == SortDirection.Asc
            ? rows.OrderBy(updatedAt).ThenBy(key) : rows.OrderByDescending(updatedAt).ThenByDescending(key);
        var all = ordered.ToList();
        return new PagedResult<T>(all.Skip((int)Math.Min(Offset, all.Count)).Take(Size).ToList(),
            Page, Size, all.Count);
    }
}

/// <summary>One page of a list plus the numbers a client needs to ask for the next one.</summary>
public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int Size, int Total)
{
    public int TotalPages => (int)Math.Ceiling(Total / (double)Size);

    /// <summary>Same paging numbers with other items, e.g. after loading child rows.</summary>
    public PagedResult<TOut> Map<TOut>(Func<IReadOnlyList<T>, IReadOnlyList<TOut>> map) =>
        new(map(Items), Page, Size, Total);
}
