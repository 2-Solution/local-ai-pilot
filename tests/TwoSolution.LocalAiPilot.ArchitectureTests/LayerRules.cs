using ArchUnitNET.Domain;
using ArchUnitNET.Fluent;
using ArchUnitNET.Loader;
using ArchUnitNET.xUnitV3;
using Shouldly;
using static ArchUnitNET.Fluent.ArchRuleDefinition;
using ArchitectureModel = ArchUnitNET.Domain.Architecture;

namespace TwoSolution.LocalAiPilot.ArchitectureTests;

/// <summary>The layer rules of ADR 0001: Domain and Abstractions depend on no other layer and on no framework for
/// web, HTTP, files or configuration; Application on Domain and Abstractions only; Infrastructure on Abstractions only
/// (never on Application or Host); only the Host composes everything.</summary>
public sealed class LayerRules
{
    static readonly System.Reflection.Assembly DomainAsm = typeof(Domain.Weights).Assembly;
    static readonly System.Reflection.Assembly AbstractionsAsm = typeof(Abstractions.Ports.IInferenceSystem).Assembly;
    static readonly System.Reflection.Assembly ApplicationAsm = typeof(Application.PilotPorts).Assembly;
    static readonly System.Reflection.Assembly InfrastructureAsm = typeof(Infrastructure.Adapters).Assembly;
    static readonly System.Reflection.Assembly HostAsm = typeof(Host.Startup).Assembly;

    static readonly ArchitectureModel Arch = new ArchLoader()
        .LoadAssemblies(DomainAsm, AbstractionsAsm, ApplicationAsm, InfrastructureAsm, HostAsm).Build();

    static readonly IObjectProvider<IType> DomainLayer = Types().That().ResideInAssembly(DomainAsm).As("Domain");
    static readonly IObjectProvider<IType> AbstractionsLayer = Types().That().ResideInAssembly(AbstractionsAsm).As("Abstractions");
    static readonly IObjectProvider<IType> ApplicationLayer = Types().That().ResideInAssembly(ApplicationAsm).As("Application");
    static readonly IObjectProvider<IType> InfrastructureLayer = Types().That().ResideInAssembly(InfrastructureAsm).As("Infrastructure");
    static readonly IObjectProvider<IType> HostLayer = Types().That().ResideInAssembly(HostAsm).As("Host");

    /// <summary>Frameworks the inner layers must not touch: ASP.NET Core, configuration, DI, HTTP, files.</summary>
    static readonly IObjectProvider<IType> Frameworks = Types(true).That()
        .HaveFullNameMatching(@"^(Microsoft\.AspNetCore|Microsoft\.Extensions\.(Configuration|DependencyInjection|Options|Hosting)|System\.Net\.Http|System\.IO\.File|System\.IO\.Directory)")
        .As("web, configuration, HTTP and file frameworks");

    [Fact]
    public void DomainDependsOnNoOtherLayer()
        => Types().That().Are(DomainLayer).Should().NotDependOnAny(AbstractionsLayer).AndShould().NotDependOnAny(ApplicationLayer)
                  .AndShould().NotDependOnAny(InfrastructureLayer).AndShould().NotDependOnAny(HostLayer).Check(Arch);

    [Fact]
    public void DomainUsesNoFramework() => Types().That().Are(DomainLayer).Should().NotDependOnAny(Frameworks).Check(Arch);

    [Fact]
    public void AbstractionsDependOnNoOtherLayer()
        => Types().That().Are(AbstractionsLayer).Should().NotDependOnAny(DomainLayer).AndShould().NotDependOnAny(ApplicationLayer)
                  .AndShould().NotDependOnAny(InfrastructureLayer).AndShould().NotDependOnAny(HostLayer).Check(Arch);

    [Fact]
    public void AbstractionsUseNoFramework() => Types().That().Are(AbstractionsLayer).Should().NotDependOnAny(Frameworks).Check(Arch);

    [Fact]
    public void ApplicationDependsOnlyOnDomainAndAbstractions()
        => Types().That().Are(ApplicationLayer).Should().NotDependOnAny(InfrastructureLayer).AndShould().NotDependOnAny(HostLayer)
                  .AndShould().NotDependOnAny(Frameworks).Check(Arch);

    [Fact]
    public void InfrastructureDependsOnlyOnAbstractions()
        => Types().That().Are(InfrastructureLayer).Should().NotDependOnAny(DomainLayer).AndShould().NotDependOnAny(ApplicationLayer)
                  .AndShould().NotDependOnAny(HostLayer).Check(Arch);

    [Fact]
    public void HostHasARealStartupWithConfigureServicesAndConfigure()
    {
        var startup = typeof(Host.Startup);
        startup.GetMethod("ConfigureServices").ShouldNotBeNull();
        startup.GetMethod("Configure").ShouldNotBeNull();
    }

    /// <summary>The checker finds violations: the Host composes the Infrastructure, so the (deliberately wrong) rule
    /// "the Host must not depend on the Infrastructure" has violations. Guards against rules that pass because they
    /// select nothing.</summary>
    [Fact]
    public void AViolationIsDetected()
    {
        var wrong = Types().That().Are(HostLayer).Should().NotDependOnAny(InfrastructureLayer);
        wrong.HasNoViolations(Arch).ShouldBeFalse();
        Should.Throw<Exception>(() => wrong.Check(Arch));
    }

    [Fact]
    public void EveryLayerHasTypes()
    {
        foreach (var layer in new[] { DomainLayer, AbstractionsLayer, ApplicationLayer, InfrastructureLayer, HostLayer })
            layer.GetObjects(Arch).ShouldNotBeEmpty(layer.Description);
    }
}
