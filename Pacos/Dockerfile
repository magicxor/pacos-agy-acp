# See https://aka.ms/customizecontainer to learn how to customize your debug container and how Visual Studio uses this Dockerfile to build your images for faster debugging.

# --- Build & publish the .NET bot ---
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY ["Directory.Build.props", "Directory.Packages.props", "./"]
COPY ["Pacos/Pacos.csproj", "Pacos/"]
RUN dotnet restore "./Pacos/Pacos.csproj"
COPY . .
WORKDIR "/src/Pacos"
RUN dotnet build "./Pacos.csproj" -c $BUILD_CONFIGURATION -o /app/build

FROM build AS publish
ARG BUILD_CONFIGURATION=Release
RUN dotnet publish "./Pacos.csproj" -c $BUILD_CONFIGURATION -o /app/publish /p:UseAppHost=false

# --- Runtime image: ASP.NET Core runtime + agy CLI ---
# ASP.NET Core (not the plain .NET runtime) because the bot serves the optional Telegram webhook.
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
RUN apt-get update \
    && apt-get install -y --no-install-recommends ca-certificates curl jq tini procps ffmpeg \
    && rm -rf /var/lib/apt/lists/*

# Install agy (Google Antigravity CLI), pinned to a known-good version. The bot runs one
# `agy acp` process - the CLI's built-in ACP server - per chat, so agy must be on PATH.
# Never below 1.5.30: the ACP server of 1.5.28 and 1.5.29 ignores the permission rules of
# settings.json, so it asks Pacos about every MCP tool call, and a refused request ends the turn
# on the spot - no web access, no file delivery, replies cut short.
# On every AGY_VERSION bump re-check what Pacos relies on beyond the protocol:
# - the security policy is honored over ACP (the opt-in AgyAcpLivePolicyTests run whole turns
#   under it);
# - how a failed turn (quota, model unreachable) is reported. agy ends such a turn normally and
#   sends the error as an agent message: a warning sign and one line of text, on a line of its
#   own - see AgyErrorNotice, and its tests, which pin a captured sample;
# - how a turn blocked by the content safety filters is worded - see AgySafetyBlock;
# - how a subagent launch is reported: as a tool call named invoke_subagent, with what the
#   agent says while it waits and its reply coming as messages of their own - see
#   AgySubagentTurn, and its tests, which pin a captured sample.
ARG AGY_VERSION=1.5.30
RUN ARCH=$(dpkg --print-architecture) && \
    case "$ARCH" in \
      amd64) ASSET="agy_cli_linux_x64.tar.gz" ;; \
      arm64) ASSET="agy_cli_linux_arm64.tar.gz" ;; \
      *) echo "unsupported arch: $ARCH" && exit 1 ;; \
    esac && \
    curl -fsSL "https://github.com/google-antigravity/antigravity-cli/releases/download/${AGY_VERSION}/${ASSET}" \
      | tar -xz -C /usr/local/bin && \
    mv /usr/local/bin/antigravity /usr/local/bin/agy && \
    chmod +x /usr/local/bin/agy

# Install the GalleryDl MCP server (https://github.com/magicxor/GalleryDlManager),
# pinned to a released version. The framework-dependent build is arch-neutral IL;
# agy spawns it as `dotnet /opt/gallerydl-mcp/GalleryDl.McpServer.dll` according
# to the mcp_config.json written at startup by AgyMcpConfigHostedService.
# The shipped appsettings.json allows writing under /downloads and /tmp; empty the
# list so the baked-in baseline allows nothing and the single env override written
# by AgyMcpConfigHostedService fully defines the allow-list. Fail-closed: the
# server validates AllowedPathPrefixes with MinLength(1) on startup, so if the
# override ever goes missing the server refuses to start instead of widening.
ENV GALLERYDL_MCP_VERSION=0.3.1
RUN mkdir -p /opt/gallerydl-mcp && \
    curl -fsSL "https://github.com/magicxor/GalleryDlManager/releases/download/${GALLERYDL_MCP_VERSION}/GalleryDl.McpServer-${GALLERYDL_MCP_VERSION}.tar.gz" \
      | tar -xz -C /opt/gallerydl-mcp && \
    jq '.GalleryDlApi.AllowedPathPrefixes = []' /opt/gallerydl-mcp/appsettings.json > /opt/gallerydl-mcp/appsettings.json.tmp && \
    mv /opt/gallerydl-mcp/appsettings.json.tmp /opt/gallerydl-mcp/appsettings.json

# Install the FileMcp MCP server (https://github.com/magicxor/FileMcp), pinned to a
# released version. The framework-dependent build is arch-neutral IL; agy spawns it
# as `dotnet /opt/file-mcp/FileMcp.dll` according to the mcp_config.json written at
# startup by AgyMcpConfigHostedService. Unlike GalleryDl there is NO backend service
# and NO container image to pull: FileMcp is entirely local (stdio only). Empty both
# allow-list arrays in the shipped appsettings.json so the baked-in baseline allows
# nothing (FileMcp treats an empty pattern list as deny-all) and the env overrides
# written by AgyMcpConfigHostedService fully define the source/target allow-list.
# Fail-closed: if the overrides ever go missing the server still starts but every
# move is blocked.
ENV FILE_MCP_VERSION=0.0.1
RUN mkdir -p /opt/file-mcp && \
    curl -fsSL "https://github.com/magicxor/FileMcp/releases/download/${FILE_MCP_VERSION}/FileMcp-${FILE_MCP_VERSION}.tar.gz" \
      | tar -xz -C /opt/file-mcp && \
    jq '.FileMove.AllowedSourcePatterns = [] | .FileMove.AllowedTargetPatterns = []' /opt/file-mcp/appsettings.json > /opt/file-mcp/appsettings.json.tmp && \
    mv /opt/file-mcp/appsettings.json.tmp /opt/file-mcp/appsettings.json

# Install the Crawl4AiMcp MCP server (https://github.com/magicxor/Crawl4AiMcp), pinned to a
# released version. The framework-dependent build is arch-neutral IL; agy spawns it as
# `dotnet /opt/crawl4ai-mcp/Crawl4AiMcp.dll` according to the mcp_config.json written at
# startup by AgyMcpConfigHostedService. It is a local stdio server that proxies the crawl4ai
# REST backend (the crawl4ai sidecar container on the compose network, http://crawl4ai:11235).
# Empty the output-dir allow-list in the shipped appsettings.json so the baked-in baseline
# allows nothing (Crawl4AiMcp treats an empty pattern list as deny-all) and the env override
# written by AgyMcpConfigHostedService fully defines it. Fail-closed: if the override ever
# goes missing every write is blocked.
ENV CRAWL4AI_MCP_VERSION=0.0.2
RUN mkdir -p /opt/crawl4ai-mcp && \
    curl -fsSL "https://github.com/magicxor/Crawl4AiMcp/releases/download/${CRAWL4AI_MCP_VERSION}/Crawl4AiMcp-${CRAWL4AI_MCP_VERSION}.tar.gz" \
      | tar -xz -C /opt/crawl4ai-mcp && \
    jq '.Crawl4Ai.AllowedOutputPatterns = []' /opt/crawl4ai-mcp/appsettings.json > /opt/crawl4ai-mcp/appsettings.json.tmp && \
    mv /opt/crawl4ai-mcp/appsettings.json.tmp /opt/crawl4ai-mcp/appsettings.json

# Install the QuickChartMcp MCP server (https://github.com/magicxor/QuickChartMcp), pinned to a
# released version. The framework-dependent build is arch-neutral IL; agy spawns it as
# `dotnet /opt/quickchart-mcp/QuickChartMcp.dll` according to the mcp_config.json written at
# startup by AgyMcpConfigHostedService. It is a local stdio server that renders Chart.js configs
# via the QuickChart backend (the quickchart sidecar container on the compose network,
# http://quickchart:3400). Empty the output-dir allow-list in the shipped appsettings.json so the
# baked-in baseline allows nothing (QuickChartMcp treats an empty pattern list as deny-all) and
# the env override written by AgyMcpConfigHostedService fully defines it. Fail-closed: if the
# override ever goes missing every write is blocked.
ENV QUICKCHART_MCP_VERSION=0.0.11
RUN mkdir -p /opt/quickchart-mcp && \
    curl -fsSL "https://github.com/magicxor/QuickChartMcp/releases/download/${QUICKCHART_MCP_VERSION}/QuickChartMcp-${QUICKCHART_MCP_VERSION}.tar.gz" \
      | tar -xz -C /opt/quickchart-mcp && \
    jq '.QuickChart.AllowedOutputPatterns = []' /opt/quickchart-mcp/appsettings.json > /opt/quickchart-mcp/appsettings.json.tmp && \
    mv /opt/quickchart-mcp/appsettings.json.tmp /opt/quickchart-mcp/appsettings.json

# Install the MovieAdvisor MCP server (https://github.com/magicxor/MovieAdvisor), pinned to a
# released version. The framework-dependent build is arch-neutral IL; agy spawns it as
# `dotnet /opt/movieadvisor-mcp/MovieAdvisor.McpServer.dll` according to the mcp_config.json
# written at startup by AgyMcpConfigHostedService. It is a local stdio server over the MovieAdvisor
# REST API (the movieadvisor-api sidecar on the compose network, http://movieadvisor-api:8080),
# which owns the per-chat history of which releases a chat has already been offered. Unlike the
# other servers it writes no files, so there is no path allow-list to empty out - and the chat it
# serves is not configured here either: it comes from TELEGRAM_CHAT_ID, which AcpSessionPool
# injects into each chat's agy process. What IS emptied is the baked-in BaseUrl, which points
# at localhost and is never right inside this container: fail-closed, so a missing env override
# stops the server at startup instead of failing every tool call with a connection error.
ENV MOVIEADVISOR_MCP_VERSION=0.0.0-alpha.4
RUN mkdir -p /opt/movieadvisor-mcp && \
    curl -fsSL "https://github.com/magicxor/MovieAdvisor/releases/download/${MOVIEADVISOR_MCP_VERSION}/MovieAdvisor.McpServer-${MOVIEADVISOR_MCP_VERSION}.tar.gz" \
      | tar -xz -C /opt/movieadvisor-mcp && \
    jq '.MovieAdvisorApi.BaseUrl = ""' /opt/movieadvisor-mcp/appsettings.json > /opt/movieadvisor-mcp/appsettings.json.tmp && \
    mv /opt/movieadvisor-mcp/appsettings.json.tmp /opt/movieadvisor-mcp/appsettings.json

# Pin the agy CLI to the installed version; never let it self-update at runtime.
ENV AGY_CLI_DISABLE_AUTO_UPDATE=true

# Run as a dedicated non-root user so agy can persist auth/state under HOME.
RUN useradd -m -s /bin/bash agent
ENV HOME=/home/agent

# Pre-create the agy state directory owned by the runtime user. A named volume
# mounted here (see deploy workflow) inherits this ownership on first creation,
# so the non-root `agent` user can write to it. Without this the volume mount
# point is created as root:root and agy fails with UnauthorizedAccessException.
RUN mkdir -p /home/agent/.gemini && chown -R agent:agent /home/agent/.gemini

WORKDIR /app
COPY --from=publish --chown=agent:agent /app/publish .

# The agy security policy (deny ALL shell commands, restrict file access to the
# per-chat workspace and brain dir) is enforced in code at startup — see
# AgySecurityPolicyHostedService — so it can never be forgotten or shadowed.
# File delivery goes through the filemcp MCP server, not the shell. The policy is
# fail-closed: for everything outside the allow list agy asks the bot, which refuses.

USER agent
# Telegram webhook endpoint (only mapped when Pacos__WebhookUrl is set); the aspnet base image
# makes Kestrel listen here via ASPNETCORE_HTTP_PORTS.
EXPOSE 8080
HEALTHCHECK --interval=30s --timeout=5s --retries=3 \
  CMD pgrep -f Pacos.dll || exit 1
ENTRYPOINT ["tini", "--", "dotnet", "Pacos.dll"]
