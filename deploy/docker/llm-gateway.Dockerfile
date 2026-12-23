# LLM Gateway image (ADR-0017): restore and publish on the SDK, run on the chiseled (distroless, non-root) ASP.NET
# runtime. The image validates its own controls and provider bindings in the pipeline:
#   docker run <image> --validate-controls /config/controls --confirm-exceptions
# Build from the repository root:  docker build -f deploy/docker/llm-gateway.Dockerfile -t llm-gateway .
ARG DOTNET_VERSION=10.0

FROM mcr.microsoft.com/dotnet/sdk:${DOTNET_VERSION} AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/ src/
RUN dotnet publish src/LlmGateway/LlmGateway.Host/LlmGateway.Host.csproj -c Release -o /app --no-self-contained /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:${DOTNET_VERSION}-noble-chiseled AS runtime
WORKDIR /app
COPY --from=build /app ./
# 8080: agent API. 8081: admin plane (internal only, separate Service); its endpoints answer only on the 8081 listener.
ENV ASPNETCORE_HTTP_PORTS=8080;8081 \
    Admin__Port=8081 \
    DOTNET_EnableDiagnostics=0
EXPOSE 8080 8081
USER $APP_UID
ENTRYPOINT ["dotnet", "LlmGateway.Host.dll"]
