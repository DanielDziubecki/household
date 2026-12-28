using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Household.Tests;

internal sealed class IntakeHost(string connectionString, Action<IServiceCollection>? replaceServices = null, IReadOnlyDictionary<string, string?>? settings = null) : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Household.slnx")))
        {
            root = root.Parent;
        }
        if (root is null)
        {
            throw new DirectoryNotFoundException("Run the intake host from a Household checkout.");
        }
        builder.UseContentRoot(Path.Combine(root.FullName, "src", "Household.Web"));
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Household"] = connectionString,
                ["OpenRouter:ApiKey"] = "",
            });
            if (settings is not null)
            {
                configuration.AddInMemoryCollection(settings);
            }
        });
        if (replaceServices is not null)
        {
            builder.ConfigureTestServices(replaceServices);
        }
    }
}
