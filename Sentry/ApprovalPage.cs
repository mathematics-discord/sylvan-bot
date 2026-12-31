using System.Net;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using NetCord;

namespace Sentry;

internal static class ApprovalPage
{
    internal static void Configure(IServiceCollection services, Settings settings, string secret)
    {
        services.AddDataProtection()
            .UseEphemeralDataProtectionProvider();
        services.AddAntiforgery(options =>
        {
            options.Cookie.Name = "__Host-Sentry-CSRF";
            options.Cookie.Path = "/";
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        });
        services.AddAuthentication()
            .AddCookie()
            .AddOpenIdConnect(options => PocketId.Configure(options, settings.ClientId, secret));
    }

    internal static void Map(WebApplication app, Settings settings)
    {
        ForwardedHeadersOptions proxy = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedProto,
            ForwardLimit = 1,
        };
        proxy.KnownIPNetworks.Clear();
        proxy.KnownProxies.Clear();
        proxy.KnownProxies.Add(IPAddress.Parse(settings.ApacheProxy));
        app.UseForwardedHeaders(proxy);
        app.Use(async (context, next) =>
        {
            HttpRequest request = context.Request;
            HttpResponse response = context.Response;
            response.Headers.CacheControl = "no-store";
            response.Headers["Referrer-Policy"] = "no-referrer";
            response.Headers.ContentSecurityPolicy =
                "default-src 'none'; style-src 'self'; img-src 'self'; " +
                $"form-action 'self' {PocketId.Issuer}; frame-ancestors 'none'; base-uri 'none'";
            response.Headers.XContentTypeOptions = "nosniff";
            bool callback = request.Path.Equals("/signin-oidc", StringComparison.OrdinalIgnoreCase);
            bool trusted = request.IsHttps && $"https://{request.Host}" == settings.Origin;
            if (!trusted || (callback && !HttpMethods.IsPost(request.Method)))
            {
                response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }

            try
            {
                await next(context);
            }
            catch (Exception)
            {
                if (response.HasStarted)
                    context.Abort();
                else
                {
                    IResult error = Page("""
                        <h1>Sentry couldn't finish</h1>
                        <p>Check <code>/sudo status</code> in Discord before trying again.</p>
                        """, StatusCodes.Status503ServiceUnavailable);
                    await error.ExecuteAsync(context);
                }
            }
        });

        string web = Path.Combine(AppContext.BaseDirectory, "Web");
        app.MapGet("/ui/sentry.css", () => Results.File(Path.Combine(web, "sentry.css"), "text/css"));
        app.MapGet("/ui/torus.webp", () => Results.File(Path.Combine(web, "torus.webp"), "image/webp"));
        app.MapGet("/ui/mathcord.webp", () => Results.File(Path.Combine(web, "mathcord.webp"), "image/webp"));
        app.MapGet("/ui/equations.webp", () => Results.File(Path.Combine(web, "equations.webp"), "image/webp"));

        app.UseAuthentication();
        app.MapGet("/approve/{link:guid}", Show);
        app.MapPost("/approve/{link:guid}", ConfirmAsync);
    }

    private static IResult Show(Guid link, Sudo sudo, HttpContext context, IAntiforgery antiforgery, Settings settings)
    {
        if (!sudo.Review(link).TryGet(out Review? review))
            return Denied();

        AntiforgeryTokenSet tokens = antiforgery.GetAndStoreTokens(context);
        return ReviewPage(review, settings.GuildId, link, tokens);
    }

    private static IResult ReviewPage(Review review, ulong guildId, Guid link, AntiforgeryTokenSet tokens)
    {
        string details = review.Request.TryGet(out Request? request)
            ? Describe(request, guildId)
            : """
              <div class="eyebrow">Identity check</div>
              <h1>Verify your identity</h1>
              <p>Sign in to see your Pocket ID details. This check cannot link an account or grant a Discord role.</p>
              """;
        string action = review.Request.HasValue ? "Approve with Pocket ID" : "Verify with Pocket ID";
        return Page($"""
            {details}
            <form method="post" action="/approve/{link:N}">
                <input type="hidden" name="{Encode(tokens.FormFieldName)}" value="{Encode(tokens.RequestToken!)}">
                <button type="submit">
                    <svg viewBox="0 0 24 24" aria-hidden="true">
                        <circle cx="7.5" cy="7.5" r="4"/>
                        <path d="M1.5 20v-1a5 5 0 0 1 5-5h2a5 5 0 0 1 4.5 3M18.5 11.5V21m0-3h2m-2-3h2"/>
                        <circle cx="18.5" cy="8.5" r="3"/>
                    </svg>
                    {action}
                </button>
            </form>
            <footer>Link expires at <time datetime="{review.Deadline:O}">{review.Deadline.UtcDateTime:HH:mm:ss} UTC</time></footer>
            """);
    }

    private static string Describe(Request request, ulong guildId)
    {
        Capability capability = request.Capability;
        string permissions = capability.Permissions == 0
            ? "None"
            : Regex.Replace(((Permissions)capability.Permissions).ToString(), "(?<=[a-z])(?=[A-Z])", " ");
        string duration = request.Minutes == 1 ? "1 minute" : $"{request.Minutes} minutes";
        return $"""
            <div class="eyebrow">
                Temporary role
                <span class="duration">
                    <svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="12" cy="12" r="9"/><path d="M12 7v5l3.5 2"/></svg>
                    {duration}
                </span>
            </div>
            <h1><bdi>{Encode(request.RoleName)}</bdi></h1>
            <dl>
                <div>
                    <dt>
                        <svg viewBox="0 0 24 24" aria-hidden="true">
                            <circle cx="12" cy="7.5" r="4"/>
                            <path d="M4.5 21v-1.5a5 5 0 0 1 5-5h5a5 5 0 0 1 5 5V21"/>
                        </svg>
                        Account
                    </dt>
                    <dd><bdi>{Encode(request.Account.Name)}</bdi></dd>
                </div>
                <div>
                    <dt>
                        <svg viewBox="0 0 24 24" aria-hidden="true">
                            <rect x="3" y="3" width="18" height="7" rx="2"/>
                            <rect x="3" y="14" width="18" height="7" rx="2"/>
                            <path d="M7 6.5h.1M7 17.5h.1"/>
                        </svg>
                        Server
                    </dt>
                    <dd><bdi>{Encode(request.GuildName)}</bdi></dd>
                </div>
                <div>
                    <dt>
                        <svg viewBox="0 0 24 24" aria-hidden="true">
                            <path d="M12 2 3.5 5.6v5.8c0 4.6 3.4 8.4 8.5 10.6 5.1-2.2 8.5-6 8.5-10.6V5.6Z"/>
                            <path d="m8.5 12 2.4 2.4 4.8-5"/>
                        </svg>
                        Permissions
                    </dt>
                    <dd>{Encode(permissions)}</dd>
                </div>
            </dl>
            <details>
                <summary>Request details <svg viewBox="0 0 24 24" aria-hidden="true"><path d="m6 9 6 6 6-6"/></svg></summary>
                <dl>
                    <div><dt>Account ID</dt><dd><code>{request.Account.Id}</code></dd></div>
                    <div><dt>Server ID</dt><dd><code>{guildId}</code></dd></div>
                    <div><dt>Role ID</dt><dd><code>{capability.RoleId}</code></dd></div>
                    <div><dt>Capability</dt><dd><code>{Encode(capability.Key)}</code></dd></div>
                    <div><dt>Permission mask</dt><dd><code>{capability.Permissions}</code></dd></div>
                    <div><dt>Access starts</dt><dd>On approval</dd></div>
                </dl>
            </details>
            <p class="note">Only approve requests you started. This role applies to every Discord session on your account.</p>
            """;
    }

    private static async Task<IResult> ConfirmAsync(Guid link, Sudo sudo, HttpContext context, IAntiforgery antiforgery)
    {
        if (!await antiforgery.IsRequestValidAsync(context) || !sudo.Confirm(link).TryGet(out Guid challenge))
            return Denied();

        return Results.Challenge(PocketId.Challenge(challenge), [OpenIdConnectDefaults.AuthenticationScheme]);
    }

    internal static async Task CompleteAsync(TicketReceivedContext context)
    {
        context.HandleResponse();
        Sudo sudo = context.HttpContext.RequestServices.GetRequiredService<Sudo>();
        Guid challenge = PocketId.ChallengeId(context.Properties);
        Passkey passkey = PocketId.Read(context.Principal!);
        IHostApplicationLifetime lifetime = context.HttpContext.RequestServices.GetRequiredService<IHostApplicationLifetime>();
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            context.HttpContext.RequestAborted, lifetime.ApplicationStopping);
        ApprovalResult result = await sudo.CompleteAsync(challenge, passkey, cancellation.Token);
        IResult page = result switch
        {
            ApprovalResult.Identity => Page($"""
                <div class="eyebrow">Identity check</div>
                <h1>Identity verified</h1>
                <p>Keep these details private. No accounts were linked and no role was granted.</p>
                <dl class="identity">
                    <div><dt>Issuer (iss)</dt><dd><code>{Encode(passkey.Issuer)}</code></dd></div>
                    <div><dt>Subject (sub)</dt><dd><code>{Encode(passkey.Subject)}</code></dd></div>
                </dl>
                """),
            ApprovalResult.Active => Page("""
                <div class="eyebrow success">Approved</div>
                <h1>Role granted</h1>
                <p>Return to Discord. Use <code>/sudo status</code> to check when access ends or <code>/sudo end</code> to give it up early.</p>
                """),
            ApprovalResult.Unresolved => Page("""
                <div class="eyebrow alert">Removal unconfirmed</div>
                <h1>Check your access</h1>
                <p>You may still have the role. Check <code>/sudo status</code> in Discord and contact the server owner.</p>
                """),
            _ => Denied(),
        };
        await page.ExecuteAsync(context.HttpContext);
    }

    internal static Task RejectAsync(RemoteFailureContext context)
    {
        context.HandleResponse();
        Sudo sudo = context.HttpContext.RequestServices.GetRequiredService<Sudo>();
        sudo.Reject(PocketId.ChallengeId(context.Properties));
        return Denied().ExecuteAsync(context.HttpContext);
    }

    private static string Encode(string value) => HtmlEncoder.Default.Encode(value);

    private static IResult Denied() => Page("""
        <div class="eyebrow alert">Not approved</div>
        <h1>Request unavailable</h1>
        <p>The link may have expired or been used, or verification didn't finish.
        Check <code>/sudo status</code> in Discord before trying again.</p>
        """);

    private static IResult Page(string content, int statusCode = StatusCodes.Status200OK) => Results.Content($"""
        <!doctype html>
        <html lang="en">
        <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <meta name="color-scheme" content="light dark">
            <title>Sentry · Mathematics</title>
            <link rel="icon" href="/ui/torus.webp">
            <link rel="stylesheet" href="/ui/sentry.css">
        </head>
        <body>
            <main>
                <header>
                    <div class="brand"><img src="/ui/torus.webp" alt=""> Sentry</div>
                    <label class="theme" title="Switch theme">
                        <input type="checkbox" aria-label="Invert system theme">
                        <svg class="sun" viewBox="0 0 24 24" aria-hidden="true">
                            <circle cx="12" cy="12" r="4"/>
                            <path d="M12 2v2m0 16v2M2 12h2m16 0h2M5 5l1.4 1.4m11.2 11.2L19 19M5 19l1.4-1.4M17.6 6.4 19 5"/>
                        </svg>
                        <svg class="moon" viewBox="0 0 24 24" aria-hidden="true">
                            <path d="M21 13A9 9 0 1 1 11 3a7.5 7.5 0 0 0 10 10Z"/>
                        </svg>
                    </label>
                </header>
                <section>{content}</section>
            </main>
        </body>
        </html>
        """, "text/html; charset=utf-8", statusCode: statusCode);
}
