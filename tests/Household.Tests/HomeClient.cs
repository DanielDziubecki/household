using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using Xunit;

namespace Household.Tests;

internal static partial class HomeClient
{
    public static string FixturePath(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    public const string AddPath = "/add";

    /// <summary>Uploads on Dodaj and returns its receipt.</summary>
    public static Task<string> UploadAsync(HttpClient client, byte[] bytes, string name, CancellationToken cancellationToken) =>
        SubmitAsync(client, null, (bytes, name), cancellationToken);

    /// <summary>Submits Dodaj without scripts and returns the page it answers with.</summary>
    public static async Task<string> SubmitAsync(HttpClient client, string? note, (byte[] Bytes, string Name)? upload, CancellationToken cancellationToken)
    {
        var add = await client.GetStringAsync(new Uri(AddPath, UriKind.Relative), cancellationToken);
        using var request = IntakeRequest(add, note, upload, enhanced: false);
        using var response = await client.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(cancellationToken);
    }

    public static string IntakeToken(string html)
    {
        var token = RequestToken().Match(html).Groups[1].Value;
        Assert.NotEmpty(token);
        return token;
    }

    public static HttpRequestMessage IntakeRequest(string add, string? note, (byte[] Bytes, string Name)? upload,
        bool enhanced, string? token = null, bool omitToken = false)
    {
        var form = new MultipartFormDataContent();
        if (!omitToken)
        {
            form.Add(new StringContent(token ?? IntakeToken(add)), "__RequestVerificationToken");
        }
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
        var request = new HttpRequestMessage(HttpMethod.Post, new Uri(AddPath, UriKind.Relative)) { Content = form };
        if (enhanced)
        {
            request.Headers.Add("X-Household-Region", "intake-feedback");
        }
        return request;
    }

    public static Task<string> DocumentsAsync(HttpClient client, CancellationToken cancellationToken, string filters = "") =>
        client.GetStringAsync(new Uri("/items" + filters, UriKind.Relative), cancellationToken);

    /// <summary>Submits one of the item's own type forms from the given Dokumenty page, with its antiforgery token.</summary>
    public static async Task<string> PostTypeFormAsync(HttpClient client, string documents, string handler, Guid sourceId,
        Dictionary<string, string> fields, CancellationToken cancellationToken, bool enhanced = false)
    {
        var form = Assert.Single(TypeForm().Matches(documents), match =>
            match.Value.Contains(sourceId.ToString("D"), StringComparison.Ordinal) && match.Value.Contains($"handler={handler}", StringComparison.Ordinal));
        var token = RequestToken().Match(form.Value).Groups[1].Value;
        Assert.NotEmpty(token);
        using var content = new FormUrlEncodedContent(fields.Append(new("__RequestVerificationToken", token)));
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(WebUtility.HtmlDecode(form.Groups[1].Value), UriKind.Relative)) { Content = content };
        if (enhanced)
        {
            request.Headers.Add("X-Household-Region", "types");
        }
        using var response = await client.SendAsync(request, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync(cancellationToken);
    }

    public static Task MarkPaidAsync(HttpClient client, string row, CancellationToken cancellationToken) =>
        PostPaymentActionAsync(client, row, "id", cancellationToken);

    public static Task UndoPaidAsync(HttpClient client, string row, CancellationToken cancellationToken) =>
        PostPaymentActionAsync(client, row, "paymentId", cancellationToken);

    private static async Task PostPaymentActionAsync(HttpClient client, string row, string idField, CancellationToken cancellationToken)
    {
        var form = Assert.Single(TypeForm().Matches(row));
        var token = RequestToken().Match(form.Value).Groups[1].Value;
        Assert.NotEmpty(token);
        var id = Assert.Single(EditInputs().Matches(form.Value), match => match.Groups[1].Value == idField).Groups[2].Value;
        using var content = new FormUrlEncodedContent([new(idField, id), new("__RequestVerificationToken", token)]);
        using var response = await client.PostAsync(new Uri(WebUtility.HtmlDecode(form.Groups[1].Value), UriKind.Relative), content, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    /// <summary>Submits the rendered edit form with the specified draft changes.</summary>
    public static async Task<HttpResponseMessage> PostCorrectionAsync(HttpClient client, string path, string edit,
        Dictionary<string, string> changes, CancellationToken cancellationToken, string[]? omit = null,
        IEnumerable<KeyValuePair<string, string>>? repeat = null)
    {
        using var request = CorrectionRequest(path, edit, changes, omit, repeat);
        return await client.SendAsync(request, cancellationToken);
    }

    public static HttpRequestMessage CorrectionRequest(string path, string edit, Dictionary<string, string> changes,
        string[]? omit = null, IEnumerable<KeyValuePair<string, string>>? repeat = null)
    {
        edit = Assert.Single(EditForm().Matches(edit)).Value;
        var fields = EditInputs().Matches(edit).ToDictionary(match => match.Groups[1].Value, match => WebUtility.HtmlDecode(match.Groups[2].Value));
        foreach (Match textarea in EditTextareas().Matches(edit))
        {
            fields.Add(textarea.Groups[1].Value, WebUtility.HtmlDecode(textarea.Groups[2].Value));
        }
        if (SelectedType().Match(edit) is { Success: true } selected)
        {
            fields.Add("type", WebUtility.HtmlDecode(selected.Groups[1].Value));
        }
        Assert.NotEmpty(fields["__RequestVerificationToken"]);
        foreach (var (key, value) in changes)
        {
            fields[key] = value;
        }
        return new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative))
        {
            Content = new FormUrlEncodedContent(fields.Where(field => omit?.Contains(field.Key) != true).Concat(repeat ?? [])),
        };
    }

    [GeneratedRegex("<form class=\"edit\".*?</form>", RegexOptions.Singleline)]
    private static partial Regex EditForm();

    [GeneratedRegex("<input[^>]* name=\"([^\"]+)\"[^>]* value=\"([^\"]*)\"")]
    private static partial Regex EditInputs();

    [GeneratedRegex("<textarea[^>]* name=\"([^\"]+)\"[^>]*>(.*?)</textarea>", RegexOptions.Singleline)]
    private static partial Regex EditTextareas();

    [GeneratedRegex("<option value=\"([^\"]*)\" selected(?:=\"selected\")?>")]
    private static partial Regex SelectedType();

    /// <summary>The item whose original the page links to.</summary>
    public static Guid SourceId(string html) => Guid.Parse(SourceLink().Match(html).Groups[1].Value);

    /// <summary>The first item whose details the page links to: a calendar row has no link to the original.</summary>
    public static Guid ItemId(string html) => Guid.Parse(ItemLink().Match(html).Groups[1].Value);

    /// <summary>The receipt's link to the saved event on Kalendarz.</summary>
    public static string EventLink(string receipt) => WebUtility.HtmlDecode(Assert.Single(JumpLink().Matches(receipt)).Groups[1].Value);

    /// <summary>
    /// Removes the hidden notices that home.js clones, so assertions see only what the page shows.
    /// </summary>
    public static string WithoutIntakeTemplate(string html)
    {
        Assert.Single(IntakeTemplate().Matches(html), match => match.Groups[1].Value == "mixed");
        return IntakeTemplate().Replace(html, "");
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex RequestToken();

    [GeneratedRegex("<form[^>]* action=\"([^\"]*handler=[^\"]*)\"[^>]*>.*?</form>", RegexOptions.Singleline)]
    private static partial Regex TypeForm();

    [GeneratedRegex("<template[^>]* id=\"(mixed|oversized|unconfirmed)-intake-problem\"[^>]*>.*?</template>", RegexOptions.Singleline)]
    private static partial Regex IntakeTemplate();

    [GeneratedRegex("href=\"/sources/([0-9a-f-]{36})\"")]
    private static partial Regex SourceLink();

    [GeneratedRegex("<a href=\"([^\"]+)\">Przejdź do wydarzenia</a>")]
    private static partial Regex JumpLink();

    [GeneratedRegex("href=\"/items/([0-9a-f-]{36})\"")]
    private static partial Regex ItemLink();
}
