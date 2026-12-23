using System;
using Eolent.Kernel.Data;
using Eolent.Kernel.Jobs;
using Eolent.Kernel.Modules;
using Eolent.Kernel.Settings;
using EolentHosting.Applications.Application;
using EolentHosting.Applications.Application.Deployments;
using EolentHosting.Applications.Application.Tasks;
using EolentHosting.Applications.Application.Uploads;
using EolentHosting.Applications.Contracts;
using EolentHosting.Applications.Domain;
using EolentHosting.Applications.Infrastructure;
using Microsoft.Extensions.Configuration;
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

        // Releases, deployments and the queue of the operator.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IModuleModel, DeploymentModel>());
        services.TryAddScoped<IDeploymentStore, EfDeploymentStore>();
        services.TryAddScoped<IOperatorTaskStore, EfOperatorTaskStore>();
        services.TryAddScoped<SecretText>();
        services.TryAddScoped<OperatorTaskService>();
        services.TryAddScoped<IServerReportStore, EfServerReportStore>();
        services.TryAddScoped<OperatorReportService>();
        services.TryAddScoped<OperatorSourceService>();
        services.TryAddScoped<IOperatorTasks>(static provider => provider.GetRequiredService<OperatorTaskService>());
        services.TryAddScoped<DeploymentService>();
        services.TryAddScoped<RetentionService>();
        services.TryAddScoped<RoutingRequests>();
        services.TryAddScoped<EgressRequests>();
        services.TryAddScoped(static provider => new EgressList(
            provider.GetRequiredService<IHostedApplicationStore>(),
            provider.GetRequiredService<IApplicationPartsStore>(),
            provider.GetRequiredService<InstallationSettings>(),
            EgressHosts.HostOf(provider.GetRequiredService<IConfiguration>()["Authentication:Authority"])));
        services.TryAddScoped<DomainChecks>();
        services.TryAddSingleton<RoutingMemory>();
        services.TryAddScoped<RoutingReconciler>();
        services.TryAddEnumerable([
            ServiceDescriptor.Scoped<IOperatorTaskHandler, BuildHandler>(),
            ServiceDescriptor.Scoped<IOperatorTaskHandler, DeployHandler>(),
            ServiceDescriptor.Scoped<IOperatorTaskHandler, StartHandler>(),
            ServiceDescriptor.Scoped<IOperatorTaskHandler, StopHandler>(),
            ServiceDescriptor.Scoped<IOperatorTaskHandler, PruneHandler>(),
            ServiceDescriptor.Scoped<IOperatorTaskHandler, RemovalHandler>(),
            ServiceDescriptor.Scoped<IOperatorTaskHandler, RoutingHandler>(),
            ServiceDescriptor.Scoped<IOperatorTaskHandler, DomainCheckHandler>(),
            ServiceDescriptor.Scoped<IOperatorTaskHandler, EgressHandler>(),
        ]);
        services.TryAddSingleton<WatchStart>();
        services.TryAddSingleton<IOperatorDispatcher, OperatorDispatcher>();
        services.TryAddSingleton<ICleanUp, CleanUp>();
        services.AddEolentJob<EndLostTasksJob>(EndLostTasksJob.Name);
        services.AddEolentJob<PruneReleasesJob>(PruneReleasesJob.Name);
        services.AddEolentJob<CheckDomainsJob>(CheckDomainsJob.Name);
        services.AddEolentJob<ReconcileRoutingJob>(ReconcileRoutingJob.Name);

        // The values of the secrets are protected per row; the host needs AddEolentDataProtection (hub ADR 0026).
        services.AddEolentSecretColumn(ApplicationSecrets.Value);

        // Other modules use this one only through its Contracts project (ADR 0009).
        services.TryAddScoped<IHostedApplicationLookup>(static provider => provider.GetRequiredService<HostedApplicationService>());
    }
}
