# GitOps config applier (pipeline job): applies config/agents|contracts|servers to the registry as the pipeline identity.
# Build from the repository root:  docker build -f deploy/docker/config-applier.Dockerfile -t mcp-config-applier .
ARG DOTNET_VERSION=10.0

FROM mcr.microsoft.com/dotnet/sdk:${DOTNET_VERSION} AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/ src/
COPY tools/Registry.ConfigApplier/ tools/Registry.ConfigApplier/
RUN dotnet publish tools/Registry.ConfigApplier/Registry.ConfigApplier.csproj -c Release -o /app --no-self-contained /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/runtime:${DOTNET_VERSION}-noble-chiseled AS runtime
WORKDIR /app
COPY --from=build /app ./
USER $APP_UID
ENTRYPOINT ["dotnet", "Registry.ConfigApplier.dll"]
