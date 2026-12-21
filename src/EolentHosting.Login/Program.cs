using System;
using System.IO;
using System.Linq;
using System.Net.Http.Headers;
using Eolent.Kernel.Data;
using EolentHosting.Login;
using EolentHosting.Login.SignIn;
using EolentHosting.Login.SignUp;
using EolentHosting.Login.SignUp.Screening;
using EolentHosting.Login.Web;
using EolentHosting.Login.Zitadel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

// `--screen-file` is the one-time (and repeatable) check of a list of accounts against the sanctions lists, run by an operator on local files: it starts nothing and reads no database.
if (args.Contains("--screen-file", StringComparer.Ordinal))
{
    return EolentHosting.Login.SignUp.Screening.ScreenFileCommand.Run(args, Console.Out, Console.Error);
}

// The login page: a platform service of its own (never a customer application). It signs a person in only through the identity provider's session API and holds the key to it.
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddLoginPage(builder.Configuration);
builder.Services.AddLoginPlatform(builder.Configuration);
var app = builder.Build();
app.UseLoginPage();

// `--migrate` (the deployment runs the image with it before the page starts) applies the migrations of the page's database and exits: 0 when it is current, 1 with the reason.
if (args.Contains("--migrate", StringComparer.Ordinal))
{
    try
    {
        await EolentDatabase.MigrateAsync<LoginContext>(app.Services);
        Console.WriteLine("The database is up to date.");
        return 0;
    }
#pragma warning disable CA1031 // The reason goes to the operator whatever it is.
    catch (Exception exception)
#pragma warning restore CA1031
    {
        Console.Error.WriteLine("The migrations were not applied: " + exception.Message);
        return 1;
    }
}

// `--cases` lists the open screening cases (exact first, then the same country, then the score) and `--decide <id> clear|confirm --by <name> --note <reason>` records a person's decision.
if (args.Contains("--cases", StringComparer.Ordinal) || args.Contains("--decide", StringComparer.Ordinal))
{
    return await EolentHosting.Login.SignUp.Screening.CasesCommand.RunAsync(args, app.Services, Console.Out, Console.Error);
}

// `--export <user id>` (or `--export-unattached`) writes the records kept about an account (facts, checks, holds, decisions, acceptances) as JSON to the standard output.
if (args.Contains("--export", StringComparer.Ordinal) || args.Contains("--export-unattached", StringComparer.Ordinal))
{
    return await EolentHosting.Login.SignUp.Screening.ExportCommand.RunAsync(args, app.Services, Console.Out, Console.Error);
}

await app.RunAsync();
return 0;

namespace EolentHosting.Login
{
    /// <summary>The wiring of the page, shared by the program and the tests.</summary>
    public static class LoginWiring
    {
        /// <summary>Adds the page's services. The tests replace <see cref="IZitadelApi"/> and <see cref="ICodeMailer"/>.</summary>
        public static IServiceCollection AddLoginPage(this IServiceCollection services, IConfiguration configuration)
        {
            services.AddOptions<LoginOptions>().Bind(configuration.GetSection("Login"));
            services.AddSingleton(TimeProvider.System);
            services.AddSingleton<LoginMetrics>();
            services.AddSingleton<SignInService>();
            services.AddSingleton<SignUpService>();
            services.AddSingleton<InMemorySignUpStore>();
            services.TryAddSingleton<ISignUpStore>(provider => provider.GetRequiredService<InMemorySignUpStore>());
            services.TryAddSingleton<IComplianceLog>(provider => provider.GetRequiredService<InMemorySignUpStore>());
            services.AddSingleton<ITermsSource>(provider =>
            {
                var options = provider.GetRequiredService<IOptions<LoginOptions>>().Value;
                return string.IsNullOrWhiteSpace(options.TermsFile) ? new NoTerms() : new FileTermsSource(options.TermsFile, options.TermsVersion, provider.GetRequiredService<TimeProvider>());
            });
            services.AddSingleton<PrivacyNotice>(provider =>
            {
                var options = provider.GetRequiredService<IOptions<LoginOptions>>().Value;
                return new PrivacyNotice(string.IsNullOrWhiteSpace(options.PrivacyFile) ? new NoTerms() : new FileTermsSource(options.PrivacyFile, "privacy", provider.GetRequiredService<TimeProvider>()));
            });
            services.AddSingleton<IScreeningLists>(provider =>
            {
                var options = provider.GetRequiredService<IOptions<LoginOptions>>().Value;
                return string.IsNullOrWhiteSpace(options.ScreeningDirectory)
                    ? new NoScreeningLists()
                    : new FileScreeningLists(options.ScreeningDirectory, TimeSpan.FromHours(Math.Max(1, options.ScreeningMaxAgeHours)), null, provider.GetRequiredService<TimeProvider>());
            });
            services.AddSingleton<InMemoryScreeningCases>();
            services.TryAddSingleton<IScreeningCases>(provider => provider.GetRequiredService<InMemoryScreeningCases>());
            services.AddSingleton<ScreeningService>();
            services.AddSingleton<IBlockedCountries>(provider =>
            {
                var path = provider.GetRequiredService<IOptions<LoginOptions>>().Value.BlockedCountriesFile;
                return string.IsNullOrWhiteSpace(path) ? new NoBlockedList() : new FileBlockedCountries(path, provider.GetRequiredService<TimeProvider>());
            });
            services.AddSingleton<IIpCountryLookup>(provider =>
            {
                var path = provider.GetRequiredService<IOptions<LoginOptions>>().Value.IpCountryFile;
                return string.IsNullOrWhiteSpace(path) ? new NoIpCountry() : new FileIpCountry(path, provider.GetRequiredService<TimeProvider>());
            });
            services.AddSingleton<ICodeMailer, NoMailer>();
            services.AddHttpClient<IZitadelApi, ZitadelApi>((provider, http) =>
            {
                var options = provider.GetRequiredService<IOptions<LoginOptions>>().Value;
                if (!Uri.TryCreate(options.ZitadelUrl, UriKind.Absolute, out var url))
                {
                    throw new InvalidOperationException("Set Login:ZitadelUrl to the address of the identity provider's API.");
                }

                http.BaseAddress = url;
                http.Timeout = TimeSpan.FromSeconds(10);
                http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ServiceKey(options));
                if (!string.IsNullOrEmpty(options.ZitadelInstanceHost))
                {
                    http.DefaultRequestHeaders.Add("x-zitadel-instance-host", options.ZitadelInstanceHost);
                }
            });
            services.AddHttpClient(Tenants.ConsoleTenantProvisioner.ZitadelClient, (provider, http) =>
            {
                var options = provider.GetRequiredService<IOptions<LoginOptions>>().Value;
                http.BaseAddress = Uri.TryCreate(options.ZitadelUrl, UriKind.Absolute, out var url) ? url : null;
                http.Timeout = TimeSpan.FromSeconds(10);
                http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ServiceKey(options));
                if (!string.IsNullOrEmpty(options.ZitadelInstanceHost))
                {
                    http.DefaultRequestHeaders.Add("x-zitadel-instance-host", options.ZitadelInstanceHost);
                }
            });
            services.AddHttpClient(Tenants.ConsoleTenantProvisioner.TokenClient, (provider, http) =>
            {
                var options = provider.GetRequiredService<IOptions<LoginOptions>>().Value;
                http.BaseAddress = Uri.TryCreate(options.ZitadelUrl, UriKind.Absolute, out var url) ? url : null;
                http.Timeout = TimeSpan.FromSeconds(10);
                if (!string.IsNullOrEmpty(options.ZitadelInstanceHost))
                {
                    http.DefaultRequestHeaders.Add("x-zitadel-instance-host", options.ZitadelInstanceHost);
                }
            });
            services.AddHttpClient(Tenants.ConsoleTenantProvisioner.ConsoleClient, (provider, http) =>
            {
                var options = provider.GetRequiredService<IOptions<LoginOptions>>().Value;
                http.BaseAddress = Uri.TryCreate(options.TenantsConsoleUrl, UriKind.Absolute, out var url) ? url : null;
                http.Timeout = TimeSpan.FromSeconds(15);
            });
            services.AddSingleton<Tenants.ITenantProvisioner>(provider => provider.GetRequiredService<IOptions<LoginOptions>>().Value.TenantsEnabled
                ? ActivatorUtilities.CreateInstance<Tenants.ConsoleTenantProvisioner>(provider)
                : new Tenants.NoTenants());
            return services;
        }

        /// <summary>Adds the middleware and the routes of the page.</summary>
        public static WebApplication UseLoginPage(this WebApplication app)
        {
            var options = app.Services.GetRequiredService<IOptions<LoginOptions>>().Value;
            if (options.BehindProxy)
            {
                var forwarded = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost, ForwardLimit = 1 };
                forwarded.KnownIPNetworks.Clear();
                forwarded.KnownProxies.Clear();
                app.UseForwardedHeaders(forwarded);
            }

            app.Use(async (context, next) =>
            {
                var headers = context.Response.Headers;
                headers.CacheControl = "no-store";
                headers["Content-Security-Policy"] = "default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; frame-ancestors 'none'";
                headers["X-Content-Type-Options"] = "nosniff";
                // same-origin, not no-referrer: with no-referrer browsers send "Origin: null" on a form post and the origin check refuses it. Nothing is sent to other sites either way.
                headers["Referrer-Policy"] = "same-origin";
                headers["X-Frame-Options"] = "DENY";
                await next();
            });
            app.MapLogin();
            return app;
        }

        private static string ServiceKey(LoginOptions options)
        {
            var key = !string.IsNullOrWhiteSpace(options.ServiceKey) ? options.ServiceKey : !string.IsNullOrWhiteSpace(options.ServiceKeyFile) ? File.ReadAllText(options.ServiceKeyFile) : string.Empty;
            return string.IsNullOrWhiteSpace(key) ? throw new InvalidOperationException("Set Login:ServiceKey or Login:ServiceKeyFile (the service key of this page).") : key.Trim();
        }
    }
}
