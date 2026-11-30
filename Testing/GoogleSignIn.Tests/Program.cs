using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using TaRge25Shop.Configuration;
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

// Exercise MVC, Razor, Identity, cookies and the real Google OAuth handler.
// Google HTTP responses are simulated; no real credentials or SQL Server are used.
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
builder.Services.AddIdentity<ApplicationUser, IdentityRole>()
    .AddEntityFrameworkStores<TaRge25ShopContext>().AddDefaultTokenProviders();
builder.Services.AddSingleton<IEmailServices, UnusedEmailServices>();
var google = new FakeGoogleBackchannel();
builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
{
    ["Google:ClientId"] = "test-client",
    ["Google:ClientSecret"] = "test-secret"
});
builder.Services.AddAuthentication().AddGoogle(options =>
{
    GoogleAuthenticationConfiguration.Configure(options, builder.Configuration);
    options.Backchannel = new HttpClient(google);
    // Loopback test server uses HTTP. Production retains the secure default.
    options.CorrelationCookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
});
await using var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllerRoute("default", "{controller=Home}/{action=Index}/{id?}");
using (var scope = app.Services.CreateScope())
{
    await scope.ServiceProvider.GetRequiredService<TaRge25ShopContext>().Database.EnsureCreatedAsync();
    var result = await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>()
        .CreateAsync(new ApplicationUser
        {
            UserName = "local@example.test", Email = "local@example.test", EmailConfirmed = true
        }, "CorrectPassword123!");
    if (!result.Succeeded) throw new Exception("Could not create isolated local test user.");
}

await app.StartAsync();
try
{
    var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
    HttpClient NewBrowser() => new(new HttpClientHandler
    {
        AllowAutoRedirect = false, CookieContainer = new CookieContainer()
    }) { BaseAddress = new Uri(address) };

    async Task<string> Begin(HttpClient browser, string returnUrl = "/Home/Privacy", bool linking = false)
    {
        var html = await browser.GetStringAsync(linking ? "/Account/GoogleAccount"
            : "/Account/Login?returnUrl=" + Uri.EscapeDataString(returnUrl));
        var tokenInput = Regex.Matches(html, "<input[^>]+>").Cast<Match>()
            .First(match => match.Value.Contains("name=\"__RequestVerificationToken\""));
        var token = WebUtility.HtmlDecode(Regex.Match(tokenInput.Value, "value=\"([^\"]*)\"").Groups[1].Value);
        using var response = await browser.PostAsync(linking ? "/Account/LinkGoogle" : "/Account/GoogleLogin", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["returnUrl"] = returnUrl, ["__RequestVerificationToken"] = token
        }));
        if (response.StatusCode != HttpStatusCode.Redirect || response.Headers.Location?.Host != "accounts.google.com")
            throw new Exception("Google challenge did not redirect to accounts.google.com.");
        var query = QueryHelpers.ParseQuery(response.Headers.Location.Query);
        if (query["redirect_uri"] != address + "/signin-google")
            throw new Exception("Google challenge used an incorrect callback URL.");
        return query["state"].ToString();
    }

    async Task<HttpResponseMessage> Complete(HttpClient browser, string state, bool cancel = false)
    {
        using var middlewareResponse = await browser.GetAsync("/signin-google?state=" + Uri.EscapeDataString(state)
            + (cancel ? "&error=access_denied" : "&code=test-code"));
        if (middlewareResponse.StatusCode != HttpStatusCode.Redirect)
            throw new Exception("OAuth middleware did not return a local redirect.");
        return await browser.GetAsync(middlewareResponse.Headers.Location!);
    }

    async Task<string> LoginError(HttpClient browser, HttpResponseMessage response)
    {
        if (response.StatusCode != HttpStatusCode.Redirect || !response.Headers.Location!.OriginalString.StartsWith("/Account/Login"))
            throw new Exception("Expected an error redirect to the login page.");
        return await browser.GetStringAsync(response.Headers.Location);
    }

    async Task LocalLogin(HttpClient browser, string email)
    {
        using var response = await browser.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Email"] = email, ["Password"] = "CorrectPassword123!"
        }));
        if (response.StatusCode != HttpStatusCode.Redirect)
            throw new Exception("Local sign-in failed for " + email);
    }

    using (var browser = NewBrowser())
    {
        var html = await browser.GetStringAsync("/Account/Login?returnUrl=%2FHome%2FPrivacy");
        Check(html.Contains("Continue with Google") && html.Contains("value=\"/Home/Privacy\"")
            && Regex.Matches(html, "<form\\b").Count == 2,
            "Login renders separate password and Google forms and preserves the return URL");
        using var csrf = await browser.PostAsync("/Account/GoogleLogin", new FormUrlEncodedContent(new Dictionary<string, string>()));
        using var get = await browser.GetAsync("/Account/GoogleLogin");
        Check(csrf.StatusCode == HttpStatusCode.BadRequest && get.StatusCode == HttpStatusCode.MethodNotAllowed,
            "Google sign-in requires POST and an antiforgery token");
        using var missing = await browser.GetAsync("/Account/GoogleLoginCallback");
        Check((await LoginError(browser, missing)).Contains("could not be verified"),
            "Callback without a valid external cookie returns a friendly error");

        google.SetProfile("google-user", "new@example.test");
        using var response = await Complete(browser, await Begin(browser));
        Check(response.StatusCode == HttpStatusCode.Redirect && response.Headers.Location?.OriginalString == "/Home/Privacy",
            "A new Google account signs in and redirects to the requested local page");
        Check((await browser.GetStringAsync("/Account/Login")).Contains("logoutForm"),
            "Google sign-in creates a working application session");
        using (var scope = app.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await users.FindByEmailAsync("new@example.test"))!;
            Check(user.EmailConfirmed && !await users.HasPasswordAsync(user)
                && (await users.GetLoginsAsync(user)).Single().ProviderKey == "google-user",
                "New account has a verified email and Google login without a local password");
        }
        using var logout = await browser.PostAsync("/Account/Logout", new FormUrlEncodedContent(new Dictionary<string, string>()));
        Check(!(await browser.GetStringAsync("/Account/Login")).Contains("logoutForm"), "Logout ends the Google application session");
        using var replay = await browser.GetAsync("/Account/GoogleLoginCallback");
        Check((await LoginError(browser, replay)).Contains("could not be verified"),
            "The consumed external cookie cannot be reused to sign in");
    }

    using (var browser = NewBrowser())
    {
        google.SetProfile("google-user", "changed@example.test");
        using var response = await Complete(browser, await Begin(browser, "https://evil.example"));
        using var scope = app.Services.CreateScope();
        Check(response.Headers.Location?.OriginalString == "/"
            && await scope.ServiceProvider.GetRequiredService<TaRge25ShopContext>().Users.CountAsync() == 2,
            "Repeat sign-in uses Google's stable ID and rejects external redirects without creating a duplicate user");
    }

    using (var scope = app.Services.CreateScope())
    {
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await users.FindByEmailAsync("new@example.test"))!;
        await users.SetLockoutEndDateAsync(user, DateTimeOffset.UtcNow.AddMinutes(5));
    }
    using (var browser = NewBrowser())
    {
        using var response = await Complete(browser, await Begin(browser));
        Check((await response.Content.ReadAsStringAsync()).Contains("Your account has been locked"), "Google sign-in respects account lockout");
    }
    using (var scope = app.Services.CreateScope())
    {
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await users.FindByEmailAsync("new@example.test"))!;
        await users.SetLockoutEndDateAsync(user, null);
        await users.SetTwoFactorEnabledAsync(user, true);
    }
    using (var browser = NewBrowser())
    {
        using var response = await Complete(browser, await Begin(browser));
        Check((await LoginError(browser, response)).Contains("requires additional verification")
            && !(await browser.GetStringAsync("/Account/Login")).Contains("logoutForm"),
            "Google sign-in cannot bypass a two-factor requirement");
    }

    foreach (var (email, verified) in new (string, bool?)[]
    {
        ("unverified@example.test", false),
        ("", true),
        ("missing-verification@example.test", null)
    })
    {
        using var browser = NewBrowser();
        google.SetProfile("unverified-user", email, verified);
        using var response = await Complete(browser, await Begin(browser));
        using var scope = app.Services.CreateScope();
        Check((await LoginError(browser, response)).Contains("did not provide a verified email")
            && await scope.ServiceProvider.GetRequiredService<TaRge25ShopContext>().Users.CountAsync() == 2,
            "Missing or unverified Google email cannot create an account: " + email);
    }
    using (var browser = NewBrowser())
    {
        google.SetProfile("local-google", "local@example.test");
        using var response = await Complete(browser, await Begin(browser));
        using var scope = app.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Check((await LoginError(browser, response)).Contains("An account already uses this email")
            && await users.FindByLoginAsync("Google", "local-google") == null,
            "Google cannot automatically take over a local account with the same email");
        using var local = await browser.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Email"] = "local@example.test", ["Password"] = "CorrectPassword123!"
        }));
        Check(local.StatusCode == HttpStatusCode.Redirect, "Existing password sign-in still works");

        Check((await browser.GetStringAsync("/Account/GoogleAccount")).Contains("Connect Google"),
            "An existing local user can open the Google connection page");
        using var csrf = await browser.PostAsync("/Account/LinkGoogle", new FormUrlEncodedContent(new Dictionary<string, string>()));
        Check(csrf.StatusCode == HttpStatusCode.BadRequest, "Connecting Google requires an antiforgery token");
        var originalUser = (await users.FindByEmailAsync("local@example.test"))!;
        using var connected = await Complete(browser, await Begin(browser, linking: true));
        Check(connected.Headers.Location?.OriginalString == "/Account/GoogleAccount"
            && (await browser.GetStringAsync("/Account/GoogleAccount")).Contains("Google is connected"),
            "A signed-in user can explicitly connect Google to the existing account");
        using var logout = await browser.PostAsync("/Account/Logout", new FormUrlEncodedContent(new Dictionary<string, string>()));
        using var googleLogin = await Complete(browser, await Begin(browser));
        var linkedUser = (await users.FindByLoginAsync("Google", "local-google"))!;
        Check(googleLogin.Headers.Location?.OriginalString == "/Home/Privacy" && linkedUser.Id == originalUser.Id
            && await users.CheckPasswordAsync(linkedUser, "CorrectPassword123!")
            && await users.Users.CountAsync() == 2,
            "Connected Google signs into the original account and preserves its password without creating a duplicate");
    }
    using (var scope = app.Services.CreateScope())
    {
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var created = await users.CreateAsync(new ApplicationUser
        {
            UserName = "second@example.test", Email = "second@example.test", EmailConfirmed = true
        }, "CorrectPassword123!");
        if (!created.Succeeded) throw new Exception("Could not create second linking-test account.");
    }
    using (var browser = NewBrowser())
    {
        using var accountPage = await browser.GetAsync("/Account/GoogleAccount");
        using var connect = await browser.PostAsync("/Account/LinkGoogle", new FormUrlEncodedContent(new Dictionary<string, string>()));
        Check(accountPage.StatusCode == HttpStatusCode.Redirect && connect.StatusCode == HttpStatusCode.Redirect
            && accountPage.Headers.Location!.OriginalString.Contains("/Account/Login")
            && connect.Headers.Location!.OriginalString.Contains("/Account/Login"),
            "Google connection pages and actions require local authentication");
        await LocalLogin(browser, "second@example.test");
        google.SetProfile("local-google", "local@example.test");
        using var response = await Complete(browser, await Begin(browser, linking: true));
        var html = await browser.GetStringAsync(response.Headers.Location!);
        using var scope = app.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Check(html.Contains("may already be connected to another account")
            && (await users.FindByLoginAsync("Google", "local-google"))!.Email == "local@example.test",
            "A Google login already connected to another account cannot be reassigned");
    }
    using (var browser = NewBrowser())
    {
        await LocalLogin(browser, "second@example.test");
        google.SetProfile("switch-google", "switch@example.test");
        var state = await Begin(browser, linking: true);
        await LocalLogin(browser, "local@example.test");
        using var response = await Complete(browser, state);
        using var scope = app.Services.CreateScope();
        Check((await browser.GetStringAsync(response.Headers.Location!)).Contains("could not be verified")
            && await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>()
                .FindByLoginAsync("Google", "switch-google") == null,
            "Switching local users during the OAuth round trip cannot link Google to the wrong account");
    }
    using (var browser = NewBrowser())
    {
        await LocalLogin(browser, "second@example.test");
        google.SetProfile("link-only-google", "link-only@example.test");
        var state = await Begin(browser, linking: true);
        using var middleware = await browser.GetAsync("/signin-google?state=" + Uri.EscapeDataString(state) + "&code=test-code");
        if (middleware.StatusCode != HttpStatusCode.Redirect) throw new Exception("Linking OAuth round trip failed.");
        using var wrongCallback = await browser.GetAsync("/Account/GoogleLoginCallback");
        using var scope = app.Services.CreateScope();
        Check((await LoginError(browser, wrongCallback)).Contains("could not be verified")
            && await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>()
                .FindByLoginAsync("Google", "link-only-google") == null,
            "A Google linking cookie cannot be reused as a normal sign-in callback");
    }
    using (var browser = NewBrowser())
    {
        using var cancelled = await Complete(browser, await Begin(browser), cancel: true);
        Check((await cancelled.Content.ReadAsStringAsync()).Contains("cancelled or could not be completed"),
            "Google cancellation displays a friendly login error");
        using var tampered = await browser.GetAsync("/signin-google?state=invalid&code=test-code");
        Check(tampered.Headers.Location?.OriginalString == "/Account/Login?googleError=true", "Invalid OAuth state is rejected");
    }
}
finally
{
    await app.StopAsync();
}

sealed class FakeGoogleBackchannel : HttpMessageHandler
{
    private string profile = "{}";
    public void SetProfile(string id, string email, bool? verified = true) =>
        profile = JsonSerializer.Serialize(new { sub = id, email, name = "Google Test User", email_verified = verified });

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(request.Method == HttpMethod.Post
                ? "{\"access_token\":\"test-token\",\"token_type\":\"Bearer\",\"expires_in\":3600}"
                : profile, System.Text.Encoding.UTF8, "application/json")
        });
}

sealed class UnusedEmailServices : IEmailServices
{
    public void SendEmail(EmailDto dto) => throw new NotSupportedException();
    public void SendEmailWithToken(EmailTokenDto dto) => throw new NotSupportedException();
}
