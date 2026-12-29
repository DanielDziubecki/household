using Household.Web.Auth;
using Household.Web.Data;
using Household.Web.Extraction;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using OpenTelemetry.Trace;

var builder = WebApplication.CreateBuilder(args);
if (builder.Configuration["urls"] is null)
{
    builder.WebHost.UseUrls("http://127.0.0.1:8080");
}

// Do not log request data, database parameter values, or exception messages from these boundaries.
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.None);
builder.Logging.AddFilter("Microsoft.EntityFrameworkCore", LogLevel.None);
builder.Services.AddOpenTelemetry().WithTracing(tracing => tracing.AddAspNetCoreInstrumentation().AddHttpClientInstrumentation());
builder.Services.AddDbContext<HouseholdDbContext>((services, options) => options.UseNpgsql(
    services.GetRequiredService<IConfiguration>().GetConnectionString("Household")));
builder.Services.AddScoped<SourceStore>();
builder.Services.AddScoped<ItemTypeStore>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHouseholdAuth();
builder.Services.AddRazorPages();
builder.Services.AddScoped<IEventExtractor, OpenRouterEventExtractor>();
builder.Services.AddHttpClient(OpenRouterEventExtractor.ClientName, client => client.Timeout = TimeSpan.FromSeconds(90))
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
    .RemoveAllLoggers();

var app = builder.Build();
HouseholdAuth.RequireSettings(app.Configuration);
app.UseExceptionHandler(new ExceptionHandlerOptions
{
    SuppressDiagnosticsCallback = _ => true,
    ExceptionHandler = context => context.Response.WriteAsync("Nie udało się wykonać operacji.", context.RequestAborted),
});
app.UseAuthentication();
app.UseAuthorization();
app.MapStaticAssets().AllowAnonymous();
app.MapGet("/health", () => Results.Ok()).AllowAnonymous();
app.MapSignOut();
app.MapRazorPages();
app.MapGet("/sources/{id:guid}", async (Guid id, SourceStore store, HttpContext context, CancellationToken cancellationToken) =>
{
    var source = await store.FindAsync(id, cancellationToken);
    if (source is null)
    {
        return Results.NotFound();
    }

    context.Response.Headers.XContentTypeOptions = "nosniff";
    if (source.Bytes is not { } bytes)
    {
        return Results.Text(source.Note);
    }

    var inline = source.MediaType is "application/pdf" or "image/png" or "image/jpeg" or "image/webp";
    return Results.File(bytes, source.MediaType, inline ? null : "source", enableRangeProcessing: true);
});
await using (var scope = app.Services.CreateAsyncScope())
{
    await scope.ServiceProvider.GetRequiredService<HouseholdDbContext>().Database.MigrateAsync();
}

await app.RunAsync();

public partial class Program;
