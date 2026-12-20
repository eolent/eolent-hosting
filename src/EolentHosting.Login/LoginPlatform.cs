using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Eolent.Audit.Api;
using Eolent.Jobs.Api;
using Eolent.Kernel.AspNetCore;
using Eolent.Kernel.Authorization;
using Eolent.Kernel.Data;
using Eolent.Kernel.Data.PostgreSql;
using Eolent.Kernel.Http;
using Eolent.Kernel.Jobs;
using Eolent.Kernel.Modules;
using Eolent.Kernel.Persistence;
using Eolent.Kernel.Settings;
using Eolent.Mail.Api;
using Eolent.Mail.Application;
using Eolent.Settings.Api;
using EolentHosting.Login.SignIn;
using EolentHosting.Login.SignUp;
using EolentHosting.Login.SignUp.Screening;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace EolentHosting.Login;

/// <summary>The Eolent side of the page: the mail module (queue, dispatcher, SMTP to the relay) with the settings and the jobs it needs, and a database for them.</summary>
public static class LoginPlatform
{
    /// <summary>Adds the mail module and what it needs, and replaces the page's mailer with the one that queues through it.</summary>
    public static IServiceCollection AddLoginPlatform(this IServiceCollection services, IConfiguration configuration)
    {
        var connection = configuration["APP_CONNECTION"] ?? throw new InvalidOperationException("Set APP_CONNECTION to the PostgreSQL connection string of the login page's database.");
        services.AddEolent(modules =>
        {
            // The settings and the jobs record what they change; the audit module keeps it.
            modules.AddModule(new AuditModule());
            modules.AddModule(new SettingsModule());
            modules.AddModule(new JobsModule());
            // The relay's certificate comes from the server's own authority, which publishes no revocation list: Login:Mail:CheckCertificateRevocation=false switches the check off for it (chain, name and STARTTLS stay required).
            var check = !bool.TryParse(configuration["Login:Mail:CheckCertificateRevocation"], out var parsed) || parsed;
            modules.AddModule(new MailModule(new MailOptions { CheckCertificateRevocation = check }));
        });
        // The sign-in mail is a host message: the page has no tenants. The built-in tenant of a single deployment is what the platform needs to start.
        services.AddEolentTenancy(configuration.GetSection("Eolent:Tenancy"));
        services.AddEolentAuthorization();
        // Nobody holds a permission here: the page has no operations behind a login, and the platform needs a store of grants to start.
        services.AddSingleton<IGrantStore, NoGrants>();
        services.AddSingleton<IFeatureOverrideStore, InMemoryFeatureOverrideStore>();
        services.AddEolentSettings();
        services.AddEolentJobs(options => configuration.GetSection("Jobs").Bind(options));
        services.AddEolentDataProtection(configuration);
        // The relay is on a private network: Eolent:OutgoingAddresses:Clients:mail:AllowedNetworks names exactly its address and nothing wider (the address check stays on, with no exemption).
        services.AddEolentOutgoingAddresses(configuration);
        services.AddEolentData<LoginContext>((_, options) => options.UseEolentPostgreSql(connection));
        services.AddEolentAudit();
        services.AddEolentOutbox(options => configuration.GetSection("Outbox").Bind(options));
        services.AddSingleton<ICodeMailer, MailCodeMailer>();
        services.AddHostedService<BlockedListRechecker>();
        services.AddHostedService<ScreeningRechecker>();
        services.AddSingleton<IScreeningCases, EfScreeningCases>();
        // The facts of each account and the append-only records are kept in the page's database (these replace the in-memory defaults of the page).
        services.AddSingleton<EfSignUpStore>();
        services.AddSingleton<ISignUpStore>(provider => provider.GetRequiredService<EfSignUpStore>());
        services.AddSingleton<IComplianceLog>(provider => provider.GetRequiredService<EfSignUpStore>());
        services.AddHostedService<MailSettingsSeeder>();
        return services;
    }

    private sealed class NoGrants : IGrantStore
    {
        public Task<Grants> GetGrantsAsync(Guid principalId, Guid? tenantId, CancellationToken cancellationToken) => Task.FromResult(Grants.None);
    }

    // Puts the page's mail settings (the relay and the sender) into the settings of the mail module, at the host level, each time the page starts; the configuration is the one source.
    private sealed class MailSettingsSeeder(IServiceScopeFactory scopes, IOptions<LoginOptions> options) : IHostedService
    {
        public async Task StartAsync(CancellationToken cancellationToken)
        {
            var mail = options.Value.Mail;
            await using var scope = scopes.CreateAsyncScope();
            var settings = scope.ServiceProvider.GetRequiredService<ISettings>();
            await settings.SetAsync(MailSettings.Host, SettingLevel.Global, mail.Host, cancellationToken: cancellationToken);
            await settings.SetAsync(MailSettings.Port, SettingLevel.Global, mail.Port, cancellationToken: cancellationToken);
            await settings.SetAsync(MailSettings.Security, SettingLevel.Global, mail.Security, cancellationToken: cancellationToken);
            await settings.SetAsync(MailSettings.SenderAddress, SettingLevel.Global, mail.SenderAddress, cancellationToken: cancellationToken);
            await settings.SetAsync(MailSettings.SenderName, SettingLevel.Global, mail.SenderName, cancellationToken: cancellationToken);
            if (!string.IsNullOrEmpty(mail.User))
            {
                await settings.SetAsync(MailSettings.User, SettingLevel.Global, mail.User, cancellationToken: cancellationToken);
                var password = !string.IsNullOrEmpty(mail.Password) ? mail.Password : !string.IsNullOrEmpty(mail.PasswordFile) ? (await File.ReadAllTextAsync(mail.PasswordFile, cancellationToken)).Trim() : string.Empty;
                await settings.SetAsync(MailSettings.Password, SettingLevel.Global, password, cancellationToken: cancellationToken);
            }
            else
            {
                // The configuration is the one source: a login removed from it must not stay stored from an earlier start.
                await settings.RemoveAsync(MailSettings.User, SettingLevel.Global, cancellationToken: cancellationToken);
                await settings.RemoveAsync(MailSettings.Password, SettingLevel.Global, cancellationToken: cancellationToken);
            }

            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().CommitAsync(cancellationToken);
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
