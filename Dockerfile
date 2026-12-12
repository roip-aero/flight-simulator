# The instructor PC's stack: the host, the instructor web app and a Linux build of ArduPlane SITL (ADR 0006).
# Building needs internet; running does not. See docs/docker.md.

# ArduPlane SITL, from the same commit as the pinned Windows binaries (sitl/bin/git.txt).
FROM ubuntu:24.04 AS sitl
RUN apt-get update \
 && apt-get install -y --no-install-recommends ca-certificates git g++ pkg-config python3 python3-pip python3-setuptools \
 && pip3 install --break-system-packages empy==3.3.4 pexpect future
COPY sitl/bin/git.txt /tmp/git.txt
RUN commit="$(awk '$1 == "commit" { print $2; exit }' /tmp/git.txt | tr -d '\r')" \
 && git init -q /ardupilot && cd /ardupilot \
 && git remote add origin https://github.com/ArduPilot/ardupilot.git \
 && git fetch -q --depth 1 origin "$commit" && git checkout -q FETCH_HEAD \
 && git submodule update -q --init --recursive --depth 1
RUN cd /ardupilot && ./waf configure --board sitl && ./waf plane

# The instructor app.
FROM node:24-slim AS web
WORKDIR /src/instructor
COPY instructor/package.json instructor/package-lock.json ./
RUN npm ci
COPY instructor/ ./
RUN npm run build

# The host.
FROM mcr.microsoft.com/dotnet/sdk:10.0-noble AS host
WORKDIR /src
COPY host/ host/
RUN dotnet publish host/UavTrainer.Host/UavTrainer.Host.csproj -c Release -o /out

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble
# procps: the host freezes SITL with `kill -STOP`.
RUN apt-get update && apt-get install -y --no-install-recommends procps && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=host /out ./
COPY --from=web /src/host/UavTrainer.Host/wwwroot ./wwwroot
COPY sitl/params sitl/params
COPY --from=sitl /ardupilot/build/sitl/bin/arduplane sitl/linux/arduplane
RUN mkdir -p sitl/run /data /tiles && chown $APP_UID sitl/run /data
ENV ASPNETCORE_HTTP_PORTS=5080 \
    Sitl__Root=/app/sitl \
    UAVTRAINER_SITL_EXE=linux/arduplane \
    Tiles__Root=/tiles \
    Data__Path=/data/uavtrainer.db
USER $APP_UID
EXPOSE 5080
ENTRYPOINT ["dotnet", "UavTrainer.Host.dll"]
