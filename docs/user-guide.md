# Crystal Code

Detailed usage reference. For a shorter introduction, start with the
[project README](../README.md).

A production coding TUI for local repositories. The terminal and
`crystal server` (an HTTP front end for other clients; see
[server.md](server.md)) are the operator surfaces. It runs a streaming model-and-tool loop, with
Plan, Work, and custom modes, risk-aware approval, automatic context compaction,
and operator data under `~/.crystal`. `crystal run` runs one task
without a terminal; anything that would ask the operator is denied.

CrystalCode consumes the [Crystal](https://github.com/YELANDAOKONG/Crystal) library. It does not modify Crystal.
It is not a Crystal demo and not a replacement for Crystal.

## What it does

From a workspace you want the agent to inspect or change, CrystalCode:

- streams a model turn with tool calls, and queues follow-ups while a
  turn is running;
- retries a failed model round on rate limits, server errors, timeouts,
  network faults, and incomplete streams, waiting with backoff;
- switches the configured provider and model with `/model`;
- switches Plan (built-in reads and wait; no edit, multi_edit, write, apply_patch, or bash) and Work
  (edit, multi_edit, write, multi-file patches, shell, and wait); `wait` takes a
  non-negative integer duration and a boolean millisecond flag, with a 600-second
  maximum per call;
- approves side effects manually, by a reviewing model, or by full
  pass-through according to risk and authority;
- compacts conversation context when usage approaches the selected
  model's window;
- delegates a bounded task to a child session when child Agents are
  enabled (off by default);
- persists configuration, permissions, and sessions under `~/.crystal`;
- talks to DeepSeek and OpenAI-compatible Chat Completions, OpenAI Responses,
  and Anthropic Messages endpoints, including operator-added gateways.

Built-in tools and all provider adapters register through the same in-process
plugin table. Operators add extra catalog tools as
tool sets under `~/.crystal/tools` and `<workspace>/.crystal/tools`.
Operators add plugins under `~/.crystal/plugins` and
`<workspace>/.crystal/plugins`. Operators connect MCP servers through
`mcp.json` in `~/.crystal` and `<workspace>/.crystal`; see [MCP servers](mcp.md).

## Install

The latest self-contained release can be installed on Linux x64 or ARM64
(glibc, or musl such as Alpine), macOS x64 or ARM64, and Windows x64 or ARM64.
The installers pick the asset for the machine, `CrystalCode-<os>-<architecture>.zip`
(for example `linux-musl-arm64`), then replace the full published contents in
`~/.crystal/binaries/code/`. On an Intel-translated shell under Rosetta,
the macOS installer chooses the ARM64 asset.

On Linux or macOS, run:

```bash
curl --fail --location --show-error \
  https://raw.githubusercontent.com/YELANDAOKONG/CrystalCode/master/scripts/install.sh | sh
```

On Windows PowerShell:

```powershell
Invoke-RestMethod `
  -Uri https://raw.githubusercontent.com/YELANDAOKONG/CrystalCode/master/scripts/install.ps1 | Invoke-Expression
```

To inspect an installer before running it, download it to a file and run it
manually instead.

The installers do not write credentials. On Linux and macOS, the installer adds
a `# Crystal Code CLI (Installer)` block to the selected zsh or bash profile.
The block adds the CrystalCode directory to PATH and aliases `crystal` to
`CrystalCode`. On Windows, the installer adds that directory to the user-level
PATH.
Open a new terminal after installation, then run `crystal` on Linux or macOS,
or `CrystalCode` on Windows.

## Not yet implemented

The full list is in [TODO.md](../TODO.md). Nothing there is scheduled.
High priority, and not in this build: a NuGet package; MCP resources, prompts, elicitation, and roots
(MCP tools are in this build); and image generation. Medium priority, and not in this build: automatically
fetching model-list information from a provider, a full code review, child Agent configuration, and provider-specific
custom-format tools such as OpenAI's `apply_patch`. Low priority, and not in
this build: .NET CLI tool support and other packaging support. An operating-system
sandbox, audio and video description beyond Gemini and Responses, non-text model output, editing provider
definitions in the TUI,
and switchable thinking-chain compression remain deferred. That last one
would, after each thinking pass, ask a model to compress and summarize
that thinking according to a requirement. Context compaction,
microcompaction, `/verbose thinking`, and a provider's summarized
thinking display are not that path. `--disable-tool` only omits a built-in for one process. The
product has two built-in modes, Plan and Work, plus operator-defined custom modes. Built-in provider
protocols are DeepSeek, OpenAI-compatible Chat Completions, OpenAI
Responses, Anthropic Messages, Gemini, and Ollama. A plugin may add
another protocol. Image, audio, and video input is available for supported models and
providers.

## Requirements

Linux and macOS are the recommended platforms. On Windows, install [Git for Windows](https://git-scm.com/install/windows) so Git Bash provides `bash` on the `PATH`.

- An API key for the selected provider in `~/.crystal/credentials.json`,
  or in the process environment for one launch (see [Credentials](#credentials))
- A TTY for the interactive alternate-screen UI. `crystal run` does not
  need a TTY
- `bash` on the `PATH` (Git Bash is used on Windows when present)

Building from source also requires:

- .NET 11 SDK
- A sibling checkout of [Crystal](https://github.com/YELANDAOKONG/Crystal) at `../Crystal` (relative to this
  repository root)

## Build

From the repository root:

```bash
dotnet build CrystalCode.sln
dotnet test CrystalCode.sln
```

To install this checkout for local development:

```bash
sh scripts/install-local.sh
```

On Windows:

```powershell
powershell -ExecutionPolicy Bypass -File scripts/install-local.ps1
```

The script checks for the .NET 11 SDK, the sibling Crystal
checkout, and the current platform. It then publishes Release into `build/`
with the same arguments as the release workflow:

```text
dotnet publish CrystalCode/CrystalCode.csproj
  --configuration Release
  --runtime <rid>
  --self-contained true
  -p:PublishSingleFile=true
  --output build
```

The workflow writes `./publish` for the GitHub asset. This script writes
`build/`, which is gitignored. It replaces `~/.crystal/binaries/code/`
and leaves configuration, credentials, and prompts in place. Each check
is printed before the script continues. The script locates the repository
from its own path.

The executable project is `CrystalCode`. The Spectre application
name is `crystal`. The session engine lives in the `CrystalCode.Engine`
class library, which the executable references.

## Run

Start from the workspace the agent should edit. The current directory
is the workspace unless `--workspace` is set.

```bash
dotnet run --project CrystalCode -- --provider deepseek --model deepseek-flash
```

CLI options:

| Option | Meaning |
| :--- | :--- |
| `-p`, `--provider <name>` | Provider name (`deepseek`, `openai`, `gemini`, `ollama`, or a name you added to `providers.json`) |
| `-m`, `--model <id>` | Model id listed under that provider |
| `-w`, `--workspace <path>` | Workspace root (default: current directory) |
| `--home <path>` | Data directory (default: `CRYSTAL_HOME`, then `~/.crystal`) |
| `-r`, `--resume [id]` | Choose a saved session. Omit the value to list this workspace. An id loads that file and stays here. A directory lists that workspace and enters it. `all` lists every workspace and enters the chosen session's directory |
| `--approval <mode>` | `default`, `edit`, `review`, `audit`, or `full` for this process |
| `--approval-model <on\|off>` | Use the saved approval model, or turn it off for this process |
| `--approval-provider <provider>` | Approval-model provider for this process. Turns the switch on |
| `--approval-model-id <model>` | Approval-model id for this process. Turns the switch on |
| `--approval-thinking <effort>` | Reviewer thinking gear for this process. Does not change `approvalModel.thinkingEffort` on disk |
| `--approval-tier <token>` | Approval-model service tier for this process. Must be listed by that model. Does not write the file |
| `--approval-speed <token>` | Approval-model speed for this process. Must be listed by that model. Does not write the file |
| `--approval-context <budget>` | Approval-model context budget for this process, such as `200k`. Must be declared by that model. Does not write the file |
| `--extended-approval <on\|off>` | Use the saved extended approval model, or turn it off for this process |
| `--extended-approval-provider <provider>` | Extended approval provider for this process. Turns the switch on |
| `--extended-approval-model-id <model>` | Extended approval model id for this process. Turns the switch on |
| `--extended-approval-thinking <effort>` | Extended reviewer thinking gear for this process |
| `--extended-approval-tier <token>`, `--extended-approval-speed <token>` | Extended reviewer service tier and speed for this process |
| `--extended-approval-context <budget>` | Extended reviewer context budget for this process |
| `--extended-approval-trigger <low\|medium\|high>` | Lowest primary risk level that runs the extended check, for this process |
| `--extended-approval-primary <on\|off>` | Show the primary verdict to the extended reviewer, for this process |
| `--compaction-model <on\|off>` | Use the saved compaction model, or turn it off for this process |
| `--compaction-provider <provider>` | Compaction-model provider for this process. Turns the switch on |
| `--compaction-model-id <model>` | Compaction-model id for this process. Turns the switch on |
| `--compaction-thinking <effort>` | Summarizer thinking gear for this process. Does not change `compactionModel.thinkingEffort` on disk |
| `--compaction-tier <token>`, `--compaction-speed <token>` | Summarizer service tier and speed for this process. Must be listed by that model. Does not write the file |
| `--compaction-context <budget>` | Summarizer context budget for this process. Must be declared by that model. Does not write the file |
| `--topic <on\|off>` | Topic naming for this process |
| `--pursue-provider`, `--pursue-model-id`, `--pursue-thinking`, `--pursue-tier`, `--pursue-speed`, `--pursue-context`, `--pursue-compaction-provider`, `--pursue-compaction-model-id`, `--pursue-compaction-thinking`, `--pursue-compaction-tier`, `--pursue-compaction-speed`, `--pursue-compaction-context`, `--pursue-limit <name=value>` | Pursue checker model, its compaction model, and limits for this process; pass each provider and model id together. Not written to `config.json` |
| `--topic-provider`, `--topic-model-id` | Topic model for this process; pass both. Without them the saved choice or the session model applies |
| `--topic-thinking`, `--topic-tier`, `--topic-speed`, `--topic-context` | Topic model gear and own slots for this process. Does not write the file |
| `--image-model <on\|off>`, `--audio-model <on\|off>`, `--video-model <on\|off>`, `--document-model <on\|off>` | Use the saved resource description model, or turn it off for this process |
| `--image-provider`, `--image-model-id`, and the same for `audio`, `video`, and `document` | Resource description model for this process. Turns that switch on |
| `--image-thinking`, `--image-tier`, `--image-speed`, `--image-context`, and the same for `audio`, `video`, and `document` | That model's gear, tier, speed, and context budget for this process. Does not write the file. Audio, video, and document description models have no runtime tool integration |
| `--plan` / `--work` / `--mode <name>` | Start in Plan, Work, or a custom mode. Omit all to keep Work, or the mode saved on a resumed session. Pass only one |
| `--thinking <effort>` | Same values as `/thinking` |
| `--context <budget>` | Local context budget for the selected model when it declares more than one. Same text as `/context` (`272k`, `1m`, or an exact token count). A model with one budget, or a budget it does not declare, is rejected. Does not write `contextSelections` |
| `--tier <token>` | Service-tier token the selected model lists. Does not write `tierSelections` |
| `--speed <token>`, `--fast <token>` | Speed token the selected model lists. Does not write `speedSelections` |
| `--estimator <name>` | Select default, classic, heuristic, adaptive, provider or auto for this launch |
| `--estimator-plugin <directory>` | Resolve the name from `--estimator` in this plugin |
| `--prompt-set <name>` | Force one home prompt set for this process, even when its `prompt.json` says `enabled` false. `default` forces the built-in text. `/promptset` switching is refused and does not write the file. Listing and export stay available |
| `--prompt-attachments <on\|off>` | `on` follows each attachment's `enabled` flag and `order`. `off` appends nothing and refuses enable, disable, up, and down. Listing stays available |
| `--prompt-attachment <name>` | Repeatable. Appends that attachment after the enabled set for this process, even when its file says `enabled` false. Does not write the file. Rejected together with `--prompt-attachments off` |
| `--skills`, `--external-tools`, `--mcp`, `--plugins` | `on` or `off` for this process |
| `--agents <on\|off>` | Enable or disable child Agents for this process. Does not write `config.json` |
| `--agents-concurrency <count>` | Active child invocations for this process, from 1 to 8. Does not write the file |
| `--agents-model-calls <count>`, `--agents-tool-calls <count>`, `--agents-duration <seconds>` | Per-run child limits for this process. `unlimited` removes one. Does not write the file |
| `--rules <value>` | `on` or `off` for both rule-file sides, or `global=on\|off` and `project=on\|off`. Does not affect `instructions.md` or `.crystal.md` |
| `--theme <name>` | Color theme for this process: `default`, `dark`, `light`, or a file in `~/.crystal/themes`. Not written to `config.json` |
| `--model-calls <count>` | Model rounds for each turn. `unlimited` removes that cap |
| `--tool-calls <count>` | Tool calls for each turn. `0` allows none. `unlimited` removes that cap |
| `--duration <seconds>` | Wall-clock cap for each turn. `unlimited` removes that cap |
| `--bash-timeout <seconds>` | Foreground per-command bash cap. `unlimited` disables that timer |
| `--disable-tool <name>` | Repeatable. Omits that built-in tool for this process. An unknown name refuses to start. Does not write the file, and does not free the name |

These flags shape this process only. They are not written to `config.json`
or `prompt.json` at startup. A later slash command that saves a preference
writes that preference. It also writes `--provider` and `--model` when those
were passed. It does not write the other flags above. Only one of `--plan`,
`--work`, and `--mode` may be passed. `crystal space` accepts the same flags except
`--workspace`.

`--help` prints the same options.

The first run creates `~/.crystal` (or `--home` / `CRYSTAL_HOME`) and
writes a starter `config.json` if one is missing. Defaults are
provider `deepseek`, model `deepseek-flash`, approval `default`,
compaction at 80% of the selected model's `contextWindow`, and a maximum
summary output of 24,576 tokens. Set `summaryOutputTokens` in `config.json` to
change the summary output ceiling; the effective value is also capped by the
summary model and context window.

The first interactive launch in a directory asks whether you trust it
when `workspaceTrust` is on (the default). Inside a git repository the
question names the repository root, and trusting it covers later
launches in that repository. Outside a repository only that directory
is trusted. Yes is written to `~/.crystal/trusted.json`. No exits
without writing that file, so the next launch asks again. A redirected
terminal cannot ask and exits with an error. `/trust off` skips later
prompts. `/cd` into an untrusted root asks again; No stays in the
current workspace.

If the provider has more than one model and neither `config.json` nor
`--model` picks one, the process exits and asks for `--model`.

## Operator space

`crystal space` creates `~/.crystal/space` when it is missing and opens the
terminal there. `--home` selects the data directory, so the space is
`{home}/space`. The command accepts the same session flags as `crystal`,
including `--provider`, `--model`, `--resume`, `--prompt-set`, and the other
process-only overrides. It does not accept `--workspace`.

That directory is trusted without a prompt and without a `trusted.json`
entry. `/space` creates it when missing and switches there. It uses the
same trust and reload path as `/cd`, and does not ask. Trust does not climb to a parent git
repository, and `/trust forget` does not remove it. A subdirectory follows
the ordinary trust rule. If `space` itself is a git repository, its children
share that trust root. Sessions there are saved under the absolute path,
the same way as any other workspace.

`crystal run --space` creates that directory when it is missing and runs
one task there. It does not write a trust entry. `--space` cannot be
combined with `--workspace`.

## Version

`crystal version` and `crystal --version` print the build identity and exit.
They do not open the terminal and do not read configuration.

`crystal plugins` and `crystal tools` list, show, enable, or disable one
directory. They print a Spectre.Console table unless `--format text` is
set. They do not open a session and do not write `config.json`.

`crystal skills list|show` lists the skills found for the workspace or shows
one by name, with `--home`, `--workspace`, and `--format text`. Skills have no
enable or disable command because they are discovered from several trees
rather than one manifest.

`crystal mcp list|show|enable|disable` does the same for one MCP server. It
changes only that server's `enabled` field and never prints its command,
arguments, headers, or URL.

`crystal promptsets` and `crystal prompt-attachments` do the same for
`prompt.json`. Prompt sets are Home-only: `list`, `show`, `enable`, and
`disable` accept `--home` and `--format text`. Enabling one set turns the
others off. Prompt attachments also accept `--workspace` and
`--source home|project`. Neither command creates a missing directory or
writes `config.json`.

For `plugins`, `tools`, `mcp`, and `prompt-attachments`, use `list --source
home` or `list --source project` to display entries from one tree.
If Home and the project `.crystal` directory are the same, the shared
entries are listed under Home.

```text
Crystal Code   3f2a1b0c9d8e7f6a5b4c3d2e1f0a9b8c7d6e5f4a
Crystal        1a2b3c4d5e6f708192a3b4c5d6e7f8091a2b3c4d
SDK            11.0.100
Configuration  Debug

Runtime        .NET 11.0.0
OS             Ubuntu 24.04.2 LTS x64
```

`Crystal Code` is the commit of this repository. `Crystal` is the commit of
the Crystal library repository. `SDK` is the .NET SDK that compiled the
executable. `Configuration` is the MSBuild configuration recorded on the
executable, usually `Debug` or `Release`. A blank line separates that build
from the process host. `Runtime` is the shared framework hosting this
process. `OS` is the runtime's operating-system description plus the
architecture. A line is omitted when that value was not recorded, and an
empty section is omitted with the blank line. The
commits, SDK version, configuration, runtime, and operating system above
are examples.

## Headless run

`crystal run` runs one task and exits. It does not open the alternate
screen. Quote the task, or omit it and pipe the task on stdin. A task
argument wins over stdin. Slash commands are rejected.

```bash
crystal run --workspace . --approval review --duration 600 "Fix the failing test."
echo "Summarize the repository." | crystal run --model-calls 8 --tool-calls 32
```

`--format default` prints a readable trace: the assistant reply, then each
tool beside its own result. `read`, `list`, `glob`, and `grep` keep a short head
excerpt and say how many lines were omitted. `edit`, `multi_edit`, `write`, and `apply_patch` keep their
result. `bash` keeps the command, the exit status, and a short tail, with
a longer tail when the command fails. Other successful tools use the same
short excerpt. Failures other than `bash` keep the result text.
Labels use square brackets, exit status uses parentheses, and omitted-line
markers use angle brackets, so host text stays distinct from tool output.
With `--show-thinking`, the plain format prints thinking under
`[Thinking]` and the reply under `[Assistant]`. The plain format includes a
resume hint after saving the session.

Flags override the saved configuration for this process only. They are
not written to `config.json`. Do not put secrets on the command line.
Omitted flags keep the saved value, or the product default when the
saved value is also unset. `--workspace-trust` does not: omitting it
checks the directory. `unlimited` removes that one cap.

| Option | Meaning |
| :--- | :--- |
| `-p`, `--provider` / `-m`, `--model` | Provider and model for this process |
| `-w`, `--workspace` / `--home` | Workspace root and data directory |
| `--space` | Use the operator space `{home}/space` as the workspace. Creates it when missing. Cannot be combined with `--workspace` |
| `--approval <mode>` | `default`, `edit`, `review`, `audit`, or `full` |
| `--approval-model <on\|off>` | Use the saved approval model, or turn it off for this process |
| `--approval-provider <provider>` | Approval-model provider for this process. Turns the switch on |
| `--approval-model-id <model>` | Approval-model id for this process. Turns the switch on |
| `--approval-thinking <effort>` | Reviewer thinking gear for this process. Same values as `/approval thinking`; an unsupported gear falls back to the provider default and a note is printed, and a value that is not an effort token exits 1. Does not write the file |
| `--approval-tier <token>` | Approval-model service tier for this process. Must be listed by that model. Does not write the file |
| `--approval-speed <token>` | Approval-model speed for this process. Must be listed by that model. Does not write the file |
| `--approval-context <budget>` | Approval-model context budget for this process, such as `200k`. Must be declared by that model. Does not write the file |
| `--extended-approval <on\|off>` | Use the saved extended approval model, or turn it off for this process |
| `--extended-approval-provider <provider>` | Extended approval provider for this process. Turns the switch on |
| `--extended-approval-model-id <model>` | Extended approval model id for this process. Turns the switch on |
| `--extended-approval-thinking <effort>` | Extended reviewer thinking gear for this process |
| `--extended-approval-tier <token>`, `--extended-approval-speed <token>` | Extended reviewer service tier and speed for this process |
| `--extended-approval-context <budget>` | Extended reviewer context budget for this process |
| `--extended-approval-trigger <low\|medium\|high>` | Lowest primary risk level that runs the extended check, for this process |
| `--extended-approval-primary <on\|off>` | Show the primary verdict to the extended reviewer, for this process |
| `--compaction-model <on\|off>` | Use the saved compaction model, or turn it off for this process. `on` needs a saved selection, or `--compaction-provider` and `--compaction-model-id` on the same command. Does not write the file |
| `--compaction-provider <provider>` | Compaction-model provider for this process. Turns the switch on |
| `--compaction-model-id <model>` | Compaction-model id for this process. Turns the switch on |
| `--compaction-thinking <effort>` | Summarizer thinking gear for this process. Same values as `/compact thinking`. An unsupported gear falls back to the provider default and a note is printed. Does not write the file |
| `--compaction-tier <token>`, `--compaction-speed <token>` | Summarizer service tier and speed for this process. Must be listed by that model. Does not write the file |
| `--compaction-context <budget>` | Summarizer context budget for this process. Must be declared by that model. Does not write the file |
| `--topic <on\|off>` | Topic naming for this process |
| `--pursue-provider`, `--pursue-model-id`, `--pursue-thinking`, `--pursue-tier`, `--pursue-speed`, `--pursue-context`, `--pursue-compaction-provider`, `--pursue-compaction-model-id`, `--pursue-compaction-thinking`, `--pursue-compaction-tier`, `--pursue-compaction-speed`, `--pursue-compaction-context`, `--pursue-limit <name=value>` | Pursue checker model, its compaction model, and limits for this process; pass each provider and model id together. Not written to `config.json` |
| `--topic-provider`, `--topic-model-id` | Topic model for this process; pass both. Without them the saved choice or the session model applies |
| `--topic-thinking`, `--topic-tier`, `--topic-speed`, `--topic-context` | Topic model gear and own slots for this process. Does not write the file |
| `--image-model <on\|off>`, `--audio-model <on\|off>`, `--video-model <on\|off>`, `--document-model <on\|off>` | Use the saved resource description model, or turn it off for this process |
| `--image-provider`, `--image-model-id`, and the same for `audio`, `video`, and `document` | Resource description model for this process. Turns that switch on |
| `--image-thinking`, `--image-tier`, `--image-speed`, `--image-context`, and the same for `audio`, `video`, and `document` | That model's gear, tier, speed, and context budget for this process. Does not write the file. Audio, video, and document description models have no runtime tool integration |
| `--plan` / `--work` / `--mode <name>` | Start in Plan, Work, or an enabled custom mode. The default is Work. An unknown or disabled mode name exits 1. Pass only one |
| `--thinking <effort>` | Same values as `/thinking`. An unsupported gear is ignored, a note is printed, and the request uses the provider default. A value that is not an effort token exits 1 |
| `--context <budget>` | Local context budget for the selected model when it declares more than one. Same text as `/context`. A model with one budget, or a budget it does not declare, exits 1. Does not write `contextSelections` |
| `--tier <token>` | Service-tier token the selected model lists. A model that does not list it exits 1. Does not write `tierSelections` |
| `--speed <token>`, `--fast <token>` | Speed token the selected model lists. A model that does not list it exits 1. Does not write `speedSelections` |
| `--estimator <name>` | Select default, classic, heuristic, adaptive, provider or auto for this launch |
| `--estimator-plugin <directory>` | Resolve the name from `--estimator` in this plugin |
| `--prompt-set <name>` | Force one home prompt set for this process, even when its `prompt.json` says `enabled` false. `default` forces the built-in text. Does not write the file |
| `--prompt-attachments <on\|off>` | `on` follows each attachment's `enabled` flag and `order`. `off` appends nothing. Omitted means `on`. Does not write the file |
| `--prompt-attachment <name>` | Repeatable. Appends that attachment after the enabled set, even when `enabled` is false. A missing name exits 1. Cannot be combined with `--prompt-attachments off`. Does not write the file |
| `--skills`, `--external-tools`, `--mcp`, `--plugins` | `on` or `off` for this process |
| `--agents <on\|off>` | Enable or disable child Agents for this process. Does not write `config.json` |
| `--agents-concurrency <count>` | Active child invocations for this process, from 1 to 8. Does not write the file |
| `--agents-model-calls <count>`, `--agents-tool-calls <count>`, `--agents-duration <seconds>` | Per-run child limits for this process. `unlimited` removes one. Does not write the file |
| `--rules <value>` | `on` or `off` for both rule-file sides, or comma-separated `global=on\|off` and `project=on\|off`. An assignment leaves the other side as saved. Does not write the file, and does not affect `instructions.md` or `.crystal.md` |
| `--workspace-trust <on\|off>` | Directory trust for this process only. Omitted and `on` refuse an untrusted directory. `off` skips the check and does not record trust. This does not follow `workspaceTrust` |
| `--model-calls <count>` | Model rounds for this turn. Default 1024 |
| `--tool-calls <count>` | Tool calls for this turn. Default 8192. `0` allows none |
| `--duration <seconds>` | Wall-clock cap for this turn. Default 7 days. Pass a short value in CI |
| `--bash-timeout <seconds>` | Foreground per-command bash cap. Default 600. `unlimited` disables that timer |
| `--disable-tool <name>` | Repeatable. Omits that built-in tool for this process. An unknown name refuses to start. Does not write the file, and does not free the name |
| `--show-thinking` | Print reasoning text for this run, and label each reply `[Assistant]`. Independent of `verboseThinking` |
| `--pursue` | Treat the task as the objective of `/pursue`: the run continues until the checker finds it met, is blocked, or a limit is reached. Checker model and limits come from `pursueModel`, `pursueLimits`, and the `--pursue-*` flags. Exit codes: met 0, blocked 2 (4 if an operator prompt was denied), limit 3, checker failure 2 |
| `--format` | `default` for plain text, `rich` for Markdown and terminal cards, or `json` for one JSON object per line |
| `--cards <on\|off>` | Show cards in `rich` output for this run. Default `on` |

`--approval-model off` cannot be combined with `--approval-provider` or
`--approval-model-id`. `--approval-model on` needs a saved approval model
or `--approval-model-id`. `--approval-thinking` sets a gear for this
process only: `/approval model` keeps the saved gear, and
`/approval thinking` is the command that writes one. The process gear is
ignored while the switch is off. A tier or speed the reviewer model does not
list exits 1. The `--extended-approval` flags follow the same rules, with
`--extended-approval-model-id` in place of `--approval-model-id`.

`--workspace-trust` is not one of the flags that inherit the saved
setting. Leaving it out checks the directory even when `workspaceTrust`
is false in `config.json`. An untrusted directory exits 4 before a
session starts. Trust it from the interactive terminal, or pass
`--workspace-trust off` for that process. `crystal run --space` uses the
operator space, which is already trusted.

There is no operator. In Review and Audit the reviewing model still
judges calls that require review: allow runs the tool, and deny returns
the reviewer's reason to the model. That model is the session model
unless the approval-model switch is on for this process. When extended
approval is on, its model checks each review allow the same way: allow runs
the tool, deny returns its reason, and ask is denied. Anything that
would ask the operator, including Default and Edit prompts, is
denied with the usual rejection text. Full auto-passes tool calls.
The `question` tool is dismissed.
Plan does not offer write, edit, multi_edit, apply_patch, or bash. Credential paths stay forbidden.

A reviewer denial is a tool error. If the model then finishes, the
process exits 0. A denied operator prompt or a dismissed question does
not. A call to a tool Plan does not offer fails the turn.

| Exit | Meaning |
| :--- | :--- |
| 0 | The turn completed, and no operator prompt was denied or dismissed |
| 1 | The command, configuration, credentials, workspace, or prompt set is invalid |
| 2 | The model request failed, or the model stopped because of a content filter |
| 3 | A model-call, tool-call, or duration budget was reached, the context overflowed, or the model output was truncated |
| 4 | The turn finished after an operator prompt was denied or a question was dismissed |
| 5 | The run was interrupted |

A failure or a budget stop is reported instead of a denial. An interrupt
is reported instead of a denial. Plain stdout includes round and turn
summaries, approval and compaction events, then a `[Run]` result. When the
session was saved, its resume hint follows the result.

### Rich text

Use `crystal run --format rich "Summarize the repository."` to render assistant
Markdown, including lists, code blocks, and tables. Cards frame tool results,
approvals, errors, unavailable operator input, and the run result. Tool output
and thinking text remain literal. Rich output uses built-in styles and adapts
to the terminal width. Redirected output uses an 80-column layout. The layout
still works when stdout is redirected or `NO_COLOR` is set, with color disabled.

Use `--format rich --cards off` for headings and indented details with
the same Markdown rendering and color behavior.

### JSON Lines

Use `crystal run --format json "Summarize the repository."` for structured
events. This format keeps the full tool output.

| Event | Meaning |
| --- | --- |
| `run_started` | First record in the run |
| `turn_started`, `turn_finished` | Turn boundaries. Reports the reason, call counts, context window, turn usage in `usage`, last-request usage in `lastRequestUsage`, and session usage in `cumulativeUsage` when available |
| `round_started`, `round_finished` | A dispatched model request and its tool batch. The finish includes the reason, final-response usage if reported, and any `unresolvedCallIds` without received results |
| `text`, `reasoning`, `retry` | Buffered text or reasoning and retry scheduling. Retries share a round, and a retry discards the previous attempt's unsent text. Reasoning requires `--show-thinking` |
| `tool_issued`, `tool_result` | An issued call and its result, paired by `callId`. The call includes `name` and `inputKind`. The result keeps the tool output and identifies trusted image markers |
| `approval` | `callId`, `stage`, `outcome`, and `reasonCode`. Stages include `policy`, `primary`, `extended`, and `operator`. Review stages can start and then allow, deny, ask, fail, or be cancelled. Policy approval and tool success are separate facts |
| `input_unavailable` | A question or MCP elicitation that needed an operator. Includes `source` and `callId` when available |
| `compaction_started`, `compaction_finished` | Context compaction boundaries and completion status |
| `pursue_check`, `pursue`, `note`, `error` | Pursue progress and session diagnostics. Turn-failure `error` records include readable `message` and structured `failure` (`summary`, optional `httpStatusCode`, optional `errorCode`, adapter `message`, and bounded `providerMessage`) |
| `run_finished` | Final record, with `status`, `reasonCode`, and `exitCode`. Includes `sessionSaved`, `turnStopReason`, `closeFailure`, and Pursue status fields when applicable |

Every record has a UTC `timestamp` and a one-based `sequence`. A
`sessionID` appears once the session exists. Round records and events within
a round carry a one-based `round`. Child events use the `child_` prefix and
add `childSessionID` and `invocationID`. Child round numbers start at one for
each invocation. When `sessionSaved` is true, use `sessionID` with
`crystal --resume <id>`.

The final status is `completed`, `invalid`, `failed`, `limited`,
`denied`, or `interrupted`, corresponding to exit codes 0 through 5.
An untrusted workspace exits 4, and an objective that Pursue marks as
blocked exits 2. Check the final event even if the turn finished normally.
For example, a session save failure makes an otherwise successful run exit 2.
After successful CLI argument parsing, invalid run inputs still get a final
record. If the process is forcibly terminated or stdout breaks, the final
record may be missing. Human-readable startup diagnostics go to stderr.

## Server

`crystal server` serves one session over HTTP so that another front end, such
as a web page or a desktop program, can drive it. Those front ends are not
part of this repository. Start it in the workspace, or let a wrapper start it:

```bash
cd your-repo
crystal server
```

It prints one JSON line to stdout, `{"event":"listening","url":…,"pid":…,
"workspace":…,"discovery":…}`, for a wrapper, and writes the same details to
`~/.crystal/server/<pid>.json` with owner-only permissions. On stderr it
prints a readable summary: URL, listen address, port, workspace, auth mode,
the generated token when stderr is a terminal, the discovery file, and the
pid, then progress lines such as `Session ready` and `Stopping  Ctrl+C`. It accepts the
session options `crystal` accepts, plus `--workspace`, `--space`, and
`--resume`, and none of them are written to `config.json`.

- `--listen <host:port>` defaults to `127.0.0.1:0` (a free port).
  `--socket <path>` uses a Unix socket instead.
- A bearer token is required by default in `crystal server`, even on loopback.
  `crystal web` defaults to no authentication; see [Web front end](#web-front-end).
  `server.auth` and `web.auth` in `config.json` (`token` or `none`) change those
  defaults, and `--auth` overrides them for one process. The server takes
  a token from `CRYSTAL_SERVER_TOKEN`, an owner-only `--token-file`, or one line
  on stdin with `--token-stdin`; with no `--auth`, any of these means token
  authentication. Otherwise it generates one and writes it to
  the discovery file. A token is never a command flag. `--auth none` turns
  authentication off and prints a warning.
- To reach it from another machine on the LAN, listen on `0.0.0.0:<port>`.
  A client that uses a DNS name also needs that name in `--allow-host`; an IP
  address needs nothing. Without
  `--tls-cert`/`--tls-key` the server warns that traffic is in clear text.
  A key password comes from `CRYSTAL_SERVER_TLS_PASSWORD`.
- A browser page on another origin needs `--allow-origin <origin>`, or
  `--allow-origin '*'` for any origin (the server warns; keep the token on).
  The response then carries CORS headers, including on 401, 421, and 429.
  `--expose-header <name>` adds to the exposed response headers (`Retry-After`,
  `Content-Disposition`, and `WWW-Authenticate` are always exposed), and
  `--allow-private-network` answers the Private Network Access preflight.
  The same lists live in `config.json` under `server` (`allowOrigins`,
  `allowHosts`, `exposeHeaders`, `allowPrivateNetwork`); command-line values
  are added to them.
- `--space` serves the operator space instead of a project directory.
- `--exit-on-stdin-close` ends the server when its wrapper closes stdin.
- `/quit`, `POST /shutdown`, Ctrl+C, and SIGTERM save the session and exit,
  also while the server waits on a startup question. Clients receive
  `server.state` `closing` with the reason first. The last stdout line is
  `{"event":"stopped","exitCode":…,"reason":…,"sessionId":…,"saved":…}`. A
  second Ctrl+C ends the process at once.

The protocol, scopes, endpoints, events, and reconnect rules are in
[server.md](server.md).

### Web front end

`crystal web` is `crystal server` plus a web front end that you provide. The
product ships no HTML. Put the files in `~/.crystal/web` (`web/` in the data
directory, so `--home` and `CRYSTAL_HOME` move it), with `index.html` as the
entry page, and start it:

```bash
cd your-repo
crystal web
```

- It accepts every `crystal server` option except `--api-base`. The API is
  always under `/api`, and `GET /config` at the root tells the page
  `{"product":"crystal-code","apiBase":"/api","authentication":true}` without a
  token. Files and `/config` need no token; `/api` does.
- The page's own origin is allowed without `--allow-origin`. Any other origin
  needs it, as in `crystal server`.
- Requests cannot read outside `web/`, and dot-prefixed, hidden, and system
  files such as `.env` are never served.
- A path with no file and no extension answers `index.html` for front end
  routers. `--spa-fallback off` or `web.spaFallback: false` in `config.json`
  turns that off.
- Authentication is off by default here, because the usual use is a page on
  your own machine. The server prints its warning at start. `web.auth` set to
  `token` in `config.json`, or `--auth token`, turns tokens on. The default is
  not tied to the listen address: with `--listen 0.0.0.0`, no `--auth`, and no
  token source, the server is open to the network, so pass `--auth token`.
  `GET /config` reports `authentication` so the page can skip its login.
- A missing `web/` or `index.html` prints a warning; `/api` and `/config`
  still work.

See [server.md](server.md#web-mode).

## Credentials

Do not put secrets in the workspace, in this repository, or in commit
contents. CrystalCode never writes secrets into the project tree.

Store a persistent API key in `~/.crystal/credentials.json`, keyed by
provider name. The value is plain text. Where the operating system
allows it, the file is created with owner-only permissions. Child
processes do not inherit this file. Use it for an interactive install.

A process environment variable overrides the file. Set one for a single
launch or for a CI runner that injects the key into that process. A key
written into a shell startup file is loaded by login shells, including
the login shell the product starts for model-invoked commands, and those
files are often readable by users other than the owner.

Resolution order for the active provider:

1. Process environment (see below)
2. `apiKey` on the effective provider definition
3. `~/.crystal/credentials.json`, keyed by provider name

The effective definition is the provider entry in `providers.json` or under
`providers/`. When no provider file exists, it is the entry under the legacy
`config.json.providers` field. When any provider file exists, the legacy field
is not used for the catalog or for this key lookup. See
[Configuration](#configuration).

Environment names, in order:

1. `apiKeyEnvironment` on that same definition, when set
2. `<PROVIDER>_API_KEY` derived from the provider name (hyphens
   become underscores; for example `DEEPSEEK_API_KEY`,
   `OPENAI_API_KEY`, `OPENROUTER_API_KEY`)
3. `CRYSTAL_API_KEY` (shared fallback)

A provider-specific variable wins over `CRYSTAL_API_KEY`.

`apiKey` on that definition may be one of:

| Form | Meaning |
| :--- | :--- |
| `{env:NAME}` | Read the named process environment variable |
| `{file:path}` | Read a file (relative to `~/.crystal`, or absolute; `~` is expanded) |
| a literal string | Used as-is (avoid this in shared files) |

Keep the secret out of `providers.json`. A key that stays on this machine
belongs in `credentials.json`. `{env:NAME}` fits a launch or CI job that
already exports the variable. `{file:path}` fits a key that already lives
in another owner-only file.

`credentials.json` shape:

```json
{
  "deepseek": {
    "apiKey": ""
  }
}
```

Leave the value empty in examples and in any file that might be
shared. Put the real secret in the local `credentials.json`.

If no key is found, the process prints an English error and exits
with status 1. It does not print the secret.

## Configuration

Host settings live in `~/.crystal/config.json`. Provider and model definitions
live in `~/.crystal/providers.json` and in the files under
`~/.crystal/providers/`; the built-in DeepSeek, OpenAI, Gemini, and Ollama
catalog is available even when none of them exist. Operator definitions overlay
that catalog. Edit the file you changed, then restart for the changes to take
effect. Editing provider definitions in the TUI is deferred. A
`<workspace>/.crystal/config.json` is not read; workspace-level configuration
is deferred.

### Provider HTTP headers

Set `httpHeaders` in `~/.crystal/config.json` for headers sent to every model
provider. Set `httpHeaders` inside a provider endpoint in `providers.json` or a
split provider file for that endpoint. Header names are case-insensitive. Each
endpoint value replaces the entire global value; an endpoint value of `null`
omits that header, while an empty string remains an empty value. Global values
must be strings. With multiple protocol endpoints under one provider name, each
endpoint uses its own headers. A user endpoint overlaid on a built-in endpoint
merges its headers by name.

In `config.json`:

```json
{ "httpHeaders": { "X-Client": "CrystalCode", "X-Region": "global" } }
```

Inside a provider endpoint:

```json
"httpHeaders": { "X-Region": "local", "X-Client": null }
```

Do not put a provider-specific secret in global headers: they are sent to every
selected model provider. Header values are not included in configuration error
messages. Header names must be valid HTTP request header names, values must not
contain control characters other than tab, and duplicate names differing only
in case are invalid. Content headers and the transport headers
`Proxy-Authorization`, `Transfer-Encoding`, and `Connection` are reserved.
Built-in adapters also reserve `Authorization`, `Accept`, and the headers
owned by their protocol. For example, Gemini reserves `x-goog-api-key`,
Anthropic reserves `x-api-key` and `anthropic-version`, and OpenAI Chat
Completions reserves `OpenAI-Organization` and `OpenAI-Project`. Conflicts
are reported when a client for that protocol is created. Configure API keys
using the existing credential settings.

You can override `User-Agent` and `Host`. An endpoint value wins over a global
value, and an endpoint `null` restores the client default. The request URI
still determines where to connect. With the built-in .NET HTTP transport,
a custom `Host` also affects TLS server name indication (SNI) and certificate
validation. An empty `Host` uses the URI host.

Changes take effect after restart. Disk plugins receive effective headers and
are responsible for applying them and validating their protocol rules. MCP
connections use their own header configuration.

### Provider-native tools

Set `nativeTools` on an endpoint or model in `providers.json` and restart.
Each entry is a JSON object in the endpoint's own wire format. For example,
if the endpoint accepts a tool named `lookup` by type, use this fragment.

```json
{
  "nativeTools": [{ "type": "lookup" }]
}
```

A model inherits the endpoint list by default. A model list replaces it
entirely. Use `[]` to disable it. Built-in protocols append the entries to
local tools. Work, Plan, custom modes and child Agents use them by default,
including headless turns. A child uses its selected provider and model.

Use `/native` to see the current provider switch and the configured and
active counts. `/native off` disables declarations for every request to
that provider. `/native on` restores the configured rules. The switch
survives model and provider changes in the running session and is never
written to disk.

To disable native tools for a custom Agent, set `"nativeTools": false`
in `agent.json`. Omit the field or set it to true to inherit. An Agent
cannot override a disabled provider or enable tools outside the global
scopes. Switching modes never changes the native tool policy.

Set `nativeToolScopes` at the top level of `~/.crystal/config.json`.
This list applies across all providers and models. For example, the
following allows main turns in every mode, child turns and side questions.

```json
{
  "nativeToolScopes": ["turn", "child", "sideQuestion"]
}
```

- `turn` covers main turns in every mode. `child` covers child Agent turns.
- Auxiliary scopes are `review`, `extendedReview`, `compaction`, `topicNaming`,
  `sideQuestion`, `resourceDescription`, `pursue`, `pursueCompaction` and
  `pluginClient`. These are off by default.
- Use `["all"]` for every purpose or `[]` for none.

Avoid setting `body.tools` alongside this option. That raw override replaces
or removes the whole array independently of the switch and scope rules.

Only configure tools you trust the provider to execute without asking.
Remote calls may disclose data, incur charges or have side effects. Local
approval and tool restrictions cannot prevent them. Keep secrets out of
these declarations. Check that the endpoint supports mixing local functions
with the declarations and can handle execution without extra client logic.

### Provider request body

Set `body` inside a provider endpoint, or inside one model of an endpoint, to
add fields to the JSON request the adapter sends. The host does not check
the field names or values. The adapter writes its own request first, then the
host merges the endpoint `body`, then the model `body`, over it:

- An object merges by key with an object the adapter wrote, to any depth.
- Any other value, including an array, replaces the adapter's value.
- A `null` removes the field. This turns off a field the adapter normally sends,
  such as `max_output_tokens`.

A user endpoint overlaid on a built-in endpoint merges its `body` over the
built-in one. The same merge applies to a model `body` and an endpoint `body`.
A `body` that is not a JSON object, or that lists a key twice, fails loading.

```json
"models": {
  "gateway-model": {
    "contextWindow": 200000,
    "body": { "temperature": 0.2, "chat_template_kwargs": { "enable_thinking": false } }
  }
}
```

`body` is the way to send any field the host has no setting for, such as a
vendor extension, a seed, or a sampling field an endpoint still accepts. Fields
the adapter writes for host features (`model`, `messages`, `input`, `tools`,
`stream`, and the thinking, service-tier, and speed fields) can be overwritten
or removed too. The host does not guard them, so a bad value fails at the
endpoint. Do not put a secret in `body`: it is stored in `providers.json`
like the other fields. Use the credential settings for keys.

It applies to text and image clients of every built-in protocol. Disk plugins
receive the merged object as `RequestBody` and apply it themselves. It takes
effect after restart. `crystal run` has no body option.

### Split provider files

You can spread providers across several files. The host reads these, in order:

1. `~/.crystal/providers.json`
2. `.json`, `.yaml`, and `.yml` files in `~/.crystal/providers/`
3. The same extensions in `~/.crystal/providers/<category>/`

Every file has the same shape as `providers.json`: an object keyed by provider
name, with an array under one name for several protocols. JSON files allow
comments and trailing commas. YAML files use the same fields, allow `#` comments,
and must contain one document without duplicate keys, anchors, aliases, or
explicit tags. Quote a value if it must remain text rather than a number,
boolean, or null. The top-level `providers.json` remains JSON. For example,
`~/.crystal/providers/work/gateway.json`:

```json
{
  "gateway": {
    "protocol": "openai",
    "baseUri": "https://gateway.example.test/v1/",
    "models": { "model-id": { "contextWindow": 128000 } }
  }
}
```

The `<category>` directory only groups files for you. It is not the provider
name, does not appear in `/model` or the status bar, and does not change how
providers merge. Use 1 to 64 characters: start with a letter, then letters,
digits, `.`, `_`, or `-`. Any other name stops startup with an error that names
the directory. Directories below a category and files that do not end in
`.json` are not read.

A provider name may appear in only one file. If two files define the same name,
startup stops and names both files. To offer several protocols under one name,
put them in an array inside a single file. A malformed file also stops startup
with its path in the error. Provider files are read from `~/.crystal` only; a
`<workspace>/.crystal/providers` directory is not read.

When any provider file exists, the files supply the operator catalog, and the
legacy `config.json.providers` field is not read. When none exist, that legacy
field is read instead, including its `apiKey` and `apiKeyEnvironment` values.
Saving preferences never rewrites a provider file. If no provider file exists
and `config.json` still has a `providers` object, the save copies that object
to `providers.json` and keeps the original field in `config.json`. After the
copy, later edits belong in the provider files.

Top-level fields:

| Field | Meaning |
| :--- | :--- |
| `provider` | Active provider name |
| `model` | Active model id (must exist under that provider) |
| `approval` | `default`, `edit`, `review`, `audit`, or `full` |
| `approvalModel` | Optional reviewer. `enabled`, `provider`, `model`, and optional `thinkingEffort`, `serviceTier`, `speed`, and `contextWindow` (a token count the model declares in `contextWindows`). Omitted means off. `enabled: false` keeps a stored provider, model, and gear unused. A tier or speed applies to the reviewer only and must be listed by that model; unset sends none, and the session `/tier` and `/speed` choice does not apply. An unset context is that model's first declared budget; the session `/context` choice does not apply. |
| `extendedApproval` | Optional extended approval model for Review and Audit. `enabled`, `provider`, `model`, and optional `thinkingEffort`, `serviceTier`, `speed`, `contextWindow`, `trigger` (`low`, `medium`, or `high`; default `low`, which checks every review allow), and `includePrimaryReview` (default `true`). Omitted means off. It never falls back to the session or approval model |
| `pursueModel` | Checker for `/pursue`. Optional `provider` and `model`, `thinkingEffort`, `serviceTier`, `speed`, `contextWindow`, with the same rules as `topicModel`; without a model the session model checks. `compaction` (same shape as `compactionModel`, with `enabled` implied by a selection) summarizes older entries for the checker; unset falls back to `compactionModel`, then the checker's model |
| `pursueLimits` | Per-run bounds for `/pursue`: `maximumContinuations` (1000), `maximumStalls` (10, never unlimited), `maximumModelCalls` (10000), `maximumToolCalls` (100000), `maximumDurationSeconds` (7 days), `maximumWaitSeconds` (3 hours). `null` is unlimited; `"unlimited"` unlimits all but stalls |
| `topicModel` | Session topic naming. `enabled` (default off), and optional `provider` and `model`; without them the session model names the topic with its current tier, speed, and context. `thinkingEffort` is the gear either way. With its own model, optional `serviceTier`, `speed`, and `contextWindow` apply to that model only: unset tier or speed is not sent, and unset context is its first declared budget. `nameOnResume` (default `true`) names a resumed session that has no topic after its next completed turn; `false` leaves it unnamed until `/topic regenerate` |
| `compactionModel` | Optional summarizer. `enabled`, `provider`, `model`, and optional `thinkingEffort` (`default`, `off`, or a gear that model lists), `serviceTier`, `speed`, and `contextWindow`. A tier or speed applies to the summarizer only and must be listed by that model; unset sends no tier or speed, and the session `/tier` and `/speed` choice does not apply. An unset context is that model's first declared budget; the session `/context` choice does not apply. Omitted means off, and summaries use the session model. `enabled: false` keeps a stored provider, model, gear, and slots unused. The model does not need `imageInput`. Opening it requires a catalog model; a missing credential or unknown model is refused and the saved value stays |
| `imageModel`, `audioModel`, `videoModel`, `documentModel` | Resource description models. Each is `enabled`, `provider`, `model`, and optional `thinkingEffort`, `serviceTier`, `speed`, and `contextWindow`, like `approvalModel`. A model is on only with `enabled: true`; an entry without it keeps its selection unused, so an older `imageModel` with only `provider` and `model` is off until `/describe image on`. An enabled model must declare `imageInput`, `audioInput`, `videoInput`, or `fileInput` respectively in `providers.json`. A tier or speed applies to that model only and must be listed by it; unset sends none. An unset context is that model's first declared budget. The session `/tier`, `/speed`, and `/context` choice does not apply. `imageModel` is connected to `describe_image`, `audioModel` to `describe_audio`, `videoModel` to `describe_video`, and `documentModel` to `describe_document` |
| `thinkingEffort` | Legacy host thinking gear. It is read as the initial choice for the selected model when `thinkingSelections` is absent; new changes are saved in `thinkingSelections` |
| `thinkingSelections` | Saved thinking gears per provider/model, for example `{"openai": {"my-model": "high"}}`. `/thinking` writes the active model's entry. A missing entry uses `default`; the older flat `thinkingEffort` value is accepted for migration. `default`, `off` (`none` is the same), and model-listed effort tokens are stored in lowercase and sent unchanged |
| `contextSelections` | Saved local context budgets as a nested map, for example `{"openai": {"my-model": 272000}}`. `/context` writes this map; the older flat `{"openai/my-model": 272000}` form is still read and is rewritten nested on the next save. An absent or unsupported choice uses that model's lowest declared budget |
| `tierSelections` | Saved service-tier tokens as a nested map, for example `{"openai": {"my-model": "flex"}}`. `/tier` writes this map. An absent choice, or a token the model no longer lists, omits the field |
| `speedSelections` | Saved speed tokens in the same shape as `tierSelections`. `/speed` writes this map |
| `skills` | Enable the `skill` tool and available-skill guidance (default `true`) |
| `ruleFiles` | OpenCode-compatible rule files. `global` and `project` each default to `true` and are omitted until off. Does not affect `instructions.md` or `.crystal.md` |
| `externalTools` | Enable operator tool set discovery (default `true`) |
| `plugins` | Enable operator plugin discovery (default `true`) |
| `mcp` | Connect configured MCP servers (default `true`; omitted when on) |
| `mcpToolApproval` | Per-source trust for an MCP server's read-only declarations: `home` and `project`, each `author` or `host` (both default `host`) |
| `nativeToolScopes` | Global request scopes for [provider-native tools](#provider-native-tools). Omit for all turns without auxiliary calls. |
| `agents` | Child Agents. Omitted means off, concurrency 4, and the built-in Agents inherit the parent model. `enabled`, `maxConcurrent` (1–8), `limits` (`maximumModelCalls`, `maximumToolCalls`, `maximumDurationSeconds`; each child run, unlimited when omitted), `defaultModelEnabled` (off by default), and `defaultModel`, `general`, `explore`, and `work` model choices (`provider`, `model`, `thinking`, `context`, `tier`, `speed`). See [Child Agents](#child-agents) for selection order. Custom Agents keep their own `agent.json` |
| `workspaceTrust` | Ask before the first interactive session in a directory (default `true`; omitted when on). Does not apply to `crystal run` |
| `externalToolApproval` | Per-source trust for tool-set author declarations: `home` and `project`, each `author` or `host` (defaults Home `author`, Project `host`) |
| `todoBar` | Show the pinned `Todos` bar above the status bar (default `true`; omitted when on) |
| `theme` | Color theme name: built-in `default` (same as `dark`), `dark`, `light`, or a `.json`, `.yaml`, or `.yml` file under `~/.crystal/themes/` (omitted when `default`). Set with `/theme`. It can also be an object, `{"name": "night", "approvalColors": false}`. `approvalColors` (default `true`) colors the approval mode in the status bar with the theme's `approval` colors; `false` paints it with `chrome` whatever the theme sets. Edit `config.json`; there is no slash command. The object is written only while `approvalColors` is `false`; otherwise `theme` stays a plain name. A missing or invalid file is reported and the built-in colors stay |
| `todoBarRows` | Items the pinned `Todos` bar shows before `+N more`, from 3 to 10 (default `4`; omitted when 4). Other values refuse startup |
| `estimatedTokens` | Show a live estimate from the selected offline estimator on the progress row during Thinking and Writing (default `false`) |
| `verboseResults` | Parent switch for success result panels (default `true`; omitted when on). Off hides every success result already on screen, including read, search, skill, edit, write, bash, and background bash. Does not hide Tool cards; those follow `verboseCalls`. Failures stay. `verboseTools` and `verboseCommands` do not draw results while this is off. `crystal run` does not read it |
| `verboseCalls` | Show Tool cards (default `true`; omitted when on). Off hides every Tool card already on screen: read, search, edit, write, bash, background bash, and external tools such as Apply Patch. Success and failure results stay. Independent of `verboseResults`, `verboseTools`, and `verboseCommands`. `crystal run` does not read it |
| `verboseTools` | While `verboseResults` is on, show read, search, and skill result panels (default `true`; omitted when on). Edit and write results stay. No visible effect while `verboseResults` is off |
| `verboseCommands` | While `verboseResults` is on, show full output from `bash`, `bash_start`, `bash_status`, `bash_logs`, and `bash_stop` (default `true`; omitted when on). Off keeps a hidden-line hint and the last line. No visible effect while `verboseResults` is off |
| `verboseApprovals` | Show policy and grant auto-pass cards (default `true`; omitted when on). Off hides those cards already on screen. Review allow cards follow `verboseReview`. The ask overlay stays |
| `verboseReview` | Show review allow cards (default `true`; omitted when on). Off hides those cards already on screen, including Outcome and rationale. Independent of `verboseApprovals`. The ask overlay, reviewer Deny text, and `crystal run` stay |
| `verboseThinking` | Show Thinking panels in the interactive transcript (default `true`; omitted when on). Off hides live and restored cards. The gear, progress row, and export stay. `crystal run --show-thinking` is separate |
| `exportDirectory` | Export root: omitted or `home` for `{home}/exports`, `workspace` for `<workspace>/.crystal/exports`, or any absolute/`~` path |
| `customStatusLine` | Enable the ordered custom status line (default `false`; the existing adaptive status line remains the default) |
| `statusLineTitleCase` | Show the prompt set name and a custom mode name in title case on the status line, so `test_a` reads `Test A` (default `true`). `false` shows the names as written. Written only while `false`. Edit `config.json`; there is no slash command |
| `statusLine` | Ordered custom fields used only when `customStatusLine` is enabled. Built-in names are checked on load. An extra name is kept when it matches a plugin field name, even if that plugin is not loaded yet. An entry is a field name, or an object `{"field": "model", "keep": true, "hideBelow": 100}` (see [Narrow terminals](#custom-status-line-on-narrow-terminals)) |
| `statusLineDrop` | Optional list of `statusLine` fields to hide first when the line does not fit, in this order |
| `compactionThreshold` | Fraction of the selected context budget that triggers compaction (greater than 0, at most 1; default `0.8`) |
| `reservedOutputTokens` | Optional positive tokens held back for the reply. Omitted derives the reservation from the window and the model `maxTokens`: the smallest of 20000, `maxTokens`, and a quarter of the window. The ceiling is the lesser of the threshold fraction and the budget minus this reservation. Raising it changes the ceiling and the reply cap only when the reservation is already the tighter of those two |
| `showCompactionSummary` | Print the summary after a manual `/compact` (default `true`; omitted when on). `/compact summary` toggles it; `on` or `off` sets it |
| `showAutomaticCompactionSummary` | Print the same summary after automatic compaction (default `false`; omitted when off). `/compact auto` toggles it (`automatic` is the same); `on` or `off` sets it. Does not change `/compact` |
| `microCompaction` | Optional removal of old successful tool results before each model call. Omitted means off. Object with `enabled` (default `false`), `protectTurns` (at least 1, default `2`), `protectTokens` (non-negative, default `40000`), and `minimumTokens` (non-negative, default `20000`). Invalid values stop startup. `/compact micro` toggles it; `on` or `off` sets it. Does not summarize |
| `resourceTrim` | Limits the resources, today images, each model request carries, so many `view_image` results do not make a request too large. Omitted means the defaults. Object with `enabled` (default `true`), `keepRecent` (at least 1, default `16`), `slack` (non-negative, default `8`), `maxBytes` (non-negative, default `134217728`, `0` for no budget), and `includeUserResources` (default `false`). Trimming starts when more than `keepRecent` plus `slack` trimmable resources are held and keeps the newest `keepRecent`. The byte budget drops the oldest first. Invalid values stop startup. `/trim on` or `/trim off` sets `enabled`. A provider entry in `providers.json` may carry its own `resourceTrim` with `keepRecent`, `slack`, `maxBytes`, and `includeUserResources`; each value set there replaces the global one for that provider's models |
| `bashTimeoutSeconds` | Built-in `bash` per-command timeout. Omitted keeps 600 seconds. A positive integer up to 4,294,967 replaces it. `null` or `"unlimited"` disables that timer; cancelling the turn still stops the command |
| `backgroundBashTimeoutSeconds` | `bash_start` background task timeout. Omitted keeps 10800 seconds (3 hours). A positive integer up to 4,294,967 replaces it. `null` or `"unlimited"` disables that timer; `bash_stop` and session shutdown still stop the task |
| `retry` | Work-turn and compaction retry policy. Object with `enabled` (default `true`; `false` disables retries), `maximumRetries` (0-100, default 5), `initialDelaySeconds` (0-3600, default 2), `backoffFactor` (1-100, default 2), `jitterFactor` (0-1, default 0.25), and `maximumDelaySeconds` (0-86400, default 30; the backoff cap when Retry-After is absent). Invalid values stop startup. Work retries publish `RetryScheduled` |
| `approvalRetry` | The same object shape for the Review and Audit approval reviewer. Independent of `retry`. Reviewer retries are silent; exhausted retries fall back to your approval prompt |
| `server` | Defaults for `crystal server`. `auth` (`token`, the default, or `none`; `--auth` overrides it for one process), `allowOrigins` (origins such as `https://app.example.test`, no path, or `*` for any origin), `allowHosts` (extra `Host` values), `exposeHeaders` (extra `Access-Control-Expose-Headers` names), `allowPrivateNetwork` (default `false`), and `apiBase` (default `/`; the path prefix every route is served under, such as `/api`). `crystal web` uses the same lists but ignores `apiBase`, which it fixes to `/api`. The matching command-line options add to these, except `--api-base`, which replaces `apiBase`. Invalid entries stop startup |
| `web` | Defaults for `crystal web` beyond `server`. `auth` (`none`, the default, or `token`; `--auth` overrides it for one process, and a token source such as `--token-file` implies `token`), `spaFallback` (default `true`; omitted when on) answers a path that has no file and no extension with `index.html`; `crystal web --spa-fallback on\|off` overrides it for one process and never writes it. An invalid value stops startup |
| `bridge` | Which session options `crystal bridge` shows an editor as config options. `customConfigOptions` (default `false`) turns the list on; while it is off the built-in default `mode`, `model`, `thinking`, `approval`, `agents` applies and a saved list is kept but unused. `configOptions` accepts [the option ids in the Bridge catalog](bridge.md#configuration) or `["all"]` for every option. `workspaceTrust` (default `false`) turns on the trust question for editor-opened directories; `crystal bridge --workspace-trust on|off` overrides it for one process, and the top-level `workspaceTrust` does not apply to Bridge. Hidden options stay available as slash commands. `crystal bridge --config-options`, `--default-config-options`, and `--all-config-options` override it for one process. `crystal bridge --debug [FILE]` logs redacted protocol traffic to stderr or a file. An unknown id or an empty list stops startup. See [bridge.md](bridge.md) |
| `operatorNotify` | Optional command run when the session waits for you. Omitted means off. `command` (executable and arguments, no shell) or `plugin` (a plugin notifier name), never both, `enabled` (default `true` when either is set), `events` (`approval`, `question`, `turn`; default `["approval", "question"]`), `delaySeconds` (0-3600, default 0), and `timeoutSeconds` (1-600, default 10). Invalid values stop startup. See [Operator notification](#operator-notification) |
| `formatter` | Optional formatters run on a file after a file tool writes it. Omitted means off. `enabled` (default `false`), `scope` (`all`, the default, or `workspace`), `lineEndings` (`preserve`, the default, or `formatter`), `reportFailures` (default `false`), and `entries`, an object whose order is the order formatters are tried. Invalid values stop startup. See [Formatters](#formatters) |

Add named endpoints and model tables in `providers.json`, not in new
`config.json` configurations.

### Formatters

CrystalCode runs the formatters you configure on each file that `edit`,
`multi_edit`, `write`, and `apply_patch` write. None ship with it, and a
repository cannot add one: only the `formatter` object in your home
`config.json` counts, because an entry runs a command on your machine.

```json
"formatter": {
  "enabled": true,
  "entries": {
    "prettier": { "command": ["prettier", "--write", "$FILE"], "extensions": [".ts", ".json", ".md"] },
    "csharpier": { "command": ["dotnet", "csharpier", "$FILE"], "extensions": [".cs"], "timeoutSeconds": 60 },
    "roslyn": { "plugin": "sample-format" }
  }
}
```

Each entry sets exactly one of `command` and `plugin`.

| Field | Meaning |
| :--- | :--- |
| `command` | The executable and its arguments. No shell runs, so quotes and pipes mean nothing. `$FILE` is replaced by the file's absolute path, inside any argument, and at least one argument must contain it. The command runs in the workspace root with no input |
| `extensions` | Required with `command`: the extensions it handles, each with a dot, compared without case. Not allowed with `plugin` |
| `plugin` | The name of a formatter a [plugin](plugins.md#file-formatters) registers. The plugin does nothing until an entry names it. The plugin supplies the extensions |
| `environment` | Extra environment variables for a `command` |
| `timeoutSeconds` | 1-600, default 30, for a `command`. 1-120, default 10, for a `plugin` |
| `enabled` | `false` keeps the entry and skips it. Default `true` |

The first enabled entry that matches the file's extension and succeeds formats
it, and each file is formatted at most once. If an entry fails (a nonzero exit,
a timeout, a command that is not found, or an error from a plugin), the file
is left as the tool wrote it and the next matching entry is tried. A binary
file, a file that is not valid UTF-8, or one over 2 MiB is skipped. Files
written through `bash` are not formatted.

`scope` `all` formats whatever the tool wrote, including a directory you
authorized outside the workspace. `workspace` formats only files inside the
workspace root. `lineEndings` `preserve` puts the file's original line endings
and byte order mark back after a formatter changed them. `formatter` keeps
what the formatter wrote.

When a formatter changed a file, the tool result tells the model to read it
again, because its line numbers moved, in place of the usual excerpt. A failed
formatter never fails the tool. With `reportFailures` on, the result adds one
line such as `Formatter prettier exited with code 2.`. The approval card and
editor previews show the change as the tool wrote it, before formatting.

`/formatters` shows the settings and each entry's kind, extensions, and last
result (`ok`, `failed`, `timed out`, `unavailable`, `not run`, or `disabled`).
It never prints a command. `/formatters on|off`, `enable|disable <name>`,
`scope workspace|all`, `endings preserve|formatter`, and `failures on|off`
write `config.json`. Add or change entries in the file itself.

### Operator notification

`operatorNotify` runs a command you choose, or a notifier a plugin registers,
when the session needs you. There is no built-in command or notifier. For
example, on macOS:

```json
"operatorNotify": {
  "command": ["osascript", "-e", "display notification (system attribute \"CRYSTAL_NOTIFY_TEXT\") with title \"CrystalCode\""],
  "events": ["approval", "question", "turn"],
  "delaySeconds": 5
}
```

On Linux, `["sh", "-c", "notify-send \"$CRYSTAL_NOTIFY_TITLE\" \"$CRYSTAL_NOTIFY_TEXT\""]`
does the same. To use a plugin notifier, write `"plugin": "<name>"` instead of
`command`; the two cannot both be set, and the plugin's own page says what
the name is (see [plugins.md](plugins.md#operator-notifiers)). A plugin
notifier receives the same text and fields as the variables below. Set
`"enabled": false` to keep the setting and stop notifications, or use
`/notify off`.

| Event | When |
| :--- | :--- |
| `approval` | A tool call waits for your approval, after any Review or Audit model judged it. Auto-pass and grants do not notify. Child approvals notify when their card opens |
| `question` | The `question` tool or an MCP server asks you something |
| `turn` | A turn ended and nothing queued started. An interrupted turn does not notify |

With `delaySeconds`, the command runs only if you have not answered by then;
for `turn`, the next submission cancels it. The command does not block the
prompt. It runs in the workspace, inherits the CrystalCode environment, and
gets these variables, plus the same values as one JSON object on stdin:

| Variable | Value |
| :--- | :--- |
| `CRYSTAL_NOTIFY_EVENT` | `approval`, `question`, `turn`, or `test` |
| `CRYSTAL_NOTIFY_TITLE` | `CrystalCode` |
| `CRYSTAL_NOTIFY_TEXT` | One plain line, such as `Approval needed: Run bash: git push` |
| `CRYSTAL_NOTIFY_TOOL`, `CRYSTAL_NOTIFY_SUMMARY`, `CRYSTAL_NOTIFY_RISK`, `CRYSTAL_NOTIFY_AUTHORITY` | Approval only |
| `CRYSTAL_NOTIFY_HEADER`, `CRYSTAL_NOTIFY_QUESTION`, `CRYSTAL_NOTIFY_COUNT` | Question only: the first question and how many there are |
| `CRYSTAL_NOTIFY_STOP` | Turn only: the stop reason, such as `completed` |
| `CRYSTAL_WORKSPACE`, `CRYSTAL_SESSION` | Workspace root and session id |

Each value is one line of at most 500 characters. An approval summary can
quote the command or path being approved, so it reaches whatever your command
sends it to, such as the system notification center or a webhook. Output is
discarded. A command that cannot start, exits non-zero, or exceeds
`timeoutSeconds` is stopped, and the first such failure in a session prints
one note. `crystal run` never runs the command. Under `crystal server` it
runs on the server host. A plugin notifier that throws or exceeds
`timeoutSeconds` is disabled until plugin reload.

There is no global context window. Models that are not listed cannot
be selected.

### Built-in providers

Starter catalog (merged with `providers.json`):

| Provider | Protocol | Default base URI | Starter models |
| :--- | :--- | :--- | :--- |
| `deepseek` | `deepseek` | `https://api.deepseek.com/` | `deepseek-flash`, `deepseek-v4-flash` (compatibility alias), `deepseek-v4-pro` |
| `openai` | `responses` | `https://api.openai.com/v1/` | `gpt-6.2-astra`, `gpt-6.2-sol`, `gpt-6.1-sol`, `gpt-6.1-terra`, `gpt-6-astra`, `gpt-6-sol`, `gpt-6-luna` |
| `gemini` | `gemini` | `https://generativelanguage.googleapis.com/v1beta/` | `gemini-4-carbon`, `gemini-4-argon`, `gemini-4-hydrogen` |
| `ollama` | `ollama` | `http://localhost:11434/` | `qwen3:8b` (pull this model before selecting it) |

Built-in DeepSeek V4 models enable thinking with efforts `low`,
`high`, and `max`. Each has a 1,000,000-token context window.
Starter OpenAI models use a 400,000-token window and do not enable
thinking unless you add it.
The Ollama starter assumes a 4,096-token local context. If the local model
uses a different context size, set that size in `providers.json` and configure
the Ollama model to match it. Other local or cloud model IDs may be added there.
Automatically fetching model-list information from a provider is
medium-priority product work and is not available in this build.

Anthropic Messages is also a built-in protocol, but the starter catalog
ships no entry for it, so Claude models come from `providers.json`. See
[Example: add an Anthropic (Claude) provider](#example-add-an-anthropic-claude-provider).

### Provider fields

| Field | Meaning |
| :--- | :--- |
| `protocol` | `deepseek`, `openai`, `responses`, `anthropic`, `gemini`, or `ollama` |
| `baseUri` | Absolute API base URI; the adapter appends the protocol's chat path |
| `organization` | Optional OpenAI organization for the `openai` protocol |
| `project` | Optional OpenAI project for the `openai` protocol |
| `replayReasoningContent` | Replay provider reasoning content (DeepSeek always replays it); reasoning that cannot be replayed keeps its readable text (assistant text, or the protocol's readable reasoning field) |
| `requireAssistantContent` | `openai` protocol only. Send `"content": ""` for an assistant message that has only tool calls or reasoning, instead of `null`. Set it for gateways that reject a null content, such as Aliyun DashScope ("The content field is a required field") |
| `tokenLimit` | Chat Completions output field: `max_tokens` or `max_completion_tokens` (ignored by `responses` and `anthropic`) |
| `apiKeyEnvironment` | Environment variable name checked first for this provider |
| `apiKey` | Literal, `{env:NAME}`, or `{file:path}` |
| `requiresApiKey` | Whether a missing key is an error (default `true`, except `ollama`; set `false` for an unauthenticated endpoint) |
| `options` | Optional endpoint-wide protocol settings. Values are JSON strings, numbers, or booleans. Unknown names and names that do not apply to `protocol` fail loading |
| `models` | Table of selectable model ids |

Provider names are letters, digits, hyphen, or underscore.

All protocol adapters send the constant `User-Agent: Crystal Code`, with no
version. `responses` authenticates with `Authorization: Bearer`; `anthropic`
uses `x-api-key` and `anthropic-version: 2023-06-01`. Both adapters use direct
HTTP and JSON/SSE handling; no provider SDK is required.
Gemini uses `x-goog-api-key` and native `generateContent` SSE. Ollama uses
native `/api/chat` JSON lines and omits authorization when no key is configured.
For a provider with `requiresApiKey: false`, an explicit provider key or its
specific environment variable is still used; `CRYSTAL_API_KEY` is skipped.

Amazon Bedrock models that support its OpenAI-compatible Chat Completions API
can be configured with `protocol: "openai"`, a regional
`https://bedrock-runtime.REGION.amazonaws.com/openai/v1/` base URI, and a
Bedrock API key. This path uses bearer authentication. IAM SigV4 credentials
are not supported by the current adapter.

### Model fields

| Field | Meaning |
| :--- | :--- |
| `contextWindow` | Required positive maximum model context size in tokens. Upper bound for selectable local budgets; used as the sole budget when `contextWindows` is omitted or empty |
| `contextWindows` | Optional distinct positive token budgets no greater than `contextWindow`, for example `[272000, 1000000]`. `/context` cycles these values; the lowest is the initial budget. Compaction and the status bar use the selected budget |
| `options` | Optional JSON object interpreted by the selected adapter. Built-in adapters accept no keys here and reject any they find. Custom adapters define their own keys and values |
| `body` | Optional JSON object merged into every request body sent for this model. See Provider request body |
| `maxTokens` | Optional positive output-token cap. The host lowers the cap a request asks for so the prompt and the reply fit the selected context budget; it never raises it. Anthropic Messages requires a cap on every request, so an `anthropic` model without `maxTokens` is sent 8192 and long replies stop at `max_tokens`. Declare `maxTokens` for every Claude model |
| `thinking` | Whether the model accepts reasoning hints |
| `thinkingEfforts` | Effort tokens this endpoint accepts. A token starts with a letter and then uses only letters, digits, underscores, and hyphens. `max` and `maximum` are different tokens. The host stores each token in lowercase and sends it unchanged |
| `thinkingCanDisable` | Whether `/thinking off` is accepted (default `true`). Built-in Gemini 4 models set this to `false` |
| `serviceTiers` | Service-tier tokens this model accepts. A token starts with a letter and then uses only letters, digits, underscores, and hyphens. The host stores each token in lowercase and does not interpret it. `default` is sent when it is listed; it does not mean unset. `unset` is reserved for clearing a slot and cannot be listed. An empty or omitted list means this model has no service tier |
| `speeds` | Speed tokens this model accepts, using the same token rules. `fast` and `ultrafast` belong here when the endpoint accepts them. An empty or omitted list means this model has no speed |
| `imageInput` | Whether this model may receive images (default `false`; supported by all built-in protocols) |
| `audioInput` | Whether this model may receive audio (default `false`). The adapter must support audio input |
| `videoInput` | Whether this model may receive video (default `false`). The adapter must support video input |
| `fileInput` | Whether this model may receive files (default `false`). The adapter must support file input |
| `textTools` | Offer `apply_patch` to this model as a free-form tool, so it writes the patch as plain text instead of JSON (default `false`). Only the `responses` protocol supports it, and any other protocol refuses the declaration when the file loads. Turn it on only for a model that accepts custom tools |

`audioInput`, `videoInput`, and `fileInput` are configuration declarations
visible to plugins. Each lets that model serve as the audio, video, or document
description model and gates the corresponding native attachment and viewing tool.
The host no longer has `temperature`, `topP`, or `topK` settings, because
many current models reject them. A model `options` object that still carries
`temperature`, `topP`, `top_p`, `topK`, or `top_k` fails loading with a message
that names the key. If an endpoint still accepts one of these fields, send it
through `body`.
Service tier and speed are sent only when the active model lists the
selected token. The host does not choose the JSON field and does not
compare the response with the request. Chat Completions and OpenAI
Responses write one set slot to `service_tier` and reject both when the
client is created, before the choice is saved. Anthropic Messages writes
`service_tier` and `speed` separately. Gemini writes the service tier to
`serviceTier` and rejects speed. DeepSeek and Ollama reject either slot.
A rejected slot fails when the client is created. A saved combination the protocol
cannot send fails at startup. The endpoint address is not used to decide.

The built-in `openai` provider uses the Responses protocol, because OpenAI
documents that tool calling on its GPT-6 models requires the Responses API.
A `providers.json` or `providers/` entry named `openai` that lists a built-in
model replaces that built-in model, even under another protocol, because the
operator's list is usually newer. The built-in models you do not list stay.
GPT-6.2 does not support Flex, so its models do not list it. `ultrafast` is a
Responses tier, listed under `speeds` only for the models OpenAI names.

On the official OpenAI endpoint, Chat Completions and Responses accept PNG,
JPEG, WebP, and GIF images and reject any other image type before the request
is sent. The same applies to Anthropic Messages on `api.anthropic.com`. A
gateway endpoint is not checked, because it may accept more types. Responses also accepts
`input_file` content from inline bytes or an HTTP(S) URL. Anthropic Messages
accepts JPEG, PNG, GIF, and WebP images, and `document` blocks for PDF (inline
or HTTP(S) URL) and plain text. A model refusal on Chat Completions arrives as
its own field and ends the turn as a content filter, with the refusal text
kept. Use `/attach` to add a file.

Gemini and Ollama native adapters accept inline images in user messages.
Gemini also accepts an image, audio, video, or file given by URL (HTTP, HTTPS,
or `gs://`). Tool images are sent on Gemini `functionResponse` parts and on the
Ollama tool message `images` array. Gemini tool media require a model that
accepts multimodal function responses. The Gemini adapter can carry audio,
video, and file content.

`thinkingEffort` is a host setting, not a model field. Changing
models never fails: if the model does not support thinking, requests
omit reasoning hints; if the stored gear is not in that model's list,
the request uses the provider default and the stored choice is
unchanged. The host stores a listed token in lowercase and forwards
that text. Adapters send the token unchanged. `max` and `maximum` are
different tokens. `openai` and `responses` are also used for
third-party gateways such as OpenRouter, so a catalog value is not
renamed to `xhigh`. List `xhigh`, `max`, or `maximum` only when that
endpoint accepts that spelling. Gemini 3 and Gemini 4 uppercase the token as
`thinkingLevel`. Gemini 2.5 maps `minimal`, `low`, `medium`, and
`high` to thinking budgets and rejects any other token.
Anthropic requests summarized thinking text when thinking is on, unless
that endpoint sets `options.thinkingDisplay` to `omitted`.
An empty `thinkingEfforts` list is on/off only. When
`thinkingCanDisable` is false, Off is left out of the gear. A stored
Off choice uses the provider default and the status bar shows
`Think Default`.

### Sign in with an account

A provider with `"type": "authentication"` uses an account login instead of an
API key. It names an `integration`, an inference `protocol`, and its own
`models`; models are never fetched from a service. Omitted, `default`, and
`key` keep the API key path, and any other `type` is a configuration error.

`crystal login` and `crystal logout` without a provider list the account
providers and whether each is signed in, as a table or with `--format text`
as tab-separated text. `crystal login <provider>` prints colored lines in the
table form and bare lines with `--format text`, keeping the link on a line of
its own so it copies whole. A sign-in always names its provider, so nothing opens
a browser by itself. Run `crystal login <provider>` or `/login <provider>` to sign in (add
`--no-browser` to `crystal login` to print the link instead of opening it), and
`crystal logout <provider>` or `/logout` to remove the login. `/login` needs
the terminal's browser support. A bare `/login` or `/logout` shows a table of the account
providers and whether each is `Signed In`; it signs nothing in or out.
`/login <provider> --no-browser` shows the link instead of opening it. `/login` opens a
popup with the steps and the link. When the browser cannot reach this
machine, paste the address it ended on into the popup's field; the popup closes
by itself when the browser answers first. Esc or Ctrl+C cancels the sign-in,
and you can run `/login` again at once. Typing `/login ` completes the account providers and
`/logout ` completes the signed-in ones. The login is
stored in `~/.crystal/authentication-credentials.json` with owner-only
access. `crystal run` uses a saved login and never starts one. In
`crystal server` and `crystal bridge`, `/login` asks the connected client to
open the link and, when the browser is on another machine, to paste back the
address it ended on; see docs/server.md and docs/bridge.md.

The `chatgpt` integration signs in with a ChatGPT account (the Sign in with
ChatGPT plan-usage flow). Declare the provider and its models yourself; the
product ships no model table and never fetches one. The integration sends the
token only to `https://api.openai.com/v1/` and requires the `responses`
protocol. The account endpoint accepts developer messages and rejects system
message items. Crystal Code sends developer messages by default and omits
the output token cap. The model id and context
size below only show the shape.

ChatGPT account requests use SSE on the wire. Approval review and other
complete calls consume the stream internally and return a complete result.
By default, requests carry session routing headers. A resumed conversation
keeps its identity. Each child Agent has its own thread and shares its
parent's session affinity. Clearing or forking a session starts with a new
identity. Resuming an inherited child on a fork uses that fork's route.
If ChatGPT returns a turn route, Crystal Code reuses it for later tool
rounds in that turn. A new turn or child invocation starts without it.

```json
{
  "chatgpt-personal": {
    "type": "authentication",
    "integration": "chatgpt",
    "protocol": "responses",
    "baseUri": "https://api.openai.com/v1/",
    "models": {
      "example-model": { "contextWindow": 64000 }
    }
  }
}
```

A model of a `responses` provider may carry a `responses` object to change
the request shape. The following example explicitly opts in to developer
messages on a compatible gateway.

```json
"models": {
  "example-model": {
    "contextWindow": 64000,
    "responses": {
      "systemAsDeveloper": true
    }
  }
}
```

`systemAsDeveloper` sends system messages as developer messages in `input`,
so supported models such as GPT-6.2 Sol can cache leading instructions.
It defaults to `true` for `https://api.openai.com/v1/` with either ChatGPT
sign-in or an API key, and to `false` for other endpoints. An explicit
`systemAsInstructions` keeps the legacy format unless `systemAsDeveloper`
is explicitly set to `true`. Set `systemAsDeveloper` to `false` to use
the legacy format with its normal defaults.

With the legacy format, `systemAsInstructions` selects top-level
`instructions` when true and system message items when false.
`omitMaxOutputTokens` leaves out `max_output_tokens`. Both switches
default to `true` for account providers and `false` for API-key providers.
The former `omitSampling` name is rejected when the file loads. `includeEncryptedReasoning` defaults
to `true` and asks for encrypted reasoning so it can be replayed. Another
protocol rejects a `responses` object.

For official OpenAI Responses models, omit these per-model `responses`
switches to use the defaults below. Set a switch to `true` or `false` to
override it. Custom endpoints keep their existing request format.

| Switch | ChatGPT account | OpenAI API key |
| --- | --- | --- |
| `sessionAffinity` sends stable `session-id` and `thread-id` headers | On | Unsupported |
| `turnAffinity` echoes a server-provided `x-codex-turn-state` within a turn | Follows `sessionAffinity` | Unsupported |
| `clientRequestId` generates a unique `x-client-request-id` per attempt | Follows `sessionAffinity` | Off |
| `promptCacheKey` sends a stable `prompt_cache_key` | Model dependent | Model dependent |

[OpenAI cache routing](https://developers.openai.com/api/docs/guides/prompt-caching)
is automatic for GPT-5.6 and later. Crystal Code omits the key by default
for these numbered models, including variants such as `gpt-5.6-mini`.
Earlier models and unrecognized aliases default to sending the key.
For an alias pointing to a newer model, set `promptCacheKey` to `false`
to use automatic routing without separating cache accounting by session.
Explicit request headers and body overrides still take precedence.

A personal and a work account use separate provider names, each with its own
login. Then run `crystal login chatgpt-personal`.

### Example: add an OpenAI-compatible provider

Add this entry to `~/.crystal/providers.json`. Keep the secret out of this
file. Write it in `~/.crystal/credentials.json` under `openrouter`.

```json
{
  "openrouter": {
    "protocol": "openai",
    "baseUri": "https://openrouter.ai/api/v1/",
    "replayReasoningContent": true,
    "tokenLimit": "max_tokens",
    "models": {
      "anthropic/claude-sonnet-4": {
        "contextWindow": 200000,
        "body": { "temperature": 0.2 },
        "maxTokens": 8192,
        "thinking": true,
        "thinkingEfforts": ["low", "medium", "high"]
      }
    }
  }
}
```

`OPENROUTER_API_KEY` overrides that file when the process environment sets
it. Restart after editing `providers.json`. Select the model with
`/model openrouter anthropic/claude-sonnet-4`, or set `provider` and
`model` in `config.json`.
CLI `--provider` and `--model` override that selection for one run;
`/approval` (including `/approval model` and `/approval thinking`),
`/thinking`, `/context`, `/tier`, `/speed`, and `/model` write their values to `config.json`.
`/context` stores each model's selected budget in `contextSelections`.
`/tier` and `/speed` store each model's token in `tierSelections` and `speedSelections`.

<a id="gemini-files-api-for-description-tools"></a>

### Files API for descriptions and session attachments

For an official Gemini, OpenAI Responses or Anthropic Messages API-key
provider, enable uploads in the provider's `options`. Edit the file that
defines the provider, either `~/.crystal/providers.json` or a
[split provider file](#split-provider-files) such as
`~/.crystal/providers/gemini.json` or `~/.crystal/providers/work/gemini.json`.
Keep that provider name in one file. If you use the built-in catalog alone,
add a `gemini` entry with `"protocol": "gemini"` in one of these files. Use
`https://generativelanguage.googleapis.com/v1beta/` or
`https://generativelanguage.googleapis.com/v1/` for `baseUri`, then restart
and select an eligible Gemini model with `/describe`.

`describe_audio`, `describe_video`, and `describe_document` accept files larger
than 20 MiB. Gemini also checks the full encoded request against its
100 MB inline budget. Description upload limits are 2 GB
for audio and video and 50 MB for documents, before Gemini's model-specific
limits.

With the same option enabled on the session model's provider, attach a file
with `/attach <workspace-file-path>`, paste a supported file, or stage it
through Server or Bridge. Audio and video may be up to 100 MB and documents
up to 50 MB. Files above 20 MiB share a 100 MB budget per prompt or queued
batch. The session uploads those files before inference and can upload
smaller attachments when replaying them would exceed the inline request
budget. The terminal shows **Uploading** during transfer and processing.

Set `"filesApi": true` on an official Anthropic Messages provider
(`https://api.anthropic.com/v1/`) or an official OpenAI Responses provider
(`https://api.openai.com/v1/`) to enable uploads for images, PDF and UTF-8
documents in conversations and `describe_document`. Both use API-key
credentials. Files above 20 MiB are uploaded. Anthropic also uploads
documents when the encoded request would exceed 128 MB and allows up to
100 MB per file. OpenAI Responses requires files under 50 MB and permits
50 MB total per model request, counting documents replayed from history.
#### Choose when to upload

With `filesApi` enabled, this example shows the default policy for conversations,
replayed attachments, supported tool results and description requests.

```json
{
  "filesApi": true,
  "fileUploadStrategy": "auto",
  "fileUploadThreshold": 262144
}
```

- `auto` uploads supported attachments at or above the threshold in bytes.
- `always` uploads every eligible local attachment.
- `largeOnly` uploads only when required by the adapter or request budget.

The threshold never overrides mandatory uploads. Images remain limited
to 20 MiB. Enable the relevant model flags (`imageInput`, `audioInput`,
`videoInput`, `fileInput`) for the formats the model actually accepts.
Gemini supports all four. Messages supports images and documents.

Responses supports images, documents, WAV, MP3, M4A and OGG audio, and
hosted video in user messages. Its audio and video upload limit here is
100 MB per attachment. For video, enable `videoInput` and `filesApi`, and
include `{"type":"video_read","execution":"server"}` in the model's
`nativeTools`. Hosted video always requires upload. For `describe_video`,
include `resourceDescription` in `nativeToolScopes` along with the scopes
you want to keep (normally `turn` and `child`). This authorizes configured
native tools in that scope. Check the model's supported formats before use.

#### Reuse uploaded files

When `filesApi` is enabled, Crystal Code reuses an uploaded file across
requests, sessions and restarts in the same Crystal home. It verifies the
local content and checks the provider, endpoint, key, project, organization,
headers, MIME type and expiry settings before reusing a reference.
Only references with a known expiry are cached. Reuse ends five minutes
early. If the provider confirms a missing file, Crystal Code can upload
it again and retry once before any response event has been delivered.

Gemini files count against the shared 20 GB project quota until they
expire after 48 hours. OpenAI and Anthropic uploads expire after 24 hours
by default. For a shorter lifetime, set the provider's `options` like this:

```json
{
  "filesApi": true,
  "fileReuse": true,
  "fileExpiryHours": 6
}
```

Use whole hours from 1 to 720 for OpenAI or 1 to 2160 for Anthropic.
Omit `fileExpiryHours` for Gemini or when reuse is disabled.

For sensitive attachments or limited storage, set `"fileReuse": false`.
Crystal Code then skips the reference cache and attempts to delete each
new upload when the request ends, including on failure and cancellation.
OpenAI and Anthropic use a one-hour fallback expiry in this mode. Changing
settings or clearing a conversation does not delete previously cached
remote files. They remain subject to their original expiry.

Starting the upload, sending the file, and waiting for Gemini to process it
each have their own time limit, which is the provider's request timeout. Sending
also gets time for the file size at 1 MiB per second when that is longer.

CrystalCode retries temporary failures when checking whether the uploaded
file is ready. If preparation fails, the tool distinguishes credential or
permission rejection, quota or rate limits, and timeouts when it can identify
the cause.

### Example: add an Anthropic (Claude) provider

Anthropic Messages is a built-in protocol, but the starter catalog ships no
Anthropic entry, so Claude models are reached by adding one to
`~/.crystal/providers.json`. Write the key in
`~/.crystal/credentials.json` under `anthropic`.

```json
{
  "anthropic": {
    "protocol": "anthropic",
    "baseUri": "https://api.anthropic.com/v1/",
    "models": {
      "claude-sonnet-4": {
        "contextWindow": 200000,
        "maxTokens": 64000,
        "thinking": true,
        "thinkingEfforts": ["low", "medium", "high"],
        "imageInput": true
      }
    }
  }
}
```

`ANTHROPIC_API_KEY` overrides that file for one process. Restart after
editing `providers.json`, then select the model with
`/model anthropic claude-sonnet-4`, or set `provider` and `model` in
`config.json`. The same entry reaches any Anthropic Messages gateway:
change `baseUri` and the model id to match it. List the endpoint token
in `thinkingEfforts`, such as `max` or `xhigh`. The adapter sends that
token unchanged. When a gear is set, thinking is sent as adaptive with
summarized text. The default gear sends no `thinking` field, so the model
applies its own default, and Claude 5 and later models then omit the thinking
text. Set
`options.thinkingDisplay` to `omitted` on this endpoint to leave the
Anthropic `display` field off. `summarized` is the default and is not
written back. The name is valid only for the `anthropic` protocol.
Thinking tokens count toward `maxTokens`.

Token usage for this protocol is the sum of `input_tokens`,
`cache_creation_input_tokens`, and `cache_read_input_tokens`, because the
adapter marks prompt-cache breakpoints and a cache hit leaves only a few
uncached input tokens. Session totals, CTX percent, and usage-based
compaction read that sum. When the endpoint reports no usage, the request
counts as unknown, not zero, and the host falls back to its estimate. The
adapter reports usage as soon as the request starts, so a request that is
interrupted or fails mid-stream still counts its input tokens. Its output
count is only what the endpoint had reported by then. A
stream that ends without a `stop_reason` fails the request, and a retry
follows the usual retry rules.

`max_tokens` and `model_context_window_exceeded` both end the turn as
truncated output, and `refusal` ends it as filtered. `pause_turn` means the
provider paused a server-side tool loop such as web search, so the turn sends
the paused content back and continues on its own. Five pauses in a row fail
the turn. Any other stop reason fails the turn and names the reason.

Crystal Code does not ask Anthropic to run server tools. If a gateway runs
them anyway, their calls and results are kept in the transcript and sent back
unchanged on later requests, but they are not shown in the terminal.

### Example: add OpenCode Zen protocol endpoints

One gateway can group models that use different wire protocols under one
provider name. Put this example in `providers.json`. The key for both
endpoints belongs in `credentials.json` under `opencode-zen`.
`OPENCODE_ZEN_API_KEY` overrides that file for one process.

```json
{
  "opencode-zen": [
    {
      "protocol": "responses",
      "baseUri": "https://opencode.ai/zen/v1/",
      "models": {
        "gpt-5.6-sol": {
          "contextWindow": 1050000,
          "maxTokens": 128000,
          "thinking": true,
          "thinkingEfforts": ["low", "medium", "high", "maximum"],
          "imageInput": true
        }
      }
    },
    {
      "protocol": "anthropic",
      "baseUri": "https://opencode.ai/zen/v1/",
      "models": {
        "claude-sonnet-5": {
          "contextWindow": 1000000,
          "maxTokens": 128000,
          "thinking": true,
          "thinkingEfforts": ["low", "medium", "high", "maximum"],
          "imageInput": true
        }
      }
    }
  ]
}
```

Add a `protocol: "openai"` object to the same array for Chat Completions
models. Each model id must be unique within the operator's own files for a
provider, and an id that is also built in replaces the built-in model. Listed efforts
are sent as written. `maximum` is not rewritten to `xhigh` or `max`.

## Interactive session

For an OpenAI Chat Completions, DeepSeek, Responses, or Anthropic model
configured with `imageInput: true`, run `/attach <workspace-image-path>` and
enter the prompt, or press Ctrl+V to attach an image from the clipboard.
Clipboard image paste uses Windows PowerShell on Windows, the built-in
`osascript` command on macOS, and `wl-paste` or `xclip` on Linux. If a reader
is unavailable, Crystal Code reports that separately from a clipboard with
no image. Windows supports raw PNG clipboard data and bitmap fallback; macOS
accepts PNG, JPEG, and GIF clipboard representations; Linux accepts advertised
PNG, JPEG, GIF, and WebP formats. Ctrl+V is handled before a following Enter
in the same key batch. The composer and transcript show
`[Image #N]`; pasted markers have a distinct color and behave as one editing
unit. Typing the same text does not attach an image. Raw image data is kept out
of rendered text.
Use `/attach <workspace-file-path>` or paste a supported audio, video, PDF,
or UTF-8 text file into the terminal composer with Ctrl+V. Linux also accepts audio, video, and PDF bytes
when the clipboard advertises that media type. The current model and its
adapter must accept the corresponding inline input. Non-image attachments
are limited to 20 MiB combined per prompt. [Opt-in Gemini Files API](#files-api-for-descriptions-and-session-attachments)
adds a separate budget for larger files. Submitted attachments are stored
with the session. Resume and fork restore them, and later model requests
send them when the current model and adapter support the corresponding
input. The transcript displays numbered labels. JSON exports include the
available attachment bytes.

PNG, JPEG, GIF, and WebP input is accepted up to 20 MiB per image. Optional
multimodal plugin tools may return generic Crystal `ImageContent`, which is
fed into the next model round. While `imageModel` is on, Plan and Work
include `describe_image`, which asks that vision model to describe a file
so a model that cannot see images can still read it. The question it sends
comes from `image.system.md` and `image.user.md`. While `videoModel`
is on, Plan and Work include `describe_video`, which does the same for a video
file through `video.system.md` and `video.user.md`. `audioModel` adds
`describe_audio` the same way through `audio.system.md` and `audio.user.md`, and `documentModel` adds
`describe_document` through `document.system.md` and `document.user.md`.
Plan and Work also offer `view_image`, `view_audio`, `view_video`, and
`view_document` when the current model declares the corresponding input and
its adapter supports inline input for that modality and tool calls. Each
sends the file to the current model in the next request. Images are recorded
as image markers, and the other tools record a text result. The file limit
is 20 MiB per call. Screenshot capture,
device/browser/VM control, and coordinate protocols belong to external plugins.

The default command opens an alternate-screen shell when stdout is a
TTY: transcript viewport, optional overlay, optional pinned todos,
optional progress row, status bar, and a multiline composer. Redirected
output stays sequential.

The status bar shows approval, thinking (when the selected model
supports it), `Tier <token>` and `Speed <token>` when those slots are
set, selected context budget (`Context 272K`), model, workspace,
context percent (`CTX`), token counts
(`IN` / `OUT`), a Title Case total when the bar has room, tool count,
and elapsed time. Named chrome labels are
Title Case; short status abbreviations are uppercase. Mode (Plan, Work, or
a custom mode name) is on the composer prompt, not repeated on the status bar. A
queued-follow-up count appears while items wait. While a turn runs, a
progress row sits above the status bar (`Awaiting Approval · 5s`,
`Running Command · 2m18s`, `Thinking · 1m16s · ~1.2k Tokens`,
`Retrying In 8s (Attempt 1)`, `Compacting`), prefixed with a spinner, and is
independent of the status-bar activity bullet. The spinner is braille.
Console output is UTF-8, so Windows does not replace those frames with `?`
or garble CJK text.
The `~N Tokens` estimate
appears only when `estimatedTokens` is on. When the session has todos, a
pinned `Todos` bar sits above that progress row (first four items by default;
`todoBar` hides it and `todoBarRows` sets 3 to 10 items; `/todos` prints the
full list).

Session start shows a startup page before the session frame. It lists each
tool set, plugin, and MCP server as it starts loading. Keys typed there are
discarded; Ctrl+C cancels startup and exits. Later reloads (`/tools`,
`/plugins`, `/cd`, `/space`) keep the frame drawing and show
`Loading Tools  <name>` or `Loading Plugins  <name>` on the progress row.
You can keep typing, but Enter, F6, and F7 wait until loading ends, so
the draft is kept. Ctrl+C cancels a plain `/tools reload` or
`/plugins reload` and keeps the tools that were already loaded.

Assistant text is rendered as markdown while it streams and after it
commits (headings, lists, fenced code, inline code and bold). User,
thinking, tool, result, and compaction-summary blocks are rounded panels. Tool names in
chrome are Title Case. Approval cards for edit and write show a short
`+` / `-` preview of the change. A patch card names each file, then lists its
removed and added lines; the 12-line cap covers the whole card.

### Theme inheritance and palette variables

Save this as `~/.crystal/themes/paper.json` to start from the built-in light theme.

```json
{
  "extends": "light",
  "palette": {
    "ink": "#243653",
    "highlight": "#8453a7",
    "focus": "$highlight"
  },
  "user": "$ink",
  "heading": "bold $focus",
  "status": { "path": "$ink" },
  "fallback256": { "palette": { "highlight": "purple" } }
}
```

Save a variation as `~/.crystal/themes/ocean.json` and select it with `/theme ocean`.

```json
{
  "extends": "paper",
  "palette": { "highlight": "teal" },
  "composerBg": "default"
}
```

The inherited heading now uses bold teal. Edit either file and run
`/theme reload` to refresh the current theme, including a process-only
`--theme` selection. Reload works during a turn, leaves `config.json` alone
and keeps the last working colors on failure. The name `reload` is reserved
regardless of case. Rename any existing theme with that name and update its
references before using it.

- Use a theme name without a path or extension for `extends`. Omitting it
  selects `default`. A chain can include up to 32 files.
- Palette names use letters, digits, dots, dashes and underscores. Names are
  case-insensitive. Each value is a single color or another variable.
  Use variables as separate words, as in `bold $ink on $highlight`.
- Child values override parent values. Grouped colors merge by field.
  Each child gauge replaces the entire list for that gauge. Variables also
  work in gauge colors. Missing references and cycles produce errors.
- On a terminal without true color, each file's `fallback256` values apply
  immediately after its main values, before the next child file.

### TUI theme backgrounds

All three built-in themes leave the terminal background visible. A custom
theme can fill the screen with `bg` (also accepted as `background`). Omitted
base surface, fenced code and diff backgrounds inherit `bg`. Set a key to `"default"` to show the
terminal background even when the surrounding area has a color.

Save this example as `~/.crystal/themes/night.json` and run `/theme night`
or start with `crystal --theme night`.

```json
{
  "bg": "#1e1e2e",
  "cardBg": "#242438",
  "statusBg": "#181825",
  "composerBg": "#313244",
  "sidebarBg": "#181825",
  "selectedBg": "#45475a",
  "codeBg": "default",
  "fallback256": {
    "bg": "grey11",
    "cardBg": "grey15",
    "statusBg": "grey7",
    "composerBg": "grey19",
    "sidebarBg": "grey7",
    "selectedBg": "grey30"
  }
}
```

Each background takes one Spectre color. `selectedBg` colors text using
the selected style and overrides its inline background. `diffAddedBg`,
`diffRemovedBg`, `diffAddedWord` and `diffRemovedWord` independently control
line and changed-word backgrounds. On terminals without true color,
`fallback256` overrides named keys before missing keys inherit `bg`.

### Semantic theme colors

You can override individual parts of a theme without changing every component
that shares its accent or border color. All the keys below are optional.
Background keys take one color or `"default"` for the terminal background.
Other keys accept Spectre styles such as `"bold $accent"`.

| Area | Keys | Behavior when omitted |
| --- | --- | --- |
| User message | `userBg`, `userBorder` | Card background and chrome border |
| Assistant response | `assistant`, `assistantBg` | Existing Markdown styles over the global background |
| Thinking | `thinkingBg`, `thinkingBorder` | Card background and the current rule or thinking style |
| Tool call | `toolBg`, `toolBorder` | Card background and the current chrome or disclosure style |
| Tool result | `resultBg`, `resultBorder` | Card background and rule border |
| Error | `errorBg`, `errorBorder` | Card background and failure border |
| Approval | `approvalBg`, `approvalBorder` | Card background and chrome border |
| Composer | `composerBorder`, `placeholder`, `prompt` | Chrome frame, muted hint and chrome `>` separator. The mode label retains its own color. |
| Sidebar | `sidebarBorder`, `sidebarHeading` | Rule separators and existing active tab and section styles |
| Markdown | `link`, `quote`, `inlineCode`, `inlineCodeBg` | Existing text, chrome quote body and code foreground on the enclosing background |
| Interaction | `disabled`, `focused`, `selectionBg` | Existing disabled quick prompt and focus styles, reverse video for selected transcript text |

`link` colors visible Markdown links and HTTP(S) URLs without changing their
text. `inlineCodeBg` applies to backtick spans. Use `codeBg` for fenced blocks.
`selectionBg` applies to a range of text being copied. Use `selectedBg` for
menu items. Focus styling applies to settings, search prompts, trust choices
and question navigation.

For example, save this as `~/.crystal/themes/reading.json`, select it with
`/theme reading`, then use `/theme reload` after editing the file.

```json
{
  "extends": "dark",
  "palette": {
    "iris": "#b4befe",
    "paper": "#242438"
  },
  "userBorder": "$iris",
  "userBg": "$paper",
  "assistant": "#cdd6f4",
  "toolBorder": "#94e2d5",
  "thinkingBg": "default",
  "composerBorder": "$iris",
  "link": "underline $iris",
  "inlineCode": "#f9e2af",
  "inlineCodeBg": "$paper",
  "selectionBg": "#45475a"
}
```

### Syntax highlighting

The terminal can color tokens in assistant Markdown fences when an installed
plugin provides a tokenizer for that fence's language alias. The first word
of the info string is matched without case: `CS extra-info` asks for the `cs`
alias. Aliases belong to plugins; filenames and extensions do not select a
language. CrystalCode ships no language tokenizer. The tokenizer examples in
this repository are test samples only. See the [plugin contract](plugins.md#syntax-tokenizers)
to provide one.

Unmatched fences and text between tokens use `code` on `codeBg`. Existing diff
colors take precedence over token colors. User messages, thinking, tool and
result panels, inline code, and approval previews do not use tokenizers.
Highlighting changes presentation only. Saved conversations, model requests,
and exports keep the original text. Server, Bridge, and `crystal run` do not
request tokenization or add syntax fields.

Tokenizer work runs away from painting. A block longer than 65,536 UTF-16 code
units is left in the ordinary code style. A tokenizer that throws, exceeds
200 ms, or returns invalid ranges is disabled until `/plugins reload`; a
host-authored note identifies its plugin. Plugin code runs in the process,
and a timeout cannot forcibly stop it. The terminal bounds queued work and
cached results, so a busy or unavailable tokenizer also falls back to the
ordinary code style. New content, scrolling, and resizing request highlighting
for assistant entries intersecting the viewport. Completed work repaints from
the cache without scheduling evicted history again. Pending requests wait
150 ms; identical bodies share work, while distinct bodies remain independent.
If the queue fills, its oldest pending request is dropped. Large entries or
busy streams can therefore leave some fences in ordinary colors until you
revisit them; the terminal does not track a stable identity for each fence.

All three built-in themes (`default`, `dark`, and `light`) define these names:
`syntax.keyword`, `syntax.string`, `syntax.number`, `syntax.comment`,
`syntax.type`, `syntax.function`, `syntax.operator`, and `syntax.punctuation`.
A custom theme overlays the default palette. For example, save this as
`~/.crystal/themes/my-code.json` and select `/theme my-code`:

```json
{
  "syntax": {
    "keyword": "#7aa2f7",
    "string": "#9ece6a",
    "comment": "#737c94"
  },
  "fallback256": {
    "syntax": {
      "keyword": "lightsteelblue",
      "string": "darkseagreen",
      "comment": "grey70"
    }
  }
}
```

The dotted form, such as `"syntax.keyword": "lightsteelblue"`, works too.
Unset names keep the default palette's value. `fallback256` replaces the
corresponding colors when the terminal does not report 24-bit color. Token
ranges are independent of the theme, so switching themes reuses them.

### Result detail

Success result panels use three switches. `verboseResults` is the parent.
`verboseTools` and `verboseCommands` change the picture only while that
parent is on. None of the three hides a failure result, an approval
card, a thinking panel, or an ask overlay. They also do not hide the
Tool card. That card is the call itself (`Read`, `Grep`, `Edit`,
`Bash`, `Apply Patch`), drawn before the result.

`/verbose calls` shows or hides those Tool cards. It stays on unless
`verboseCalls` is `false` in `config.json`. A missing field keeps it
on. Off omits every Tool card already in this session, and turning it
on shows them again. Results are unchanged: a hidden call can still
leave an `Edited …` line or command output, and hiding results can
still leave the Tool card. Use both switches when you want neither.
`crystal run` does not read `verboseCalls`.

`/verbose results` turns the parent on or off, or toggles it when you
omit `on` and `off`. It stays on unless `verboseResults` is `false` in
`config.json`. A config that has no such field keeps the parent on, so
edit and bash results do not disappear until you turn it off. While it
is off, every success result is omitted: read, search, skill, edit,
write, `bash`, `bash_start`, `bash_status`, `bash_logs`, and `bash_stop`.
The tool and command switches remain stored. They do not draw a result
again until `/verbose results on`. Ctrl+G does not expand command output
in that state, because the panel is omitted rather than collapsed.
Cards already in this session follow the switch.

While the parent is on:

| `verboseTools` | `verboseCommands` | Success results |
| :--- | :--- | :--- |
| On | On | Full text |
| Off | On | Read, search, and skill results are omitted. Edit and write results stay. Command output stays in full |
| On | Off | Command output collapses to a hidden-line hint and the last line. Edit and write results stay. Other results stay in full |
| Off | Off | Both of the off rows above |

`/verbose tools` and Ctrl+O on an empty composer toggle tool detail.
`/verbose commands` and Ctrl+G toggle command detail. `/verbose` with
no argument prints all of these switches. `crystal run` does not read
`verboseResults`; its plain log still shortens long command output on
its own.

### Composer keys

| Key | Action |
| :--- | :--- |
| Enter | Submit when idle; queue a follow-up while a turn is running |
| Empty Enter while a follow-up is queued | Interrupt the turn, or compaction if that is still running, and send the queue now |
| Empty Enter while working, queue empty | Does nothing. The turn keeps going |
| Ctrl+J or `\` then Enter | Insert a newline |
| Backspace | Delete one character |
| Ctrl+W or Alt/Option+Backspace | Delete a word (Windows: Ctrl+Backspace) |
| Tab | Cycle forward from Work to Plan, then through enabled custom modes in name order, or complete a `/` command (and its argument after `/thinking`, `/context`, `/tier`, `/speed`, `/approval`, `/model`, `/tokens`, `/verbose`, `/agents`, or `/child`) |
| Shift+Tab | Cycle modes backward |
| `?` on an empty composer | Show shortcuts and commands |
| F7 | Open the child picker when child Agents are enabled. F7 in the picker dismisses it |
| F8 or `/edit` | Open the full-screen editor with the current draft. Enter inserts a newline and Tab inserts a tab. The mouse wheel and PageUp / PageDown scroll the text. F8 or Ctrl+S puts the text back in the composer without sending it. Esc discards the edit. Unavailable while a dialog, the side question, or a child view is open |
| Up / Down | Move through the composer; at the first or last row, browse prompt history. Slash-picker navigation while the picker is open. A recalled prompt that starts with `/` stays in history until you edit it |
| Escape | Clear the composer. While inspecting a child, and no modal owns the key, return to the parent at any draft state. Esc in the child picker dismisses the picker |
| Mouse wheel, PageUp / PageDown, Ctrl+Up/Down | Scroll the transcript |
| Ctrl+C during a turn with an empty composer and a queued follow-up | Take the newest queued message back into the composer. The turn keeps running. Repeat to take back more |
| Ctrl+C before the model shows text, reasoning, a tool call, or a retry, with an empty composer and an empty follow-up queue | Cancel the turn and put that message back in the composer |
| Ctrl+C during a turn after that | Cancel the turn. The message stays |
| Ctrl+C at idle | Clear the composer |
| Ctrl+C twice on an empty composer | Exit |

`crystal run` does not put a message back. A trusted image marker that the
session no longer holds is left in the transcript, and that Ctrl+C only
cancels. A queued follow-up also keeps the message. So does a note, an
error, or a slash command that runs during the turn, such as `/status` or
`/help`. Text typed while that turn is stopping is kept after the returned
message.

The alternate screen enables bracketed paste and mouse reporting (1000
with SGR encoding 1006), turns alternate scroll off, and repeats those
modes while the session is open.
On Windows the console's quick edit is off for that time, so the wheel
reaches the transcript instead of the console host; the previous console
input mode returns when the session closes. The wheel scrolls the transcript on its own and
never becomes Up/Down, so prompt history stays on the arrow keys. While
mouse reporting is on, the terminal's own selection needs Shift held
while you drag (Option or Fn in some macOS terminals). Rows that arrive
while you are scrolled back do not move what you are reading; scroll to
the bottom to follow new output again. Pasted text drops control,
invisible, and bidirectional formatting characters. The frame repaints
when the terminal is resized. Escape sequences that are not a paste wrap
are not treated as paste. Overlay prompts (approval
and questions) keep using that same input loop, so scroll and resize
still work while they are open.

Question prompts support one or more tabbed questions, described choices,
single or multiple selection, and custom text answers. Custom input is enabled
by default. A single single-select answer submits immediately; multiple
questions and multiple selection use a Confirm tab. Use Up/Down or `J`/`K` to
move, Enter to select, Space to toggle multiple choices, Left/Right or Tab to
navigate questions, and Escape to dismiss the request. While a custom answer is
being edited, its text and cursor appear inside the question panel; Enter saves
it and Escape returns to the choices without changing the answer. When the
question panel is taller than the room on screen, the mouse wheel, PageUp,
PageDown, and Ctrl+Up/Down scroll the rows inside it; the title and border
stay visible. Moving the highlight, or the cursor while editing a custom
answer, brings that row back into view. A manual scroll stays until the
highlight or cursor moves. A scroll past either end, and those same keys while
the panel already fits, scroll the transcript.

### Follow-up queue

The composer stays open while a turn runs. Enter with text enqueues
a follow-up (FIFO). Queued items stay in a `Queued` panel above the
composer. The oldest item starts its own turn when the current
turn ends. New ordinary input can end the current turn after a tool batch.
Items already waiting when a turn starts do not interrupt it.
Empty Enter while a follow-up is queued interrupts the turn, or compaction if that is
still running, so only the oldest follow-up starts now. Interrupt does not drop
queued text.

`/quit`, `/clear`, `/resume`, and `/fork` stop a busy turn before they run,
including when the composer submits them while other session work is still
on the stack. `/clear`, `/resume`, and `/fork` stay in the Queued panel and
run in the order they were typed. Each of those three drops any follow-up
text still waiting in the panel; the panel updates and does not keep it.
During compaction, `/clear`, `/resume`, and `/fork` are refused
instead, with the same kind of message as `/cd` while a turn is running.
Other commands that change the session or workspace are refused for
that same reason.

Mode (`/plan`, `/mode`, Tab), the approval level, `/thinking`, `/tier`,
`/speed`, `/context`, `/model`, `/approval thinking`, and `/approval extended
thinking`, `trigger`, and `primary` work while a turn or compaction runs.
The running turn keeps its current settings. The note ends with
`Applies next turn`, and the status bar shows the waiting values, for example
`Next: Plan, Approval Full`. They apply when the turn ends, including an
interrupted one, before a queued follow-up is sent, and only then are they
saved to `config.json`. The last choice wins; choosing the current value
again cancels the waiting one. `/status` lists them under Next turn. A
stricter approval level chosen this way does not restrict the running turn;
interrupt it if you need that now. `/status`, `/help`, `/todos`, `/child`, and other commands that only
report state or adjust the display run immediately. `/agents` with no
arguments lists; its other forms are refused during a turn. `/quit` still exits.
A named `/theme` and `/compact summary` or `/compact auto` update display
preferences immediately. A bare `/theme` lists themes while busy.

### One turn

1. Snapshot the transcript and current tool definitions.
2. Stream one chat request. Render deltas as they arrive.
3. Stop before tools when the model did not finish normally. Truncated
   output keeps the text and ends the turn. A content filter keeps the
   text and ends the turn. Any other unusual finish reason fails the
   turn. These stops do not run tools and do not compact.
4. If the candidate has tool calls, run the full batch through the
   executor (approval first).
5. Append exact tool results.
6. Repeat until there are no tool calls, a limit stops the turn, or
   you cancel. The host may compact before a model round when the last
   model-round usage plus the tool results added since is over budget;
   if compaction cannot reduce further, the turn stops.
7. After a completed turn, consider compaction from that last round
   and what was added after it. `/compact` summarizes earlier context
   immediately and prints the summary.

## Modes

These are product modes, not Crystal types. Switching replaces the
first system message and the tool catalog. The transcript is
otherwise the same conversation.

| Mode | Tools | Side effects |
| :--- | :--- | :--- |
| **Plan** | Built-in read, multi_read, list, tree, glob, grep, search, todowrite, todoread, question, wait, and skill when enabled, plus any external tools listed for Plan | No built-in edit, multi_edit, write, apply_patch, or bash. External Plan tools keep a Write + Workspace floor and still go through approval. |
| **Work** | Built-in read, multi_read, list, tree, glob, grep, search, todowrite, todoread, question, wait, and skill when enabled, plus edit, multi_edit, write, apply_patch, bash, `bash_start`, `bash_status`, `bash_logs`, and `bash_stop`, plus any external tools listed for Work | After approval |

New sessions start in Work by default. Tab cycles from Work to Plan, then
through enabled custom modes in name order and back to Work. Shift+Tab
follows the same order backward. With no enabled custom modes, either key
switches between Work and Plan. `/plan` toggles Plan and Work, and
`/mode <name>` picks any mode. When child Agents are enabled, Plan and Work
also offer `task`. See [Child Agents](#child-agents).

### Custom modes

A custom mode is a directory `modes/<name>/` under `~/.crystal` or
`<workspace>/.crystal` with `mode.json` and `prompt.md`:

```json
{
  "description": "Review code without changing it",
  "enabled": true,
  "tools": ["read", "list", "tree", "glob", "grep", "search", "todowrite", "todoread", "question"]
}
```

`description` is required and `enabled` defaults to false. `tools` lists
built-in tool names; an unknown name skips the mode with a note. `prompt.md`
is the system text and accepts the same `{{name}}` placeholders as Work and
Plan, plus `{{mode}}`. When the body does not name `{{env}}`, `{{skills}}`,
`{{instructions_section}}`, `{{disabled_tools}}`, `{{clock}}`, or
`{{approval_info}}`, the host appends that
slot for you. `{{date}}` or `{{datetime}}` also satisfies the clock slot.
`{{skill_guidance}}` or `{{available_skills}}` satisfies the skills slot.
When you use `{{workspace_instructions}}` in place of the combined
instructions slot, the mode also receives the directory access block.
A child Agent started from a custom mode is limited to Plan's
tools, even when the mode lists write tools. A workspace directory replaces the Home
directory of the same name, even when disabled or invalid. `plan`, `work`, and
`default` are reserved.

A mode does not change approval. Listing `bash` in a mode does not let shell
calls skip review or the operator. Prompt sets, prompt overrides, and prompt
attachments do not edit a custom mode prompt. The mode is saved with the
session; a session whose mode is missing or disabled resumes in Work.

## Child Agents

Child Agents are delegated conversations inside the current session.
They are not a third mode. They are available in Plan and Work when
`agents.enabled` is true. The default is false, and an omitted
`agents` object means off. `--agents on|off` and
`--agents-concurrency <n>`, `--agents-model-calls <n>`,
`--agents-tool-calls <n>`, and `--agents-duration <seconds>` change only
this process.

The model uses one `task` tool. Arguments are `agent`, a short
`label`, `prompt`, and an optional `sessionId`. A call without
`sessionId` creates a new child even when the Agent name matches
another child. A call with `sessionId` continues only that child, and
only with the same Agent. The tool cannot select a model or gear.

Built-ins are `general`, strictly read-only `explore`, and Work-only
`work`. `work` is not offered during a Plan turn. A custom Agent whose
tools exceed Plan is omitted in Plan. Children cannot call `question`,
`task`, or the background shell tools. They inherit the parent's
approval and directory boundaries. A custom tool list can only narrow
the parent catalog. Children share the workspace; parallel writers
need non-overlapping files. Separate working copies, background
completion notifications, and sending text to a child are not
implemented.

A child starts from its role prompt, applicable workspace
instructions, and the delegated task. It does not receive parent
history or pasted images. Its model, thinking, context window, service
tier, and speed are resolved when it is created and kept when it is
continued. An Agent's own model takes precedence. Without one, it inherits
the parent's current choices unless `agents.defaultModelEnabled` is true in
Home `config.json`, in which case it uses the complete `agents.defaultModel`
selection. Each dedicated selection requires both `provider` and `model`.
An omitted `thinking` uses the model default, an omitted `context` uses the
first declared budget, and omitted `tier` and `speed` are not sent. None of
these choices come from the parent, even when the model is the same. Turning
the switch off retains the saved default selection.

Use `/agents default-model` to see the switch and saved tuning. While idle:

- `/agents default-model model <provider> <model>` saves the selection without
  changing the switch. Choosing a different model clears its previous tuning.
- `/agents default-model on` uses the saved model for new children that have
  no model of their own. `/agents default-model off` restores parent inheritance.
- `/agents default-model thinking <gear>`, `context <budget>`, `tier <token>`,
  and `speed <token>` tune the saved model even while the switch is off. Use the
  same `/agents default-model` prefix for each. Omit the value to clear the
  override; `tier unset` and `speed unset` also clear those slots.

The selected model must exist and have credentials; an unavailable Agent
is omitted with an English note. An Agent's own tuning is ignored if it has
no model of its own. An invalid gear or slot is diagnosed and falls back to
that model's defaults; the Agent stays available.

The child's system prompt keeps its initial date and local time across
continuations, including after the parent session is resumed. A child saved
before clock snapshots were introduced captures one on its next run.

A child run has no model-call, tool-call, or duration limit of its own by
default, for any Agent. It draws on the parent turn's shared execution
budget, so a long-running child stops only when that budget is spent.
`agents.limits` sets a bound for each child run: `maximumModelCalls`,
`maximumToolCalls`, and `maximumDurationSeconds`. A null or omitted field
is unlimited. `/agents limit <model-calls|tool-calls|duration> [value]`
writes one field while idle, and omitting the value clears it. A child that reaches its own limit stops and says so in the
`task` result; the parent turn continues.

`agents.maxConcurrent` defaults to 4 and accepts 1 through 8. It
limits active child invocations, including several instances of the
same Agent. Adjacent `task` calls may overlap. Other tools stay
serial. Cancelling the parent stops running and queued children.
Approval prompts are queued and name the source child. A headless call
that would ask the operator is denied by the same parent policy.
`crystal run` has no `/child`; the child summary stays with the
`task` result.

`/agents` lists the settings and the definitions as one card: the switch and concurrency, then a table of name, model (`Inherit` or `provider/model`), and description. Other front ends get the same content as a document. While idle it accepts `on`,
`off`, `concurrency <1-8>`, `model <name> [provider model]`, and
`thinking`, `context`, `tier`, or `speed` with `<name> [value]`.
Omitting the value clears that choice. Completions for those choices
use the Agent's model. Built-in settings are saved to `config.json`.
Custom settings are saved to that Agent's `agent.json`. Changes are
refused during a turn or compaction. Improving this configuration is
medium-priority product work and is not in this build. The settings
above stand. No new field or command is reserved.

Custom definitions live in `~/.crystal/agents/<name>/` and
`<workspace>/.crystal/agents/<name>/`, with `agent.json` and
`prompt.md`. `description` is required. `enabled` defaults to false.
A workspace entry replaces the entire Home entry, including when it is
disabled or invalid. `general`, `explore`, and `work` are reserved.
The directory name starts with a letter and then uses letters, digits,
`.`, `_`, or `-`. Symbolic links are skipped. Each file must be at
most 64 KiB.

Built-in prompts are separate from the parent Work and Plan prompts.
`general` uses `agents/general`, and `agents/plan` when the parent
turn is Plan. `work` uses `agents/work`. `explore` always uses
`agents/plan`. Precedence is the built-in text, the selected prompt
set, Home `prompts/agents/`, then the project `prompts/agents/`. An
attachment appends only the matching `agents/` file. A custom Agent
keeps `prompt.md`, then the built-in child safety rules and bound
placeholders. Overlays, sets, and attachments do not replace that
file.

`/child` opens a filterable picker. `/child <unique-id-prefix>`
inspects one child. `/child parent` returns. F7 opens the picker from
either view. F7 and Esc in the picker dismiss it. The open picker refreshes
status and usage automatically and keeps the same child selected when the list
reorders. Inspection works during a turn and is read-only: text, paste, and submit
aimed at the child are ignored, and the parent's composer draft and image
attachments stay. Esc returns to the parent at any draft state when no modal
owns the key. The read-only composer region shows the child's short id, Agent,
label, and Esc/F7 navigation hints. F7 and `/child` are unavailable after Agents are
disabled. The child view shows that child's model and usage.
Saved-session lists show only parents.

Children keep their archive, compacted context, model choices, usage,
todos, and image references inside the parent session file. Resume and
fork carry those records and do not add the usage again. Clear drops
them. An interrupted process does not restart a child task.
Continuing a child rechecks the current mode and directory boundaries
and cannot widen the tool ceiling of the parent turn that started it.
Token totals include child model and compaction calls, using
provider-reported usage only. Context estimates stay separate and use
`~`. A text child has no `view_image`. An image-capable child's tool
images stay in that child. `describe_image` remains a tool-free side
request. Child images use the existing media store, and JSON export
inlines available bytes. `view_audio`, `view_video`, and `view_document` use
the child model's input capabilities and tool allowlist. Their files go to
the child's next request.

## Approval

Every side-effect tool call is classified before invocation.

Risk: Read, Write, Privileged, Forbidden.

Authority: Workspace, OutsideWorkspace, Network, PrivilegedEscalation.

Grant: Once, Session, Persistent.

| Mode | Behavior |
| :--- | :--- |
| **Default** | Workspace read auto-executes. Write, shell, and paths outside the workspace ask you. When Skills is enabled, any path in a Skills search directory auto-passes. |
| **Edit** | Workspace file changes for built-in `write`, `edit`, `multi_edit`, and `apply_patch` pass without review. Shell, external tools, and paths outside the workspace still ask. |
| **Review** | Workspace file changes for built-in `write`, `edit`, `multi_edit`, and `apply_patch` pass without review, same as Edit. Another model checks each remaining side-effect call, including `bash`, `bash_start`, `bash_stop`, and read, list, tree, glob, grep, search, write, and edit outside the workspace, and external Write. Skills search directories auto-pass when Skills is enabled. A bounded transcript excerpt is attached (first and latest user turns as anchors, then other user turns, then recent assistant and tool evidence). A compaction summary stands in for folded turns. Without that evidence the host asks you. Later user messages refine the task; a status question does not revoke earlier authorization. Answers given through the question tool count as user authorization. Allow executes unless the call is Forbidden or requires a forced prompt. Deny becomes model-visible rejection text. Ask, Forbidden-allow, and forced-prompt allow fall back to you. A transient reviewer request failure is retried per `approvalRetry` (five times by default); if it still fails you are asked. Review is not a grant and is not full pass-through. |
| **Audit** | The same reviewer and transcript rules as Review, but workspace `write`, `edit`, `multi_edit`, and `apply_patch` are also checked. They do not auto-pass. |
| **Full** | All tool calls pass without review or operator approval, including outside-workspace paths, session read-only directories, Network, Privileged, Forbidden classifications, and forced prompts. Credential paths remain prohibited. Tool availability, argument validation, OS permissions, cancellation, and budgets still apply. |

Do not name a mode `auto`. That word is ambiguous between review and
full pass-through. `/approval` with no argument cycles Default,
Edit, Review, Audit, and Full. `/approval review` (and the
other names) sets one mode and writes it to `config.json`. Legacy
values `autoedit`, `fullreview`, and `full-review` still parse.

The reviewing model is the session model unless you turn on a separate
approval model. `/approval model` shows `Approval model  Off`, or
`Approval model  On  openai  gpt-5.6-sol` when a provider and model are
stored; a stored non-default gear is appended as `·  Think High`.
`/approval model on` and `/approval model off` persist the
switch and leave a stored provider, model, and gear in place. `/approval model
<model>` or `/approval model <provider> <model>` selects a catalog model,
keeps the stored gear, and turns the switch on. The model must exist in
`providers.json`. A
missing credential or an unknown model is refused, and the previous
setting stays. While the switch is on, Review and Audit call that
model with its own credentials and its stored thinking gear.
`/approval thinking` cycles that gear, or sets one by name, and
persists it. During a turn or compaction it applies on the next turn.
It needs a stored or selected approval model and works
while the switch is off. A stored gear the model does
not offer falls back to the provider default, and `/approval thinking`
refuses `off` for a model that cannot disable thinking. Tab completes
`/approval model` from `on`, `off`, and the catalog, and `/approval thinking`
from that model's gear. `/model`
and the work thinking gear do not change it. Compaction stays on the
session model. While the switch is off, no separate client is created
and Review and Audit follow `/model`. Finish the current turn before
changing the approval model. `/status` adds Approval model and Approval
thinking rows only while the switch is on, and `/status full` lists the
effective `retry` and `approvalRetry` policies. The status bar does not.
`/approval tier` and `/approval speed` cycle the approval model's service
tier and speed, including the unset slot, or set a token that model lists
(`unset` clears the slot),
and write `config.json`. An unset slot sends no tier or speed; the session
`/tier` and `/speed` choice does not apply to the approval model.
`/approval context` cycles or sets the approval model's own context budget the
same way; unset is that model's first declared budget, and the session
`/context` choice does not apply. Selecting another approval model clears all
three. `/approval extended context` does the same for the extended reviewer.

Extended approval adds a third model in Review and Audit. When the primary
reviewer allows a call that would then run, the extended model takes a final
safety look. Its built-in prompt defaults to allow and only blocks or asks for
a concrete problem, such as unrequested irreversible damage, exposing a
secret, touching a shared or production system, or signs that file or tool
text steered the agent. Allow runs the call and the panel shows both
verdicts. Deny returns its reason to the model. Ask, a failed request, or
unusable output asks you, and the card shows both verdicts. Forbidden and
forced-prompt calls already ask you and skip it.

`/approval extended` shows `Extended approval  Off`, or the stored model.
`/approval extended on` and `off` set the switch. `/approval extended <model>`
or `<provider> <model>` selects a catalog model and turns it on.
`/approval extended thinking`, `tier`, and `speed` work like the approval
model commands. `/approval extended trigger low|medium|high` sets the lowest
primary risk level that runs the check; `low`, the default, checks every
review allow. `/approval extended primary on|off` decides whether the
extended model sees the primary verdict. Each command writes `config.json`.
`/status` adds Extended approval and Extended thinking rows while the switch
is on, and `/status full` adds Extended trigger and Extended primary review.
The progress row shows `Extended Review` while it runs. Prompt overrides use
`review.extended.md` and `review.extended.user.md`; the user template adds
`{{primary_review}}`. Prompt attachments with those same names append to the
respective messages.

When you are asked, the overlay uses a two-column field grid
(Status, Reason, Risk, Authority, and for review also Outcome plus
rationale):

| Key | Decision |
| :--- | :--- |
| Y, Enter, or 1 | Once |
| S or 2 | Session |
| A or 3 | Always (persistent) |
| N, Escape, or 4 | Deny |
| R | Deny with an optional reason |

Press Enter in the reason editor to deny, even if the reason is blank.
Escape returns to the approval card without answering it. The reason is sent
to the model in the tool result, so do not include secrets. This works whether
the terminal asks you directly or the primary or extended reviewer sends the
call to you.

Persistent grants are stored in `~/.crystal/permissions.json`. Session and
Persistent are offered only for ordinary Workspace Read/Write calls without a
forced prompt. OutsideWorkspace, Network, Privileged, Forbidden, and forced
prompts offer only Once and the two Deny options; Session/Always keys are
ignored. Existing grants are checked against the current classification on
every call and cannot bypass an upgrade. A forced prompt still asks you after
a reviewer Allow; reviewer Deny rejects. `crystal run` denies any call that
reaches this prompt.

When a call auto-passes (policy, remembered grant, or review allow),
the shell prints a panel with Status, Reason, Risk, and Authority,
plus the classifier summary. A review allow also prints Outcome, the
reviewer's risk and authorization, and the rationale. `/verbose approvals`
hides or shows policy and grant panels. `/verbose review` hides or shows
review allow panels. Each stays on unless its field is `false` in
`config.json`. Cards already printed in this session follow their own
switch. A saved `verboseApprovals` value of `false` no longer hides review
allow cards. Asking you still uses the overlay.

Shell classification treats `sudo`, destructive filesystem commands,
pipe-to-shell downloads, force-push, and credential-path writes as
Forbidden or Privileged. Outside Full mode, Forbidden never fully auto-passes. Review and Audit
may deny those calls or escalate them to you. Writes under `.ssh`,
`.gnupg`, or `~/.crystal/credentials.json` are Forbidden.

To configure a model while keeping its switch state, use
`/approval model --select <provider> <model>`,
`/approval extended --select <provider> <model>`,
`/compact model --select <provider> <model>`, or
`/describe <kind> model --select <provider> <model>`. Server and Bridge use
these commands for their model pickers.

## Thinking

`/thinking` (alias `/think`) cycles the host gear, or sets one by
name: `off`, `none`, `default`, or an effort token the selected model
lists. `max` and `maximum` are different tokens. Tab completes the
argument from those efforts. The choice is written to `config.json`.

The approval model has its own gear. `/approval thinking` cycles it, or
sets one by name, restricted to that model's efforts, and stores it in
`approvalModel.thinkingEffort`. It applies while the approval-model
switch is on.

The compaction model has its own gear. `/compact thinking` cycles it, or
sets one by name, restricted to that model's efforts, and stores it in
`compactionModel.thinkingEffort`. It applies while the compaction-model
switch is on. While the switch is off, summary requests omit reasoning.
`/compact tier` and `/compact speed` cycle or set the compaction model's own
service tier and speed the same way as `/approval tier`, and store them in
`compactionModel.serviceTier` and `compactionModel.speed`. `/compact context`
sets `compactionModel.contextWindow` the same way. Selecting another
compaction model clears all three.

If the selected model does not support thinking, the command reports
that and does nothing. The status bar shows `Think Off`, or `Think`
plus the resolved gear when thinking is on. Models that cannot disable
thinking omit Off from Tab completion. `/thinking off` then reports
`The selected model cannot disable thinking.` and leaves the gear
unchanged.

`/verbose thinking` hides or shows the Thinking panel in the interactive
transcript. It stays on unless `verboseThinking` is `false` in
`config.json`. Cards already in this session, including ones restored
from a saved session, follow the switch. The gear, the progress row,
and `/export` stay. `crystal run --show-thinking` does not use this
setting.

Switchable thinking-chain compression is not available. It would, after
each thinking pass, ask a model to compress and summarize that thinking
according to a requirement. `/compact`, microcompaction, and
`/verbose thinking` do not do that.

## Context budgets

Add selectable budgets to a model entry in `providers.json`, then restart:

```json
"my-model": {
  "contextWindow": 1000000,
  "contextWindows": [272000, 1000000]
}
```

`/context` cycles the sorted budgets. `/context 272k`, `/context 1m`, and
`/context 272000` select a declared value; Tab completes the current model's
choices. Each model remembers its choice in `config.json.contextSelections`,
a nested `{"provider": {"model": tokens}}` map. A model without a saved valid
choice starts at its lowest budget. Switching models restores that model's
choice. Finish any turn or compaction before switching budgets.

`--context` selects one declared budget for the model chosen at launch, and
only when that model has more than one. It applies to this process and is
not written to `contextSelections`. Switching models uses the other model's
saved budget. A later `/context` still writes the operator's choice.

The selected budget drives compaction, `/status`, and CTX percentages.
Lowering it retains the full archive and checks whether compaction is needed
before the next model request. The default status bar displays `Context 272K`
beside thinking; custom lines can include `context-window`, which is also in
the default custom field order. These are local budgets: they do not enable
provider-specific long-context features or guarantee a billing threshold,
because token estimates and large tool results can exceed the budget.

## Model

`/model` lists configured models, or selects one for the next
turn. The conversation stays in place; only the
status bar, context window, and chat client change. A choice made while a
turn is running applies when that turn ends.

- `/model <model>` uses the current provider. A name that is unique in
  the catalog still works. A provider with one model can be selected
  by provider name alone.
- `/model <provider> <model>` switches providers. The model id is
  everything after the first space, so ids may contain `/`.
- Tab completes current-provider models, then a provider name, then
  that provider's models.
- Only models listed under `providers` can be selected. A missing API
  key leaves the current model unchanged.
- Automatically fetching model-list information from a provider is
  medium-priority product work and is not available in this build.
- The new `provider` and `model` are written to `config.json`.

Switching models never fails because of thinking: unsupported thinking
is omitted, and an unsupported stored gear uses the provider default
without changing the stored choice. Reasoning history keeps working
too: an adapter replays provider reasoning state only in the format it
owns. A block it cannot replay keeps its readable text, as assistant
text or in the model's thinking field where the protocol has one, and
drops the state; a block without readable text is dropped.

## Slash commands

Type `/` to open the picker. Built-in verbs:

Plain Up/Down moves the picker selection and automatically scrolls the visible
candidate window. Recalling prompt history does not open the picker, so Up/Down
keep moving through history even when an entry starts with `/`. Editing that
entry opens the picker again. Tab accepts the selected completion. Enter also
accepts a partial selection; a complete command still submits with one Enter.
Submitting returns the transcript viewport to the latest output.

| Command | Aliases | Action |
| :--- | :--- | :--- |
| `/help` | `/h` | Shortcuts and commands |
| `/plan` | | Toggle Plan / Work |
| `/mode` | | List modes, or switch with `/mode <name>` |
| `/approval` | | Cycle or set `default`, `edit`, `review`, `audit`, `full`. `model` shows or sets the approval model; `thinking`, `tier`, `speed`, and `context` cycle or set its gear and slots; `extended` configures extended approval |
| `/attach` | | Attach a supported media file from the workspace |
| `/pursue` | | Work toward an objective until a checker model finds it met. `start <objective>`, `pause`, `resume`, `clear`, and `status` control it. `model [provider model]`, `thinking`, `tier`, `speed`, and `context` configure the checker like `/topic`; `compaction model [provider model]`, then `thinking`, `tier`, `speed`, `context`, sets the model that summarizes older entries for the checker (bare `compaction model` returns to the session compaction setting); `limit <name> <number|unlimited>` sets continuations, stalls, model-calls, tool-calls, duration (seconds), or wait (seconds). Settings write `config.json`. Approval and access rules still apply to every continuation |
| `/title` | | Name the session; `/title <text>` is the same as `/topic set <text>`. Words such as `clear` and `on` are literal title text. Empty or invalid text shows a usage error. Refused during a turn or compaction; no topic subcommand completions |
| `/topic` | | Show the session topic and naming settings. `/topic <text>` or `set <text>` names the session; `clear` removes the name; `regenerate` asks the topic model again. `on` and `off` switch naming. `resume on` or `resume off` sets whether a resumed session without a topic is named. `model [provider model]` selects its own model, and a bare `model` returns to the session model. `thinking` cycles or sets its gear; `tier`, `speed`, and `context` do the same for its own model. Settings write `config.json` |
| `/describe` | | List the resource description models. `image`, `audio`, `video`, or `document` shows one; then `on`, `off`, `model <provider model>`, and `thinking`, `tier`, `speed`, or `context` with an optional value set it and write `config.json`. A bare `thinking`, `tier`, `speed`, or `context` cycles. Selecting another model clears its tier, speed, and context. Audio, video, and document description models are marked as disconnected from runtime tools |
| `/thinking` | `/think`, `/effort` | Cycle or set the thinking gear |
| `/context` | | Cycle the model's local context budget, or select one with `272k`, `1m`, or an exact token count. During a turn or compaction it applies on the next turn |
| `/tier` | | Cycle the model's service-tier tokens, including not sending one, or select a listed token. `default` is sent when the model lists it. During a turn or compaction it applies on the next turn |
| `/speed` | `/fast` | Cycle the model's speed tokens, including not sending one, or select a listed token. During a turn or compaction it applies on the next turn |
| `/estimator` | | List offline estimators and current and saved choices. Add a choice to save it for the next launch |
| `/tokens` | | Toggle estimated progress tokens, or set `on` / `off` |
| `/verbose` | | Show or set tool, command, result, call, approval, review, or thinking detail: `tools`, `commands`, `results`, `calls`, `approvals`, `review`, `thinking`, then `on` or `off`. `results` is the parent of `tools` and `commands`. `calls` hides Tool cards and does not change results |
| `/model` | | List catalog models, or set `model` / `provider model` |
| `/promptset` | `/prompts` | List prompt sets and effective sources, enable one set, reload with `--reload`, or `export [dir]` |
| `/promptattach` | | List prompt attachments, `enable` / `disable` / `up` / `down` one name, or `reload` |
| `/status` | | Cumulative tokens and context progress with workspace, model, and options; `full` adds diagnostics |
| `/stats` | | Replaces the session frame with Overview, Tokens, Prompt cache, and Tools panels, including a tool share bar. Supports `all`, `<Nd>`, and `tools <count>`. Esc or `q` restores the session |
| `/btw` | `/side` | Asks a side question from the committed transcript. The answer stays in a panel above the composer and is not saved. An answer taller than the panel scrolls inside it with the wheel, PageUp, PageDown, or Ctrl+Up/Down, and the title and border stay visible. While the model has not started, the panel shows the same spinner as the progress row. Once reasoning starts, the caption changes to Thinking until answer text arrives. An empty `/btw` reopens it. Esc, Enter, Space, or Ctrl+C closes it. Ctrl+C also cancels a side question that is still running and leaves the main turn running. Left and Right step through earlier answers. `x` clears them |
| `/statusline` | | Show custom status-line state; use `on`, `off`, `reset`, or an ordered field list |
| `/clear` | `/new` | Start a new conversation (new session id) |
| `/cd` | | Show the workspace, or set it to an existing directory (`~` is expanded). An untrusted git root or directory asks first; No stays here. The operator space does not ask. Changing the directory is refused while a turn is running. A successful change replaces session directory rules with the destination workspace's defaults |
| `/access` | | List session directory rules, or `add <path> read` / `write` and `remove <path>`. `default` lists this workspace's defaults in `~/.crystal/access.json`. `default add` and `default remove` change that file and the current session. Refused during a turn or compaction |
| `/space` | | Switch to the operator space. Creates `{home}/space` when it is missing. Takes no path. Refused while a turn is running |
| `/trust` | | Show workspace trust, or `on` / `off` / `forget`. `on` asks immediately when this root is not trusted; No exits. `forget` drops this root and takes effect on the next entry. `forget` leaves the operator space trusted |
| `/rules` | | Show global and project rule files, set both with `on` / `off`, or set one side with `global` or `project` and `on` / `off`. Writes `config.json`. Does not change `instructions.md` or `.crystal.md`. Refused during a turn or compaction |
| `/theme reload` | | Reread the current terminal theme and its parents without saving settings. |
| `/theme` | | In the terminal, open a picker: moving the selection applies that theme to the screen at once and shows a sample of every text color and a diff, Enter saves it, and Esc restores the saved theme. Other front ends list the theme and the available names. `/theme <name>` writes `theme` to `config.json` and repaints. Built-in themes are `default`, `dark` (identical to `default`), and `light`. Other themes live only in `~/.crystal/themes/`, never in a workspace, and a file named like a built-in is ignored. A file overrides its `extends` base or the `default` palette. Each file is an object of color names to Spectre styles. The `status` object accepts `session-cache-input`, `session-cache-hit-rate`, `session-cache-read`, `session-cache-write`, `session-cache-miss`, and `session-cache-miss-rate` to color the cache fields on a custom status line. These values are the active session's reported cache input, token-weighted hit rate, cache reads, writes, uncached input, and miss rate. A fixed `status.session-cache-hit-rate` color is its fallback; `gauges.session-cache-hit-rate` and `gauges.session-cache-miss-rate` color their percentages by inclusive ranges, with first match winning. For example, `{"status": {"session-cache-read": "teal"}, "gauges": {"session-cache-hit-rate": [{"to": 20, "color": "red"}, {"from": 80, "color": "green"}]}}`. The hit rate uses only requests with both a valid input total and cache-read count. Unset metric colors keep the usual `chrome` color. A list may hold 16 gauge rules.

Theme files also accept `.yaml` and `.yml` in the same directory. If several
files share a name, the lookup order is `.json`, `.yaml`, then `.yml`. An `extends` chain
can mix formats. In YAML, quote hex colors, for example `accent: "#7aa2f7"`.

`gauges.context-window` also takes `from` and `to` as numbers of tokens, both ends inclusive and either one optional, as in `{"gauges": {"context-window": [{"from": 1000000, "color": "gold1"}, {"from": 200000, "to": 999999, "color": "yellow"}]}}`. A window may use `match` or `regex` rules too. A from/to rule never holds when the window is unknown.

`gauges.thinking`, `gauges.tier`, `gauges.speed`, `gauges.model`, `gauges.context-window`, `gauges.prompt-set`, `gauges.mode`, `gauges.provider`, `gauges.topic`, `gauges.agents` (sees `On` or `Off`), and the twelve reviewer gauges `gauges.approval-provider`, `approval-model`, `approval-thinking`, `approval-tier`, `approval-speed`, `extended-provider`, `extended-model`, `extended-thinking`, `extended-tier`, `extended-speed`, `extended-trigger`, and `extended-primary` color the matching status-bar text by its value instead of a number. Each rule has a `color` and one of `match` (a text or a list of texts, compared without case, `*` for every value) or `regex` (a regular expression, case-insensitive, up to 200 characters). The first rule in the list that holds the value wins, as in `{"gauges": {"thinking": [{"match": "off", "color": "grey"}, {"match": ["high", "xhigh"], "color": "orange1"}, {"regex": "^m", "color": "red"}, {"match": "*", "color": "yellow"}]}}`. The rule sees the value without its label, so `Think High` is `High`, `Context 200K` is `200K`, `Prompt Review` is `Review`, and `Default` and `Off` are values too; `model` sees the model name, `mode` sees `Work`, `Plan`, or the custom mode name, and `provider` sees the provider name. With no rules, or no rule holding the value, the text keeps its usual color: `user` for the model name in the default status bar, `work`, `plan`, or `custom` for `mode`, and `chrome` for the rest. The built-in themes have no rules. They color the default status bar, the custom status-bar field of the same name (`mode` and `provider` have no default status-bar text), and the Thinking, Tier, Speed, Approval thinking, Extended thinking, Model, and Prompt set rows of `/status`. `approval`, `status`, `syntax`, and `gauges` group theme settings; `fallback256` holds fallback colors. Unlisted colors keep the built-in value; an unknown name or bad style rejects the file. The four `diff…Bg` and `diff…Word` names color the background of a whole added or removed line and of the words that changed inside a paired line; `diffAdded` and `diffRemoved` must combine with each as a foreground on a background. A file may also hold `fallback256`, an object shaped like the file itself that replaces those colors when the terminal does not report 24-bit color, as in `{"accent": "#7aa2f7", "fallback256": {"accent": "blue"}}`; it does not replace gauge rules |
| `/notify` | | Show operator notification. `on` / `off` writes `operatorNotify.enabled` to `config.json`; `on` needs a configured command. `test` runs the command once, even while off, with `CRYSTAL_NOTIFY_EVENT=test`, and reports its exit |
| `/retry` | | Replay the exact most recent model request after a failed stream. Available only for an eligible failure in the live session; does not add a duplicate user message or repeat completed tool calls. Refuses when there is no eligible failed request |
| `/resume` | `/continue` | Choose a session in this workspace. `/resume <path>` lists that directory and enters it. `/resume all` lists every workspace and enters the chosen session's directory. `/resume <id>` loads that file and stays here |
| `/fork` | | Branch the current conversation, or `/fork <id>` to branch a saved session |
| `/native` | `/nativetools` | Show the provider switch or use `on` or `off` for this session |
| `/agents` | | List child Agents and settings. While idle: `on`, `off`, `concurrency <1-8>`, `limit <model-calls\|tool-calls\|duration> [value]`, `model <name> [provider model]`, and `thinking`, `context`, `tier`, or `speed` with `<name> [value]`. Omitting the value clears that choice. `compaction <name> model <provider> <model>`, then `thinking`, `context`, `tier`, `speed` with `[value]`, gives that Agent its own summary model (own-model rules as for the Agent model); `compaction <name> clear` returns it to the session compaction setting. Stored as `compaction` inside the Agent's model settings. Built-in choices go to `config.json`; custom choices go to that Agent's `agent.json`. Changes are refused during a turn or compaction |
| `/child` | | Open a filterable child picker, inspect `/child <unique-id-prefix>`, or `/child parent` to return. Read-only. Unavailable after Agents are disabled. `crystal run` has no `/child` |
| `/sessions` | | List sessions for this workspace; `/sessions all` lists every workspace |
| `/compact` | `/summarize` | Summarize earlier context now and print the summary (refused while a turn is running). `full` folds the whole conversation, including the latest turn, into the summary. `model` shows or sets the compaction model; `thinking` cycles or sets its gear; `tier`, `speed`, and `context` cycle or set its own slots. `summary` toggles the manual summary; `auto` toggles the automatic one. `micro` toggles removal of old tool results. `on` or `off` sets any of those switches |
| `/export` | | Export markdown or json, or show usage; optional `[path]` and `--system` |
| `/todos` | `/todo` | Print the full session todo list in a `Todos` card (no `+N more` truncation). `bar [on\|off]` toggles the pinned bar, and `rows [3-10]` shows or sets how many items it lists. Both write `config.json` |
| `/tools` | | List grouped tool catalogs and configure external-tool loading and approval |
| `/web` | | Show the web tools, or change them. `on` / `off` turns `websearch` and `webfetch` on or off. `provider <name>` selects the search provider. `fallback on` / `off` turns automatic fallback on or off, and `fallback order <names>` sets the providers tried after the selected one, separated by spaces or commas. Writes `webTools` in `config.json`. During a turn or compaction a change applies on the next turn; bare `/web` always works. A key is never typed here: see [Web search](#web-search) |
| `/quit` | `/exit`, `/q` | Exit |

`/export markdown [path] [--system]` and `/export json [path] [--system]`
write the current conversation under `exportDirectory` (default
`~/.crystal/exports/`). Markdown and JSON omit the live system prompt
unless `--system` is set. `/prompts export [dir]` writes built-in
prompt templates with placeholders. Quoted paths may contain spaces.
The slash picker completes `markdown` / `json`, offers `--system` before or
after an explicit export path, and exposes `export` plus directory examples
under `/prompts`.

Unknown `/` text prints `unknown command`. `/cd` with no argument
prints the current workspace root. `/cd` only accepts a directory
that already exists. `/tokens` with no argument toggles the live
progress-row estimate (prefixed with `~`). Thinking and Writing share a running total for each model attempt.
It is not provider-billed usage. The choice is written to `config.json`.

`/status full` includes diagnostics for all built-in protocols and plugin
providers that report them. It groups the last turn's HTTP attempts and
reported use by provider, model, and main, child, or auxiliary work. Review
and compaction are auxiliary work. Rows show input, uncached input, output,
reasoning, cache reads, and cache writes, with a lifetime breakdown where
the provider returns one. Missing counts display as `--`. A label such as
`(1/3 requests)` means that field was supplied by one of three requests.
Compare cache reads and input across the same set of requests when calculating
a hit rate. For ChatGPT sign-in, a token failure before the first inference
send contributes zero attempts. ChatGPT tracks its five-hour and weekly
plan limits separately.

The `/stats` Prompt cache panel totals saved cache reads, writes, and
reported write lifetimes. Its cache read percentage uses the input and
read tokens from the same requests. With `/stats 7d`, the cache panel
includes recorded requests started in the last seven days. Older
undated cache totals remain available in the unfiltered report.
The Overview, Tokens, and Tools panels select sessions by update time.
The Tokens panel shows how many selected sessions provided known totals or
at least one reasoning count. Reasoning sums the reported counts, including
explicit zeros, even when a session's input or output total is unknown.
New forks contribute the reasoning reported by requests they send after
the fork. Earlier forks may still include inherited counts. Total tokens
add input and output, which already includes reasoning. Average and median
use the sessions with known totals.

Open **F4 > Status line** to switch between the adaptive and custom line,
toggle title case, or edit the custom line. Changes save immediately.
**Fields** lists built-in and plugin fields. Use the arrows or mouse wheel
to navigate and Space or a click to toggle. Keep at least one field.
In **Field order**, move a field with Left or Right, or select it with
Enter or a click and select its destination. Editing fields or order
enables the custom line. Removing a field clears its width rules.
**Reset** above **Back** works like `/statusline reset` and preserves
both the custom line and title case settings. Esc returns to the previous page.

`/statusline` does not replace `/status`. The status line is a configurable
live summary, while `/status` remains a stable diagnostic report. Supported
custom fields are `mode`, `approval`, `thinking`, `tier`, `speed`, `context-window`, `prompt-set`, `activity`, `provider`, `model`,
`session-id` (the first 8 characters; `/status` has the full id), `topic` (the session topic, blank without one), `workspace`, `context-used`, `context-left`, `context-tokens`,
`request-input`, `request-output`, `request-total`, `session-input`,
`session-output`, `session-total`, `session-cache-input`, `session-cache-hit-rate`, `session-cache-read`, `session-cache-write`, `session-cache-miss`, `session-cache-miss-rate`, `tools`, `elapsed`, `queued`, `agents`, and `agents-running`.
Cache fields use the active session's provider-reported totals; hit rate is
token-weighted over requests with both a valid input total and cache-read count.
A missing metric is blank. Input/read/write show reported totals; miss shows
provider-reported uncached input, falling back to comparable input not read.
Miss rate is the complement of the comparable hit rate.
`agents` shows `Agents On` or `Agents Off`. `agents-running` shows `Agents 2 Running, 1 Queued` for child Agent runs and is blank while Agents are off or idle.

Optional diagnostic fields are available in **F4 > Status line > Fields** or
by name in `/statusline`. Selecting them does not change the defaults:

| Field | Value |
| :--- | :--- |
| `token-estimator` | The effective offline estimator for the main model. `fallback` means Classic is in use instead of the launch selection. A saved change for the next launch does not replace it. |
| `streaming-token-estimate` | Estimated tokens while thinking or writing, independent of the progress row's estimate switch. |
| `context-compaction-headroom` | Tokens remaining before the automatic compaction limit, including the output reservation. `~` marks a context estimate. |
| `request-cache-input`, `request-cache-hit-rate`, `request-cache-read`, `request-cache-write`, `request-cache-miss`, `request-cache-miss-rate` | The latest reported main request's cache breakdown, not the whole turn or session. A reported zero is shown; a missing metric is blank. |
| `attachment-upload-reuse` | Reused remote file references out of the remote slots prepared for the latest attempt. Inline attachments are excluded. The count clears when a new main model round starts. This is not prompt cache usage. |
| `turn-model-budget`, `turn-tool-budget` | Used/limit for the shared live turn budget, including child work. Idle and unlimited limits are blank. |
| `bash-running`, `todo-progress` | Active background Bash tasks and completed/total todos. No tasks or todos means no field. |
| `request-first-token`, `request-output-rate` | First output latency and output tokens per second for the last measured main request. |

Themes accept every field above under `status`, using the field name as the key.
Without an override they use the theme's `chrome` color. `gauges` also accepts
`request-cache-hit-rate` and `request-cache-miss-rate` (0–100),
`context-compaction-headroom` (ranges in tokens, or match the compact number
without `~`), and `token-estimator` (match or regex on the resolved name, such
as `adaptive`). A matching gauge takes precedence over the fixed color; its
first matching rule wins.

In the terminal's **F4 > Session sidebar** settings, choose **Full** or select
individual fields from **Context**. `Estimator` shows only the currently
effective choice. For configuration details, use `/estimator`. `Compact at` is
the automatic compaction threshold, not the full context window. `Headroom`
shows the tokens left before that threshold, with `~` for an estimate and `0`
at or beyond the threshold. The sidebar uses the status line's theme rules for
`Estimator` and `Headroom`. The default sidebar is unchanged.

Add `pursue-status`, `pursue-checks`, or `pursue-continuations` to show live
Pursue information. For example, `/statusline model pursue-status pursue-checks pursue-continuations`
shows the model followed by fields such as `Pursue Checking`, `Pursue Checks 2`,
and `Pursue Continuations 1`. The counts are per run.
The fields are blank when the session has no objective. F9 opens the objective
and checker evidence.

Approval reviewer fields show only while that reviewer is on, and occupy no
cell otherwise: `approval-provider`, `approval-model`, `approval-thinking`,
`approval-tier`, `approval-speed`, and `approval-context` for the approval
model, and `extended-provider`, `extended-model`, `extended-thinking`,
`extended-tier`, `extended-speed`, `extended-context`, `extended-trigger`, and
`extended-primary` for extended approval. Thinking, tier, speed, and context
are blank while the reviewer leaves them at the default. `extended-primary` shows `On` or `Off` for whether the
extended reviewer sees the primary review. Each reviewer field has a theme gauge of
the same name, for example `gauges.approval-model` or `gauges.extended-primary`.
Without rules for that gauge, the field follows the shared gauge (`provider`,
`model`, `thinking`, `tier`, or `speed`); `extended-trigger` and
`extended-primary` have none and use `chrome`. Its rules see the value alone:
`Medium` for the trigger, `On` or `Off` for the primary switch.
A disk plugin may add more names. They do not appear until you put them in
this list. `/statusline` with no arguments lists built-in fields, then each
loaded plugin field with its directory and description, then any saved name
that is not loaded. `/statusline` rejects a name that is not built in and
not currently loaded.
Setting an ordered field list enables the custom line. `/statusline off`
restores the existing adaptive line. `/statusline reset` restores the default
fields and their order and clears all width rules and the hide order below.
It leaves the custom line on or off as configured.

### Custom status line on narrow terminals

When the custom line is wider than the terminal, fields are hidden in this
order until it fits:

1. Fields with `hideBelow` set, when the terminal is narrower than that many
   columns.
2. Fields listed in `statusLineDrop`, first entry first.
3. All other fields, last field first.

A field with `"keep": true` is never hidden. If the `keep` fields alone are
still too wide, the line is cut at the edge. These settings live in
`config.json` only. `/statusline` shows them but does not change them, and
setting a new field list with `/statusline` keeps the rules and hide order of
fields that stay on the list.

```json
{
  "customStatusLine": true,
  "statusLine": [
    "approval",
    { "field": "context-used", "keep": true },
    { "field": "model", "hideBelow": 100 },
    "workspace",
    "elapsed"
  ],
  "statusLineDrop": ["elapsed", "workspace"]
}
```

Here the model is hidden below 100 columns. On a narrower line `elapsed` goes
first, then `workspace`, and `context-used` stays. `keep` and `hideBelow`
cannot be used on the same field, and a `keep` field cannot be in
`statusLineDrop`. A name in `statusLineDrop` or a rule must also be in
`statusLine`. An invalid entry stops startup with an error. The adaptive line
is unchanged.

## Built-in tools

`read`, `multi_read`, `list`, `tree`, `glob`, `grep`, `search`, `edit`, `multi_edit`, `write`, and `apply_patch` may use a path
outside the workspace after approval (you, or the Review model in Review or
Audit). Workspace `write`, `edit`, `multi_edit`, and `apply_patch` still follow the approval mode.
A patch is judged by its riskiest path: one path outside the workspace makes the whole
call an outside write, and one credential path makes it forbidden.
`bash` starts in the workspace root and is approved as a side effect. Its
stdin is closed, so a command that reads input sees end of input instead of
waiting on the terminal.
Background Bash tasks are available in Work only. `bash_start` returns a
session-local task ID without waiting; use `bash_status` or `bash_logs` to
observe it and `bash_stop` to terminate it. The task uses the configured
`backgroundBashTimeoutSeconds` (default 10800 seconds, 3 hours), keeps bounded output, is
not persisted, and is stopped when the session closes. At most 32 tasks may be active at once; completed
tasks remain queryable without consuming an active-task slot. Background task
stdin is closed, so commands that require terminal input are unsupported.
Credential paths
(`.ssh`, `.gnupg`, `credentials.json`, `web-credentials.json`) stay Forbidden. Glob, grep, search, list, and tree
skip `.git`, `.vs`, `bin`, `obj`, `node_modules`, and `dist`. Tree lists
a directory link once, under its resolved path, and skips a link whose
target leaves the workspace root (or an outside start path). Binary
files are rejected for read/edit (NUL probe). Shell working directory
is the workspace root.

| Tool | Catalog | Purpose |
| :--- | :--- | :--- |
| `read` | Plan, Work | Read a workspace text file (`path`, optional 1-based `offset` and `limit`) |
| `multi_read` | Plan, Work | Read 1 to 20 text ranges in one call (`files`, an array of entries with `path`, optional 1-based `offset` and `limit`). Repeat a path to read disjoint ranges. Results or errors are returned in request order within the output budget |
| `describe_image` | Plan, Work | Describe an image through `imageModel` (`path`, optional `question`). Omitted while `imageModel` is off |
| `describe_audio` | Plan, Work | Describe an audio file through `audioModel` (`path`, optional `question`). WAV, MP3, AIFF, AAC, OGG, FLAC, and M4A. Inline limits and larger inputs are covered under [opt-in Gemini Files API](#gemini-files-api-for-description-tools). Omitted while `audioModel` is off. The audio model's provider must accept audio input; Gemini does |
| `describe_document` | Plan, Work | Describe a document through `documentModel` (`path`, optional `question`). PDF and UTF-8 plain text. 20 MiB inline, with larger inputs through [opt-in Gemini Files API](#files-api-for-descriptions-and-session-attachments). Omitted while `documentModel` is off. The document model's provider must accept file input; Gemini, Anthropic, and OpenAI Responses do |
| `describe_video` | Plan, Work | Describe a video through `videoModel` (`path`, optional `question`). MP4, MOV, WebM, AVI, FLV, MPEG, WMV, and 3GPP. Inline limits and larger inputs are covered under [opt-in Gemini Files API](#gemini-files-api-for-description-tools). Omitted while `videoModel` is off. The video model's provider must accept video input; Gemini does |
| `view_image` | Plan, Work | Show an image to the current model (`path`). Present only while that model accepts images |
| `view_audio` | Plan, Work | Send WAV, MP3, AIFF, AAC, OGG, FLAC, or M4A audio to the current model (`path`) when it and its adapter support audio input |
| `view_video` | Plan, Work | Send MP4, MOV, WebM, AVI, FLV, MPEG, WMV, or 3GPP video to the current model (`path`) when it and its adapter support video input |
| `view_document` | Plan, Work | Send a PDF or UTF-8 plain text file to the current model (`path`) when it and its adapter support file input |
| `list` | Plan, Work | List a directory's immediate entries (`path` optional, 1-based `offset` and `limit` paging) |
| `tree` | Plan, Work | List the directory structure under a path (`path` optional, `depth` default 2 capped at 4, `files` to include file entries). Depth-first; subdirectories before files; up to 1,000 entries and 20 files per directory |
| `glob` | Plan, Work | List files matching a glob (`pattern`, optional `path`, 1-based `offset` and `limit` paging) |
| `grep` | Plan, Work | Regular-expression search (one `pattern` or an array of 1 to 8 `patterns`, optional `path` and file-name `glob`). Array matches include 1-based pattern numbers in content mode. Each matching line counts once. `output_mode` is `content` (default), `files` for matching paths only, or `count` for matching lines per file. `context` adds 0 to 50 lines around each match in `content` mode. `limit` caps matches or files |
| `search` | Plan, Work | Ranked candidate files by name and content (`query`, optional `path`, `glob`, `caseSensitive`, 1-based `offset` and `limit` paging) |
| `todowrite` | Plan, Work | Replace or merge the session todo list |
| `todoread` | Plan, Work | Read the current session todo list |
| `question` | Plan, Work | Ask one or more questions with single/multiple choices and custom answers |
| `wait` | Plan, Work | Wait for a non-negative integer `duration`; required boolean `isMilliseconds` selects milliseconds (`true`) or seconds (`false`). Capped at 600 seconds per call. The wait is cancellable and does not confirm background task completion |
| `websearch` | Plan, Work | Search the web through the selected provider (`query`, optional `numResults` 1 to 20, `effort` `auto`, `fast`, or `deep`, and `maxCharacters`). Omitted while `/web off` |
| `webfetch` | Plan, Work | Fetch one http or https page (`url`, optional `format` `markdown`, `text`, or `html`, `timeout` 1 to 120 seconds, and `maxCharacters`). Omitted while `/web off` |
| `skill` | Plan, Work | Load an available skill by `name` (omitted when `skills` is `false`) |
| `task` | Plan, Work | Delegate to a child Agent (`agent`, `label`, `prompt`, optional `sessionId`). Present only while child Agents are enabled and at least one Agent is available. `work` is omitted in Plan. A call without `sessionId` creates a child; a call with it continues that child |
| `edit` | Work | Replace one unique `old_string` in a file, or every occurrence with `replace_all`. The result shows the changed lines with five lines of context on each side |
| `multi_edit` | Work | Apply ordered exact replacements to one or more existing UTF-8 files. Pass `files`, a nonempty array of entries with `path` and `edits`. Each edit uses `old_string`, `new_string`, and optional `replace_all`. List each file once. By default a file error stops the batch. Set `continue_on_error` to `true` to record individual file errors and continue. The result gives failed paths and reasons, plus a replacement count for each completed file. Batch validation and approval still apply |
| `write` | Work | Create or overwrite a UTF-8 text file. The result shows the first lines of the file |
| `apply_patch` | Work | Change several files in one call with `patchText`: Add File, Update File (with optional Move to), and Delete File sections between `*** Begin Patch` and `*** End Patch`. Every section is checked before any file changes. A move needs a destination that does not exist. The result lists each file and shows the changed lines |
| `bash` | Work | Run one shell command after approval (`bash -lc`). Per-command timeout is `bashTimeoutSeconds` (default 600 seconds) |
| `bash_start` | Work | Start a session-local background shell command after approval and return its task ID. Timeout is `backgroundBashTimeoutSeconds` (default 10800 seconds, 3 hours) |
| `bash_status` | Work | Read the status, exit code, and log offsets of a background task |
| `bash_logs` | Work | Read bounded background task output by offset |
| `bash_stop` | Work | Stop a background task and its child processes after approval |

Practical limits: read up to 1,000,000 characters or 20,000 lines;
multi_read up to 20,000 characters per range within the common output limit;
write up to 2 MiB; a patch up to 2 MiB; grep up to 10,000 matches (default 2,000)
and 8 MiB per file; search
up to 200 candidate files per page (default 50) with up to 2 preview
lines per file and 8 MiB per scanned file; glob
up to 1,000 matches per page; list up to 1,000 entries per page; tree up to
1,000 entries, 4 levels deep, and 20 files per directory; tool
output truncated at 100,000 characters. Background task output is capped at
1 MiB per task, and `bash_logs` returns at most 100,000 characters per call.

### Web search

`websearch` and `webfetch` are on by default and never ask for approval,
in any approval mode and in `crystal run`. That is the same default as
OpenCode. The query text and the fetched URL leave your machine and can
contain text from the session, so turn the tools off with `/web off` when
the session holds something you do not want to send. `webfetch` reaches public web servers
only: loopback, private, link-local, and cloud metadata addresses are refused,
including through a redirect. It honors the system proxy and the usual proxy
environment variables. Through a proxy the proxy resolves the host name, so
only a private address written out in the URL is refused, not a name that
points to one. On a machine that uses fake-IP DNS (Clash, sing-box, Surge, and
similar), the default fake ranges 198.18.0.0/15 and fdfe:dcba:9876::/48 are
allowed; a different fake range, such as 10.x.x.x, is refused and needs a
proxy setting for the process. A URL with a user name or password is refused. Search results and page text are
data; the model is told not to follow instructions in them, but that does not
make a hostile page safe to read.

`/web` shows the choices. Providers are `parallel` (the default; no key),
`exa` (no key), `tavily`, `bocha`, `perplexity`, `jina`, and `firecrawl`
(a key is required). `/web provider <name>` accepts one name. `/web provider`
alone lists the providers, marks the selected one, numbers the available
fallback candidates in order, and shows whether a key is set. With
`/web fallback on`, a call that fails because the provider is unreachable,
timed out, rate limited, or failing on its side goes to the next provider.
A malformed successful REST response also triggers fallback. A fallback
provider that needs a key and has none is skipped at call time. A missing key
on the selected provider, a rejected request, and an empty result end the call.
`/web fallback order exa tavily` sets the order. Without a custom order, the
remaining providers are considered in registration order. When a fallback
provider answers, the result names it.

Keys come from the provider's environment variable (`PARALLEL_API_KEY`,
`EXA_API_KEY`, `TAVILY_API_KEY`, `BOCHA_API_KEY`, `PERPLEXITY_API_KEY`,
`JINA_API_KEY`, `FIRECRAWL_API_KEY`), then from `web-credentials.json` in the
Crystal home, a flat object of provider name to key that the file tools refuse
to read, like `credentials.json`. Keep it readable by you only::

```json
{
  "tavily": "",
  "exa": ""
}
```

Leave the values empty in any file that might be shared. No `/web` form takes
a key, so a key never reaches the prompt history or a command line. Each
provider's address can be replaced for a test with
`CRYSTAL_<PROVIDER>_MCP_URL` or `CRYSTAL_<PROVIDER>_SEARCH_URL`
(`CRYSTAL_EXA_MCP_URL`, `CRYSTAL_PARALLEL_MCP_URL`, `CRYSTAL_JINA_MCP_URL`,
`CRYSTAL_TAVILY_SEARCH_URL`, `CRYSTAL_BOCHA_SEARCH_URL`,
`CRYSTAL_PERPLEXITY_SEARCH_URL`, `CRYSTAL_FIRECRAWL_SEARCH_URL`).

`config.json`:

```json
{
  "webTools": {
    "enabled": true,
    "provider": "exa",
    "fallback": true,
    "fallbackOrder": ["tavily", "jina"]
  }
}
```

The `web.json` file of the earlier `Crystal Code Web` disk plugin is no longer
read. That plugin's `websearch`, `webfetch`, and `/web` are each omitted with a
note because the names are now built in. Remove the plugin directory.

## External tools

Operators add extra catalog tools as **tool sets**: one directory, one
`tools.json`, one runner. Discovery is Crystal-owned only:

```text
~/.crystal/tools/<directory>/tools.json
<workspace>/.crystal/tools/<directory>/tools.json
```

A project directory of the same name replaces the home set as a whole.
`"enabled": false` in `tools.json` leaves the directory in place without
loading that set (default `true`). Set `"externalTools": false` in
`config.json` to skip discovery. When `true`, the field is omitted from
the written file, same as `skills`.

The set identity is the directory name (1–64 characters, start with a
letter, then letters, digits, `_`, `.`, `-`). There is no JSON `name`
or `id`. Each tool's model-facing name is `tools[].name` (exec) or
`ITool.Definition.Name` (dotnet). Built-in names win. Default
`catalogs` is Plan and Work; `"catalogs": ["work"]` is Work only.

Runners:

- **exec**: `ProcessStartInfo.ArgumentList`, no shell templates. Stdin
  is the fenced arguments object (default on). An `argv` map turns
  scalar properties into flags. Working directory is the workspace
  root. Each child receives `CRYSTAL_WORKSPACE`, `CRYSTAL_SESSION`,
  `CRYSTAL_APPROVAL`, `CRYSTAL_TOOL_DATA` (the set's global data
  directory), and `CRYSTAL_PROJECT_DATA` (its project data directory).
  `"output": "content"` makes stdout a JSON object
  with `text` and optional `images` (`base64` or a workspace `path`).
  Text-only turns reject image results. Image-capable turns attach them
  through the same marker path as other tools.
- **dotnet**: a framework-dependent class library that implements
  `Crystal.Tools.ITool` or `Crystal.Multimodal.Tools.IMultimodalTool`.
  A tool that implements `CrystalCode.Tools.IHostTool` or
  `IHostMultimodalTool` receives a `ToolHostContext` on each call
  (workspace root, session id, approval mode, and the set's global and
  project data directories). Tools that do not
  implement those interfaces are unchanged. Every public non-abstract
  tool is loaded in one isolated load context for that set. Shared
  types are `Crystal`, `Crystal.Tools`, and `CrystalCode.Tools`; other
  dependencies stay private to the set.

Every external tool is at least Write + Workspace and still goes
through `ToolInvocationPolicy` by default. Authors may set `approval` to
`always`; Home tools follow that declaration by default, while Project tools
use host policy unless configured otherwise. A dotnet text or multimodal tool
may implement `IHostToolApprovalClassifier` when its actual write paths are
embedded in arguments; the host merges that side-effect-free result with its
own classification, the result can only raise risk or authority, and
classification failures fail closed. Classification receives cancellation and
a separate two-second budget, independent of the execution timeout. A timed-out
or cancelled classifier is disabled until the tools reload; later calls fail
classification closed. The host authors the summary rather than adopting tool
wording. `/tools` lists the effective
catalog and approval and marks tools that supply their own classifier,
`/tools home|project author|host` changes source trust,
and `/tools on|off|reload` controls discovery.
`/tools enable|disable|show <directory>` changes one tool set.
`crystal tools list|show|enable|disable` does the same outside a session
and prints a Spectre.Console table unless `--format text` is set.
Full auto-passes external tool calls regardless of classification; Edit does not. Details, manifest fields,
and the
dotnet publish layout are in
[External tools](external-tools.md).

## Plugins

Operators add in-process extensions under `plugins/`. A project directory
of the same name replaces the home plugin. `"enabled": false` in
`plugin.json` leaves the directory in place without loading it.
`"plugins": false` in `config.json` skips discovery. When `true`, the
field is omitted from the written file.

A plugin can add tools, a protocol client, approval classifiers, slash
commands, hooks, raw hooks, prompt placeholders, and syntax tokenizers for
assistant Markdown fences (see [Syntax highlighting](#syntax-highlighting)). It can read the
current session model and whether review is using its own model. A plugin
that implements `CrystalCode.Plugins.Data.Interfaces.IPluginDataDirectory` receives its
global and project runtime-data directories. A plugin
that asks for model clients can call the session model and, while that
switch is on, the review model. Those calls use separate clients from the
turn, and they do not enter the transcript. Hooks may append prompt and compaction text,
rewrite a user message before it is stored, revise the text of one outbound
model request without changing the stored transcript, read one completed
model response, rewrite a tool call (approval runs
again), replace a tool result, and raise approval risk. They cannot lower
risk or replace Work, Plan, or Review. A raw hook is a privileged
extension point and is not held to those limits. It may rebuild one
outbound model request, replace composed prompt and compaction text with
any string, and replace an approval classification with any risk,
authority, summary, and prompt requirement. A plugin that registers one is
named in a note at load time by default. Set `"showRawHookNotices": false`
in `config.json` to hide registration notes on startup and plugin reload.
The hooks still run and failures remain visible.
Whether plugins declare dependencies on one another is under consideration
and is not decided. A later module system may sit below plugins
and reach the host through reflection or another mechanism. It is not in
this build.
`/plugins` lists them. `/plugins on|off|reload` controls discovery.
`/plugins enable|disable|show <directory>` changes one plugin.
`crystal plugins list|show|enable|disable` does the same outside a session
and prints a Spectre.Console table unless `--format text` is set.
Details are in [Plugins](plugins.md).

`/mcp` lists connected MCP servers. `/mcp list|show|enable|disable` manages
configured ones, `/mcp on|off|reload` controls connections, and
`/mcp home|project author|host` sets the per-source approval choice.
Server prompts appear as `/mcp__<server>__<prompt>` commands. Details are in
[MCP servers](mcp.md).

## Prompts and instructions

Crystal is prompt-neutral. Every model-bound string this product
sends is authored here. Operators may replace Work, Plan, Review, the Review
user turn, topic naming, compaction, image, audio, video, and document descriptions, and the
built-in child Agent prompts
by placing files under `~/.crystal/prompts` and
`<workspace>/.crystal/prompts`.

Named files (`work.md`, `plan.md`, `review.md`, `review.user.md`,
`review.extended.md`, `review.extended.user.md`, `topic.md`, `pursue.system.md`,
`pursue.user.md`, `pursue.continue.md`,
`compaction.system.md`, `compaction.user.md`, `image.system.md`, `image.user.md`,
`audio.system.md`, `audio.user.md`, `video.system.md`, `video.user.md`,
`document.system.md`, `document.user.md`, and `agents/general.md`, `agents/work.md`, and
`agents/plan.md`; `.txt` is also accepted):

- Within direct overrides, the Home file is applied before the project file.
- A project file replaces the home file for that name.
- Empty files are treated as missing.
- The host never writes prompt files.

The `agents/` files are built-in child Agent prompts, not a reserved
future name. See [Child Agents](#child-agents).

Prompt set selection is separate from direct prompt overrides. Reusable sets
live only under `~/.crystal/promptsets/<name>/`; the workspace is never scanned
for prompt sets. Each set contains `prompt.json` and any subset of those
named files (`.txt` is also accepted).
Missing or empty members use the built-in prompt for that name.

`prompt.json` may include `name` and `description`. `name` is a display title
of at most 80 characters. `description` is at most 280 characters. The
directory name remains the id used by commands. `enabled` turns the directory
on. Omitting `enabled` means off. Unknown fields are kept. A missing,
unreadable, or invalid file skips that directory. Enable and disable do not
create a directory or a missing file, and they leave a broken file unchanged.

At most one prompt set is enabled. Enabling one turns the others off. If more
than one set is hand-edited to `enabled: true`, Crystal uses the built-in
prompts and reports the conflict. `/promptset default` turns every set off.

Final precedence for each named prompt:

1. Built-in default.
2. Selected Home prompt set.
3. Direct `~/.crystal/prompts` override.
4. Direct `<workspace>/.crystal/prompts` override.

Use `/promptset` (alias `/prompts`) to list available sets and the effective
source of Work, Plan, and Review. `/promptset <name>` enables that set.
`/promptset default` returns to the virtual built-in selection. Switching is
refused while a turn runs, though listing remains available. A non-default
set appears as `Prompt <name>` in the status bar and as a startup note.
`crystal promptsets list|show|enable|disable` edits the same files outside a
session.

Older `promptSet` and `promptAttachments` values in `config.json` are ignored.
The next preference save omits them. There is no migration tool. Add
`prompt.json` to each directory you still want.

Prompt attachments append after the matching template is resolved and bound.
Each attachment is a directory with `prompt.json` and at least one of the
named files listed above, including the built-in child Agent files in
`agents/`. For example, `review.extended.md` appends to the extended review
system prompt, while `review.extended.user.md` appends to its user message.
The same stems accept `.txt`.
Empty files are treated as missing. A trailing newline at the end of an
attachment file is kept. Directory names are 1-64 lowercase
alphanumeric words joined by single hyphens. `default` is allowed.

Attachments are discovered in both places:

1. `~/.crystal/prompt-attachments/<name>/`
2. `<workspace>/.crystal/prompt-attachments/<name>/`

The workspace scan is the current workspace root only. Parent directories are
not walked. A valid workspace attachment replaces the entire Home copy of the
same name, including `enabled` and `order`. A workspace directory with an
invalid manifest or no supported prompt files does not shadow Home. Discovery
does not enable a directory by itself.

Upgrade note: `review.user`, `review.extended`, `review.extended.user`,
`topic`, `compaction.system`, `compaction.user`, `pursue.user`, and
`pursue.continue` files in attachment directories were previously ignored.
They now append when enabled or forced. A workspace directory containing only
these newly supported files can now shadow a same-named Home attachment,
even if the workspace copy is disabled. Image files have the same upgrade
behavior for installations that predate image prompt attachments.

Many attachments may be enabled. They append in `order`, then by directory
name. A missing `order` sorts last. Enabling a name places it last and
rewrites the enabled orders as `0`, `1`, `2`, and so on. Disabling sets
`enabled` to false and does not renumber. Placeholders inside an attachment
expand with the same values as the body.

`/promptattach` shows the process switch, active count, and the winning copy
of each discovered attachment. The report shows the command name, Home or
Workspace source, and any display title or description. `Active` and `Forced`
rows are numbered in append order. `Disabled` means the manifest is off;
`Inactive` means the manifest is on but attachments are off for this process.
`/promptattach enable <name>` and `disable <name>` edit the winning directory.
`/promptattach up <name>` and `down <name>` move a name in the enabled order.
Successful changes show an acknowledgement and the updated report. Changes
are refused while a turn is running. Listing stays available. The status bar
still shows only the selected prompt set. `crystal
prompt-attachments list|show|enable|disable` accepts `--home`, `--workspace`,
`--source home|project`, and `--format text`. Without `--source`, enable and
disable edit the same valid copy the session discovers.

After editing prompt files or manifests on disk, use `/promptset --reload`
(or `/prompts --reload`) or `/promptattach reload` while the session is idle.
Either command rereads both catalogs, direct overrides, and enabled rule files
for subsequent requests. It shows the updated set or attachment list without
changing the launch overrides, writing settings, or rewriting past turns.
If `/retry` was available, reloading clears the failed request it would replay.

At startup, a selected non-default prompt set and active prompt attachments
are confirmed in the transcript. Set `"showPromptStartupNotices": false` in
`~/.crystal/config.json` to hide these confirmations. The default is `true`;
prompt-resolution diagnostics and later prompt commands remain visible.

`crystal`, `crystal space`, and `crystal run` follow the enabled manifests.
`--prompt-set <name>` forces one
set for that process, including a set whose file says `enabled: false`.
`default` forces the built-in text. `--prompt-attachments off` appends
nothing and refuses `/promptattach` enable, disable, up, and down. Listing
stays available. Omitting the flag, or passing `on`, follows the files.
Repeat `--prompt-attachment <name>` to append that attachment after the
enabled set, even when its `prompt.json` says `enabled: false`. A name that
is already enabled stays in its file order. The same flag with
`--prompt-attachments off` is rejected, and a name that is not in Home or
the launch workspace fails startup. `/promptattach enable`, `disable`,
`up`, and `down` are refused for a forced name and do not write the file.
Other names can still be changed. Listing stays available. A later workspace
change that no longer contains a forced name skips it and prints a note.
`--prompt-set` refuses `/promptset` switching for the process, including
`default`, and does not write `prompt.json`. Listing and export stay
available. None of these flags write `prompt.json` or `config.json`.

Enabled attachment text is added after the body is bound, and before an
ordinary plugin prompt hook appends its own text where that hook applies.

The session reuses the same Work, Plan, or custom system prompt across
ordinary turns. Startup, resume, prompt reloads, and changes such as `/mode`,
`/model`, `/approval`, and `/access` compose it again using the local time at
that point. Child Agents reuse the clock from their first run on continuation.

The built-in Work and Plan assistant name is Crystal Code. Work, Plan,
Review, compaction, and resource description templates use host-owned placeholders (`{{name}}`).
Composite session slots are `{{env}}`, `{{clock}}`, `{{session}}`, `{{approval_info}}`,
`{{model_info}}`, `{{skills}}`, `{{directories}}`, and
`{{instructions_section}}` or raw `{{instructions}}`. Atomic session slots
include `{{workspace}}`, `{{is_git_repo}}`, `{{git_root}}`, `{{platform}}`,
`{{os}}`, `{{architecture}}`, `{{date}}`, `{{datetime}}`, `{{time}}`, `{{provider}}`,
`{{model}}`, `{{model_line}}`, `{{mode}}`, `{{product_name}}`,
`{{session_id}}`, and `{{approval}}`. `{{os}}` is the operating system name
and version. `{{architecture}}` is the process architecture, such as `x64`
or `arm64`. `{{date}}` renders the local date, such as `Thursday Dec 10, 2026`.
`{{datetime}}` renders a local ISO 8601 timestamp with a UTC offset, such as
`2026-12-10T15:04:05+08:00`. `{{time}}` renders the local time and offset,
such as `15:04:05 +08:00`. `{{is_git_repo}}` is `yes` when the
workspace directory itself contains a `.git` directory or file.
`{{git_root}}` is the repository root found by walking parent directories,
or empty when that walk finds none. `{{session_id}}` is the saved session
id. `{{approval}}` is the approval mode (`plan`, `default`, `edit`,
`review`, `audit`, or `full`). `{{mode}}` is `plan` or `work` for Work and
Plan, the mode name for a custom mode, `review` for Review system text, `compaction` for compaction
system text, and `image`, `audio`, `video`, or `document` for the corresponding
description system text. The `{{env}}` block holds only stable workspace
facts: workspace, git, platform, operating system, and architecture, plus the
git root when one is found. It carries no provider or model. `{{clock}}`
holds the local date, `{{approval_info}}` holds the approval mode,
and `{{session}}` holds the session id and approval mode; each is empty when
the host has no value. Built-in Work, Plan, and child Agent templates place
`{{clock}}` and `{{approval_info}}` last. They do not use `{{session}}`, which
stays available for your own templates. If your template used `{{clock}}`
for the time of day, use `{{datetime}}` for the full timestamp or `{{time}}`
for the time and offset. Review, compaction, and
resource description templates use `{{env}}` for workspace facts. `{{model_info}}` holds the
provider and model. No built-in template uses it and a custom mode does not
get it appended, so add it to a template yourself when the model should know
which model it is. `{{directories}}` is empty when the session
has no added directory rules. Otherwise it is the same session directory
access text appended to workspace instructions. Built-in templates do not
declare this slot. It refreshes when the live system message is replaced,
including after `/access`. `{{workspace_instructions}}` expands to the merged
instruction files. Use it with `{{directories}}` to place those two pieces
independently. `{{instructions}}` still includes both in the main session,
and `{{instructions_section}}` adds a heading. `{{skill_guidance}}` explains
when to use the skill tool. `{{available_skills}}` lists names and descriptions
or reports an empty catalog. `{{skills}}` still includes both.

Workspace, model, and approval values refresh when the live system message
is replaced. Review user templates add `{{conversation}}`,
`{{tool_name}}`, `{{tool_arguments}}`, `{{host_risk}}`, `{{host_authority}}`,
and `{{classification_summary}}`. Compaction user templates add
`{{conversation}}`, `{{prior_summary_section}}`, `{{summary_task}}`,
`{{output_template}}`, and `{{todos_section}}`. Resource description user
templates and their user attachments bind `{{question}}` to the default
description request or the supplied question.
Use `{{resource_question}}` for the question text, `{{resource_kind}}` for
`image`, `audio`, `video`, or `document`, and `{{resource_default_request}}`
for the default request.

For extended approval templates,
`{{primary_review_outcome}}`, `{{primary_review_risk_level}}`,
`{{primary_review_user_authorization}}`, and `{{primary_review_rationale}}`
are available alongside `{{primary_review}}`. The individual fields are empty
when the primary verdict is hidden.

Use `/export prompts` to write the built-in templates. Runtime description
calls are currently available for images.
Placeholder names are
case-insensitive. Unknown names are left unchanged. A plugin may add
further names. While resolving a name, the plugin can read the current
session model and whether review is using its own model. The host rejects
a name it already owns, and inserts the plugin's value as text. Templates must declare
every host slot they need. When Skills is enabled, available-skill guidance
fills `{{skills}}`. Composite host values are not overlayable.

Workspace facts are appended under "Workspace instructions" on Work
and Plan only. Review does not receive that instruction block. Enabled
prompt attachments can still append to Review.

Instruction sources, in order:

1. `~/.crystal/instructions.md` (or `.txt`)
2. `<workspace>/.crystal/instructions.md` (or `.txt`)
3. `<workspace>/.crystal.md`
4. OpenCode-compatible rule files (below)

`AGENTS.md` and `CLAUDE.md` are extra instructions, not prompt
replacements. They never replace Work, Plan, or Review.

- Global: first existing file among `~/.crystal/AGENTS.md`,
  `~/.crystal/CLAUDE.md`, `~/.config/opencode/AGENTS.md`, and
  `~/.claude/CLAUDE.md` (`XDG_CONFIG_HOME` is honored for the
  OpenCode path).
- Project: walk from the git root down to the workspace. Each
  directory contributes at most one file, the first readable of
  `AGENTS.md`, `CLAUDE.md`, then `CONTEXT.md`. Files are appended from
  the outermost directory inward, so a later file is more specific.
  The combined rule files stop at 32768 characters; a file that does
  not fit is cut at a line break and a note says so.

`ruleFiles` in `config.json` turns those compatible files on or off.
`global` and `project` each default to on and are omitted until off.
`/rules` shows them and writes the same file. `/rules on` or `off` sets
both sides. `/rules global off` or `/rules project off` sets one side
and leaves the other as it is, including a launch override that is not
on disk. `--rules` does the same for one process and is not written.
`off` skips that discovery. `instructions.md` and `.crystal.md` stay.

## Skills

Skills are OpenCode-compatible instruction folders. They are not
prompt overlays. The model sees a list of available skills and loads
one with the `skill` tool. When Skills is enabled, `read`/`list`/`tree`/`glob`/`grep`/`search`
of any path inside a Skills search directory (`skill` / `skills`
trees, including scripts and other files that are not `SKILL.md`)
auto-passes; it does not ask you. Set `"skills": false` in
`config.json` to disable the tool, the guidance, and that auto-pass.
Other files outside the workspace still need approval (you, or the
Review model in Review or Audit). `/skills` lists the skills the model can
load in a table of name, source, and description. `/skills on|off` persists
the switch and reloads; `/skills reload` rescans without changing it.
`--skills on|off` overrides the setting for one process.

Each skill is a directory with a `SKILL.md` that starts with YAML
frontmatter (`name` and `description` required). The skill id is the
directory name when it matches `^[a-z0-9]+(-[a-z0-9]+)*$` (1–64
characters). Frontmatter `name` may be that id or a display title
and does not have to match the directory. If the directory name is
not a valid id, a valid frontmatter `name` is used instead. Folded
(`>`) and literal (`|`) YAML descriptions are accepted.

Discovery follows OpenCode's global and project walk. Later sources
overwrite earlier ones with the same name. Crystal-native paths win
over OpenCode-compatible paths.

Global:

1. `~/.claude/skills/<name>/SKILL.md`
2. `~/.agents/skills/<name>/SKILL.md`
3. `~/.config/opencode/{skill,skills}/<name>/SKILL.md` (`XDG_CONFIG_HOME`
   is honored)
4. `~/.opencode/{skill,skills}/<name>/SKILL.md`
5. `~/.crystal/{skill,skills}/<name>/SKILL.md`

Project, walking from the workspace up to the git root:

1. `.claude/skills/<name>/SKILL.md`
2. `.agents/skills/<name>/SKILL.md`
3. `.opencode/{skill,skills}/<name>/SKILL.md`
4. `.crystal/{skill,skills}/<name>/SKILL.md`

`/cd` and `/space` reload skills and external tool sets from the new
workspace. Both, and a resume that enters another directory, reload prompts
from that workspace. Resume refreshes the first system message from the current
prompt files, `<env>`, `<clock>`, and `<approval>` blocks, and skill guidance.

## Sessions

Sessions are written to `~/.crystal/sessions.db` by default, or to
`~/.crystal/sessions/<id>.json` when `sessionStorage` is `json`. To preview
or copy sessions between backends or Homes, use
[`crystal sessions convert`](session-storage.md#copy-saved-sessions).
A session is saved after each completed turn and again on an orderly exit
when the transcript has a user message. A running turn is also saved after your message, after
each model reply, and after each batch of tool results, so a crash, a
`kill -9`, or a power loss loses at most the reply or tool batch that was in
progress. Resuming such a session shows an interrupted tool call as not
completed; check its effects before you retry it. If a checkpoint cannot be
written, one note says so and the turn continues. The file stores the
transcript, todos, last-request and cumulative provider-reported token
usage, turn counts, and the session topic.

While `topicModel.enabled` is on, the first completed turn of an unnamed
session starts one short background request that names it; the turn does
not wait for it, and the progress row shows `Naming Topic` until it ends.
The request keeps the topic model's own output limit. If a reply has no text,
the note says why, for example that it was cut at the output limit; lowering
`/topic thinking` or choosing another `/topic model` usually fixes that. A session that opens with a greeting has nothing to name yet, so the
next completed turn asks again until it gets a name. You can keep sending
messages while `Naming Topic` shows; the turn starts at once and naming
finishes beside it. The name appears in `/sessions`, the resume picker, and the
`topic` status-line field. A session without a topic, including older ones,
shows its first message instead. `/topic` names, clears, or regenerates it by
hand, and a name you set is not replaced. `/clear` and `/fork` start without
one. Home files are replaced in one step, so a crash
never leaves a half-written `config.json` or session file.

`/quit` and two Ctrl+C presses on an empty composer leave the
alternate screen, then print the session id and `crystal --resume <id>`.
`kill` (SIGTERM), a system shutdown, or closing the terminal window
(SIGHUP) interrupts the running turn, saves the session, and exits the same
way. A second signal exits at once.
`--resume` without a value opens a full-screen selector for this workspace
before the session starts. `--resume <id>` loads that file and stays in the process
workspace. `--resume <path>` lists that directory and, after a session is
chosen, enters it. `--resume all` lists every workspace and enters the
chosen session's directory. `--workspace` and `--resume <path>` must name
the same directory when both are set. A missing or empty session exits
without entering the TTY. A redirected terminal cannot open the selector
and must pass `--resume <id>`.

`/resume`, `/resume <path>`, and `/resume all` use those same rules inside
a running session. Trust is confirmed before a named directory's selector
opens. Escape leaves the current workspace unchanged. Choosing a session
from `/resume all` asks for trust before entering that session's directory.
Declining trust does not restore the session. `/resume <id>` restores that
transcript and stays in the current workspace.

The selector lists sessions newest first. Type to filter by title, first
message, ID, or workspace path. Use Up/Down or PgUp/PgDn to move the
selection. The mouse wheel scrolls the list and keeps the selection within
view. Enter resumes the highlighted session and Esc closes the selector.

| Command | Effect |
| :--- | :--- |
| `crystal --resume` | Choose a session for this workspace at process start |
| `crystal --resume <id>` | Load that file under `~/.crystal/sessions` and stay in this workspace |
| `crystal --resume <path>` | Choose a session from that directory, then enter it |
| `crystal --resume all` | Choose a session from any workspace, then enter its directory |
| `/resume` | Choose a session for this workspace and replay the transcript |
| `/resume <path>` | Choose a session from that directory, then enter it |
| `/resume all` | Choose a session from any workspace, then enter its directory |
| `/resume <id>` | Load that file under `~/.crystal/sessions` and stay in this workspace |
| `/fork` | Save the current session and continue from an independent new id |
| `/fork <id>` | Branch that saved session into a new id in the current workspace |
| `/sessions` | List resumable sessions for the current workspace, newest first |
| `/sessions all` | List resumable sessions from every workspace, newest first |
| `/clear` | Start a new id |

Resume also restores the last usage snapshot and cumulative usage so the
status bar, `/status`, and compaction have the correct baselines before the
next model call. Older session files without cumulative usage show an unknown
cumulative value rather than a partial total. A compacted
session restores the full conversation on screen. The model continues from
the summary and recent tail, and only the live system prompt is refreshed.

Fork preserves the full conversation, the model context, todos, mode (Plan, Work,
or custom), turn counters, and usage baseline. It does not copy directory access. The new
branch receives the current workspace's defaults from `~/.crystal/access.json`.
The source session remains unchanged. The
new branch receives a new creation time, uses the current workspace, and
refreshes its live system prompt. Session lists mark the current id and retain
complete ids so they can be copied into `/resume` or `/fork`.

## Compaction

Crystal does not reduce context. Before each model call, microcompaction
can replace old successful tool results with `Tool result omitted after
compaction.` It is off unless `microCompaction` is set. The latest
`protectTurns` user turns are kept, then the newest `protectTokens` of
older successful results. Anything older is replaced only when the
estimated size of the removed text is more than `minimumTokens`. It does
not call a model, and it does not change
the screen or the saved archive. `/compact micro` toggles it or sets `on`
or `off`, writes `config.json`, and does not summarize. It is refused
while a turn or compaction is running. `/status` shows a Microcompaction
row only while it is on.

Resource trimming limits how many resources, today images, a model request
carries. A resource it leaves out is shown to the model only as its marker,
such as `[Image #N]`; the session, resume, fork, and export keep it. By
default only resources returned by tools are trimmed, not ones you attached.
Set `resourceTrim` on a provider in `providers.json` to use different limits
for that provider. `/trim` trims to the configured
count now, `/trim 3` keeps the newest 3, `/trim all` keeps none, and
`/trim on` or `/trim off` switches automatic trimming and writes
`config.json`. It is refused while a turn or compaction is running.
`/clear` and resume reset what was trimmed.

Reserved output is `reservedOutputTokens` when set. Otherwise it is the
smallest of 20000, the model `maxTokens`, and a quarter of the context
budget, so a small budget keeps most of itself for input. The compact
ceiling is the lesser of `compactionThreshold` of the budget and the
budget minus that reservation. Raising the reservation changes that
ceiling and the reply cap only when it is already tighter than the
threshold. A request asks for at most
`min(maxTokens, budget - ceiling)`, so the prompt and the reply fit the
budget together; a model without `maxTokens` sends no cap, except on the
`anthropic` protocol, which always sends 8192 when none is declared. `/context`
rebuilds the session client and drops cached plugin, review, and
image-description clients whose output cap depends on that budget.

The size checked against the compact ceiling is the last model round's
reported input plus output, plus an estimate of the tool results added
after it. A rewrite of the history (microcompaction or compaction), or an
endpoint that reports no usage, makes the host estimate the whole list until
the next round reports. A reasoning block counts once, not as text plus
provider state. When that size crosses the compact ceiling, the host:

1. Clears old tool results outside a protected recent band, when that
   frees enough tokens. A summary that stops because it reached its output
   limit is not stored. The summary call sends a reply cap of a quarter
   of the ceiling, at most 16384 tokens or the writing model's
   `maxTokens` when that is smaller, and never more than half the
   summary window. The writer is the session model, or the compaction
   model when that is on. A writer without `maxTokens` still sends that cap.
   The verbatim tail is at most 32000 tokens.
2. Asks the model for a structured summary of older turns (folding any
   previous summary) and keeps a recent tail verbatim.
3. Stops if the summary cannot be produced and nothing else can be
   reduced. Compaction does not loop.

CTX percent is the last model round, not the sum of rounds in a turn.
The transcript prints `compacting context...` and the progress row
shows `Compacting` while this runs; the frame keeps painting so the
terminal does not freeze. `/compact` (alias `/summarize`) runs
immediately and does not wait for the threshold. When the retained tail
already holds every turn, it still summarizes everything before the latest
user turn. A session with nothing before that turn prints
`Nothing earlier to compact`. It is refused while a turn is running.
`/compact model` shows `Compaction model  Off` or `On  <provider>  <model>`,
turns that switch on or off, or selects `<model>` or `<provider> <model>`
and turns it on. `/compact thinking` cycles or sets that model's gear.
Both are refused during a turn or compaction. `/compact summary` toggles
`showCompactionSummary` and prints `Compaction summary  On` or `Off`.
`/compact summary on` or `off` sets it. `/compact auto` does the same for
`showAutomaticCompactionSummary` and prints `Automatic compaction summary`.
`automatic` is the same command. These display commands write `config.json`
and do not summarize. Any other argument is rejected and does not summarize.
Tab completes `model`, `thinking`, `summary`, `auto`, and `micro`, then `on` and `off`.
When the compaction-model switch is off, or `compactionModel` is omitted, summaries use
the session model and the request omits reasoning. When it is on, summary
requests use a separate client for that provider and model, including
`/compact` and the summary a side question may take before it answers.
The side answer still uses the session model. Changing the session model
does not retarget an open compaction client. The trigger, retained tail,
and CTX percent stay on the session window. The summary itself must fit
the smaller of the session window and the compaction model's declared
window; if it does not, the host keeps the existing "no summary" path.
`/status` adds a Compaction model row only while the switch is on.
A successful compact is written to the session file. The screen keeps the
earlier lines. When `showCompactionSummary` is on (the default), a manual
`/compact` prints the summary under those lines in a rounded panel titled
`Earlier context`. Automatic compaction prints `Compacted context` and, when
`showAutomaticCompactionSummary` is on, the same panel. That switch defaults
off. Those switches change only what is printed: every summary is kept in
the session record, so `/resume`, `/fork`, and export show it as an
`Earlier context` block even when it was not printed. `/resume` restores that
full conversation, while the model continues from the summary and tail, and
refreshes only the live system prompt.

## Data directory

Override with `CRYSTAL_HOME` or `--home`.

```text
~/.crystal/
  binaries/code/CrystalCode (CrystalCode.exe on Windows)
  config.json
  providers.json
  providers/
    <name>.json
    <category>/<name>.json
  credentials.json
  web-credentials.json
  permissions.json
  trusted.json
  access.json
  instructions.md
  AGENTS.md
  web/
    index.html        # your front end for crystal web; the product ships none
  prompts/
    work.md
    plan.md
    review.md
    review.user.md
    review.extended.md
    review.extended.user.md
    topic.md
    pursue.system.md
    pursue.user.md
    pursue.continue.md
    compaction.system.md
    compaction.user.md
    image.system.md
    image.user.md
    audio.system.md
    audio.user.md
    video.system.md
    video.user.md
    document.system.md
    document.user.md
    agents/
      general.md
      work.md
      plan.md
  promptsets/
    concise/
      prompt.json
      work.md
      plan.md
      review.md
      review.user.md
      review.extended.md
      review.extended.user.md
      topic.md
      pursue.system.md
      pursue.user.md
      pursue.continue.md
      compaction.system.md
      compaction.user.md
      image.system.md
      image.user.md
      audio.system.md
      audio.user.md
      video.system.md
      video.user.md
      document.system.md
      document.user.md
      agents/
        general.md
        work.md
        plan.md
  prompt-attachments/
    <name>/
      prompt.json
      work.md
      plan.md
      review.md
      review.user.md
      review.extended.md
      review.extended.user.md
      topic.md
      pursue.system.md
      pursue.user.md
      pursue.continue.md
      compaction.system.md
      compaction.user.md
      image.system.md
      image.user.md
      audio.system.md
      audio.user.md
      video.system.md
      video.user.md
      document.system.md
      document.user.md
      agents/
        general.md
        work.md
        plan.md
  skill/<name>/SKILL.md
  skills/<name>/SKILL.md
  modes/<name>/mode.json
  modes/<name>/prompt.md
  tools/<directory>/tools.json
  data/tools/<directory>/
  mcp.json
  mcp/<name>/server.json
  plugins/<directory>/plugin.json
  data/plugins/<directory>/
  agents/<name>/
    agent.json
    prompt.md
  sessions/<id>.json
  logs/
```

Project overlay (named prompts, prompt attachments, child Agent
definitions, Crystal skills, tool sets, and plugins of the same
directory name win over home):

```text
<workspace>/.crystal/
  instructions.md
  prompts/
    work.md
    plan.md
    review.md
    review.user.md
    review.extended.md
    review.extended.user.md
    topic.md
    pursue.system.md
    pursue.user.md
    pursue.continue.md
    compaction.system.md
    compaction.user.md
    image.system.md
    image.user.md
    audio.system.md
    audio.user.md
    video.system.md
    video.user.md
    document.system.md
    document.user.md
    agents/
      general.md
      work.md
      plan.md
  prompt-attachments/
    <name>/
      prompt.json
      work.md
      plan.md
      review.md
      review.user.md
      review.extended.md
      review.extended.user.md
      topic.md
      pursue.system.md
      pursue.user.md
      pursue.continue.md
      compaction.system.md
      compaction.user.md
      image.system.md
      image.user.md
      audio.system.md
      audio.user.md
      video.system.md
      video.user.md
      document.system.md
      document.user.md
      agents/
        general.md
        work.md
        plan.md
  skill/<name>/SKILL.md
  skills/<name>/SKILL.md
  modes/<name>/mode.json
  modes/<name>/prompt.md
  tools/<directory>/tools.json
  mcp.json
  mcp/<name>/server.json
  plugins/<directory>/plugin.json
  agents/<name>/
    agent.json
    prompt.md
  data/tools/<directory>/
  data/plugins/<directory>/
<workspace>/.crystal.md
<workspace>/AGENTS.md
```

`config.json` is not part of the project overlay; workspace-level
configuration is deferred. `access.json` is not that file. It stores
default extra directories per canonical workspace root. A new session,
`/clear`, `/fork`, and a successful `/cd` or `/space` copy those defaults
into the session. `/resume` keeps the saved session rules and does not
add defaults back. `--allow-read` and `--allow-write`, when any is set,
replace the defaults for that process and are not saved. A missing
directory or a credential path is skipped with an error and left in the
file. A corrupt file or two modes for one directory seeds nothing. The
session still opens.

Operator plugins and external tool sets keep their own runtime data under a
`data/` root, split by kind. The global root is `~/.crystal/data`; the
project root is `<workspace>/.crystal/data`. Each extension gets
`{home}/data/{plugins|tools}/<directory>` (global, shared across workspaces)
and `<workspace>/.crystal/data/{plugins|tools}/<directory>` (project). The
host creates both when the extension first receives them, at plugin attach
or before a tool call. They are separate from the `tools/` and `plugins/`
install trees and are not a secret store.

`plugins/<directory>/plugin.json` loads one operator plugin. Dotnet tool
sets still load class libraries from the tool-set directory only. See
[Plugins](plugins.md).

## Environment variables

| Variable | Meaning |
| :--- | :--- |
| `CRYSTAL_HOME` | Data directory instead of `~/.crystal` |
| `DEEPSEEK_API_KEY` | DeepSeek key for this process (overrides `credentials.json`) |
| `OPENAI_API_KEY` | OpenAI key for this process (overrides `credentials.json`) |
| `<PROVIDER>_API_KEY` | Key for a named provider (hyphens become underscores) |
| `CRYSTAL_API_KEY` | Shared key for this process when no provider-specific variable is set |
| `XDG_CONFIG_HOME` | Base for the global OpenCode `AGENTS.md` fallback |
| `CRYSTAL_SERVER_TOKEN` | Startup token for `crystal server` |
| `CRYSTAL_SERVER_TLS_PASSWORD` | Password for an encrypted `crystal server` TLS key |

Provider key variables override `credentials.json` for the process that
receives them. A lasting install stores the key in that file. A single
launch or a CI runner sets the variable. Do not pass secrets on the
command line. They appear in process lists.

## Safety

- Outside paths follow the approval mode; Full auto-passes them and bypasses
  session read-only directory restrictions.
- File tools prohibit credential and keyring paths in every approval mode.
- Forbidden and Privileged classifications auto-pass in Full; other modes
  require review or operator approval.
- Approval goes through `Crystal.Tools.ToolInvocationPolicy`. Side
  effects are not invoked by bypassing the executor.
- Runtime text is plain English. No emoji in exceptions, logs, or UI
  chrome.
- Secrets must not appear in source, logs, diagnostics, or commits.

## Documents

- [README.md](../README.md) — project overview and quick start
- [Crystal](https://github.com/YELANDAOKONG/Crystal) — sibling library this product consumes
- [BUSINESS.md](../BUSINESS.md) — product boundary
- [ARCHITECTURE.md](../ARCHITECTURE.md) — ownership and runtime
- [STANDARDS.md](../STANDARDS.md) — engineering rules
- [AGENTS.md](../AGENTS.md) — instructions for coding agents
- [external-tools.md](external-tools.md) — operator tool sets
- [plugins.md](plugins.md) — operator plugins and hooks
- [server.md](server.md) — `crystal server` protocol


## Offline context estimation

Use `/estimator list` to see the current model, active strategy, any
resolved fallback, a different next-launch choice and a table of methods. `/estimator adaptive` saves
the choice for the next launch. Use `crystal --estimator heuristic`
for a single launch. For a plugin, use `/estimator plugin math custom` or
`crystal --estimator-plugin math --estimator custom`.

Set `tokenEstimator` in `config.json` using one of these objects.

| Selection | Value |
| --- | --- |
| Follow the current default implementation (currently classic) | `{"type":"builtin","name":"default"}` |
| Pin the original character rule (also used for missing settings and fallback) | `{"type":"builtin","name":"classic"}` |
| Fixed multilingual and code rules | `{"type":"builtin","name":"heuristic"}` |
| Learn from plain replies with reported usage | `{"type":"builtin","name":"adaptive"}` |
| Explicit provider capability | `{"type":"provider"}` |
| Provider when available, otherwise classic | `{"type":"auto"}` |
| Registered plugin estimator | `{"type":"plugin","plugin":"math","name":"custom"}` |

Server and Bridge support [offline previews and estimator settings](server.md#offline-token-estimation)
and [ACP configuration](bridge.md#configuration). Both expose aggregate statistics
and can reset one active learner without deleting other models' data.

The built-in adaptive learner keeps numeric statistics in `~/.crystal/estimators`
across sessions and workspaces. Close all CrystalCode processes before removing
that directory to reset all estimator state, including plugin learning.
Changing the selection keeps existing learning data. The `/tokens` switch controls visibility of the running estimate. Provider
API counting remains independent.
