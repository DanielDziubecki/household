using System.Globalization;
using Household.Web.Calendar;
using Household.Web.Mail;

namespace Household.Web.Pages;

/// <summary>The proof in the account menu: when and how much, never which mailbox or message.</summary>
public sealed record GmailProofCard(GmailProofStatus? Status, DateTimeOffset Now, string? Outcome)
{
    public bool ConsentRejected => Outcome == GmailProof.ConsentRejected;
    public bool ReadJustFinished => Outcome == GmailProof.ReadFinished;

    public string SinceConsent(DateTimeOffset connectedAt) => (int)(Now - connectedAt).TotalDays switch
    {
        < 1 => "mniej niż dobę temu",
        1 => "1 dzień temu",
        var days => $"{days} dni temu",
    };

    public static string CountLabel(int count) => $"{count} {(count == 1 ? "wiadomość" : "wiadomości")} w tym odczycie";
    public static string Day(DateTimeOffset instant) => HomeCalendar.DayLabel(HomeCalendar.WarsawDay(instant));
    public static int Year(DateTimeOffset instant) => HomeCalendar.WarsawDay(instant).Year;
    public static string Time(DateTimeOffset instant) => HomeCalendar.WarsawTime(instant).ToString("HH:mm", CultureInfo.InvariantCulture);
    public static string Attribute(DateTimeOffset instant) => HomeCalendar.WarsawTime(instant).ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture);
}
