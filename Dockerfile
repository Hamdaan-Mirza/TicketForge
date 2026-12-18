# syntax=docker/dockerfile:1

# ---- Build -------------------------------------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Restore first, using only the project files, so this layer is cached until a dependency changes.
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/TicketForge.Domain/TicketForge.Domain.csproj src/TicketForge.Domain/
COPY src/TicketForge.Application/TicketForge.Application.csproj src/TicketForge.Application/
COPY src/TicketForge.Infrastructure/TicketForge.Infrastructure.csproj src/TicketForge.Infrastructure/
COPY src/TicketForge.Web/TicketForge.Web.csproj src/TicketForge.Web/
RUN dotnet restore src/TicketForge.Web/TicketForge.Web.csproj

COPY src/ src/
RUN dotnet publish src/TicketForge.Web/TicketForge.Web.csproj \
        --configuration Release --no-restore --output /app/publish /p:UseAppHost=false

# ---- Runtime -----------------------------------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

# The SQLite database and the ASP.NET Core data-protection keys (which protect sign-in cookies) live in
# volumes, so they survive container restarts.
RUN mkdir -p /app/data /home/app/.aspnet/DataProtection-Keys \
    && chown -R app:app /app/data /home/app/.aspnet

COPY --from=build --chown=app:app /app/publish .

# Run as the image's built-in non-root user.
USER app

ENV ASPNETCORE_HTTP_PORTS=8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    ConnectionStrings__DefaultConnection="Data Source=/app/data/ticketforge.db" \
    DOTNET_CLI_TELEMETRY_OPTOUT=1

EXPOSE 8080
VOLUME ["/app/data", "/home/app/.aspnet/DataProtection-Keys"]

# Jwt__SigningKey (32+ characters) must be supplied at run time; the app refuses to start without it.
ENTRYPOINT ["dotnet", "TicketForge.Web.dll"]
