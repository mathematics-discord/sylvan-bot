using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Sentry;

internal static class PocketId
{
    internal const string Issuer = "https://id.ratgirl.dev";
    private const string ChallengeKey = "challenge";

    internal static AuthenticationProperties Challenge(Guid id)
    {
        AuthenticationProperties properties = new AuthenticationProperties { RedirectUri = "/" };
        properties.Items[ChallengeKey] = id.ToString();
        return properties;
    }

    internal static Guid ChallengeId(AuthenticationProperties? properties) =>
        properties != null && properties.Items.TryGetValue(ChallengeKey, out string? value) && Guid.TryParse(value, out Guid id)
            ? id
            : Guid.Empty;

    internal static void Configure(OpenIdConnectOptions options, string clientId, string clientSecret)
    {
        options.SignInScheme = CookieAuthenticationDefaults.AuthenticationScheme;
        options.Authority = Issuer;
        options.ClientId = clientId;
        options.ClientSecret = clientSecret;
        options.CallbackPath = "/signin-oidc";
        options.RemoteSignOutPath = PathString.Empty;
        options.SignedOutCallbackPath = PathString.Empty;
        options.ResponseType = OpenIdConnectResponseType.Code;
        options.ResponseMode = OpenIdConnectResponseMode.FormPost;
        options.UsePkce = true;
        options.Prompt = "login";
        options.MaxAge = TimeSpan.Zero;
        options.RemoteAuthenticationTimeout = Approval.ChallengeLifetime;
        options.ProtocolValidator.NonceLifetime = Approval.ChallengeLifetime;
        options.ProtocolValidator.RequireNonce = true;
        options.BackchannelTimeout = TimeSpan.FromSeconds(15);
        options.BackchannelHttpHandler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
        options.Scope.Clear();
        options.Scope.Add("openid");
        options.SaveTokens = false;
        options.MapInboundClaims = false;
        options.ClaimActions.Clear();
        options.TokenValidationParameters.ValidIssuer = Issuer;
        options.TokenValidationParameters.ValidAudience = clientId;
        options.TokenValidationParameters.IgnoreTrailingSlashWhenValidatingAudience = false;
        options.TokenValidationParameters.ValidateIssuerSigningKey = true;
        options.TokenValidationParameters.ValidateLifetime = true;
        options.TokenValidationParameters.ClockSkew = TimeSpan.FromSeconds(30);

        options.Events.OnTokenValidated = context =>
        {
            bool signed = !string.IsNullOrEmpty(context.SecurityToken.RawSignature);
            bool audience = context.SecurityToken.Audiences
                .SequenceEqual([clientId]);
            string? party = context.Principal?.FindFirstValue("azp");
            if (context.TokenEndpointResponse == null || !signed || !audience || (party != null && party != clientId))
                context.Fail("Invalid token response.");

            return Task.CompletedTask;
        };
        options.Events.OnTicketReceived = ApprovalPage.CompleteAsync;
        options.Events.OnRemoteFailure = ApprovalPage.RejectAsync;
    }

    internal static Passkey Read(ClaimsPrincipal principal)
    {
        long.TryParse(principal.FindFirstValue("auth_time"), out long authTime);
        string[] methods = principal.FindAll("amr")
            .Select(claim => claim.Value)
            .ToArray();
        return new Passkey(principal.FindFirstValue("iss") ?? string.Empty, principal.FindFirstValue("sub") ?? string.Empty, methods, authTime);
    }
}