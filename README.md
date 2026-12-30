# Pacos Telegram Bot

[![master branch - test, build, push, deploy](https://github.com/magicxor/pacos-agy-acp/actions/workflows/on_master_push.yml/badge.svg)](https://github.com/magicxor/pacos-agy-acp/actions/workflows/on_master_push.yml)
[![Ask DeepWiki](https://deepwiki.com/badge.svg)](https://deepwiki.com/magicxor/pacos-agy-acp)

Pacos is a .NET-based Telegram bot designed to interact in group chats. It drives the agy (Google Antigravity) CLI agent over ACP (Agent Client Protocol), using the CLI's built-in `agy acp` server, to produce chat responses, run tools, and deliver generated files.

*The alpaca was scientifically described by Carl Linnaeus in his System of Nature (1758) under the Latin name Camelus pacos.*

![scr1](https://user-images.githubusercontent.com/8275793/231939658-5b52f5c3-2dba-4313-9756-4d8b16d14627.jpg)

## Features

- **AI-Powered Chat**: Responds to mentions (e.g., "pacos", "пакос") or direct messages by driving the agy agent over ACP. Each chat gets its own working directory holding a persona steering file (`AGENTS.md`) and a set of agy Agent Skills (`.agents/skills/<skill>/SKILL.md`) that carry the tool-specific instructions and are loaded on demand instead of on every turn.
- **Image Generation**: Generate or modify images via the `!drawx <prompt>` command. An optional source image can be supplied with the command or by replying to a message that contains one.
- **Movie Releases**: Answers "what is new in cinemas" per chat. The `movieadvisor` MCP server asks the `movieadvisor-api` sidecar which current releases this chat has not been offered yet; the sidecar refreshes the catalogue on its own daily schedule and remembers what it handed out, so nothing is suggested twice. The chat it answers for comes from `TELEGRAM_CHAT_ID`, injected per chat into the agent process — never from a tool argument the model could get wrong.
- **Web Search**: The `websearch` MCP server hands the agent a single `web_search` / `web_extract` tool pair backed by several search providers (Exa, Parallel, Tavily, Linkup, Brave, Firecrawl) with automatic failover, instead of one tool per provider. It is [web-search-plus-mcp](https://github.com/robbyczgw-cla/web-search-plus-mcp) running in the `websearch-mcp` sidecar behind an [mcp-proxy](https://github.com/sparfenyuk/mcp-proxy) stdio-to-Streamable-HTTP bridge (both resolved by `uvx` from the official `uv` image, no custom build); agy reaches it via `serverUrl` over the compose network. Provider keys are the sidecar's environment variables (`EXA_API_KEY`, `PARALLEL_API_KEY`, `TAVILY_API_KEY`, `LINKUP_API_KEY`, `BRAVE_API_KEY`, `FIRECRAWL_API_KEY`; every one optional), the provider order and routing preferences are `websearch-mcp.config.json`.
- **File Delivery**: The agent can return generated files (images, documents, etc.) by moving them into the chat's output directory (one fixed path per chat, emptied around every turn) via the filemcp MCP server, which the bot then forwards back to the user.
- **Chat Management**:
    - **Reset History**: Users can clear the agent's session for a specific chat with the `!resetx` command.
    - **Automatic Reset**: When Google's content safety filters block a turn, the filters would block every later prompt of that conversation too, so the bot does not retry: it resets the chat's session itself and says so under the error.
- **Language Identification**: Detects the language of incoming messages to tailor responses (using `NTextCat` with `Core14.profile.xml`).
- **Sandboxed Execution**: An enforced agy permission policy (written at startup) denies all shell commands and restricts the agent's file access to its per-chat workspace and the brain staging dir; whatever the policy does not explicitly allow agy asks the bot about, and the bot refuses. agy ends the turn on such a refusal, so the bot then tells the agent what happened and lets it finish its reply. File delivery is handled by the filemcp MCP server, not the shell. The real isolation boundary is the container (non-root user, restricted volume).
- **Asynchronous Processing**: Handles incoming Telegram updates and agent interactions asynchronously using a background task queue to ensure responsiveness.

## Core Technologies

- **Framework**: .NET (Worker Service)
- **Telegram API**: [Telegram.Bot](https://github.com/TelegramBots/telegram.bot) library
- **AI Agent**: agy ([Google Antigravity CLI](https://antigravity.google/docs/cli-using)), driven via its native [ACP server](https://antigravity.google/docs/cli/acp) (`agy acp`), one long-lived process per chat
- **Logging**: NLog (configured via `nlog.config`)
- **Configuration**: Standard .NET configuration (e.g., `appsettings.json`, environment variables)
- **Language Detection**: `NTextCat`

## Configuration

The bot reads its settings from environment variables or an `appsettings.json` file under the `Pacos` section.

**Required:**

- `TelegramBotApiKey`: Your Telegram Bot API token.
- `AllowedChatIds`: An array of Telegram chat IDs where the bot is permitted to operate.
- `ChatModel`: The model every chat session runs on: a label or an id from `agy models` (e.g. `Gemini 4 Hydrogen (High)` or `gemini-4-hydrogen-high`; both include the thinking level). It is selected for each new session over ACP; a name agy does not offer fails the session with an error that lists the available models.

**Optional:**

- `FallbackChatModel`: Model retried once when the primary model fails with a quota error (HTTP 429 / RESOURCE_EXHAUSTED). Pick one billed against a different quota pool than `ChatModel` (e.g. `Claude Sonnet 5.5 (Medium)` when the primary is a Gemini model); like `ChatModel`, a label or an id from `agy models`. Empty disables the fallback.
- `WebhookUrl`: Public HTTPS URL for receiving updates via a Telegram webhook (e.g. `https://pacos.example.com/telegram/webhook`). The bot registers it on startup with a per-run secret token and serves the URL's path on its HTTP port (`8080` in the Docker image), so a reverse proxy must forward that path unchanged. Empty (default) deletes any registered webhook and uses long polling.
- `AgyAcpCommand`: The agy executable; each chat gets its own `agy acp` process (default: `agy`).
- `AgyAcpArgs`: Extra flags appended to `agy acp` (e.g. `--log-file`).
- `WorkingDirectoryRoot`: Root directory under which per-chat working directories are created (default: a folder under the system temp directory).
- `GeminiApiKey`: Optional Gemini API key for non-interactive auth. It is passed to the agy subprocess as `GEMINI_API_KEY`, and `modelProvider` is set to `gemini` in the generated `settings.json` (the variable has no effect on its own), so model requests go straight to the Gemini API and the models on offer are those of the key. When empty, agy relies on its own persisted OAuth credentials (e.g. `~/.gemini`).
- `PromptTimeoutSeconds`: Per-turn budget (default: `300`). Pacos cancels a turn that runs this long (`session/cancel`) and reports it as timed out (anything produced so far is still delivered; a turn with nothing usable fails once, without retries). The watchdog that kills an agy process which does not end the cancelled turn is derived from it (+15%, and always at least 10s beyond the budget).
- `SessionIdleTimeoutMinutes`: When a chat has been idle (no prompt to the agent) for longer than this, its session — the agy process and the MCP servers it started — is disposed, and the next prompt starts a fresh one instead of resuming — and paying the tokens for — the stale conversation (default: `180`; `0` disables).
- `AgyCommandRuleMode`: Which set of agy command-permission rules to write (`denyall` (default) or `off`).

## Setup and Running

1.  Ensure you have the .NET SDK and the `agy` executable (1.5.30 or newer: the ACP server of earlier versions ignores the permission policy, so every MCP tool call is refused) available on `PATH`, and that agy is signed in (`agy login --status`).
2.  Configure the required settings (see **Configuration** section).
3.  Create `Core14.profile.xml` (for NTextCat language identification) in the application's root directory.
4.  Run the application:
    ```bash
    dotnet run
    ```

When running in Docker, the agy state directory (`/home/agent/.gemini`) should be backed by a named volume so the agent's OAuth credentials and state persist across deployments (see the deploy workflow). The `movieadvisor-api` sidecar keeps its SQLite database on the `movieadvisor-state` volume for the same reason: without it every chat's movie history resets on redeploy and the whole cinema line-up looks new again.

The Docker image pins agy through `AGY_VERSION` in `Pacos/Dockerfile`. agy reports a failed turn (quota exhausted, model unreachable) not as a protocol error but as an ordinary agent message, one line of the form `⚠ <error>`, which the bot recognizes to retry or switch to the fallback model; re-check that format when bumping the version (`AgyErrorNotice` and its tests pin a captured sample). A turn blocked by the content safety filters is reported the same way but resets the session instead, and is told apart by its wording, so re-check that too (`AgySafetyBlock`). A turn that ran a subagent (image generation) carries the agent's "started it, waiting" note as an ordinary message too; the bot recognizes such a turn by its `invoke_subagent` tool call and replies with the last message only, so re-check that tool name as well (`AgySubagentTurn`). The opt-in live tests exercise the installed agy end to end, including whole turns under the security policy (an allowed MCP tool, an image a subagent generated and delivered): `dotnet test --filter FullyQualifiedName~AgyAcpLive` (needs a signed-in agy on `PATH`, spends a little quota, never runs in CI). The policy tests give agy a state directory of their own, so your agy settings are not touched.

In production the webhook is reached through nginx on the host, which terminates TLS and proxies the webhook path to the container's port published on `127.0.0.1:${PACOS_HTTP_PORT}` (`docker-compose.deploy.yml`). Set the `PACOS__WEBHOOKURL` and `PACOS_HTTP_PORT` variables of each GitHub environment (a distinct port per environment) to enable it; leaving `PACOS__WEBHOOKURL` empty keeps that environment on long polling.

For local development the web search provider keys go into a git-ignored `.env` file next to `docker-compose.yml` (`EXA_API_KEY=...`, one per line); in production the deploy workflow exports them from GitHub secrets of the same names. To change the provider order, regenerate `websearch-mcp.config.json` with the aggregator's own CLI and commit the result, e.g. `uvx web-search-plus-mcp==4.1.1 config --config-path websearch-mcp.config.json set-priority exa,parallel,tavily,linkup,brave,firecrawl`.

## Bot Commands

- `pacos, <message>`: Engage in a conversation with the agent.
- `!drawx <prompt>`: Generate an image based on the provided text prompt (optionally using an attached or replied-to image as the source).
- `!resetx`: Reset the agent's session for the current chat.
