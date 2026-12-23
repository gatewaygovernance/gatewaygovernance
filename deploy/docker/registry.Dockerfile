# Registry API image: restore and publish on the SDK, run on the chiseled (distroless, non-root) ASP.NET runtime.
# Compliance profiles ship in the image (versioned with the build); the active set is chosen by configuration.
# Build from the repository root:  docker build -f deploy/docker/registry.Dockerfile -t mcp-registry .
ARG DOTNET_VERSION=10.0

FROM mcr.microsoft.com/dotnet/sdk:${DOTNET_VERSION} AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/ src/
RUN dotnet publish src/Registry/Registry.Api/Registry.Api.csproj -c Release -o /app --no-self-contained /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:${DOTNET_VERSION}-noble-chiseled AS runtime
WORKDIR /app
COPY --from=build /app ./
COPY config/compliance-profiles/ config/compliance-profiles/
ENV ASPNETCORE_HTTP_PORTS=8080 \
    ComplianceProfiles__Directory=/app/config/compliance-profiles \
    DOTNET_EnableDiagnostics=0
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "Registry.Api.dll"]
