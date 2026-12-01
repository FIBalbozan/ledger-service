# syntax=docker/dockerfile:1
# Build from the repository root:  docker build -f src/Ledger.Api/Dockerfile -t ledger-api .
ARG DOTNET_VERSION=11.0

FROM mcr.microsoft.com/dotnet/sdk:${DOTNET_VERSION}-resolute AS build
WORKDIR /repo

# Restore first, from the project files only, so the (slow) restore layer is cached until a dependency changes.
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/Ledger.Domain/Ledger.Domain.csproj src/Ledger.Domain/
COPY src/Ledger.Contracts/Ledger.Contracts.csproj src/Ledger.Contracts/
COPY src/Ledger.ServiceDefaults/Ledger.ServiceDefaults.csproj src/Ledger.ServiceDefaults/
COPY src/Ledger.Api/Ledger.Api.csproj src/Ledger.Api/
RUN dotnet restore src/Ledger.Api/Ledger.Api.csproj

COPY src/ src/
RUN dotnet publish src/Ledger.Api/Ledger.Api.csproj -c Release --no-restore -o /app /p:UseAppHost=false

# Chiseled = distroless Ubuntu: no shell, no package manager, runs as a non-root user by default.
# "-extra" adds ICU and tzdata, which Microsoft.Data.SqlClient needs (it does not support invariant globalization).
FROM mcr.microsoft.com/dotnet/aspnet:${DOTNET_VERSION}-resolute-chiseled-extra AS runtime
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "Ledger.Api.dll"]
