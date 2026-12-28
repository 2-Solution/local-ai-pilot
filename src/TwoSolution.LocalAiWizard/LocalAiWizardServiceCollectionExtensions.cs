using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TwoSolution.LocalAiWizard.Abstractions.Contracts;
using TwoSolution.LocalAiWizard.Abstractions.Ports;
using TwoSolution.LocalAiWizard.Application;
using TwoSolution.LocalAiWizard.Infrastructure;

namespace TwoSolution.LocalAiWizard;

/// <summary>The composition root of the library (ADR 0019): the options, the outbound HTTP clients with their
/// resilience handlers, the adapters behind the ports, the use cases and the background loops - everything the
/// service's Startup registers, minus the HTTP pipeline. A consumer of the library calls
/// `services.AddLocalAiWizard(configuration)`; the service (Host) calls the same code, so there is one
/// composition.</summary>
public static class LocalAiWizardServiceCollectionExtensions
{
    /// <summary>Registers the options (validated at start, reloaded on change), the adapters behind the ports, the use
    /// cases and the background loops (switch rounds, benchmark refresh). The configuration sections are the ones the
    /// service reads (Inference, Chain, HostActions, Data, Database, Sources, SourceSettings, Selection, Resources,
    /// Hardware, Weights, Api, Resilience).</summary>
    public static IServiceCollection AddLocalAiWizard(this IServiceCollection services, IConfiguration configuration)
    {
        OptionsSetup.AddAll(services, configuration);
        Outbound.Add(services, configuration);
        services.AddSingleton(sp =>
        {
            var inf = sp.GetRequiredService<IOptions<InferenceOptions>>().Value;
            return Adapters.Inference(inf, sp.GetRequiredService<IOptions<ChainOptions>>().Value, Outbound.Handler(sp, Outbound.LocalAi),
                                      sp.GetRequiredService<ILoggerFactory>().CreateLogger("TwoSolution.LocalAiWizard.Infrastructure.LocalAi"));
        });
        services.AddSingleton(sp =>
        {
            var inf = sp.GetRequiredService<IOptions<InferenceOptions>>().Value;
            var sources = sp.GetRequiredService<Current<SourcesOptions>>();
            var data = sp.GetRequiredService<IOptionsMonitor<DataOptions>>();
            return Adapters.Sources(() => sources.Value, () => data.CurrentValue.Dir, sp.GetRequiredService<IInferenceSystem>(), inf,
                                    sp.GetServices<ISourceConnectorFactory>(), Outbound.Handler(sp, Outbound.Sources));
        });
        services.AddSingleton(sp => Adapters.Store(sp.GetRequiredService<IOptions<DataOptions>>().Value, sp.GetRequiredService<IOptions<DatabaseOptions>>().Value,
                                                   sp.GetRequiredService<ILoggerFactory>().CreateLogger("TwoSolution.LocalAiWizard.Infrastructure.Persistence")));
        services.AddSingleton(sp => (IStoreHealth)sp.GetRequiredService<IStateStore>());
        services.AddSingleton(sp =>
        {
            var host = sp.GetRequiredService<IOptions<HostActionsOptions>>().Value;
            var api = sp.GetRequiredService<IOptions<ApiOptions>>().Value;
            var weights = sp.GetRequiredService<Current<WeightsSettings>>();
            var selection = sp.GetRequiredService<Current<SelectionOptions>>();
            var resources = sp.GetRequiredService<Current<ResourcesOptions>>();
            var hardware = sp.GetRequiredService<Current<HardwareOptions>>();
            return new WizardPorts(sp.GetRequiredService<IInferenceSystem>(), Adapters.HostActions(host, api.Key, Outbound.Handler(sp, Outbound.HostActions)),
                                  sp.GetRequiredService<IStateStore>(), sp.GetRequiredService<ISourceRegistry>(),
                                  Adapters.Clock(), Adapters.Ids(), () => weights.Value,
                                  () =>
                                  {
                                      var hw = hardware.Value;
                                      return new ConstraintsRequest(selection.Value.Placement, resources.Value.GpuGb, resources.Value.RamGb, resources.Value.Gpus)
                                      {
                                          RamBwGbs = hw.RamBwGbs, RamMts = hw.RamMts, RamChannels = hw.RamChannels, CpuMaxRamBwGbs = hw.CpuMaxRamBwGbs,
                                          RamReadEfficiency = hw.RamReadEfficiency, BackendRamOverheadGb = hw.BackendRamOverheadGb,
                                          Concurrency = selection.Value.Concurrency, ConcurrencyByUseCase = selection.Value.ConcurrencyByUseCase,
                                      };
                                  });
        });
        services.AddSingleton(sp => new StatusUseCase(sp.GetRequiredService<WizardPorts>(), Version));
        foreach (var t in new[]
                 {
                     typeof(ProposeUseCase), typeof(ListUseCasesUseCase), typeof(StateUseCase), typeof(ApplyUseCase), typeof(CancelUseCase),
                     typeof(RateUseCase), typeof(ImportStateUseCase), typeof(SwitchRoundUseCase), typeof(ProbeUseCase),
                     typeof(RefreshBenchmarksUseCase), typeof(CheckUseCase), typeof(ListSourcesUseCase), typeof(ServeSourceUseCase),
                     typeof(ValidateSourceUseCase), typeof(WeightsUseCase),
                 })
            services.AddSingleton(t);
        services.AddSingleton<SwitchSignal>();
        services.AddHostedService<SwitchLoop>();
        services.AddHostedService<RefreshLoop>();
        return services;
    }

    /// <summary>The library's version (the InformationalVersion of the assembly without the source revision).</summary>
    public static string Version
        => typeof(LocalAiWizardServiceCollectionExtensions).Assembly
               .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";
}