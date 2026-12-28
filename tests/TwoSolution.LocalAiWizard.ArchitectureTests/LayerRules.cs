using ArchUnitNET.Domain;
using ArchUnitNET.Fluent;
using ArchUnitNET.Loader;
using ArchUnitNET.xUnitV3;
using Shouldly;
using static ArchUnitNET.Fluent.ArchRuleDefinition;
using ArchitectureModel = ArchUnitNET.Domain.Architecture;

namespace TwoSolution.LocalAiWizard.ArchitectureTests;

/// <summary>The layer rules of ADR 0001: Domain and Abstractions depend on no other layer and on no framework for
/// web, HTTP, files or configuration; Application on Domain and Abstractions only; Infrastructure on Abstractions only
/// (never on Application or Host); only the Host composes everything.</summary>
public sealed class LayerRules
{
    static readonly System.Reflection.Assembly DomainAsm = typeof(Domain.Weights).Assembly;
    static readonly System.Reflection.Assembly AbstractionsAsm = typeof(Abstractions.Ports.IInferenceSystem).Assembly;
    static readonly System.Reflection.Assembly ApplicationAsm = typeof(Application.WizardPorts).Assembly;
    static readonly System.Reflection.Assembly InfrastructureAsm = typeof(Infrastructure.Adapters).Assembly;
    static readonly System.Reflection.Assembly HostAsm = typeof(Host.Startup).Assembly;
    static readonly System.Reflection.Assembly LibraryAsm = typeof(LocalAiWizard.LocalAiWizardServiceCollectionExtensions).Assembly;
    static readonly System.Reflection.Assembly ClientAsm = typeof(Client.LocalAiWizardClient).Assembly;

    static readonly ArchitectureModel Arch = new ArchLoader()
        .LoadAssemblies(DomainAsm, AbstractionsAsm, ApplicationAsm, InfrastructureAsm, LibraryAsm, ClientAsm, HostAsm).Build();

    static readonly IObjectProvider<IType> DomainLayer = Types().That().ResideInAssembly(DomainAsm).As("Domain");
    static readonly IObjectProvider<IType> AbstractionsLayer = Types().That().ResideInAssembly(AbstractionsAsm).As("Abstractions");
    static readonly IObjectProvider<IType> ApplicationLayer = Types().That().ResideInAssembly(ApplicationAsm).As("Application");
    static readonly IObjectProvider<IType> InfrastructureLayer = Types().That().ResideInAssembly(InfrastructureAsm).As("Infrastructure");
    static readonly IObjectProvider<IType> HostLayer = Types().That().ResideInAssembly(HostAsm).As("Host");
    static readonly IObjectProvider<IType> LibraryLayer = Types().That().ResideInAssembly(LibraryAsm).As("Library");
    static readonly IObjectProvider<IType> ClientLayer = Types().That().ResideInAssembly(ClientAsm).As("Client");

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

    /// <summary>Logging (ADR 0010): the Domain stays pure (no logging at all); Application and Infrastructure log through
    /// Microsoft.Extensions.Logging's ILogger only; Serilog is configured by the Host alone.</summary>
    static readonly IObjectProvider<IType> LoggingFrameworks = Types(true).That().HaveFullNameMatching(@"^(Microsoft\.Extensions\.Logging|Serilog)\.")
        .As("logging frameworks");
    static readonly IObjectProvider<IType> Serilog = Types(true).That().HaveFullNameMatching(@"^Serilog\.").As("Serilog");

    [Fact]
    public void DomainDoesNotLog() => Types().That().Are(DomainLayer).Should().NotDependOnAny(LoggingFrameworks).Check(Arch);

    [Fact]
    public void OnlyTheHostKnowsSerilog()
        => Types().That().Are(ApplicationLayer).Or().Are(InfrastructureLayer).Or().Are(AbstractionsLayer).Should().NotDependOnAny(Serilog).Check(Arch);

    /// <summary>The logging selectors match something: the Host does use Serilog, so the inverse rule has violations.</summary>
    [Fact]
    public void TheLoggingRulesSelectRealTypes()
    {
        Types().That().Are(HostLayer).Should().NotDependOnAny(Serilog).HasNoViolations(Arch).ShouldBeFalse();
        Types().That().Are(ApplicationLayer).Should().NotDependOnAny(LoggingFrameworks).HasNoViolations(Arch).ShouldBeFalse();
    }

    /// <summary>Persistence (ADR 0011): only Infrastructure talks to the database through EF Core; Domain, Abstractions
    /// and Application see the IStateStore port only.</summary>
    static readonly IObjectProvider<IType> DatabaseFrameworks = Types(true).That()
        .HaveFullNameMatching(@"^(Microsoft\.EntityFrameworkCore|Microsoft\.Data\.Sqlite|Npgsql)").As("database frameworks");

    [Fact]
    public void OnlyInfrastructureKnowsTheDatabase()
        => Types().That().Are(DomainLayer).Or().Are(AbstractionsLayer).Or().Are(ApplicationLayer).Should().NotDependOnAny(DatabaseFrameworks).Check(Arch);

    [Fact]
    public void TheDatabaseRuleSelectsRealTypes()
        => Types().That().Are(InfrastructureLayer).Should().NotDependOnAny(DatabaseFrameworks).HasNoViolations(Arch).ShouldBeFalse();

    [Fact]
    public void HostHasARealStartupWithConfigureServicesAndConfigure()
    {
        var startup = typeof(Host.Startup);
        startup.GetMethod("ConfigureServices").ShouldNotBeNull();
        startup.GetMethod("Configure").ShouldNotBeNull();
    }

    /// <summary>The library and the client (ADR 0019) never reference the Host: the library is the composition of
    /// the layers, the client only speaks the REST API; both must stay usable without the service.</summary>
    [Fact]
    public void LibraryAndClientNeverReferenceTheHost()
        => Types().That().Are(LibraryLayer).Or().Are(ClientLayer).Should().NotDependOnAny(HostLayer).Check(Arch);

    [Fact]
    public void TheLibraryAndClientRulesSelectRealTypes()
    {
        LibraryLayer.GetObjects(Arch).ShouldNotBeEmpty();
        ClientLayer.GetObjects(Arch).ShouldNotBeEmpty();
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
