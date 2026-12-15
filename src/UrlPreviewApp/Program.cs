using System.Net;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;
using Serilog;
using Serilog.Events;
using UrlPreviewApp.Client.Models;
using UrlPreviewApp.Client.Services;
using UrlPreviewApp.Components;
using UrlPreviewApp.Endpoints;
using UrlPreviewApp.Services;

// Legacy code pages (windows-1252, …) for pages that are not UTF-8.
Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

var builder = WebApplication.CreateBuilder(args);

// Serilog replaces the default logging providers. Sinks and levels come from the "Serilog" section of
// appsettings*.json (Console everywhere, Seq in Development), so a production sink can be added through
// configuration (e.g. environment variables) without code changes.
builder.Services.AddSerilog((services, logger) => logger
    .ReadFrom.Configuration(builder.Configuration)
    .ReadFrom.Services(services));

builder.Services.AddRazorComponents()
    .AddInteractiveWebAssemblyComponents();

builder.Services.Configure<PreviewOptions>(builder.Configuration.GetSection(PreviewOptions.SectionName));

builder.Services
    .AddHttpClient(MetadataService.HttpClientName, (services, client) =>
    {
        var options = services.GetRequiredService<IOptions<PreviewOptions>>().Value;
        client.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds + 5);
        client.DefaultRequestHeaders.UserAgent.ParseAdd(options.UserAgent);
        client.DefaultRequestHeaders.Accept.ParseAdd("text/html,application/xhtml+xml;q=0.9,*/*;q=0.8");
    })
    .ConfigurePrimaryHttpMessageHandler(services =>
    {
        var options = services.GetRequiredService<IOptions<PreviewOptions>>().Value;
        return new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 5,
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            ConnectCallback = options.AllowPrivateNetworks ? null : NetworkGuard.ConnectAsync,
        };
    });

builder.Services.AddScoped<MetadataService>();
builder.Services.AddScoped<IPageMetadataProvider>(services => services.GetRequiredService<MetadataService>());
builder.Services.AddUrlPreviewBrowserServices();

// Liveness probe for the hosting platform (DigitalOcean App Platform health check).
builder.Services.AddHealthChecks();

builder.Services.ConfigureHttpJsonOptions(json => json.SerializerOptions.TypeInfoResolverChain.Insert(0, AppJsonContext.Default));

builder.Services.AddRateLimiter(limiter =>
{
    limiter.AddPolicy(MetadataEndpoint.RateLimitPolicy, context =>
    {
        var permits = context.RequestServices.GetRequiredService<IOptions<PreviewOptions>>().Value.RequestsPerMinute;
        return RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = TimeSpan.FromMinutes(1) });
    });
    limiter.OnRejected = async (rejected, cancellationToken) =>
    {
        rejected.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        await rejected.HttpContext.Response.WriteAsJsonAsync(
            new ApiError("Too many requests. Please wait a minute and try again."),
            AppJsonContext.Default.ApiError,
            cancellationToken: cancellationToken);
    };
});

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseWebAssemblyDebugging();
}
else
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}
// One summary event per request (method, path, status, elapsed time).
app.UseSerilogRequestLogging(options => options.GetLevel = GetRequestLogLevel);
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();

app.UseRateLimiter();
app.UseAntiforgery();

app.MapStaticAssets();
app.MapHealthEndpoint();
app.MapMetadataEndpoint();
app.MapRazorComponents<App>()
    .AddInteractiveWebAssemblyRenderMode()
    .AddAdditionalAssemblies(typeof(UrlPreviewApp.Client._Imports).Assembly);

app.Run();

// Health probes and static files (WASM framework, CSS, JS, images: any path with an extension) are logged
// at Verbose, below the configured minimum level, so they do not flood the logs. Failures stay visible.
static LogEventLevel GetRequestLogLevel(HttpContext context, double elapsedMs, Exception? exception)
{
    if (exception is not null || context.Response.StatusCode >= StatusCodes.Status500InternalServerError)
    {
        return LogEventLevel.Error;
    }

    var path = context.Request.Path;
    return path.StartsWithSegments(HealthEndpoint.Path) || Path.HasExtension(path.Value)
        ? LogEventLevel.Verbose
        : LogEventLevel.Information;
}

/// <summary>Entry point, exposed for integration tests.</summary>
public partial class Program;
