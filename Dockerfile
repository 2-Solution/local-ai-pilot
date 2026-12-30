# LocalAI-Wizard - a project by 2Solution GmbH. Build: .NET 10 SDK (LTS); run: ASP.NET Core 10 runtime, non-root.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props global.json LocalAiWizard.slnx ./
COPY spec/ spec/
COPY src/ src/
COPY docs/assets/localai-wizard-icon.svg docs/assets/
RUN dotnet publish src/TwoSolution.LocalAiWizard.Host/TwoSolution.LocalAiWizard.Host.csproj -c Release -o /app --no-self-contained

FROM mcr.microsoft.com/dotnet/aspnet:10.0
LABEL org.opencontainers.image.title="LocalAI-Wizard" \
      org.opencontainers.image.description="Recommends local AI models per use case and machine, explains why, and switches them safely. Works with LocalAI; not affiliated with the LocalAI project" \
      org.opencontainers.image.vendor="2Solution GmbH" \
      org.opencontainers.image.licenses="Apache-2.0" \
      org.opencontainers.image.source="https://github.com/2-Solution/localai-wizard"
WORKDIR /app
COPY --from=build /app ./
COPY LICENSE NOTICE ./
# compose files written for the images up to 0.2.x probe with the old file name (ADR 0020)
RUN for e in dll runtimeconfig.json deps.json; do ln -s "TwoSolution.LocalAiWizard.Host.$e" "TwoSolution.LocalAiPilot.Host.$e"; done
ENV ASPNETCORE_HTTP_PORTS=8040 \
    Data__Dir=/data
RUN mkdir -p /data && chown app:app /data
USER app
VOLUME /data
EXPOSE 8040
HEALTHCHECK --interval=30s --timeout=5s --start-period=20s --retries=3 CMD ["dotnet", "TwoSolution.LocalAiWizard.Host.dll", "--probe"]
ENTRYPOINT ["dotnet", "TwoSolution.LocalAiWizard.Host.dll"]
