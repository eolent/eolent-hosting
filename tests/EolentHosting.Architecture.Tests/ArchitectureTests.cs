using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Eolent.Architecture;

namespace EolentHosting.Architecture.Tests;

/// <summary>The architecture rules of Eolent modules (ADR 0004 and 0009) applied to this solution. They pass today and fail the pull request that breaks them.</summary>
public sealed class ArchitectureTests
{
    private static readonly ArchitectureOptions Options = new() { Prefix = "EolentHosting", HostProjects = ["EolentHosting.Host", "EolentHosting.HostMulti", "EolentHosting.Login", "EolentHosting.LoginGate", "EolentHosting.Operator"], SolutionTestProjects = ["EolentHosting.Architecture.Tests"] };
    private static readonly ArchitectureChecks Rules = new(Options);
    private static readonly string Root = ProjectGraph.FindRoot("EolentHosting.slnx");
    private static readonly ProjectGraph Graph = ProjectGraph.Load(Root, Options);

    private static string RulesFolder => typeof(ArchitectureTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(static a => a.Key == "EolentLayerRulesFolder").Value
        ?? throw new InvalidOperationException("The rules folder of the Eolent.Architecture package is not known.");

    // The failure lists every problem in full: Assert.Empty shortens the items of the collection it prints.
    private static void NoProblems(IEnumerable<string> problems)
    {
        var list = problems.ToList();
        Assert.True(list.Count == 0, Environment.NewLine + string.Join(Environment.NewLine, list));
    }

    [Fact]
    public void The_graph_is_not_empty_so_no_rule_passes_vacuously()
    {
        Assert.NotEmpty(Graph.Sources);
    }

    [Fact]
    public void Projects_follow_the_naming_and_folder_layout()
    {
        NoProblems(Rules.Layout(Graph));
    }

    [Fact]
    public void Project_references_point_inward_and_between_modules_only_through_Contracts()
    {
        NoProblems(Rules.References(Graph));
    }

    // The operator is a process of its own (modules, section 4): it knows the Console through the Contracts of the applications module and nothing else, so that the Console's rules, data and code
    // cannot come into the process that holds the key to the servers. And the Console, in turn, never references the operator.
    [Fact]
    public void The_operator_uses_nothing_of_the_console_but_the_contracts_and_the_console_does_not_use_the_operator()
    {
        var problems = new List<string>();
        var operatorReferences = References(Path.Combine(Root, "src", "EolentHosting.Operator", "EolentHosting.Operator.csproj"));
        problems.AddRange(operatorReferences.Where(static r => r != "EolentHosting.Applications.Contracts").Select(static r => $"EolentHosting.Operator references {r}"));
        Assert.Contains("EolentHosting.Applications.Contracts", operatorReferences);

        // Listed as a host, the operator escapes the rules of a module's own projects (they would let it reference only the layers of a module). So what they would have checked is checked here:
        // it uses no package of Eolent either, and it is the Contracts it references and no module's package, Domain or Infrastructure.
        var packages = System.Xml.Linq.XDocument.Load(Path.Combine(Root, "src", "EolentHosting.Operator", "EolentHosting.Operator.csproj")).Descendants("PackageReference").Select(static e => (string?)e.Attribute("Include") ?? string.Empty);
        problems.AddRange(packages.Where(static p => p.StartsWith("Eolent", StringComparison.OrdinalIgnoreCase)).Select(static p => $"EolentHosting.Operator references the package {p}"));
        foreach (var project in Directory.GetFiles(Path.Combine(Root, "src"), "*.csproj", SearchOption.AllDirectories).Where(static p => !p.Contains("EolentHosting.Operator", StringComparison.Ordinal)))
        {
            problems.AddRange(References(project).Where(static r => r == "EolentHosting.Operator").Select(_ => $"{Path.GetFileNameWithoutExtension(project)} references EolentHosting.Operator"));
        }

        NoProblems(problems);
    }

    private static List<string> References(string project)
        => [.. System.Xml.Linq.XDocument.Load(project).Descendants("ProjectReference").Select(static e => Path.GetFileNameWithoutExtension(((string?)e.Attribute("Include") ?? string.Empty).Replace('\\', '/')))];

    [Fact]
    public void A_module_declares_in_its_manifest_every_module_it_uses()
    {
        NoProblems(Rules.DeclaredDependencies(Graph));
    }

    [Fact]
    public void Layer_projects_reference_no_package_or_framework_their_layer_bans()
    {
        NoProblems(Rules.Packages(Graph, RulesFolder));
    }

    // Examines every layer assembly that the test project can see (it references every project under src): the types must depend on no namespace their layer bans.
    [Fact]
    public void Compiled_layer_types_depend_on_no_namespace_their_layer_bans()
    {
        var failures = new List<string>();
        foreach (var file in Directory.GetFiles(AppContext.BaseDirectory, "EolentHosting.*.dll"))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            var (kind, _, layer) = Rules.Classify(name);
            if (kind != "layer")
            {
                continue;
            }

            failures.AddRange(TypeRules.Violations(Assembly.LoadFrom(file), LayerRules.Load(RulesFolder, layer)).Select(type => $"{name}: {type} depends on a namespace the {layer} layer bans"));
        }

        NoProblems(failures);
    }

    [Fact]
    public void The_multi_tenant_host_has_the_same_modules_as_the_single_host_and_the_tenants_module_in_addition()
    {
        static string[] Modules(string host) => System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(Path.Combine(Root, "src", host, "Program.cs")), @"AddModule\(new (\w+)\(\)\)").Select(static m => m.Groups[1].Value).Order().ToArray();

        Assert.Equal(Modules("EolentHosting.Host").Append("TenantsModule").Order(), Modules("EolentHosting.HostMulti"));
    }

    [Fact]
    public void The_multi_tenant_host_migrations_are_those_of_the_single_host_followed_by_AddTenants()
    {
        static string[] Ids(string host) => Directory.GetFiles(Path.Combine(Root, "src", host, "Migrations", "PostgreSql"), "2*.cs").Where(static f => !f.EndsWith(".Designer.cs", StringComparison.Ordinal)).Select(static f => Path.GetFileNameWithoutExtension(f)).Order().ToArray();

        Assert.Equal(Ids("EolentHosting.Host"), Ids("EolentHosting.HostMulti").Where(static n => !n.EndsWith("_AddTenants", StringComparison.Ordinal)));
        Assert.Single(Ids("EolentHosting.HostMulti"), static n => n.EndsWith("_AddTenants", StringComparison.Ordinal));
    }
}
