# Stage 1: Build Blazor WASM client
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS client-build
WORKDIR /src
COPY Directory.Build.props ./
COPY src/HotelDruid.Shared/ src/HotelDruid.Shared/
COPY src/HotelDruid.Client/ src/HotelDruid.Client/
COPY deploy/build/docker/link-assets.py /tmp/link-assets.py
ARG HOTELDRUID_BUILD_NUMBER=
RUN apt-get update \
 && apt-get install -y --no-install-recommends python3 \
 && rm -rf /var/lib/apt/lists/*
RUN set -eu; \
    version_args=""; \
    if [ -n "${HOTELDRUID_BUILD_NUMBER}" ]; then \
      base=$(sed -n 's/.*<Version>\([^<]*\)<\/Version>.*/\1/p' Directory.Build.props | head -n 1); \
      version_args="-p:InformationalVersion=${base}.${HOTELDRUID_BUILD_NUMBER} -p:IncludeSourceRevisionInInformationalVersion=false"; \
      if [ "${HOTELDRUID_BUILD_NUMBER}" -le 65535 ]; then \
        version_args="${version_args} -p:FileVersion=${base}.${HOTELDRUID_BUILD_NUMBER}"; \
      fi; \
    fi; \
    dotnet publish src/HotelDruid.Client/HotelDruid.Client.csproj \
      -c Release -o /artifacts/client $version_args \
 && python3 /tmp/link-assets.py /artifacts/client

# Stage 2: Build API
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS api-build
WORKDIR /src
COPY Directory.Build.props ./
COPY src/HotelDruid.Shared/ src/HotelDruid.Shared/
COPY src/HotelDruid.Pat/ src/HotelDruid.Pat/
COPY components/channels/HotelDruid.Channels/ components/channels/HotelDruid.Channels/
COPY components/extensions/HotelDruid.Extensions.SecureStorage/ components/extensions/HotelDruid.Extensions.SecureStorage/
COPY components/extensions/HotelDruid.Extensions.Tls/ components/extensions/HotelDruid.Extensions.Tls/
COPY src/HotelDruid.Billing.FatturaPA/ src/HotelDruid.Billing.FatturaPA/
COPY src/HotelDruid.Compliance.Italy/ src/HotelDruid.Compliance.Italy/
COPY src/HotelDruid.Compliance.Germany/ src/HotelDruid.Compliance.Germany/
COPY src/HotelDruid.Compliance.Spain/ src/HotelDruid.Compliance.Spain/
COPY src/HotelDruid.Compliance.Switzerland/ src/HotelDruid.Compliance.Switzerland/
COPY src/HotelDruid.Compliance.Austria/ src/HotelDruid.Compliance.Austria/
COPY src/HotelDruid.Compliance.UnitedKingdom/ src/HotelDruid.Compliance.UnitedKingdom/
COPY third-party-licenses/ third-party-licenses/
COPY src/HotelDruid.Api/ src/HotelDruid.Api/
ARG HOTELDRUID_BUILD_NUMBER=
RUN set -eu; \
    version_args=""; \
    if [ -n "${HOTELDRUID_BUILD_NUMBER}" ]; then \
      base=$(sed -n 's/.*<Version>\([^<]*\)<\/Version>.*/\1/p' Directory.Build.props | head -n 1); \
      version_args="-p:InformationalVersion=${base}.${HOTELDRUID_BUILD_NUMBER} -p:IncludeSourceRevisionInInformationalVersion=false"; \
      if [ "${HOTELDRUID_BUILD_NUMBER}" -le 65535 ]; then \
        version_args="${version_args} -p:FileVersion=${base}.${HOTELDRUID_BUILD_NUMBER}"; \
      fi; \
    fi; \
    dotnet publish src/HotelDruid.Api/HotelDruid.Api.csproj \
      -c Release -o /artifacts/api $version_args

# Stage 3: Runtime. Alpine is the small image that can still run a health check.
FROM mcr.microsoft.com/dotnet/aspnet:10.0-alpine AS final
WORKDIR /app
COPY --from=api-build /artifacts/api ./
COPY --from=client-build /artifacts/client/wwwroot ./wwwroot/

USER root
RUN apk add --no-cache curl su-exec \
 && mkdir -p /data \
 && chown app:app /data
COPY deploy/container/entrypoint.sh /entrypoint.sh
RUN chmod +x /entrypoint.sh

ENV ASPNETCORE_URLS=http://+:8080
ENV ASPNETCORE_ENVIRONMENT=Production
ENV HOTELDRUID_DATAROOT=/data

EXPOSE 8080
HEALTHCHECK --interval=30s --timeout=10s --start-period=20s --retries=3 \
    CMD curl -f http://localhost:8080/health || exit 1

ENTRYPOINT ["/entrypoint.sh"]

