using System;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using EolentHosting.Login.SignIn;
using EolentHosting.Login.SignUp;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;

namespace EolentHosting.Login.Web;

/// <summary>The routes of the login page. Forms are posted from this page only (checked by origin), the cookie holds the attempt and nothing else, and no response says whether an address is known.</summary>
internal static partial class LoginEndpoints
{
    private const string CookieName = "login_attempt";

    public static void MapLogin(this IEndpointRouteBuilder app)
    {
        app.MapGet("/healthz", () => Results.Text("ok"));
        // The counters are for the scrape only: with Login:MetricsPort set they answer on that port and nowhere else (404 on the public one), so a proxy mistake cannot publish them.
        app.MapGet("/metrics", (HttpContext http, LoginMetrics metrics, IOptions<LoginOptions> options)
            => options.Value.MetricsPort != 0 && http.Connection.LocalPort != options.Value.MetricsPort ? Results.NotFound() : Results.Text(metrics.Render(), "text/plain; version=0.0.4"));

        app.MapGet("/", (HttpContext http, IOptions<LoginOptions> options) => Html(Pages.Start(SignInContext.None, signUpOpen: options.Value.SignUpOpen)));

        // Where a new person signs up. The facts and the checks come before the account is created and before any code is mailed.
        app.MapGet("/signup", (SignUpService signUps, LoginMetrics metrics) =>
        {
            if (!signUps.IsOpen)
            {
                metrics.Refused(Refusal.SignUpClosed);
                return Html(Pages.Error("Sign-up is not open", "We are not taking new accounts yet."), 404);
            }

            return Html(Pages.SignUp(signUps.Texts!));
        });

        // The terms in force, to read before accepting (a page of its own; 404 when there are none).
        app.MapGet("/terms", (SignUpService signUps) => signUps.Texts is { } texts ? Html(Pages.Terms(texts.Terms.Text)) : Html(Pages.Error("No terms yet", "There are no terms in force."), 404));

        // The privacy notice shown at sign-up (a page of its own; 404 when there is none).
        app.MapGet("/privacy", (PrivacyNotice privacy) => privacy.Text is { } text ? Html(Pages.Privacy(text)) : Html(Pages.Error("No notice yet", "There is no privacy notice yet."), 404));

        // The step before a sign-in finishes when the person still has to accept something: asked here, in a browser, after the code, and nowhere else.
        app.MapGet("/accept", (HttpContext http, SignInService service, SignUpService signUps) =>
        {
            var pending = service.PendingFor(Cookie(http));
            return pending == Pending.None || signUps.Texts is not { } texts ? Results.Redirect("/") : Html(Pages.Accept(texts, pending));
        });

        app.MapPost("/accept", async (HttpContext http, SignInService service, SignUpService signUps, LoginMetrics metrics, IOptions<LoginOptions> options) =>
        {
            if (!SameOrigin(http, options.Value))
            {
                metrics.Refused(Refusal.BadOrigin);
                return Html(Pages.Error("Not allowed", "This form must be sent from this page."), 403);
            }

            var attempt = Cookie(http);
            var pending = service.PendingFor(attempt);
            if (pending == Pending.None || signUps.Texts is not { } texts)
            {
                return Results.Redirect("/");
            }

            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            SignUpFacts? facts = null;
            if (pending.HasFlag(Pending.Facts))
            {
                var (parsed, error) = SignUpFactsParser.Parse(form["name"], form["organisation"], form["individual"] == "yes", form["country"], form["region"]);
                if (parsed is null)
                {
                    metrics.Refused(Refusal.BadFacts);
                    return Html(Pages.Accept(texts, pending, FactsMessage(error)), 400);
                }

                facts = parsed;
            }

            var ip = ClientAddress(http);
            var (result, outcome) = await service.AcceptAsync(attempt, facts, TicksOf(form), ip, signUps.IpCountryOf(ip), http.RequestAborted);
            if (!result.Ok)
            {
                return result.CanRetry
                    ? Html(Pages.Accept(texts, pending, "Please tick every box that is shown: each has to be ticked by you.", facts), 400)
                    : Html(Pages.Error("Sign-in not completed", "Start again."), 403);
            }

            return outcome == AcceptOutcome.Held ? Html(Pages.Held(), 403) : await ContinueAfterVerifiedAsync(http, service, options.Value);
        });

        app.MapPost("/signup", async (HttpContext http, SignInService service, SignUpService signUps, LoginMetrics metrics, IOptions<LoginOptions> options) =>
        {
            if (!SameOrigin(http, options.Value))
            {
                metrics.Refused(Refusal.BadOrigin);
                return Html(Pages.Error("Not allowed", "This form must be sent from this page."), 403);
            }

            if (!signUps.IsOpen)
            {
                metrics.Refused(Refusal.SignUpClosed);
                return Html(Pages.Error("Sign-up is not open", "We are not taking new accounts yet."), 404);
            }

            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            var (facts, error) = SignUpFactsParser.Parse(form["name"], form["organisation"], form["individual"] == "yes", form["country"], form["region"]);
            if (facts is null)
            {
                metrics.Refused(Refusal.BadFacts);
                return Html(Pages.SignUp(signUps.Texts!, FactsMessage(error), email: form["email"]), 400);
            }

            var ticks = TicksOf(form);

            var ip = ClientAddress(http);
            var request = new SignUpRequest(facts, ip, signUps.IpCountryOf(ip), ticks);
            var verdict = await signUps.CheckAsync(request, http.RequestAborted);
            if (verdict is SignUpVerdict.NoList or SignUpVerdict.NoTerms or SignUpVerdict.NoScreening)
            {
                // The list or the terms went away after the form was shown: the page is closed, and the person is not told their country is blocked.
                metrics.Refused(Refusal.SignUpClosed);
                return Html(Pages.Error("Sign-up is not open", "We are not taking new accounts yet."), 404);
            }

            if (verdict == SignUpVerdict.NotAccepted)
            {
                metrics.Refused(Refusal.NotAccepted);
                return Html(Pages.SignUp(signUps.Texts!, "Please accept the terms and confirm both statements: each box has to be ticked by you.", facts, form["email"]), 400);
            }

            if (verdict != SignUpVerdict.Allowed)
            {
                metrics.Refused(verdict == SignUpVerdict.BlockedIp ? Refusal.BlockedIp : Refusal.BlockedCountry);
                return Html(Pages.Error("We cannot provide the service here", RefusalText(verdict, signUps.ContactAddress)), 403);
            }

            var result = await service.StartAsync(form["email"], SignInContext.None, Network(http), http.RequestAborted, request);
            if (result.NetworkLimited)
            {
                http.Response.Headers.RetryAfter = "300";
                return Html(Pages.Error("Too many tries", "Please wait a few minutes and try again."), 429);
            }

            SetCookie(http, options.Value, result.AttemptId!);
            return Results.Redirect("/code", permanent: false, preserveMethod: false);
        });

        // ZITADEL sends the browser here with the id of its authorization request.
        app.MapGet("/login", (HttpContext http, SignInService service, LoginMetrics metrics, IOptions<LoginOptions> options) =>
        {
            var id = http.Request.Query["authRequest"].ToString();
            if (!Id().IsMatch(id))
            {
                metrics.Refused(Refusal.BadContext);
                return Html(Pages.Error("This sign-in cannot continue", "Go back to the application and start the sign-in again."), 400);
            }

            return Html(Pages.Start(new SignInContext(ContextKind.AuthRequest, id), signUpOpen: options.Value.SignUpOpen));
        });

        app.MapPost("/start", async (HttpContext http, SignInService service, LoginMetrics metrics, IOptions<LoginOptions> options) =>
        {
            if (!SameOrigin(http, options.Value))
            {
                metrics.Refused(Refusal.BadOrigin);
                return Html(Pages.Error("Not allowed", "This form must be sent from this page."), 403);
            }

            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            var context = ContextFrom(form["kind"], form["value"]);
            if (context is null)
            {
                metrics.Refused(Refusal.BadContext);
                return Html(Pages.Error("This sign-in cannot continue", "Go back to the application and start the sign-in again."), 400);
            }

            var result = await service.StartAsync(form["email"], context, Network(http), http.RequestAborted);
            if (result.NetworkLimited)
            {
                http.Response.Headers.RetryAfter = "300";
                return Html(Pages.Error("Too many tries", "Please wait a few minutes and try again."), 429);
            }

            SetCookie(http, options.Value, result.AttemptId!);
            return Results.Redirect("/code", permanent: false, preserveMethod: false);
        });

        app.MapGet("/code", (HttpContext http, SignInService service) => service.IsWaitingForCode(Cookie(http)) ? Html(Pages.Code()) : Results.Redirect("/"));

        app.MapPost("/code", async (HttpContext http, SignInService service, LoginMetrics metrics, IOptions<LoginOptions> options) =>
        {
            if (!SameOrigin(http, options.Value))
            {
                metrics.Refused(Refusal.BadOrigin);
                return Html(Pages.Error("Not allowed", "This form must be sent from this page."), 403);
            }

            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            return await VerifyAndFinishAsync(http, service, form["code"], options.Value);
        });

        // The e-mailed link: opening it shows a button and changes nothing (mail scanners open links); only the button, in the browser that asked, finishes the sign-in.
        app.MapGet("/confirm", (HttpContext http, SignInService service) =>
        {
            var link = http.Request.Query["l"].ToString();
            return service.LinkBelongsTo(link, Cookie(http)) ? Html(Pages.Link(link)) : Html(Pages.LinkForeign(), 403);
        });

        app.MapPost("/confirm", async (HttpContext http, SignInService service, LoginMetrics metrics, IOptions<LoginOptions> options) =>
        {
            if (!SameOrigin(http, options.Value))
            {
                metrics.Refused(Refusal.BadOrigin);
                return Html(Pages.Error("Not allowed", "This form must be sent from this page."), 403);
            }

            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            var attempt = Cookie(http);
            if (!service.LinkBelongsTo(form["l"], attempt))
            {
                return Html(Pages.LinkForeign(), 403);
            }

            return await VerifyAndFinishAsync(http, service, service.CodeForLink(attempt), options.Value);
        });

        app.MapGet("/device", async (HttpContext http, SignInService service, LoginMetrics metrics, IOptions<LoginOptions> options) =>
        {
            var userCode = http.Request.Query["user_code"].ToString();
            if (string.IsNullOrEmpty(userCode))
            {
                return Html(Pages.DeviceAsk());
            }

            if (!UserCode().IsMatch(userCode))
            {
                metrics.Refused(Refusal.BadContext);
                return Html(Pages.Error("Unknown code", "That code is not valid. Check what the command line shows."), 400);
            }

            if (!service.IsConfirmedForDevice(Cookie(http), userCode))
            {
                return Html(Pages.Start(new SignInContext(ContextKind.Device, userCode), signUpOpen: options.Value.SignUpOpen));
            }

            var request = await service.PreviewDeviceAsync(userCode, http.RequestAborted);
            return request is null
                ? Html(Pages.Error("Unknown code", "That code is not valid or has expired. Start again on your computer."), 404)
                : Html(Pages.Device(userCode, request.ClientName));
        });

        app.MapPost("/device/approve", async (HttpContext http, SignInService service, LoginMetrics metrics, IOptions<LoginOptions> options) =>
        {
            if (!SameOrigin(http, options.Value))
            {
                metrics.Refused(Refusal.BadOrigin);
                return Html(Pages.Error("Not allowed", "This form must be sent from this page."), 403);
            }

            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            var userCode = form["user_code"].ToString();
            if (!UserCode().IsMatch(userCode))
            {
                metrics.Refused(Refusal.BadContext);
                return Html(Pages.Error("Unknown code", "That code is not valid."), 400);
            }

            var approve = form["decision"] == "approve";
            var result = await service.DecideDeviceAsync(Cookie(http), userCode, approve, http.RequestAborted);
            return result.Ok ? Html(Pages.DeviceDone(approve)) : Html(Pages.Error("Not approved", "Sign in again and retry."), 403);
        });
    }

    // Used by the code form and by the link's button: check the code, then finish the sign-in (read the session back again).
    private static async Task<IResult> VerifyAndFinishAsync(HttpContext http, SignInService service, string? code, LoginOptions options)
    {
        var attempt = Cookie(http);
        var verified = await service.VerifyAsync(attempt, code, Network(http), http.RequestAborted);
        if (!verified.Ok)
        {
            return verified.CanRetry
                ? Html(Pages.Code("That code did not work. Check it and try again."), 200)
                : Html(Pages.Error("Sign-in not completed", "The code did not work or has expired. Start again."), 403);
        }

        if (service.PendingFor(attempt) != Pending.None)
        {
            return Results.Redirect("/accept");
        }

        return await ContinueAfterVerifiedAsync(http, service, options);
    }

    // The person is confirmed and has accepted what was due: a device approval is a second step on its own page, anything else finishes now.
    private static async Task<IResult> ContinueAfterVerifiedAsync(HttpContext http, SignInService service, LoginOptions options)
    {
        var attempt = Cookie(http);
        var context = service.ContextOf(attempt);
        if (context is { Kind: ContextKind.Device })
        {
            // A device approval is a second, deliberate step on its own page.
            return Results.Redirect("/device?user_code=" + Uri.EscapeDataString(context.Value));
        }

        var finished = await service.CompleteAsync(attempt, http.RequestAborted);
        if (!finished.Ok)
        {
            return finished.Reason == Refusal.Held
                ? Html(Pages.Held(), 403)
                : Html(Pages.Error("Sign-in not completed", "Start again."), 403);
        }

        ClearCookie(http, options);
        return finished.RedirectUrl is { } to && Uri.TryCreate(to, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? Results.Redirect(uri.AbsoluteUri) : Html(Pages.Done());
    }

    private static string RefusalText(SignUpVerdict verdict, string contact)
    {
        var text = verdict == SignUpVerdict.BlockedIp
            ? "We cannot provide the service to sign-ups from where your connection appears to be. If this is a mistake, for example because of a VPN, try again without it"
            : "We cannot provide the service in or for the country or region you stated";
        return contact.Length > 0 ? $"{text}, or write to {contact}." : text + ".";
    }

    private static Ticks TicksOf(Microsoft.AspNetCore.Http.IFormCollection form) => new(form["terms"] == "yes", form["s1"] == "yes", form["s2"] == "yes");

    private static string FactsMessage(FactsError? error) => error switch
    {
        FactsError.Name => "Please enter your name.",
        FactsError.Organisation => "Enter the organisation, or tick that you sign up as an individual (not both).",
        FactsError.NoCountry => "Please choose the country.",
        FactsError.BadCountry => "That country is not on the list.",
        FactsError.BadRegion => "Please choose the region of Ukraine.",
        _ => "Please check the form.",
    };

    // The address of the client as the proxy reports it (the whole address, for the record; the limits use Network).
    private static IPAddress ClientAddress(HttpContext http)
    {
        var address = http.Connection.RemoteIpAddress ?? IPAddress.None;
        return address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
    }

    private static SignInContext? ContextFrom(string? kind, string? value) => kind switch
    {
        "auth" when value is not null && Id().IsMatch(value) => new SignInContext(ContextKind.AuthRequest, value),
        "device" when value is not null && UserCode().IsMatch(value) => new SignInContext(ContextKind.Device, value),
        "none" or "" or null => SignInContext.None,
        _ => null,
    };

    private static IResult Html(string page, int status = 200) => Results.Content(page, "text/html; charset=utf-8", statusCode: status);

    private static string? Cookie(HttpContext http) => http.Request.Cookies.TryGetValue(CookieName, out var value) ? value : null;

    private static void SetCookie(HttpContext http, LoginOptions options, string value)
        => http.Response.Cookies.Append(CookieName, value, new CookieOptions { HttpOnly = true, Secure = options.CookieSecure, SameSite = SameSiteMode.Lax, Path = "/", MaxAge = options.AttemptLifetime + options.VerifiedLifetime });

    private static void ClearCookie(HttpContext http, LoginOptions options)
        => http.Response.Cookies.Delete(CookieName, new CookieOptions { HttpOnly = true, Secure = options.CookieSecure, SameSite = SameSiteMode.Lax, Path = "/" });

    // A form is accepted only from this page: the browser sends Origin on a post. Without it (an old client, or a request that is not from a browser) the post is refused.
    private static bool SameOrigin(HttpContext http, LoginOptions options)
    {
        var origin = http.Request.Headers.Origin.ToString();
        var expected = string.IsNullOrEmpty(options.PublicUrl) ? $"{http.Request.Scheme}://{http.Request.Host}" : options.PublicUrl.TrimEnd('/');
        return string.Equals(origin, expected, StringComparison.OrdinalIgnoreCase);
    }

    // The network of the client for the limits: the address, or the /64 of an IPv6 address (one household owns a whole /64).
    private static string Network(HttpContext http)
    {
        var address = http.Connection.RemoteIpAddress ?? IPAddress.None;
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var bytes = address.GetAddressBytes();
            Array.Clear(bytes, 8, 8);
            address = new IPAddress(bytes);
        }

        return address.ToString();
    }

    [GeneratedRegex(@"^[A-Za-z0-9_\-]{1,200}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex Id();

    [GeneratedRegex(@"^[A-Za-z0-9\-]{1,32}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex UserCode();
}
