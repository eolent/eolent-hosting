using System.Linq;
using Eolent.Kernel.Errors;
using EolentHosting.Applications.Domain;
using FluentValidation;

namespace EolentHosting.Applications.Application;

/// <summary>The error codes of the module; <c>module.json</c> declares them and <c>i18n</c> has their texts.</summary>
public static class ApplicationErrors
{
    /// <summary>Another application has the short name (A1, X2).</summary>
    public const string SlugTaken = "Applications.Applications.SlugTaken";

    /// <summary>The modes do not change after the first deployment (A2).</summary>
    public const string ModesFixed = "Applications.Applications.ModesFixed";

    /// <summary>The application is removed.</summary>
    public const string Removed = "Applications.Applications.Removed";

    /// <summary>Another change of the same application was saved first; nothing was saved.</summary>
    public const string Busy = "Applications.Applications.Busy";

    /// <summary>A setting or secret with this name exists.</summary>
    public const string NameTaken = "Applications.Settings.NameTaken";

    /// <summary>The system sets this value itself (C3, C4).</summary>
    public const string Reserved = "Applications.Settings.Reserved";

    /// <summary>The installation cannot make a sign-in client now: no identity provider is set up for it, or it did not answer. Nothing was saved.</summary>
    public const string SignInUnavailable = "Applications.SignIn.Unavailable";

    /// <summary>A hosted sign-in is chosen when the application is made and does not change.</summary>
    public const string SignInFixed = "Applications.SignIn.Fixed";

    /// <summary>The application has as many settings, secrets or domains as it may.</summary>
    public const string TooMany = "Applications.Applications.TooMany";

    /// <summary>The domain belongs to an application already (N2, X2).</summary>
    public const string DomainTaken = "Applications.Domains.Taken";

    /// <summary>The name is under the installation's own root domain (N1).</summary>
    public const string DomainUnderRoot = "Applications.Domains.UnderRoot";

    /// <summary>The installation does not allow domains of an application's own (N2).</summary>
    public const string DomainsNotAllowed = "Applications.Domains.NotAllowed";

    internal static EolentException NoSignInClient() => EolentException.Of(SignInUnavailable, 503);

    internal static EolentException Conflict(string code, params (string Name, object? Value)[] arguments) => EolentException.Of(code, 409, arguments);
}

/// <summary>What a client sends to create an application.</summary>
/// <param name="Name">The display name.</param>
/// <param name="Slug">The short name (A1); it never changes.</param>
/// <param name="TenancyMode">How it separates its tenants (A2); <c>Single</c> when absent.</param>
/// <param name="SignInMode">How people sign in (A2); <c>Oidc</c> when absent.</param>
/// <param name="MemoryMegabytes">The memory limit of its host (A6); the installation's default when absent.</param>
/// <param name="DatabaseMegabytes">The size limit of its database (A8); 5 GB when absent.</param>
/// <param name="AdministratorEmail">The verified address of the first administrator of a hosted application; the creator's own when absent.</param>
public sealed record CreateHostedApplication(string Name, string Slug, string? TenancyMode = null, string? SignInMode = null, int? MemoryMegabytes = null, int? DatabaseMegabytes = null, string? AdministratorEmail = null);

/// <summary>What a client sends to change an application: a JSON Merge Patch, so an absent property is left alone. None of them can be cleared, and the short name is not among them.</summary>
/// <param name="Name">The new display name.</param>
/// <param name="TenancyMode">The new tenancy mode.</param>
/// <param name="SignInMode">The new sign-in mode.</param>
/// <param name="MemoryMegabytes">The new memory limit.</param>
/// <param name="DatabaseMegabytes">The new size limit of the database.</param>
public sealed record UpdateHostedApplication(string? Name = null, string? TenancyMode = null, string? SignInMode = null, int? MemoryMegabytes = null, int? DatabaseMegabytes = null);

/// <summary>The rules of a new application.</summary>
public sealed class CreateHostedApplicationValidator : AbstractValidator<CreateHostedApplication>
{
    /// <summary>The longest display name.</summary>
    public const int NameLength = 100;

    /// <summary>Creates the validator.</summary>
    public CreateHostedApplicationValidator()
    {
        RuleFor(static e => e.Name).NotEmpty().MaximumLength(NameLength);
        RuleFor(static e => e.Slug).NotEmpty().Must(static v => string.IsNullOrEmpty(v) || (ShortNames.IsValid(v) && !ShortNames.Reserved.Contains(v)));
        RuleFor(static e => e.TenancyMode).Must(static v => v is null || TenancyModes.All.Contains(v));
        RuleFor(static e => e.SignInMode).Must(static v => v is null || SignInModes.All.Contains(v));
        RuleFor(static e => e.MemoryMegabytes).Must(static v => v is null or (>= HostedApplication.MinMemoryMegabytes and <= HostedApplication.MaxMemoryMegabytes));
        RuleFor(static e => e.DatabaseMegabytes).Must(static v => v is null or (>= HostedApplication.MinDatabaseMegabytes and <= HostedApplication.MaxDatabaseMegabytes));
    }
}

/// <summary>The same rules for a change.</summary>
public sealed class UpdateHostedApplicationValidator : AbstractValidator<UpdateHostedApplication>
{
    /// <summary>Creates the validator.</summary>
    public UpdateHostedApplicationValidator()
    {
        When(static e => e.Name is not null, () => RuleFor(static e => e.Name!).NotEmpty().MaximumLength(CreateHostedApplicationValidator.NameLength));
        RuleFor(static e => e.TenancyMode).Must(static v => v is null || TenancyModes.All.Contains(v));
        RuleFor(static e => e.SignInMode).Must(static v => v is null || SignInModes.All.Contains(v));
        RuleFor(static e => e.MemoryMegabytes).Must(static v => v is null or (>= HostedApplication.MinMemoryMegabytes and <= HostedApplication.MaxMemoryMegabytes));
        RuleFor(static e => e.DatabaseMegabytes).Must(static v => v is null or (>= HostedApplication.MinDatabaseMegabytes and <= HostedApplication.MaxDatabaseMegabytes));
    }
}
