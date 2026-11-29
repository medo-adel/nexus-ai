# NEXUS AI — .NET API image (Phase 2).
# Build context is backend/ (see docker-compose.yml: context: ./backend,
# dockerfile: ../infrastructure/docker/api.Dockerfile).
# NOTE: because the build context is backend/, COPY paths below are
# relative to backend/ — NOT to the repo root and NOT to this Dockerfile's
# folder. Do not COPY ../... — Docker forbids copying outside the context.
# Actual layout (verified against the repo): backend/Nexus.sln with
# projects under backend/src/Nexus.{Api,Application,Domain,Infrastructure}/
# and tests under backend/tests/. The API targets net10.0.
# .NET version: .NET 10 SDK / ASP.NET Core 10 runtime (per prerequisites).

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
# Copy solution + project files first for layer caching, then restore.
COPY Nexus.sln ./
COPY src/Nexus.Api/Nexus.Api.csproj src/Nexus.Api/
COPY src/Nexus.Application/Nexus.Application.csproj src/Nexus.Application/
COPY src/Nexus.Domain/Nexus.Domain.csproj src/Nexus.Domain/
COPY src/Nexus.Infrastructure/Nexus.Infrastructure.csproj src/Nexus.Infrastructure/
RUN dotnet restore Nexus.sln
COPY . .
RUN dotnet publish src/Nexus.Api/Nexus.Api.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish .
ENV ASPNETCORE_URLS=http://+:5000
EXPOSE 5000
ENTRYPOINT ["dotnet", "Nexus.Api.dll"]
