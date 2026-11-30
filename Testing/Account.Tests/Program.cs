using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TaRge25Shop.Controllers;
using TaRge25Shop.Core.Domain;
using TaRge25Shop.Core.Dto;
using TaRge25Shop.Core.ServiceInterface;
using TaRge25Shop.Data;

static void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
    Console.WriteLine("PASS: " + message);
}

// Exercise MVC, Razor, Identity password hashing, cookies and database-backed lockout.
// This isolated database never connects to the application's SQL Server database.
await using var connection = new SqliteConnection("Data Source=:memory:");
await connection.OpenAsync();
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    ApplicationName = typeof(AccountController).Assembly.FullName,
    EnvironmentName = "Development"
});
builder.Logging.ClearProviders();
builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Services.AddControllersWithViews().AddApplicationPart(typeof(AccountController).Assembly);
builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
builder.Services.AddDbContext<TaRge25ShopContext>(options => options.UseSqlite(connection));
builder.Services.AddIdentity<ApplicationUser, IdentityRole>(options =>
{
    options.Lockout.AllowedForNewUsers = true;
    options.Lockout.MaxFailedAccessAttempts = 3;
    options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);
}).AddEntityFrameworkStores<TaRge25ShopContext>().AddDefaultTokenProviders();
var emails = new RecordingEmailServices();
builder.Services.AddSingleton<IEmailServices>(emails);
await using var app = builder.Build();
app.UseDeveloperExceptionPage();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllerRoute("default", "{controller=Home}/{action=Index}/{id?}");

const string email = "lockout@example.test";
const string password = "CorrectPassword123!";
using (var scope = app.Services.CreateScope())
{
    await scope.ServiceProvider.GetRequiredService<TaRge25ShopContext>().Database.EnsureCreatedAsync();
    var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
    foreach (var address in new[] { email, "other@example.test", "unconfirmed@example.test" })
    {
        var created = await users.CreateAsync(new ApplicationUser
        {
            UserName = address, Email = address,
            EmailConfirmed = address != "unconfirmed@example.test"
        }, password);
        if (!created.Succeeded) throw new Exception(string.Join(", ", created.Errors.Select(e => e.Description)));
    }
}

await app.StartAsync();
try
{
    var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
    using var handler = new HttpClientHandler { AllowAutoRedirect = false, CookieContainer = new CookieContainer() };
    using var browser = new HttpClient(handler) { BaseAddress = new Uri(address) };

    async Task<(HttpStatusCode Status, string Html, string? Location)> Login(string account, string attempt)
    {
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Email"] = account, ["Password"] = attempt, ["RememberMe"] = "false"
        });
        using var response = await browser.PostAsync("/Account/Login", form);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(), response.Headers.Location?.OriginalString);
    }

    if (!args.Contains("--password-reset-only"))
    {
        var first = await Login(email, "WrongPassword123!");
        var second = await Login(email, "WrongPassword123!");
        Check(first.Status == HttpStatusCode.OK && second.Status == HttpStatusCode.OK
            && first.Html.Contains("Invalid login attempt") && second.Html.Contains("Invalid login attempt"),
            "The first two wrong passwords redisplay the login form");
        var third = await Login(email, "WrongPassword123!");
        Check(third.Status == HttpStatusCode.OK && third.Html.Contains("Your account has been locked")
            && third.Html.Contains("5 minutes") && third.Html.Contains("Back to login"),
            "The third wrong password renders the Account Locked view");
        Check((await Login(email, password)).Html.Contains("Your account has been locked"),
            "Even the correct password cannot sign in during lockout");
        Check((await Login("other@example.test", password)).Status == HttpStatusCode.Redirect,
            "Locking one account does not lock another account");

        using (var scope = app.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await users.FindByEmailAsync(email))!;
            var remaining = user.LockoutEnd - DateTimeOffset.UtcNow;
            Check(user.LockoutEnabled && remaining > TimeSpan.FromMinutes(4) && remaining <= TimeSpan.FromMinutes(5),
                "Lockout is persisted to the user record for five minutes");
            await users.SetLockoutEndDateAsync(user, DateTimeOffset.UtcNow.AddSeconds(-1));
        }
        var unlocked = await Login(email, password);
        Check(unlocked.Status == HttpStatusCode.Redirect && unlocked.Location == "/",
            "The correct password succeeds after lockout expires");

        await Login(email, "WrongPassword123!");
        await Login(email, password);
        var afterSuccess = await Login(email, "WrongPassword123!");
        using (var scope = app.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await users.FindByEmailAsync(email))!;
            Check(afterSuccess.Html.Contains("Invalid login attempt") && user.AccessFailedCount == 1,
                "A successful sign-in resets the consecutive failure count");
        }
        Check((await Login("missing@example.test", "WrongPassword123!")).Html.Contains("Invalid login attempt"),
            "Unknown accounts receive the normal invalid-login message");
        Check((await Login("unconfirmed@example.test", password)).Html.Contains("Email not confirmed yet"),
            "Email confirmation is still required");
        await Login("unconfirmed@example.test", "WrongPassword123!");
        await Login("unconfirmed@example.test", "WrongPassword123!");
        var unconfirmedThird = await Login("unconfirmed@example.test", "WrongPassword123!");
        Check(unconfirmedThird.Html.Contains("Your account has been locked")
            && (await Login("unconfirmed@example.test", password)).Html.Contains("Your account has been locked"),
            "Unconfirmed accounts also show the locked view after three failures");
    }

    async Task<(HttpStatusCode Status, string Html)> RequestReset(string account)
    {
        using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["Email"] = account });
        using var response = await browser.PostAsync("/Account/ForgotPassword", form);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    var missing = await RequestReset("missing@example.test");
    var unconfirmed = await RequestReset("unconfirmed@example.test");
    Check(missing.Status == HttpStatusCode.OK && unconfirmed.Status == HttpStatusCode.OK
        && missing.Html == unconfirmed.Html && emails.Messages.Count == 0,
        "Missing and unconfirmed accounts show the same confirmation without sending email");
    var invalidEmail = await RequestReset("invalid-email");
    Check(invalidEmail.Status == HttpStatusCode.OK && invalidEmail.Html.Contains("not a valid e-mail address")
        && emails.Messages.Count == 0, "Invalid email addresses redisplay validation without sending email");

    const string resetEmail = "other@example.test";
    var requested = await RequestReset(resetEmail);
    Check(requested.Status == HttpStatusCode.OK && requested.Html == missing.Html
        && emails.Messages.Count == 1 && emails.Messages[0].To == resetEmail,
        "A confirmed account sends one password reset email and shows the same confirmation");
    var link = WebUtility.HtmlDecode(Regex.Match(emails.Messages[0].Body, "href='([^']+)'").Groups[1].Value);
    var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(new Uri(link).Query);
    var token = query["token"].ToString();
    Check(query["email"] == resetEmail && token.Length > 0,
        "The email link contains the account email and a reset token");
    using var resetPage = await browser.GetAsync(link);
    var resetHtml = await resetPage.Content.ReadAsStringAsync();
    string HiddenValue(string name)
    {
        var input = Regex.Matches(resetHtml, "<input[^>]+>").Cast<Match>()
            .Single(match => match.Value.Contains($"name=\"{name}\""));
        Check(input.Value.Contains("type=\"hidden\""), name + " is hidden in the reset form");
        return WebUtility.HtmlDecode(Regex.Match(input.Value, "value=\"([^\"]*)\"").Groups[1].Value);
    }
    var formEmail = HiddenValue("Email");
    var formToken = HiddenValue("Token");
    Check(resetPage.StatusCode == HttpStatusCode.OK && formEmail == resetEmail && formToken == token,
        "Opening the email link preserves email and token in the reset form");

    const string newPassword = "NewPassword456!";
    async Task<(HttpStatusCode Status, string Html, string? Location)> Reset(string resetToken, string confirmation)
    {
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Email"] = formEmail, ["Token"] = resetToken,
            ["Password"] = newPassword, ["ConfirmPassword"] = confirmation
        });
        using var response = await browser.PostAsync("/Account/ResetPassword", form);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(), response.Headers.Location?.OriginalString);
    }
    var mismatch = await Reset(formToken, "DifferentPassword789!");
    Check(mismatch.Status == HttpStatusCode.OK && mismatch.Html.Contains("do not match"),
        "Mismatched passwords redisplay validation");
    var invalidToken = await Reset("invalid-token", newPassword);
    Check(invalidToken.Status == HttpStatusCode.OK && invalidToken.Html.Contains("Invalid token"),
        "An invalid token cannot reset the password");
    using (var scope = app.Services.CreateScope())
    {
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await users.FindByEmailAsync(resetEmail))!;
        Check(await users.CheckPasswordAsync(user, password), "Failed reset attempts preserve the original password");
    }
    var reset = await Reset(formToken, newPassword);
    Check(reset.Status == HttpStatusCode.Redirect && reset.Location == "/Account/ResetPasswordConfirmation",
        "A valid reset redirects to the confirmation action");
    using var confirmationPage = await browser.GetAsync(reset.Location);
    var confirmationHtml = await confirmationPage.Content.ReadAsStringAsync();
    Check(confirmationPage.StatusCode == HttpStatusCode.OK
        && confirmationHtml.Contains("Your password has been reset") && confirmationHtml.Contains("href=\"/Account/Login\""),
        "The confirmation action renders a success message and login link");
    Check((await Login(resetEmail, password)).Html.Contains("Invalid login attempt")
        && (await Login(resetEmail, newPassword)).Status == HttpStatusCode.Redirect,
        "The new password signs in and the old password no longer works");
    var reused = await Reset(formToken, newPassword);
    Check(reused.Status == HttpStatusCode.OK && reused.Html.Contains("Invalid token"),
        "A successfully used reset token cannot be reused");
}
finally
{
    await app.StopAsync();
}

sealed class RecordingEmailServices : IEmailServices
{
    public List<EmailTokenDto> Messages { get; } = [];
    public void SendEmail(EmailDto dto) => throw new NotSupportedException();
    public void SendEmailWithToken(EmailTokenDto dto) => Messages.Add(dto);
}
