using Household.Web.Auth;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Household.Web.Pages;

[AllowAnonymous]
public sealed class SignInModel : PageModel
{
    public bool IsRefused { get; private set; }
    public bool IsFailed { get; private set; }

    public string? Destination { get; private set; }

    public void OnGet(string? result, string? destination)
    {
        IsRefused = result == HouseholdAuth.Refused;
        IsFailed = result == HouseholdAuth.Failed;
        Destination = IsRefused || IsFailed ? null : HouseholdAuth.ItemDestination(destination);
    }

    // Always show Google's account chooser; otherwise it may silently reuse an account that was just refused.
    public IActionResult OnPost([FromForm] string? destination) => Challenge(
        new GoogleChallengeProperties { RedirectUri = HouseholdAuth.ItemDestination(destination) ?? "/", IsPersistent = true, Prompt = "select_account" },
        GoogleDefaults.AuthenticationScheme);
}
