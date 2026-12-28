using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using Xunit;

namespace Household.Tests;

internal static partial class HomeClient
{
    public static string FixturePath(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    public static async Task<string> UploadAsync(HttpClient client, byte[] bytes, string name, CancellationToken cancellationToken)
    {
        var home = await client.GetStringAsync(new Uri("/", UriKind.Relative), cancellationToken);
        var token = RequestToken().Match(home).Groups[1].Value;
        Assert.NotEmpty(token);
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(token), "__RequestVerificationToken");
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "file", name);
        using var response = await client.PostAsync(new Uri("/", UriKind.Relative), form, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(cancellationToken);
    }

    public static Guid SourceId(string html) => Guid.Parse(SourceLink().Match(html).Groups[1].Value);

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex RequestToken();

    [GeneratedRegex("href=\"/sources/([0-9a-f-]{36})\"")]
    private static partial Regex SourceLink();
}
