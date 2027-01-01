using Household.Web.Ask;
using Household.Web.Calendar;
using Household.Web.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Household.Web.Pages;

public sealed class AskModel(HouseholdDbContext database, SourceStore sources, AskUsageStore askUsage, TimeProvider clock) : PageModel
{
    public AskResult Card { get; private set; } = new();
    /// <summary>The outcome of a save sent without scripts, which shows the whole page.</summary>
    public AskKeep? Kept { get; private set; }

    private DateOnly Today => HomeCalendar.WarsawDay(clock.GetUtcNow());

    public async Task OnGetAsync(CancellationToken cancellationToken) => Card = await WithFileStatusAsync(new(), Today, cancellationToken);

    public async Task<IActionResult> OnPostAskAsync([FromForm] string? question, [FromServices] AskService ask,
        [FromServices] IDataProtectionProvider protection, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        var result = await ask.AnswerAsync(question, cancellationToken);
        result = await WithFileStatusAsync(result, Today, cancellationToken);
        Card = result with { SavePayload = AnswerSavePayload.Protect(result, database.AccountKey, clock.GetUtcNow(), protection) };
        return Request.Headers[IndexModel.RegionHeader] == "ask" ? Partial("_Ask", Card) : Page();
    }

    private async Task<AskResult> WithFileStatusAsync(AskResult result, DateOnly today, CancellationToken cancellationToken)
    {
        var paused = await database.AskFileTexts.AnyAsync(file => file.Outcome == FileTextOutcome.Deferred && file.DeferredDay == today, cancellationToken)
            && await askUsage.TranscriptionsAtLimitAsync(today, cancellationToken);
        return result with
        {
            FileReadingPaused = paused,
            QuestionsAtLimit = result.Outcome == AskOutcome.Limit || (paused && await askUsage.QuestionsAtLimitAsync(today, cancellationToken)),
        };
    }

    public async Task<IActionResult> OnPostSaveAnswerAsync([FromForm] string? payload, [FromServices] IDataProtectionProvider protection,
        CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        var result = AnswerSavePayload.Read(payload, database.AccountKey, protection);
        var now = clock.GetUtcNow();
        var keep = result switch
        {
            null => new AskKeep(Problem: "Tej odpowiedzi nie można zapisać. Zapytaj jeszcze raz."),
            _ when result.Expires <= now => new AskKeep(Problem: "Odpowiedź można zapisać przez 10 minut. Zapytaj jeszcze raz i zapisz nową."),
            _ => await sources.SaveAnswerAsync(result.Question, result.Answer, result.Citations, now, cancellationToken) is { } id
                ? new AskKeep(SavedId: id)
                : new AskKeep(Problem: "Nie wszystkie źródła tej odpowiedzi są nadal dostępne. Zapytaj jeszcze raz."),
        };
        if (Request.Headers[IndexModel.RegionHeader] == "ask-keep")
        {
            return Partial("_AskKeep", keep);
        }
        Kept = keep;
        Card = await WithFileStatusAsync(new(), Today, cancellationToken);
        return Page();
    }
}
