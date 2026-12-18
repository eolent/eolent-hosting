using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace EolentHosting.Operator.Proxy;

/// <summary>
/// The build arguments that send a build through the egress proxy's build listener (egress block plan, slice E5). A build runs code of the upload (MSBuild targets, npm install scripts, the web build
/// script); the builder has no route out of its own network, and the only way out is this proxy, which lets through <c>CONNECT host:443</c> to the hosts of a fixed list of builds. The arguments are the
/// predefined proxy arguments of Docker builds, which are not kept in the history of the image and do not change its cache.
/// </summary>
public static partial class BuildProxyArguments
{
    /// <summary>The arguments for <c>docker buildx build</c>.</summary>
    /// <param name="proxy">The build listener of the egress proxy as the builder reaches it, <c>host:port</c>: a lower-case name or an IPv4 address (the builder's build steps have no resolver of the network's own), and a port from 1 to 65535.</param>
    /// <exception cref="ArgumentException">The value is not <c>host:port</c> as described. The message never quotes the value.</exception>
    public static IReadOnlyList<string> For(string proxy)
    {
        ArgumentNullException.ThrowIfNull(proxy);
        if (!AddressPattern().IsMatch(proxy) || int.Parse(proxy[(proxy.LastIndexOf(':') + 1)..], CultureInfo.InvariantCulture) is < 1 or > 65535)
        {
            throw new ArgumentException("The address of the build proxy is not host:port with a port from 1 to 65535.", nameof(proxy));
        }

        var url = "http://" + proxy;
        List<string> arguments = [];
        foreach (var (name, value) in new[]
        {
            ("HTTP_PROXY", url), ("HTTPS_PROXY", url), ("NO_PROXY", Local),
            ("http_proxy", url), ("https_proxy", url), ("no_proxy", Local),
        })
        {
            arguments.Add("--build-arg");
            arguments.Add(name + "=" + value);
        }

        return arguments;
    }

    private const string Local = "localhost,127.0.0.1";

    [GeneratedRegex(@"^[a-z0-9]([a-z0-9.-]{0,251}[a-z0-9])?:[0-9]{1,5}\z", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex AddressPattern();
}
