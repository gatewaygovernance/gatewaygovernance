# Control-plane image (ADR-0023): restore and publish on the SDK, run on the chiseled (distroless, non-root)
# ASP.NET runtime. Receives OTLP from the platform collector and serves the control-plane API.
# Build from the repository root:  docker build -f deploy/docker/observability.Dockerfile -t mcp-observability .
ARG DOTNET_VERSION=10.0

FROM mcr.microsoft.com/dotnet/sdk:${DOTNET_VERSION} AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/ src/
RUN dotnet publish src/Observability/Observability.Api/Observability.Api.csproj -c Release -o /app --no-self-contained /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:${DOTNET_VERSION}-noble-chiseled AS runtime
WORKDIR /app
COPY --from=build /app ./
ENV ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_EnableDiagnostics=0
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "Observability.Api.dll"]
