# The Kugg server: the dashboard, MCP, the queue and the cards. It hands every step to a worker
# (Kugg.Runner, on a machine that has the repositories and the agent CLIs) and runs no code
# itself, so the image has no Git and no agent CLI.
#
# Build from the Kugg root:
#   docker build -t kugg-server .
# Use kugg dashboard for an authenticated local session on its private container network.
# For a private ingress supply identity settings as described in docs/architecture.md.

FROM mcr.microsoft.com/dotnet/sdk:11.0.101@sha256:2a660309f71c98a08ed4f643fa97af262918c1ceb692121c05b08ad9b5e36e01 AS build
ARG VERSION=0.2.117
WORKDIR /src
COPY global.json ./
COPY AGENTS.md ./
COPY README.md ./
COPY docs docs
COPY src src
RUN dotnet publish src/Kugg.Server/Kugg.Server.csproj -c Release -o /out -p:Version=${VERSION}

FROM mcr.microsoft.com/dotnet/aspnet:11.0.1@sha256:7307feb1b08419ff3d001b9f0280fbc090f5ec31f8de3caddac5b460e9e284a9 AS final
# Boards, cards and versions live here: mount a volume, or the cards go with the container.
ENV KUGG_FACTORY_HOME=/data
RUN mkdir /data && chown $APP_UID /data
VOLUME /data
WORKDIR /app
COPY --from=build /out .
EXPOSE 5171
USER $APP_UID
# Unhealthy when the server stops answering or can no longer write /data. On another port, give the
# container its own check: --health-cmd "dotnet Kugg.Server.dll probe --port <port>".
HEALTHCHECK --interval=30s --timeout=10s --start-period=30s --retries=3 CMD ["dotnet", "Kugg.Server.dll", "probe"]
ENTRYPOINT ["dotnet", "Kugg.Server.dll"]
# The port inside must be the port it is published on: the server answers only to the address it is opened by.
CMD ["--runners", "--any-address", "--port", "5171", "--repo", "/data"]
