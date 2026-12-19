# syntax=docker/dockerfile:1

# 1) Weboberfläche bauen
FROM node:24-bookworm-slim AS web
WORKDIR /src/web
COPY web/package.json web/package-lock.json ./
RUN npm ci
COPY web/ ./
RUN npm run build

# 2) Backend veröffentlichen
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS backend
ARG VERSION=0.1.0
WORKDIR /src
COPY LittleSister.slnx Directory.Build.props Directory.Packages.props ./
COPY src/LittleSister.Core/LittleSister.Core.csproj src/LittleSister.Core/
COPY src/LittleSister.Infrastructure/LittleSister.Infrastructure.csproj src/LittleSister.Infrastructure/
COPY src/LittleSister.Api/LittleSister.Api.csproj src/LittleSister.Api/
RUN dotnet restore src/LittleSister.Api/LittleSister.Api.csproj
COPY src/ src/
RUN dotnet publish src/LittleSister.Api/LittleSister.Api.csproj \
      --configuration Release --no-restore --output /app \
      -p:Version="$VERSION"

# 3) go2rtc für die Live-Ansicht (MIT-Lizenz); Version hier und in der CI gemeinsam anheben
FROM alexxit/go2rtc:1.9.14 AS go2rtc

# 4) OpenVINO für die optionale KI-Erkennung (Apache 2.0); Version in scripts/fetch-openvino.sh
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS openvino
COPY scripts/fetch-openvino.sh /fetch-openvino.sh
RUN apt-get update \
    && apt-get install -y --no-install-recommends unzip \
    && bash /fetch-openvino.sh /openvino

# 5) Schlankes Laufzeit-Image mit ffmpeg für die Aufnahme, go2rtc für die Live-Ansicht
#    und dem OpenCL-Treiber, damit die KI die Intel-Grafik nutzen kann (/dev/dri durchreichen)
FROM mcr.microsoft.com/dotnet/aspnet:10.0
# Der OpenCL-Treiber aus dem Ubuntu-Archiv (23.43) erkennt neuere Intel-Grafik (z. B. N100/N150) nicht;
# daher kommt er samt Level-Zero-Laufzeit aus dem Intel-Graphics-PPA (Ubuntu 24.04 "noble").
RUN export DEBIAN_FRONTEND=noninteractive \
    && apt-get update \
    && apt-get install -y --no-install-recommends ffmpeg software-properties-common gpg-agent \
    && add-apt-repository -y ppa:kobuk-team/intel-graphics \
    && apt-get update \
    && apt-get install -y --no-install-recommends libze-intel-gpu1 libze1 intel-opencl-icd \
    && apt-get purge -y software-properties-common gpg-agent \
    && apt-get autoremove -y \
    && rm -rf /var/lib/apt/lists/*
COPY --from=go2rtc /usr/local/bin/go2rtc /usr/local/bin/go2rtc
WORKDIR /app
COPY --from=backend /app ./
COPY --from=openvino /openvino ./openvino
COPY --from=web /src/web/build ./wwwroot
COPY LICENSE THIRD-PARTY-NOTICES ./

ENV ASPNETCORE_HTTP_PORTS=8080 \
    LittleSister__DataPath=/data \
    LittleSister__DefaultRecordingsPath=/recordings

# Ordner für Datenbank/Schlüssel und Aufnahmen; gehören dem unprivilegierten Benutzer "app"
RUN mkdir -p /data /recordings && chown app:app /data /recordings
VOLUME ["/data", "/recordings"]

USER app
# 8080: Weboberfläche und API, 8555 (TCP+UDP): WebRTC für die Live-Ansicht
EXPOSE 8080 8555/tcp 8555/udp
ENTRYPOINT ["dotnet", "LittleSister.Api.dll"]
