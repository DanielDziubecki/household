using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Images;

namespace Household.Tests;

internal static class RailwayImages
{
    // Most classes start a fixture per test, so build this read-only image once per test process.
    // The Testcontainers resource reaper removes it when the process ends.
    private static readonly Lazy<Task<string>> PostgresImage = new(async () =>
    {
        var image = Build("postgres");
        await image.CreateAsync(CancellationToken.None);
        return image.FullName;
    });

    public static Task<string> PostgresAsync() => PostgresImage.Value;

    public static IFutureDockerImage BackupWorker() => Build("backup");

    private static IFutureDockerImage Build(string service) => new ImageFromDockerfileBuilder()
        .WithDockerfileDirectory(Path.Combine(RepositoryRoot(), ".railway", service))
        .Build();

    public static string RepositoryRoot()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Household.slnx")))
        {
            root = root.Parent;
        }
        return root?.FullName ?? throw new DirectoryNotFoundException("Run the database tests from a Household checkout.");
    }
}
