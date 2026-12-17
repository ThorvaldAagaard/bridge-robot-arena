# ABRA - Aagaard's Bridge Robot Arena. The images; .github/workflows/release.yml publishes them:
#   match-control   the operator's page, with SeatMatch inside
#   live-host       the public live page
#   cadabra         the analysis of a finished match
#   sample-robot    the simple robot from samples/, to try the installation with
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish src/Abra.MatchControl -c Release -o /app/control \
 && dotnet publish src/Abra.SeatMatch -c Release -o /app/seatmatch \
 && dotnet publish src/Abra.LiveHost -c Release -o /app/live \
 && dotnet publish src/Cadabra -c Release -o /app/cadabra

# BigDeal by Hans van Staveren deals the boards from a seed. A pinned version, and checked here: it must deal
# board 1 of the World Bridge Games 2024 again from that event's published key, or the build stops.
# (Bookworm's C library is older than the one it runs on below, as it must be.)
FROM gcc:14-bookworm AS bigdeal
RUN git clone https://github.com/hansvanstaveren/BigDeal.git /bigdeal && cd /bigdeal \
 && git checkout 515ec616c62595a2feb65cf7d934ea421fb06e9e && make bigdealx OS=unix
RUN mkdir /check && cd /check \
 && printf '[BigDeal]\nformats=pbn\naskformats=no\nowner=x\n' > .bigdealrc \
 && /bigdeal/bigdealx -W hrzkVbQb9F0QhgIYEwfBUwKjNHDoGZ -e XMYxVBbJZaWXnJf233CI5MJo7buhPRNDMyNzUuOTE=original \
        -p d -n 1-16 -f pbn < /dev/null \
 && grep -q 'N:AJ65.K82.AK8.J75 8.AQT75.QJT4.Q64 KT2..96532.KT983 Q9743.J9643.7.A2' d.pbn

# DDS, the double-dummy solver by Bo Haglund and Soren Hein (Apache 2.0): version 2.9.0.
# One line is changed: it takes the free memory from the Swap line of "free", so without swap it starts no threads.
FROM gcc:14-bookworm AS dds
RUN git clone -q --depth 1 -b v2.9.0 https://github.com/dds-bridge/dds.git /dds && cd /dds \
 && test "$(git rev-parse HEAD)" = 8d75755c8df81999557758c9757514edb94017bc \
 && sed -i "s#free -k | tail -n+3 | head -n1 | awk '{print \$NF}'#awk '/MemAvailable/{print \$2}' /proc/meminfo#" src/System.cpp \
 && grep -q 'MemAvailable' src/System.cpp \
 && g++ -O3 -std=c++11 -fPIC -shared -static-libstdc++ -static-libgcc -DDDS_THREADS_STL -o /libdds.so src/*.cpp -lpthread

FROM python:3.13-alpine AS sample-robot
LABEL org.opencontainers.image.source="https://github.com/ThorvaldAagaard/bridge-robot-arena" \
      org.opencontainers.image.authors="Thorvald Aagaard" org.opencontainers.image.licenses="MIT" \
      org.opencontainers.image.description="ABRA - Aagaard's Bridge Robot Arena: a simple sample robot"
COPY samples/simple-robot/robot.py /robot.py
USER nobody
ENTRYPOINT ["python", "-B", "/robot.py", "9001"]

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble AS runtime
LABEL org.opencontainers.image.source="https://github.com/ThorvaldAagaard/bridge-robot-arena" \
      org.opencontainers.image.authors="Thorvald Aagaard" org.opencontainers.image.licenses="GPL-3.0-only"
WORKDIR /app
COPY LICENSE .
USER app

FROM runtime AS live-host
LABEL org.opencontainers.image.description="ABRA - Aagaard's Bridge Robot Arena: the live page"
COPY --from=build /app/live .
HEALTHCHECK --interval=30s --timeout=5s --start-period=10s \
    CMD ["bash", "-c", "exec 3<>/dev/tcp/127.0.0.1/8099 && printf 'GET /health HTTP/1.0\\r\\nHost: localhost\\r\\n\\r\\n' >&3 && grep -q '200 OK' <&3"]
ENTRYPOINT ["dotnet", "Abra.LiveHost.dll", "--port", "8099", "--publish-port", "8098", "--data", "/data"]

FROM runtime AS match-control
LABEL org.opencontainers.image.description="ABRA - Aagaard's Bridge Robot Arena: Match Control"
COPY --from=bigdeal /bigdeal/bigdealx /usr/local/bin/bigdealx
COPY --from=build /app/seatmatch ./seatmatch
COPY --from=build /app/control .
ENV ASPNETCORE_URLS=http://+:8097 DATA_DIR=/data Logging__LogLevel__Microsoft.AspNetCore=Warning
HEALTHCHECK --interval=30s --timeout=5s --start-period=15s \
    CMD ["bash", "-c", "exec 3<>/dev/tcp/127.0.0.1/8097 && printf 'GET /health HTTP/1.0\\r\\nHost: localhost\\r\\n\\r\\n' >&3 && grep -q '200 OK' <&3"]
ENTRYPOINT ["dotnet", "Abra.MatchControl.dll"]

FROM runtime AS cadabra
LABEL org.opencontainers.image.description="Cadabra - calculate, analyse, diagnose, for ABRA, Aagaard's Bridge Robot Arena"
COPY --from=dds /libdds.so .
COPY --from=dds /dds/LICENSE ./LICENSE.dds
COPY --from=build /app/cadabra .
ENV ASPNETCORE_URLS=http://+:8095 Logging__LogLevel__Microsoft.AspNetCore=Warning
HEALTHCHECK --interval=30s --timeout=5s --start-period=10s \
    CMD ["bash", "-c", "exec 3<>/dev/tcp/127.0.0.1/8095 && printf 'GET /health HTTP/1.0\\r\\nHost: localhost\\r\\n\\r\\n' >&3 && grep -q '200 OK' <&3"]
ENTRYPOINT ["dotnet", "Cadabra.dll"]
