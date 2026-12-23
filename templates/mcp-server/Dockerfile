# Connector image (ADR-0020, MS-13, MS-15): published on the SDK image, run on the chiseled (distroless, non-root)
# ASP.NET runtime. Nothing secret is baked in: identities come from workload identity and secrets from the mounted
# secret store at runtime. Build from the repository root:  docker build -t <connector> .
ARG DOTNET_VERSION=10.0

FROM mcr.microsoft.com/dotnet/sdk:${DOTNET_VERSION} AS build
WORKDIR /src
COPY global.json nuget.config Directory.Build.props Directory.Packages.props ./
COPY src/ src/
RUN dotnet publish src/ClaimsStatusConnector/ClaimsStatusConnector.csproj -c Release -o /app --no-self-contained /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:${DOTNET_VERSION}-noble-chiseled AS runtime
WORKDIR /app
COPY --from=build /app ./
ENV ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_EnableDiagnostics=0
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "ClaimsStatusConnector.dll"]
