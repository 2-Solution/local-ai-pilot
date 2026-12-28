using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Shouldly;
using TwoSolution.LocalAiWizard.Abstractions.Contracts;
using TwoSolution.LocalAiWizard.Client;

namespace TwoSolution.LocalAiWizard.Tests;

/// <summary>UC-54 Typed client for the service (ADR 0019). The client speaks the real Startup in memory: the
/// proposal round trip, the selection round trip, the error mapping (a 400 becomes a
/// <see cref="LocalAiWizardApiException"/> with the service's stable code) and the Bearer key.</summary>
[Collection(WizardFactory.OneHostAtATime)]
public sealed class ClientTests : IDisposable
{
    readonly WizardFactory app = new();
    public void Dispose() => app.Dispose();
    static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The client over the factory's own handler (no real network, no TLS): the TestServer answers
    /// in-process.</summary>
    LocalAiWizardClient Client() => new(app.CreateClient(), new Uri("http://localhost"), WizardFactory.Key);

    [Fact]
    public async Task TheProposalRoundTripCarriesTheConstraints()
    {
        using var c = Client();
        // (placement, gpu_gb, ram_gb, gpus): 8 lands on the GPU budget
        var p = await c.GetProposalAsync(new ConstraintsRequest("ram", 8, null, null) { Concurrency = 4 }, Ct);
        p.Limits!.Placement.ShouldBe("ram");
        p.Limits.RequestedGpuGb.ShouldBe(8, "the query's gpu_gb reaches the limits echo");
        p.Plan.ShouldNotBeNull();
        p.ProposalId.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task TheSelectionRoundTripStoresAndReturnsTheSelection()
    {
        using var c = Client();
        var selected = await c.SelectUseCasesAsync(["legal", "nonsense", "programming"], Ct);
        selected.ShouldBe(["legal", "programming"]);          // the unknown id is dropped
        var state = await c.GetStateAsync(Ct);
        state.Selected.ShouldBe(["legal", "programming"]);
        var p = await c.GetProposalAsync(null, Ct);
        p.Usecases.ShouldBe(["legal", "programming"]);        // the proposal follows the selection
    }

    [Fact]
    public async Task ABadRequestBecomesAnApiExceptionWithTheStableCode()
    {
        using var c = Client();
        var e = await Should.ThrowAsync<LocalAiWizardApiException>(() => c.GetProposalAsync(new ConstraintsRequest("cloud"), Ct));
        e.StatusCode.ShouldBe(400);
        e.Error.ShouldBe("placement_invalid");
        e.Message.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task AWrongKeyBecomesAnUnauthorizedApiException()
    {
        using var c = new LocalAiWizardClient(app.CreateClient(), new Uri("http://localhost"), "wrong-key-wrong-key-wrong");
        var e = await Should.ThrowAsync<LocalAiWizardApiException>(() => c.GetStatusAsync(Ct));
        e.StatusCode.ShouldBe(401);
        e.Error.ShouldBe("unauthorized");
    }

    [Fact]
    public async Task TheStatusWrapsHealthAndState()
    {
        using var c = Client();
        var s = await c.GetStatusAsync(Ct);
        s.Health.ShouldNotBeNull();
        s.State.ShouldNotBeNull();
    }

    [Fact]
    public async Task TheUseCaseCatalogComesBack()
    {
        using var c = Client();
        var u = await c.GetUseCasesAsync(Ct);
        u.ShouldNotBeEmpty();
        u.Single(x => x.Id == "programming").Abilities.ShouldNotBeEmpty();
    }

    [Fact]
    public async Task TheClientSendsTheBearerKey()
    {
        using var c = Client();
        (await c.GetStateAsync(Ct)).ShouldNotBeNull();       // no exception: the key was accepted
        var bad = new LocalAiWizardClient(app.CreateClient(), new Uri("http://localhost"), "wrong");
        (await Should.ThrowAsync<LocalAiWizardApiException>(() => bad.GetStateAsync(Ct))).StatusCode.ShouldBe(401);
    }
}