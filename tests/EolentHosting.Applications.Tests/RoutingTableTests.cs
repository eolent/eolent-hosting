using System;
using System.Collections.Generic;
using System.Linq;
using EolentHosting.Applications.Application.Deployments;
using EolentHosting.Applications.Domain;

namespace EolentHosting.Applications.Tests;

/// <summary>N1, N4 and N5: the table of addresses that the operator gets.</summary>
public sealed class RoutingTableTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);

    private static HostedApplication App(string slug, Guid? release)
    {
        var application = new HostedApplication { Id = Guid.CreateVersion7(), Slug = slug, Name = slug };
        if (release is { } id)
        {
            application.MarkDeployed(id, Now, Now);
        }

        return application;
    }

    private static ApplicationDomain Own(HostedApplication application, string host, bool active)
    {
        var domain = new ApplicationDomain { Id = Guid.CreateVersion7(), ApplicationId = application.Id, HostName = host };
        if (active)
        {
            _ = domain.Seen(Now);
        }

        return domain;
    }

    [Fact]
    public void N1_each_application_that_runs_is_reached_under_the_root_domain_and_one_without_a_release_is_not_routed()
    {
        var shop = App("shop", Guid.CreateVersion7());
        var ghost = App("ghost", null);
        var table = RoutingHandler.Table([shop, ghost], new Dictionary<Guid, bool> { [shop.CurrentReleaseId!.Value] = true }, [], "apps.example.org");
        var route = Assert.Single(table);
        Assert.Equal(("shop.apps.example.org", "shop", "web", (string?)null), (route.Host, route.Application, route.Upstream, route.RedirectTo));
    }

    [Fact]
    public void N3_only_an_active_own_domain_is_routed_and_N5_the_others_redirect_to_the_primary_one()
    {
        var shop = App("shop", Guid.CreateVersion7());
        var pending = Own(shop, "pending.example.com", active: false);
        var active = Own(shop, "shop.example.com", active: true);
        var table = RoutingHandler.Table([shop], new Dictionary<Guid, bool>(), [pending, active], "apps.example.org");

        Assert.Equal(["shop.apps.example.org", "shop.example.com"], table.Select(static r => r.Host).ToArray());
        Assert.All(table, static r => Assert.Equal("host", r.Upstream));

        // Without a chosen own domain the address under the root domain is the primary one.
        Assert.Null(table.Single(static r => r.Host == "shop.apps.example.org").RedirectTo);
        Assert.Equal("shop.apps.example.org", table.Single(static r => r.Host == "shop.example.com").RedirectTo);
    }

    [Fact]
    public void N1_without_a_root_domain_the_own_domains_are_all_there_is_and_the_first_one_is_primary()
    {
        var shop = App("shop", Guid.CreateVersion7());
        var table = RoutingHandler.Table([shop], new Dictionary<Guid, bool>(), [Own(shop, "b.example.com", true), Own(shop, "a.example.com", true)], null);
        Assert.Equal(["a.example.com", "b.example.com"], table.Select(static r => r.Host).ToArray());
        Assert.Null(table[0].RedirectTo);
        Assert.Equal("a.example.com", table[1].RedirectTo);
        Assert.Empty(RoutingHandler.Table([shop], new Dictionary<Guid, bool>(), [], null));
    }
}
