using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using EolentHosting.Applications.Contracts;
using EolentHosting.Applications.Domain;

namespace EolentHosting.Applications.Application.Deployments;

/// <summary>The refusals of a deployment.</summary>
public static class DeploymentErrors
{
    /// <summary>Nothing of the application was ever deployed, so there is nothing to start or stop (A4).</summary>
    public const string NothingDeployed = "Applications.Applications.NothingDeployed";

    /// <summary>A required setting is missing (C2).</summary>
    public const string SettingsMissing = "Applications.Deployments.SettingsMissing";

    /// <summary>A rollback to a release that does not know the latest migration of the database (D7): the person has to confirm that the newer migrations only added things.</summary>
    public const string MigrationsNewer = "Applications.Deployments.MigrationsNewer";

    /// <summary>The release is not built, or its images are gone (R4).</summary>
    public const string ReleaseNotBuilt = "Applications.Deployments.ReleaseNotBuilt";

    /// <summary>The release has to be built and its source was deleted (U6).</summary>
    public const string SourceGone = "Applications.Deployments.SourceGone";

    /// <summary>It has ended, or is past its build (D8).</summary>
    public const string NotCancellable = "Applications.Deployments.NotCancellable";

    /// <summary>A setting that is built into the web project changed after the build (C6).</summary>
    public const string WebSettingsChanged = "Applications.Deployments.WebSettingsChanged";

    /// <summary>A secret cannot be read: its key is gone from the key ring.</summary>
    public const string SecretUnreadable = "Applications.Deployments.SecretUnreadable";

    /// <summary>Refuses when a required setting is missing (C2).</summary>
    public static void ThrowIfMissing(HostedApplication application, IReadOnlyList<ApplicationSetting> settings)
    {
        ArgumentNullException.ThrowIfNull(application);
        var missing = ValueNames.Required(application.TenancyMode, application.SignInMode).Where(r => !settings.Any(s => Same(s.Name, r))).ToList();
        if (missing.Count > 0)
        {
            throw ApplicationErrors.Conflict(SettingsMissing, ("names", string.Join(", ", missing)));
        }
    }

    internal static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

/// <summary>The settings that are built into the web project (C6).</summary>
public static class WebValues
{
    /// <summary>What they are now.</summary>
    public static WebSettings Of(IReadOnlyList<ApplicationSetting> settings)
    {
        return new WebSettings(Value(ValueNames.Authority), Value(ValueNames.WebClientId), Value(ValueNames.WebScope));

        string? Value(string name) => settings.FirstOrDefault(s => DeploymentErrors.Same(s.Name, name))?.Value;
    }

    /// <summary>Tells one set of values from another.</summary>
    public static string Digest(WebSettings web)
    {
        ArgumentNullException.ThrowIfNull(web);

        // The length in front of each value, so that no two sets look the same when joined.
        var joined = string.Concat(new[] { web.Authority, web.ClientId, web.Scope }.Select(static v => v is null ? "-;" : $"{v.Length}:{v};"));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(joined)));
    }
}
