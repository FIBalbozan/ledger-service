# syntax=docker/dockerfile:1
# Build from the repository root:  docker build -f src/Ledger.SampleConsumer/Dockerfile -t ledger-sample-consumer .
ARG DOTNET_VERSION=11.0

FROM mcr.microsoft.com/dotnet/sdk:${DOTNET_VERSION}-resolute AS build
WORKDIR /repo

COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/Ledger.Contracts/Ledger.Contracts.csproj src/Ledger.Contracts/
COPY src/Ledger.ServiceDefaults/Ledger.ServiceDefaults.csproj src/Ledger.ServiceDefaults/
COPY src/Ledger.SampleConsumer/Ledger.SampleConsumer.csproj src/Ledger.SampleConsumer/
RUN dotnet restore src/Ledger.SampleConsumer/Ledger.SampleConsumer.csproj

COPY src/ src/
RUN dotnet publish src/Ledger.SampleConsumer/Ledger.SampleConsumer.csproj -c Release --no-restore -o /app /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/runtime:${DOTNET_VERSION}-resolute-chiseled-extra AS runtime
WORKDIR /app
COPY --from=build /app .
ENTRYPOINT ["dotnet", "Ledger.SampleConsumer.dll"]
