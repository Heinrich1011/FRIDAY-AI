# syntax=docker/dockerfile:1

# ── Build Stage (.NET 10 SDK) ─────────────────────────────────────────────────
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Keep NuGet global cache inside standard SDK path during multi-stage build
ENV NUGET_PACKAGES=/root/.nuget/packages

# Copy project definitions first to optimize Docker layer caching
COPY NuGet.Config ./
COPY Friday.Core/Friday.Core.csproj Friday.Core/
COPY Friday.Infrastructure/Friday.Infrastructure.csproj Friday.Infrastructure/
COPY Friday.Mcp/Friday.Mcp.csproj Friday.Mcp/
COPY FRIDAY/FRIDAY.csproj FRIDAY/

RUN dotnet restore FRIDAY/FRIDAY.csproj

# Copy source code (local databases, secrets, bin/obj, and keys excluded by .dockerignore)
COPY Friday.Core/ Friday.Core/
COPY Friday.Infrastructure/ Friday.Infrastructure/
COPY Friday.Mcp/ Friday.Mcp/
COPY FRIDAY/ FRIDAY/

RUN dotnet publish FRIDAY/FRIDAY.csproj -c Release -o /app/publish --no-restore

# ── Runtime Stage (.NET 10 ASP.NET Runtime) ───────────────────────────────────
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app

# Install native font libraries needed by QuestPDF report generation on Linux
RUN apt-get update \
    && apt-get install -y --no-install-recommends fontconfig fonts-dejavu-core libfreetype6 \
    && rm -rf /var/lib/apt/lists/*

# Ensure persistent App_Data folders exist cleanly on fresh deployments
RUN mkdir -p /app/App_Data /app/App_Data/ApprovedDocs /app/App_Data/DataProtectionKeys /app/App_Data/Reports

COPY --from=build /app/publish ./

ENV ASPNETCORE_ENVIRONMENT=Production
ENV PORT=8080
EXPOSE 8080

# Listen dynamically on platform-provided PORT (Render sets PORT) via ASPNETCORE_URLS
ENTRYPOINT ["/bin/sh", "-c", "export ASPNETCORE_URLS=\"http://0.0.0.0:${PORT:-8080}\" && exec dotnet FRIDAY.dll"]

