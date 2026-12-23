# Control-plane UI image (ADR-0023 decision 10): restore and publish on the SDK, run on the chiseled (distroless, non-root)
# ASP.NET runtime. Serves the control-plane pages to signed-in workforce users over the control-plane API.
# Build from the repository root:  docker build -f deploy/docker/control-plane-ui.Dockerfile -t mcp-control-plane-ui .
ARG DOTNET_VERSION=10.0

FROM mcr.microsoft.com/dotnet/sdk:${DOTNET_VERSION} AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/ src/
RUN dotnet publish src/Observability/Observability.Web/Observability.Web.csproj -c Release -o /app --no-self-contained /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:${DOTNET_VERSION}-noble-chiseled AS runtime
WORKDIR /app
COPY --from=build /app ./
ENV ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_EnableDiagnostics=0
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "Observability.Web.dll"]
