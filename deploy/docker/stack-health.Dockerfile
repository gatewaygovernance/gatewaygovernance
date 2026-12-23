# In-cluster stack health scanner (docs/operations/stack-health.md): Trivy plus tools/StackHealth.Reporter on the
# chiseled (distroless, non-root) ASP.NET runtime, which the reporter's shared libraries need. The reporter runs Trivy
# on the images it is given and sends the report to the control plane as its workload identity.
# Build from the repository root:  docker build -f deploy/docker/stack-health.Dockerfile -t mcp-stack-health .
ARG DOTNET_VERSION=10.0
ARG TRIVY_VERSION=0.76.2

FROM ghcr.io/aquasecurity/trivy:${TRIVY_VERSION} AS trivy

FROM mcr.microsoft.com/dotnet/sdk:${DOTNET_VERSION} AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/ src/
COPY tools/StackHealth.Reporter/ tools/StackHealth.Reporter/
RUN dotnet publish tools/StackHealth.Reporter/StackHealth.Reporter.csproj -c Release -o /app --no-self-contained /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:${DOTNET_VERSION}-noble-chiseled AS runtime
WORKDIR /app
COPY --from=trivy /usr/local/bin/trivy /usr/local/bin/trivy
COPY --from=build /app ./
ENV DOTNET_EnableDiagnostics=0 \
    TRIVY_CACHE_DIR=/tmp/trivy \
    TRIVY_NO_PROGRESS=true
USER $APP_UID
ENTRYPOINT ["dotnet", "StackHealth.Reporter.dll"]
