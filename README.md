# Crystal Code

**An extensible, local-first coding agent built on .NET and Crystal.**

Crystal Code brings model-driven software development to your own workspace. Explore a codebase, plan changes, implement features, run tests, and delegate tasks to specialized Agents. Choose your models, customize your tools and prompts, and control how the agent acts through configurable modes and approvals.

Work in the interactive terminal, use the official [Web UI](https://web.crystalcode.ink), connect an ACP-compatible editor, integrate over HTTP, or run a task headlessly in a script or CI pipeline.

[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
[![.NET](https://img.shields.io/badge/.NET-11-512BD4.svg)](https://dotnet.microsoft.com/)
[![Platforms](https://img.shields.io/badge/platforms-linux%20%7C%20linux--musl%20%7C%20macos%20%7C%20windows-informational.svg)](#get-started)
[![Tests](https://github.com/YELANDAOKONG/CrystalCode/actions/workflows/test.yml/badge.svg?branch=master)](https://github.com/YELANDAOKONG/CrystalCode/actions/workflows/test.yml)
[![Release](https://github.com/YELANDAOKONG/CrystalCode/actions/workflows/release.yml/badge.svg)](https://github.com/YELANDAOKONG/CrystalCode/actions/workflows/release.yml)

[Official Site](https://crystalcode.ink) · [Web UI](https://web.crystalcode.ink) · [Web UI Source](https://github.com/YELANDAOKONG/CrystalCode.Web) · [Get started](#get-started) · [Features](#features) · [Interfaces](#interfaces) · [Command line](#command-line) · [Configuration](#configuration) · [User guide](docs/user-guide.md)

> [!IMPORTANT]
> **Crystal Code is looking for more maintainers.**
>
> Beyond the items listed in `TODO.md`, there are still many planned features to implement, improvements to make, and unresolved issues to address. As the project is currently maintained by a single developer, development resources are limited and progress is relatively slow.
>
> If you're interested in helping maintain the project, open a GitHub issue and tell us what you'd like to work on.
>
> For feature improvements and bug fixes, feel free to open a pull request directly.
>
> Please note that contributor-related agreements and policies have not yet been established. Preparation of these documents will begin once the first external pull request is opened.
>
> All contributions are greatly appreciated!

![Crystal Code terminal session in Work mode](docs/latest.png)

<a name="features"></a>

## ✨ Features

- **🖥️ Choose your interface.** Work in the terminal, use the official [Web UI](https://web.crystalcode.ink), connect an ACP-compatible editor with `crystal bridge`, or serve a session over HTTP to another front end with `crystal server`.
- **🎛️ Control how work happens.** Plan mode offers built-in reading and planning tools; Work also enables file edits and shell commands. Custom modes and risk-aware approvals let you shape what the agent can do.
- **🧵 Keep work moving.** Follow streamed responses and tool calls, queue follow-ups, resume or fork saved sessions, and compact older context automatically or with `/compact`.
- **🔌 Choose your models and sign-in.** Use built-in DeepSeek, OpenAI, Gemini, and Ollama providers; configure OpenAI-compatible Chat Completions, OpenAI Responses, or Anthropic Messages endpoints; or sign in to the ChatGPT account integration with `crystal login` or `/login`.
- **📎 Work with project files and media.** Attach supported workspace or clipboard images, plus audio, video, PDFs, and text where the selected model and provider allow them. Dedicated description models can describe files for session models without native input.
- **🧩 Extend the toolset.** Load skills, plugins, and operator tool sets; connect MCP servers for tools, resources, prompts, elicitation, and roots.
- **👥 Delegate bounded work.** When enabled, child Agents can use `general`, read-only `explore`, and Work-only `work`; configure them with `/agents` and inspect one with `/child` or F7. They are off by default.

Crystal Code is the coding product built on the sibling [Crystal](https://github.com/YELANDAOKONG/Crystal) library. The terminal, `crystal server`, `crystal web`, and `crystal bridge` are its operator surfaces; the official [Web UI](https://web.crystalcode.ink), `CrystalCode.Web`, is maintained separately. `crystal run` is the headless entry for one task.

<a name="interfaces"></a>

## 🖥️ Interfaces

| Interface | Entry point | Use it for |
| :--- | :--- | :--- |
| Terminal | `crystal` | Full interactive coding experience |
| Official Web UI | [web.crystalcode.ink](https://web.crystalcode.ink) | Official browser UI |
| HTTP Server | `crystal server` | Custom clients and programmatic session control |
| Web host | `crystal web` | Hosting separately supplied web files with the session API |
| ACP Bridge | `crystal bridge` | ACP-compatible editors such as Zed |
| Headless | `crystal run <task>` | One-off tasks, scripting and CI |
| Operator space | `crystal space` | Working in your dedicated Crystal Home workspace |

The interactive interfaces and HTTP server host one session per process. Headless execution exits after the task and denies requests that require an operator. The `crystal web` command serves operator-provided files from `~/.crystal/web`; it does not bundle the separately maintained official Web UI.

<a name="get-started"></a>

## 🚀 Get started

### 📦 1. Install

The self-contained release supports Linux (glibc and musl, such as Alpine) on x64 and ARM64, macOS on x64 and ARM64, and Windows on x64 and ARM64.

Linux and macOS are the recommended platforms. On Windows, install [Git for Windows](https://git-scm.com/install/windows); its Git Bash provides the `bash` shell the built-in `bash` tool uses.

**Linux or macOS**

```bash
curl --fail --location --show-error \
  https://raw.githubusercontent.com/YELANDAOKONG/CrystalCode/master/scripts/install.sh | sh
```

**Windows PowerShell**

```powershell
Invoke-RestMethod `
  -Uri https://raw.githubusercontent.com/YELANDAOKONG/CrystalCode/master/scripts/install.ps1 | Invoke-Expression
```

The installer places the application under `~/.crystal/binaries/code/` and adds that directory to your path. On Linux and macOS it also aliases `crystal` to `CrystalCode`; on Windows the command stays `CrystalCode`. Open a new terminal after installation. To inspect a script before running it, download it first and run the local copy.

### 🔑 2. Set an API key

Write the key in `~/.crystal/credentials.json` under the provider name. For the default DeepSeek provider the file looks like:

```json
{
  "deepseek": { "apiKey": "" }
}
```

The value is plain text. Where the operating system allows it, the file is limited to the owner.

`DEEPSEEK_API_KEY`, `OPENAI_API_KEY`, or `<PROVIDER>_API_KEY` overrides that file for the process that receives it. Use an environment variable for a single launch or a CI runner. See [Credentials](docs/user-guide.md#credentials) for the full lookup order.

### 🏁 3. Start in your repository

```bash
cd /path/to/your/repository
crystal
```

On Windows, run `CrystalCode` instead of `crystal`. The current directory becomes the workspace. The first run creates `~/.crystal/config.json`; the default selection is DeepSeek's `deepseek-flash` model.

Inside the app, type `/help` for commands and shortcuts. Use Tab to cycle modes, `/plan` to toggle Plan and Work, or `/mode <name>` to pick one (including custom modes under `modes/`). The [interactive session guide](docs/user-guide.md#interactive-session) covers the composer, image attachments, and follow-up queue.

## ⌨️ Everyday Slash commands

Type these inside a running session; `/help` lists them all.

| Command | What it does |
| :--- | :--- |
| `/plan` | Switch between Plan and Work |
| `/mode` | List modes, or switch with `/mode <name>` |
| `/model` | List or select a configured provider and model |
| `/approval` | View or change the approval mode |
| `/attach <path>` | Attach a supported image from the workspace |
| `/resume` | Choose a saved session for this workspace, another directory, or every workspace |
| `/fork` | Branch the current conversation into a new session |
| `/compact` | Summarize older context now |
| `/pursue` | Work toward an objective until a checker model finds it met |
| `/login` | Sign in to an account provider; `/logout` removes the login |
| `/stats` | Show session token and tool statistics |
| `/agents` | List child Agents, or turn them on, set concurrency, or choose a model |
| `/child` | Inspect one child session, or return to the parent |
| `/help` | Show all commands and shortcuts |

See the [complete command reference](docs/user-guide.md#slash-commands).

<a name="command-line"></a>

## 💻 Command line

Run these from your shell. The interactive terminal, `crystal server`, `crystal web`, and `crystal bridge` host a session; the others start, do their work, and exit without one:

| Command | What it does |
| :--- | :--- |
| `crystal server` | Serve one session over HTTP so another front end, such as a web page or a desktop program, can drive it. Prints one JSON `listening` line and writes `~/.crystal/server/<pid>.json`. A bearer token is required by default (`CRYSTAL_SERVER_TOKEN`, `--token-file`, `--token-stdin`, or generated); `--auth none` turns it off, and `server.auth` in `config.json` changes the default. Accepts the same session options as `crystal`, plus `--listen`, `--socket`, `--api-base`, `--tls-cert`/`--tls-key`, `--allow-host`, `--allow-origin`, `--expose-header`, and `--allow-private-network`. See [docs/server.md](docs/server.md) |
| `crystal web` | `crystal server` plus the web front end you put in `~/.crystal/web`. It does not bundle the separately maintained official [Web UI](https://web.crystalcode.ink). The API is fixed under `/api`, `GET /config` at the root tells the page its `apiBase` and whether authentication is on, and files and `/config` need no token. Starts without authentication by default (with a warning); `--auth token` or `web.auth` in `config.json` turns tokens on. The page's own origin is allowed; others need `--allow-origin`. Accepts every `crystal server` option except `--api-base`, plus `--spa-fallback on\|off`. See [docs/server.md](docs/server.md#web-mode) |
| `crystal bridge` | Serve one session to an Agent Client Protocol (ACP) editor such as Zed, which starts it as a subprocess and speaks ACP on stdin and stdout: saved sessions with load, resume, and fork, streaming, tool calls with diffs, permission, config options, the editor's MCP servers and extra directories, forms, child Agents, compaction updates, and `_crystal/*` extensions for the rest of the session. Configure the editor with `{"command": "crystal", "args": ["bridge"]}`. Accepts the same session options as `crystal`, plus `--workspace` and `--space` for a session request without `cwd`. See [docs/bridge.md](docs/bridge.md) |
| `crystal run <task>` | Run one task without a terminal and exit. Anything that would ask the operator is denied. Use `--format rich` for styled terminal output or `--format json` for machine-readable rounds, approvals, and results. Accepts process-only overrides such as `--provider`, `--model`, `--workspace`, `--approval`, and repeatable `--prompt-attachment`; they are not written to `config.json` |
| `crystal space` | Open the terminal in the operator space at `~/.crystal/space` |
| `crystal version` | Print the build identity and exit |
| `crystal plugins` | List, show, enable, or disable one operator plugin outside a session |
| `crystal tools` | List, show, enable, or disable one operator tool set outside a session |
| `crystal mcp` | List, show, enable, or disable one MCP server outside a session |
| `crystal login [provider]` | Sign in to an account provider. Without a provider, list account providers and their login state. `--no-browser` prints the link instead of opening it |
| `crystal logout [provider]` | Remove the saved login of an account provider |
| `crystal skills` | List or show the skills found for the workspace outside a session. Skills have no enable or disable here |
| `crystal promptsets` | List, show, enable, or disable one Home prompt set. Enabling one turns the others off |
| `crystal prompt-attachments` | List, show, enable, or disable one prompt attachment in Home or the workspace |

See the [headless run](docs/user-guide.md#headless-run) and [operator space](docs/user-guide.md#operator-space) sections of the user guide for the full option list.

### Shell completion

#### Bash

Add this line to your Bash startup file, or run it in the current shell.

```bash
complete -o filenames -C 'crystal __complete "$BASH_VERSION"' crystal
```

#### zsh

Save [`_crystal`](scripts/completions/_crystal) as
`~/.zsh/completions/_crystal`, creating the directory if needed. Add the
directory to `fpath` in `~/.zshrc` before running `compinit`.

```zsh
fpath=(~/.zsh/completions "${fpath[@]}")
autoload -Uz compinit
compinit
```

If your configuration already runs `compinit`, add only the `fpath` line
before that call. Open a new shell to load the completion.

Press Tab after a command, option, or partial value. For example,
`crystal --provider <Tab>` lists local provider names, and
`crystal -p <provider> --model <Tab>` lists that provider's models.

<a name="configuration"></a>

## ⚙️ Configuration

Preferences and provider definitions are separate:

| File | Purpose |
| :--- | :--- |
| `~/.crystal/config.json` | Active provider and model, approval mode, and session preferences |
| `~/.crystal/providers.json` | Additional provider endpoints and model definitions |
| `~/.crystal/providers/` | More provider files, optionally grouped in first-level subdirectories |
| `~/.crystal/credentials.json` | Plain-text API keys, one entry per provider |
| `~/.crystal/access.json` | Default extra directories for new sessions, per workspace |

The built-in catalog includes DeepSeek, OpenAI, Gemini, and Ollama; Anthropic Messages (Claude) is also a built-in protocol reachable by adding a provider entry. You can select any model listed in the effective catalog with `/model`, or use `--provider` and `--model` when starting the app. [Provider configuration](docs/user-guide.md#configuration) explains protocols, model fields, and examples.

Outside Full mode, file-tool access outside the workspace follows session access rules and the selected approval mode. Full bypasses the workspace fence and session read-only rules. Shell commands start in the workspace but are not sandboxed. Credential paths remain forbidden. [Approval modes](docs/user-guide.md#approval) explain which calls ask you, use a reviewing model, or pass automatically.

## 🔨 Build from source

You need the .NET 11 SDK and a sibling checkout of [Crystal](https://github.com/YELANDAOKONG/Crystal) at `../Crystal`.

```bash
dotnet build CrystalCode.sln
dotnet test CrystalCode.sln
dotnet run --project CrystalCode -- --provider deepseek --model deepseek-flash
```

To install this checkout as `crystal`:

```bash
sh scripts/install-local.sh
```

On Windows:

```powershell
powershell -ExecutionPolicy Bypass -File scripts/install-local.ps1
```

The script checks for the .NET 11 SDK, the sibling Crystal checkout, and the current platform, then publishes Release into `build/` with the release workflow arguments (`--self-contained true`, `-p:PublishSingleFile=true`, and the matching runtime). It replaces `~/.crystal/binaries/code/` and leaves configuration, credentials, and prompts in place. The script locates the repository from its own path.

Run `dotnet build`, `dotnet test`, and `dotnet run` from the Crystal Code repository root. To work on a different repository, add `--workspace <path>` after the final `--` in the `dotnet run` command. A TTY is required for the interactive UI, and `bash` must be on the path (Git Bash is used on Windows when available).

## 🤝 Contributing

Maintainers can write a commit message and commit the current change with [`commit.sh`](commit.sh). It runs `crystal run` in this repository. Extra arguments are appended to the task. The run skips external tools and the directory trust check, and it does not record the directory as trusted.

Branch roles: `master` is the main development branch. `release` is the release branch; a push to it runs the release workflow, which builds and publishes the release artifacts. `test` is used to trigger the test workflow; a push to it runs the test matrix on all supported platforms.

## 📚 Documentation

- 📘 [User guide](docs/user-guide.md): installation, configuration, commands, tools, sessions, and prompts
- 🧰 [External tools](docs/external-tools.md): tool-set format and runners
- 🧩 [Plugins](docs/plugins.md): plugin contract, tools, and hooks
- 🔌 [MCP servers](docs/mcp.md): connect MCP servers and use their tools
- 🌐 [crystal server](docs/server.md): HTTP and event-stream protocol for other front ends
- 🌉 [crystal bridge](docs/bridge.md): Agent Client Protocol front end for editors
- 📄 [Product definition](BUSINESS.md): scope and terminology
- 📋 [Deferred work](TODO.md): deferred, priority, and undecided buckets
- 🏗️ [Architecture](ARCHITECTURE.md): components and runtime behavior
- 📏 [Engineering standards](STANDARDS.md): source and verification rules
- 🤖 [Agent instructions](AGENTS.md): repository guidance for coding agents

## 🗺️ Roadmap

The full list is in [TODO.md](TODO.md); its priority buckets are not a schedule. Current MCP support includes tools, resources, prompts, elicitation, and roots; remaining gaps include sampling, remote-server OAuth, audio results, and URL-mode elicitation ([MCP guide](docs/mcp.md)). Child Agents and their current configuration are implemented; additional configuration work remains under evaluation. Other deferred work includes image generation, provider model-list discovery, and .NET tool packaging. Audio and video description beyond Gemini, an operating-system sandbox, and switchable thinking-chain compression also remain deferred. `crystal bridge` is the editor-facing front end on stdio, not an engine protocol; see [docs/bridge.md](docs/bridge.md). `crystal server` serves one session over HTTP to other front ends; see [docs/server.md](docs/server.md). Thinking-chain compression would, after each thinking pass, ask a model to compress and summarize that thinking according to a requirement. It is not context compaction. Image, audio, and video input is available for supported models and providers. A disk plugin may add fields to the custom status line; the default status bar stays adaptive. `/model` selects a configured provider and model; it does not edit the catalog. Plan and Work are built in; operators can add custom modes under `modes/`.

## 📄 License

[MIT](LICENSE)
