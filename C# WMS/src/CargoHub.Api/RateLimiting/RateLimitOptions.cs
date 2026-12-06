using System.ComponentModel.DataAnnotations;

namespace CargoHub.Api.RateLimiting;

// Settings for rate limiting (NFR-4), from the "RateLimiting" section in appsettings.json.
// Override them with environment variables such as RateLimiting__Default__Limit or
// RateLimiting__Endpoints__orders__Limit.
public sealed class RateLimitOptions : IValidatableObject
{
    public const string SectionName = "RateLimiting";

    // One day; a longer window would keep rows around for too long.
    public const int MaxWindowSeconds = 86_400;

    // Turns rate limiting off, for example in tests that send many requests with one key.
    public bool Enabled { get; set; } = true;

    // The limit for an endpoint that is not listed under Endpoints.
    public RateLimitRule Default { get; set; } = new();

    // The limit per endpoint: the first path segment after /api/v2, such as "orders".
    public Dictionary<string, RateLimitRule> Endpoints { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    // Rows of windows that ended longer ago than this are deleted by RateLimitCleanupWorker.
    public int CleanupAfterHours { get; set; } = 24;

    public RateLimitRule For(string endpoint) =>
        Endpoints.TryGetValue(endpoint, out var rule) ? rule : Default;

    // Validates the nested rules too; ValidateDataAnnotations only looks at this class.
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        var rules = Endpoints.Select(entry => ($"{nameof(Endpoints)}:{entry.Key}", entry.Value))
            .Prepend((nameof(Default), Default));
        foreach (var (name, rule) in rules)
        {
            if (rule is null)
            {
                yield return new ValidationResult($"{SectionName}:{name} is missing.");
                continue;
            }
            if (rule.Limit < 1)
                yield return new ValidationResult($"{SectionName}:{name}:Limit must be at least 1.");
            if (rule.WindowSeconds is < 1 or > MaxWindowSeconds)
                yield return new ValidationResult(
                    $"{SectionName}:{name}:WindowSeconds must be from 1 to {MaxWindowSeconds}.");
        }

        // The cleanup must never delete a window that is still running.
        var longestWindow = Endpoints.Values.Append(Default).Max(rule => rule?.WindowSeconds ?? 0);
        if (CleanupAfterHours < 1 || CleanupAfterHours * 3600L <= longestWindow)
            yield return new ValidationResult(
                $"{SectionName}:{nameof(CleanupAfterHours)} must be longer than the longest window.");
    }
}

// At most Limit requests per WindowSeconds, per API key.
public sealed class RateLimitRule
{
    public int Limit { get; set; } = 100;

    public int WindowSeconds { get; set; } = 60;
}
