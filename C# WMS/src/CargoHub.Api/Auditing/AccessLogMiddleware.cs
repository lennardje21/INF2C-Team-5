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
        var method = context.Request.Method;
        var timestamp = time.GetUtcNow().UtcDateTime.ToString(AccessLog.TimestampFormat);
        var failed = false;
        try
        {
            await next(context);
        }
        catch
        {
            // The exception handler further up turns this into a 500 after this point, so
            // the response does not show it yet.
            failed = true;
            throw;
        }
        finally
        {
            // Null when the API key was missing or unknown.
            var user = context.Items[typeof(ApiUser)] as ApiUser;
            var statusCode = failed ? StatusCodes.Status500InternalServerError : context.Response.StatusCode;
            log.Add(new AccessEntry(endpoint, method, user?.AccountId, user?.Role, statusCode, timestamp));
        }
    }
}
