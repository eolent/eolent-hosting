using System;
using Eolent.Kernel.Data;
using Eolent.Kernel.Modules;
using Eolent.Kernel.Settings;
using EolentHosting.Applications.Application;
using EolentHosting.Applications.Application.Uploads;
using EolentHosting.Applications.Contracts;
using EolentHosting.Applications.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace EolentHosting.Applications.Api;

/// <summary>
/// The Applications module. Add it with <c>builder.AddModule(new ApplicationsModule())</c>; the application's context must be given the module's model (<c>IModuleModel</c>), which this registers.
/// Map the operations with <c>endpoints.MapEolentApplications()</c> and call <c>AddEolentListQueries()</c> for their cursors.
/// </summary>
public sealed class ApplicationsModule : EolentModule
{
    /// <inheritdoc />
    public override void ConfigureServices(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IModuleModel, ApplicationsModel>());
        services.TryAddScoped<IHostedApplicationStore, EfHostedApplicationStore>();
        services.TryAddScoped<IApplicationPartsStore, EfHostedApplicationStore>();
        services.TryAddScoped<InstallationSettings>();
        services.TryAddScoped<GeneratedSecrets>();
        services.TryAddScoped<HostedApplicationService>();
        services.TryAddScoped<ApplicationPartsService>();
        services.TryAddSingleton<UploadSlots>();
        services.TryAddSingleton<IUploadFiles, FolderUploadFiles>();
        services.TryAddScoped<ISourceUploadStore, EfSourceUploadStore>();
        services.TryAddScoped<UploadService>();

        // The values of the secrets are protected per row; the host needs AddEolentDataProtection (hub ADR 0026).
        services.AddEolentSecretColumn(ApplicationSecrets.Value);

        // Other modules use this one only through its Contracts project (ADR 0009).
        services.TryAddScoped<IHostedApplicationLookup>(static provider => provider.GetRequiredService<HostedApplicationService>());
    }
}
