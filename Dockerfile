# ========== BUILD STAGE ==========
FROM mcr.microsoft.com/dotnet/sdk:10.0.405 AS build
ARG TARGETARCH
WORKDIR /src

# Copy project files first (for layer caching)
COPY SmartMicrobus.API/SmartMicrobus.API.csproj SmartMicrobus.API/
COPY SmartMicrobus.Core/SmartMicrobus.Core.csproj SmartMicrobus.Core/
COPY SmartMicrobus.Infrastructure/SmartMicrobus.Infrastructure.csproj SmartMicrobus.Infrastructure/

# Restore and publish for the same target so only its native libraries ship.
RUN dotnet restore SmartMicrobus.API/SmartMicrobus.API.csproj -a "$TARGETARCH"

# Copy everything else
COPY . .

# Build and publish
RUN dotnet publish SmartMicrobus.API/SmartMicrobus.API.csproj \
    -a "$TARGETARCH" --no-self-contained \
    -c Release \
    -o /app/publish \
    --no-restore

# ========== RUNTIME STAGE ==========
FROM mcr.microsoft.com/dotnet/aspnet:10.0.16 AS runtime
WORKDIR /app

# Keep ICU enabled for Arabic and English localization.
ENV DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false \
    ASPNETCORE_HTTP_PORTS=8080

COPY --from=build /app/publish .

RUN mkdir -p /app/wwwroot/Images /home/app/.aspnet/DataProtection-Keys \
    && chown -R app:app /app/wwwroot/Images /home/app/.aspnet \
    && chmod 700 /home/app/.aspnet/DataProtection-Keys

USER app

EXPOSE 8080

ENTRYPOINT ["dotnet", "SmartMicrobus.API.dll"]
