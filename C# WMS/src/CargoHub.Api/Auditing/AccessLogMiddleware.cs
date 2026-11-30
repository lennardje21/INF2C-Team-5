using CargoHub.Api.Authentication;

namespace CargoHub.Api.Auditing;

// Logs every request under /api to the access log, also the ones that are refused (401,
// 403) or fail. Registered just before ApiKeyMiddleware, which puts the calling account in
// context.Items; that is read after the request, so refused requests are logged too.
public sealed class AccessLogMiddleware(RequestDelegate next, AccessLog log, TimeProvider time)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments("/api"))
        {
            await next(context);
            return;
        }

        // Read before the request, so nothing further down the pipeline can change it.
        var endpoint = context.Request.Path.Value ?? "/";
        var timestamp = time.GetUtcNow().UtcDateTime.ToString(AccessLog.TimestampFormat);
        try
        {
            await next(context);
        }
        finally
        {
            // Null when the API key was missing or unknown.
            var user = context.Items[typeof(ApiUser)] as ApiUser;
            log.Add(new AccessEntry(endpoint, user?.AccountId, user?.Role, timestamp));
        }
    }
}
