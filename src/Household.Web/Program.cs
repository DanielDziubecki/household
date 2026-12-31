using Household.Web.Auth;
using Household.Web.Backups;
using Household.Web.Data;
using Household.Web.Extraction;
using Household.Web.Mail;
using Household.Web.Push;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using OpenTelemetry.Trace;

var migrateOnly = args is ["--migrate"];
try
{
    return await RunAsync(args, migrateOnly);
}
catch (Exception exception) when (exception is not Microsoft.Extensions.Hosting.HostAbortedException)
{
    Console.Error.WriteLine(migrateOnly ? "Household database migration failed." : "Household startup failed.");
    return 1;
}

static async Task<int> RunAsync(string[] args, bool migrateOnly)
{
    var builder = WebApplication.CreateBuilder(migrateOnly ? [] : args);
    if (migrateOnly)
    {
        builder.Logging.ClearProviders();
    }
    if (builder.Configuration["urls"] is null)
    {
        builder.WebHost.UseUrls("http://127.0.0.1:8080");
    }

    // Do not log request data, database parameter values, or exception messages from these boundaries.
    builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.None);
    builder.Logging.AddFilter("Microsoft.EntityFrameworkCore", LogLevel.None);
    builder.Logging.AddFilter("Microsoft.Extensions.Hosting", LogLevel.None);
    builder.Services.AddOpenTelemetry().WithTracing(tracing => tracing
        .AddSource(BackupStatus.TraceSourceName)
        .AddAspNetCoreInstrumentation(options =>
        {
            options.RecordException = false;
            options.EnrichWithHttpResponse = (activity, _) =>
            {
                // Keep the route template, not submitted query keys or values or a request path.
                activity.SetTag("url.query", null);
                activity.SetTag("url.path", null);
            };
        })
        .AddHttpClientInstrumentation(options =>
        {
            options.RecordException = false;
            options.EnrichWithHttpRequestMessage = (activity, request) =>
            {
                if (request.Options.TryGetValue(PushSender.RedactAddress, out var redact) && redact)
                {
                    activity.SetTag("url.full", null);
                    activity.SetTag("url.path", null);
                    activity.SetTag("url.query", null);
                }
                else if (request.Options.TryGetValue(GmailProofClient.TracedUrl, out var url))
                {
                    activity.SetTag("url.full", url);
                }
            };
        }));
    builder.Services.AddHttpContextAccessor();
    builder.Services.AddDbContext<HouseholdDbContext>((services, options) => options.UseNpgsql(
        services.GetRequiredService<IConfiguration>().GetConnectionString("Household")));
    builder.Services.AddScoped<SourceStore>();
    builder.Services.AddScoped<ItemTypeStore>();
    builder.Services.AddSingleton(TimeProvider.System);
    builder.Services.AddScoped<AskUsageStore>();
    builder.Services.AddScoped<Household.Web.Ask.AskService>();
    builder.Services.AddScoped<Household.Web.Ask.OpenRouterAnswerReader>();
    builder.Services.AddScoped<Household.Web.Ask.SavedRowAnswers>();
    builder.Services.AddScoped<Household.Web.Ask.AskEmbeddingClient>();
    builder.Services.AddSingleton<Household.Web.Ask.AskIndexingPause>();
    builder.Services.AddScoped<Household.Web.Ask.AskSearchIndexer>();
    builder.Services.AddHostedService<Household.Web.Ask.AskIndexingWorker>();
    builder.Services.AddScoped<Household.Web.Ask.OpenRouterFileTranscriber>();
    builder.Services.AddHostedService<Household.Web.Ask.FileTextWorker>();
    builder.Services.AddHouseholdAuth();
    builder.Services.AddGmailProof();
    builder.Services.AddRazorPages();
    builder.Services.AddScoped<IEventExtractor, OpenRouterEventExtractor>();
    builder.Services.AddSingleton(PageFetchNetwork.Production);
    builder.Services.AddSingleton(services => new PublicPageFetcher(services.GetRequiredService<PageFetchNetwork>()));
    builder.Services.AddSingleton<LinkNoteJobs>();
    builder.Services.AddHostedService<LinkNoteWorker>();
    builder.Services.AddHttpClient(OpenRouterEventExtractor.ClientName, client => client.Timeout = TimeSpan.FromSeconds(90))
        .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
        .RemoveAllLoggers();

    builder.Services.AddScoped<PushSender>();
    builder.Services.AddScoped<SharedEventAlerts>();
    builder.Services.AddScoped<DayBeforeReminders>();
    builder.Services.AddHostedService<DayBeforeReminderJob>();
    builder.Services.AddHttpClient(PushSender.ClientName)
        .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
        .AddHttpMessageHandler(() => new PushSender.RedactAddressHandler())
        .RemoveAllLoggers();

    builder.Services.AddSingleton<BackupStatus>();
    builder.Services.AddHttpClient(BackupStatus.ClientName)
        .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
        .AddHttpMessageHandler(() => new BackupStatus.TraceWithoutAddressHandler())
        .RemoveAllLoggers();

    var app = builder.Build();
    // Migration needs no Google credentials, but must never assign existing items without a known owner.
    var settingsProblem = (migrateOnly ? null : HouseholdAuth.MissingSettingsMessage(app.Configuration))
        ?? HouseholdAuth.InvalidLegacyOwnerMessage(app.Configuration);
    if (settingsProblem is not null)
    {
        Console.Error.WriteLine(settingsProblem);
        await app.DisposeAsync();
        return 1;
    }
    if (migrateOnly)
    {
        await using (app)
        {
            await MigrateAsync(app.Services);
        }
        return 0;
    }

    if (app.Configuration.GetValue<bool>("Hosting:BehindHttpsProxy"))
    {
        // The Railway edge supplies the scheme; there is no fixed proxy IP. Do not trust forwarded hosts or clients.
        var forwarding = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedProto, ForwardLimit = 1 };
        forwarding.KnownProxies.Clear();
        forwarding.KnownIPNetworks.Clear();
        app.UseForwardedHeaders(forwarding);
        app.UseCookiePolicy(new CookiePolicyOptions { Secure = CookieSecurePolicy.Always });
    }

    app.Use(async (context, next) =>
    {
        context.Response.OnStarting(() =>
        {
            context.Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
            return Task.CompletedTask;
        });
        await next(context);
    });
    app.UseExceptionHandler(new ExceptionHandlerOptions
    {
        SuppressDiagnosticsCallback = _ => true,
        ExceptionHandler = context => context.Response.WriteAsync("Nie udało się wykonać operacji.", context.RequestAborted),
    });
    app.UseAuthentication();
    app.UseAuthorization();
    app.MapStaticAssets().AllowAnonymous();
    app.MapGet("/health", () => Results.Text("OK")).AllowAnonymous();
    app.MapSignOut();
    app.MapGmailProof();
    app.MapPushSubscriptions();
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
    if (app.Configuration.GetValue("Database:MigrateOnStartup", true))
    {
        await MigrateAsync(app.Services);
    }

    using var backupWarmUp = app.Lifetime.ApplicationStarted.Register(() => app.Services.GetRequiredService<BackupStatus>().WarmUp());
    await app.RunAsync();
    return 0;
}

static async Task MigrateAsync(IServiceProvider services)
{
    await using var scope = services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<HouseholdDbContext>().Database.MigrateAsync();
}

public partial class Program;
