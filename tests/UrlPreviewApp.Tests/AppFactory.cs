using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace UrlPreviewApp.Tests;

/// <summary>
/// Test host for endpoint tests. It runs in the "Testing" environment rather than the factory's default
/// "Development", so appsettings.Development.json is not loaded and tests do not send logs to Seq.
/// </summary>
public sealed class AppFactory : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.UseEnvironment("Testing");
}
