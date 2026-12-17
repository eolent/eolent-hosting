using System;
using System.Threading;
using System.Threading.Tasks;
using EolentHosting.Applications.Application.Deployments;
using EolentHosting.Applications.Application.Uploads;
using EolentHosting.Applications.Contracts;
using EolentHosting.Applications.Domain;

namespace EolentHosting.Applications.Application.Tasks;

/// <summary>The source of a build for the operator that has claimed it (T9, T11): the stored archive and its checksum, and nothing else.</summary>
public sealed class OperatorSourceService(IOperatorTaskStore tasks, IDeploymentStore deployments, ISourceUploadStore uploads, IUploadFiles files)
{
    /// <summary>Opens the source, or returns null for everything that is not exactly that: no such task, another kind, not running, another claim token, no release, no file. The reason is not told.</summary>
    public async Task<SourceFile?> OpenAsync(Guid taskId, Guid claimToken, CancellationToken cancellationToken)
    {
        var task = await tasks.FindAsync(taskId, cancellationToken).ConfigureAwait(false);
        if (task is not { Kind: TaskKinds.Build, State: TaskStates.Running, ClaimToken: { } token } || token != claimToken)
        {
            return null;
        }

        var release = await deployments.ReleaseAsync(task.ApplicationId, task.SubjectId, cancellationToken).ConfigureAwait(false);
        if (release is null)
        {
            return null;
        }

        var upload = await uploads.GetAsync(task.ApplicationId, release.UploadId, cancellationToken).ConfigureAwait(false);
        if (upload is not { DeletedAt: null } || !files.Exists(upload.Id))
        {
            return null;
        }

        try
        {
            return new SourceFile(files.OpenRead(upload.Id), upload.Sha256, upload.Bytes);
        }
        catch (System.IO.FileNotFoundException)
        {
            return null;
        }
    }
}
