using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Google;

namespace TaRge25Shop.Configuration;

public static class GoogleAuthenticationConfiguration
{
    public const string EmailVerifiedClaim = "urn:google:email_verified";

    public static void Configure(GoogleOptions options, IConfiguration configuration)
    {
        options.ClientId = configuration["Google:ClientId"]
            ?? throw new InvalidOperationException("Google ClientId is missing.");
        options.ClientSecret = configuration["Google:ClientSecret"]
            ?? throw new InvalidOperationException("Google ClientSecret is missing.");

        // The default Google v3 userinfo endpoint uses email_verified, not verified_email.
        options.ClaimActions.MapJsonKey(EmailVerifiedClaim, "email_verified");
        options.Events.OnRemoteFailure = context =>
        {
            context.HandleResponse();
            context.Response.Redirect(context.Request.PathBase + "/Account/Login?googleError=true");
            return Task.CompletedTask;
        };
    }
}
