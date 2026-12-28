using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using Xunit;

namespace Household.Tests;

internal static partial class HomeClient
{
    public static string FixturePath(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    public static Task<string> UploadAsync(HttpClient client, byte[] bytes, string name, CancellationToken cancellationToken) =>
        SubmitAsync(client, null, (bytes, name), cancellationToken);

    public static async Task<string> SubmitAsync(HttpClient client, string? note, (byte[] Bytes, string Name)? upload, CancellationToken cancellationToken)
    {
        var home = await client.GetStringAsync(new Uri("/", UriKind.Relative), cancellationToken);
        var token = RequestToken().Match(home).Groups[1].Value;
        Assert.NotEmpty(token);
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(token), "__RequestVerificationToken");
        if (note is not null)
        {
            form.Add(new StringContent(note), "note");
        }
        if (upload is { } document)
        {
            var file = new ByteArrayContent(document.Bytes);
            file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            form.Add(file, "file", document.Name);
        }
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
