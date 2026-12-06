using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton<CargoHub.Api.Data.MySqlConnectionFactory>();
builder.Services.AddScoped(typeof(CargoHub.Api.Data.MySqlRepository<>));
builder.Services.AddScoped<CargoHub.Api.Services.WarehousesService>();
builder.Services.AddScoped<CargoHub.Api.Services.LocationsService>();
builder.Services.AddScoped<CargoHub.Api.Services.TransfersService>();
builder.Services.AddScoped<CargoHub.Api.Services.ShipmentsService>();
builder.Services.AddScoped<CargoHub.Api.Services.ItemsService>();
builder.Services.AddScoped<CargoHub.Api.Services.ItemLinesService>();
builder.Services.AddScoped<CargoHub.Api.Services.ItemGroupsService>();
builder.Services.AddScoped<CargoHub.Api.Services.ItemTypesService>();
builder.Services.AddScoped<CargoHub.Api.Services.ClientsService>();
builder.Services.AddScoped<CargoHub.Api.Services.SuppliersService>();
builder.Services.AddScoped<CargoHub.Api.Services.InventoriesService>();
builder.Services.AddScoped<CargoHub.Api.Services.OrdersService>();
builder.Services.AddScoped<CargoHub.Api.Services.AccountsService>();
builder.Services.Configure<CargoHub.Api.Monitoring.UptimeKumaOptions>(
    builder.Configuration.GetSection("UptimeKuma"));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<CargoHub.Api.Monitoring.IUptimeKumaClient, CargoHub.Api.Monitoring.UptimeKumaClient>();
builder.Services.AddScoped<CargoHub.Api.Monitoring.UptimeService>();
builder.Services.AddSingleton<CargoHub.Api.Authentication.ApiUsersService>();

// Settings for blockade detection; the app refuses to start when a value is below 1.
builder
    .Services.AddOptions<CargoHub.Api.Settings.BlockadeDetectionOptions>()
    .Bind(builder.Configuration.GetSection(CargoHub.Api.Settings.BlockadeDetectionOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

// Mail settings; production points to Resend, local runs and CI to Mailpit.
builder
    .Services.AddOptions<CargoHub.Api.Settings.EmailOptions>()
    .Bind(builder.Configuration.GetSection(CargoHub.Api.Settings.EmailOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();
builder.Services.AddSingleton<CargoHub.Api.Services.IEmailService, CargoHub.Api.Services.EmailService>();

// Blockade detection (FR-7): the stored times, the check itself, and the job that runs it.
builder.Services.AddSingleton<CargoHub.Api.Services.IBlockadeSettingsService, CargoHub.Api.Services.BlockadeSettingsService>();
builder.Services.AddScoped<CargoHub.Api.Services.IBlockadeDetectionService, CargoHub.Api.Services.BlockadeDetectionService>();
builder.Services.AddHostedService<CargoHub.Api.Services.BlockadeDetectionWorker>();

// Performance monitoring (NFR-2): request durations in perf-dd-mm-yyyy.log, a mail for slow
// requests, and GET /api/v2/metrics/performance.
builder
    .Services.AddOptions<CargoHub.Api.Monitoring.PerformanceOptions>()
    .Bind(builder.Configuration.GetSection(CargoHub.Api.Monitoring.PerformanceOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();
builder.Services.AddSingleton<CargoHub.Api.Monitoring.PerformanceLog>();
builder.Services.AddHostedService(services => services.GetRequiredService<CargoHub.Api.Monitoring.PerformanceLog>());
builder.Services.AddSingleton<CargoHub.Api.Monitoring.SlowRequestNotifier>();
// Rate limiting (NFR-4): a limit per endpoint per API key, counted in MySQL so api-a and
// api-b share it. The app refuses to start when a limit in the configuration is invalid.
builder
    .Services.AddOptions<CargoHub.Api.RateLimiting.RateLimitOptions>()
    .Bind(builder.Configuration.GetSection(CargoHub.Api.RateLimiting.RateLimitOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();
builder.Services.AddSingleton<CargoHub.Api.RateLimiting.RateLimitService>();
builder.Services.AddHostedService<CargoHub.Api.RateLimiting.RateLimitCleanupWorker>();

// Access audits (NFR-3): who called which endpoint when, in access-dd-mm-yyyy.log, and
// GET /api/v2/access/audits.
builder
    .Services.AddOptions<CargoHub.Api.Auditing.AccessLogOptions>()
    .Bind(builder.Configuration.GetSection(CargoHub.Api.Auditing.AccessLogOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();
builder.Services.AddSingleton<CargoHub.Api.Auditing.AccessLog>();
builder.Services.AddHostedService(services => services.GetRequiredService<CargoHub.Api.Auditing.AccessLog>());
builder.Services.AddScoped<CargoHub.Api.Auditing.AccessAuditService>();
builder
    .Services.AddHealthChecks()
    .AddCheck<CargoHub.Api.Data.MySqlHealthCheck>("mysql", timeout: TimeSpan.FromSeconds(4));

// Add services to the container.

builder.Services.AddControllers();
builder.Services.AddProblemDetails(options =>
    options.CustomizeProblemDetails = CargoHub.Api.Errors.ApiProblemDetails.Customize
);

// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi(
    "v2",
    options =>
    {
        options.AddDocumentTransformer<CargoHub.Api.Authentication.ApiKeyDocumentTransformer>();
        options.AddSchemaTransformer<CargoHub.Api.OpenApi.ServerSetFieldsSchemaTransformer>();
    }
);

var app = builder.Build();

// First, so it also measures requests that end in an error.
app.UseMiddleware<CargoHub.Api.Monitoring.PerformanceMiddleware>();

// Return JSON errors for unhandled exceptions and otherwise empty error responses.
app.UseExceptionHandler(errorApp =>
    errorApp.Run(context =>
        CargoHub.Api.Errors.ApiProblemDetails.WriteAsync(
            context,
            StatusCodes.Status500InternalServerError
        )
    )
);
app.UseStatusCodePages(context =>
    CargoHub.Api.Errors.ApiProblemDetails.WriteAsync(
        context.HttpContext,
        context.HttpContext.Response.StatusCode
    )
);
app.UseRouting();

// Endpoint overview: /openapi/v2.json for tools, /api/v2/docs for people.
// Neither is a controller, so ApiKeyMiddleware lets them through without an API key;
// calling an endpoint still needs one.
app.MapOpenApi();
app.MapScalarApiReference(
    "/api/v2/docs",
    options =>
    {
        options
            .WithTitle("CargoHub API")
            .AddDocument("v2")
            .AddPreferredSecuritySchemes(CargoHub.Api.Authentication.ApiKeyMiddleware.HeaderName);
        options.HideModels = true;
    }
);

app.UseHttpsRedirection();

// Just before the API key check, so refused requests (401/403) are logged as well.
app.UseMiddleware<CargoHub.Api.Auditing.AccessLogMiddleware>();
app.UseMiddleware<CargoHub.Api.Authentication.ApiKeyMiddleware>();

// After the API key check, so only valid keys get a counter.
app.UseMiddleware<CargoHub.Api.RateLimiting.RateLimitMiddleware>();

app.UseAuthorization();

app.MapControllers();

// For uptime monitors and the Docker healthcheck: 200 "Healthy", or 503 "Unhealthy" when
// MySQL is down. Not a controller, so ApiKeyMiddleware lets it through without an API key.
app.MapHealthChecks("/api/v2/health");

// A deliberately slow endpoint to try out the slow-request mail: GET /dev/slow?ms=500.
// Only when Performance:TestEndpointEnabled is true (appsettings.Development.json).
if (app.Configuration.GetValue<bool>("Performance:TestEndpointEnabled"))
{
    app.MapGet("/dev/slow", async (int? ms, CancellationToken cancellationToken) =>
    {
        var delay = Math.Clamp(ms ?? 500, 0, 10_000);
        await Task.Delay(delay, cancellationToken);
        return Results.Ok(new { sleptMs = delay });
    }).ExcludeFromDescription();
}

app.Run();

// Expose the API entry point to WebApplicationFactory in integration tests.
public partial class Program { }