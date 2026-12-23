# MCP Gateway image: restore and publish on the SDK, run on the chiseled (distroless, non-root) ASP.NET runtime.
# Build from the repository root:  docker build -f deploy/docker/gateway.Dockerfile -t mcp-gateway .
ARG DOTNET_VERSION=10.0

FROM mcr.microsoft.com/dotnet/sdk:${DOTNET_VERSION} AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/ src/
RUN dotnet publish src/Gateway/Gateway.Host/Gateway.Host.csproj -c Release -o /app --no-self-contained /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:${DOTNET_VERSION}-noble-chiseled AS runtime
WORKDIR /app
COPY --from=build /app ./
# 8080: MCP endpoint (behind the ingress). 8081: admin plane (internal only, separate Service); its endpoints answer
# only on the 8081 listener, so both ports are bound.
ENV ASPNETCORE_HTTP_PORTS=8080;8081 \
    Admin__Port=8081 \
    DOTNET_gcServer=1 \
    DOTNET_EnableDiagnostics=0
EXPOSE 8080 8081
USER $APP_UID
ENTRYPOINT ["dotnet", "Gateway.Host.dll"]
