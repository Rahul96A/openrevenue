# Build context: src/backend
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Restore first for layer caching.
COPY Directory.Build.props Directory.Packages.props OpenRevenue.slnx ./
COPY src/OpenRevenue.Domain/OpenRevenue.Domain.csproj src/OpenRevenue.Domain/
COPY src/OpenRevenue.Application/OpenRevenue.Application.csproj src/OpenRevenue.Application/
COPY src/OpenRevenue.Infrastructure/OpenRevenue.Infrastructure.csproj src/OpenRevenue.Infrastructure/
COPY src/OpenRevenue.Migrations.SqlServer/OpenRevenue.Migrations.SqlServer.csproj src/OpenRevenue.Migrations.SqlServer/
COPY src/OpenRevenue.Api/OpenRevenue.Api.csproj src/OpenRevenue.Api/
RUN dotnet restore src/OpenRevenue.Api/OpenRevenue.Api.csproj

COPY src/ src/
RUN dotnet publish src/OpenRevenue.Api/OpenRevenue.Api.csproj -c Release -o /app/publish --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
# wget for the healthcheck; ICU for culture-aware formatting; GSSAPI for Npgsql/SqlClient; fonts for QuestPDF quote/invoice PDFs.
RUN apt-get update \
    && apt-get install -y --no-install-recommends wget libicu-dev libgssapi-krb5-2 fontconfig fonts-dejavu-core \
    && rm -rf /var/lib/apt/lists/*
COPY --from=build /app/publish .
# Generated JWT key lives here (named volume in docker compose) when JWT__SigningKey isn't set.
RUN mkdir -p /app/keys && chown $APP_UID /app/keys
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "OpenRevenue.Api.dll"]
