using System.Collections.Generic;

namespace EolentHosting.Operator.Rendering;

/// <summary>
/// The closed set of what the Compose file of an application can hold (PRD, F2). There is no field for a port, a mount, a device, a network other than the application's own, a label, a command that the
/// renderer does not write itself or a capability: what has no field cannot be asked for.
/// </summary>
/// <param name="Project">The name of the Compose project.</param>
/// <param name="Application">The application's short name; each service is also known in the network as <c>&lt;application&gt;-&lt;service&gt;</c>, which is how the proxy reaches it.</param>
/// <param name="Network">The name of the application's network.</param>
/// <param name="NetworkIsShared">The network exists already and is shared (trial): the file only names it as external.</param>
/// <param name="KeysVolume">The name of the volume of the key ring.</param>
/// <param name="Services">The services, in the order of the file.</param>
internal sealed record ComposeModel(string Project, string Application, string Network, bool NetworkIsShared, string KeysVolume, IReadOnlyList<ServiceModel> Services);

/// <summary>One service with the limits of A7. Every one of them is written for every service, so a service without a limit cannot exist.</summary>
/// <param name="Name">The name of the service.</param>
/// <param name="Image">The image, by digest.</param>
/// <param name="Command">The arguments of the image's own entry point; empty for the image's default.</param>
/// <param name="Profile">The profile that keeps <c>up</c> from starting it; null for none.</param>
/// <param name="Restart">The restart policy.</param>
/// <param name="User">The user and group.</param>
/// <param name="Memory">The memory limit, with the unit.</param>
/// <param name="Cpus">The processors.</param>
/// <param name="Processes">The most processes.</param>
/// <param name="Tmpfs">The folders in memory, with their options. They count towards <paramref name="Memory"/>.</param>
/// <param name="Environment">The names of the variables, which the stack's environment gives their values.</param>
/// <param name="KeysMount">Whether the key ring's volume is mounted, writable: the only lasting place.</param>
/// <param name="HealthCheck">The health check of the image's own, when the image has none; null otherwise.</param>
internal sealed record ServiceModel(
    string Name,
    string Image,
    IReadOnlyList<string> Command,
    string? Profile,
    string Restart,
    string User,
    string Memory,
    string Cpus,
    int Processes,
    IReadOnlyList<string> Tmpfs,
    IReadOnlyList<string> Environment,
    bool KeysMount,
    string? HealthCheck);
