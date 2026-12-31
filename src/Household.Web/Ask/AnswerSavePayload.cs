using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace Household.Web.Ask;

internal sealed record AnswerCitationKey(Guid SourceId, EvidenceField Field, bool CurrentFields);

internal sealed record AnswerSavePayload(string Account, DateTimeOffset Expires, string Question, string Answer, AnswerCitationKey[] Citations)
{
    private const string Purpose = "Household.Ask.SaveAnswer.v1";

    internal static string? Protect(AskResult result, string? account, DateTimeOffset now, IDataProtectionProvider protection)
    {
        if (result.Outcome != AskOutcome.Answered || string.IsNullOrWhiteSpace(result.Answer) || result.Citations.Count == 0 || account is null)
        {
            return null;
        }
        var payload = new AnswerSavePayload(account, now.AddMinutes(10), result.Question, result.Answer,
            [.. result.Citations.Select(citation => new AnswerCitationKey(citation.SourceId, citation.Field, citation.CurrentFields))]);
        return protection.CreateProtector(Purpose).Protect(JsonSerializer.Serialize(payload));
    }

    internal static AnswerSavePayload? Read(string? submitted, string? account, IDataProtectionProvider protection)
    {
        if (string.IsNullOrEmpty(submitted) || account is null)
        {
            return null;
        }
        try
        {
            var json = protection.CreateProtector(Purpose).Unprotect(submitted);
            return JsonSerializer.Deserialize<AnswerSavePayload>(json) is { Question.Length: > 0, Answer.Length: > 0, Citations.Length: > 0 } payload
                && payload.Account == account ? payload : null;
        }
        catch (Exception exception) when (exception is CryptographicException or JsonException or FormatException)
        {
            return null;
        }
    }
}
