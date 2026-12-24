# Architecture

## Status

This document is the authoritative architecture for the current coding
product. Changes to public names and contracts follow the
[breaking change policy](STANDARDS.md#breaking-changes).

## Dependency direction

```text
CrystalCode   (terminal host: the executable)
    ↓                    ↓
CrystalCode.Display      CrystalCode.Engine
    ↓                        ↓
Spectre.Console              Crystal
(rasterization;              (Engine does not reference Providers;
Terminal.Gui is              Connections and Authentication reference
referenced, not called)      Engine and Providers, which reference Crystal)

CrystalCode.Engine also references CrystalCode.Tools, CrystalCode.Plugins,
Crystal.Tools, Crystal.Agents, and Crystal.Harness directly.
CrystalCode.Tools and CrystalCode.Plugins each reference only Crystal and
Crystal.Tools. CrystalCode references
Spectre.Console and Spectre.Console.Cli for its commands and cards.
CrystalCode.Display references Spectre.Console and Terminal.Gui only.
It does not reference Crystal, Crystal.Tools, CrystalCode.Tools, the
engine, or the executable host. CrystalCode.Engine does not reference
Spectre.Console, Terminal.Gui, CrystalCode.Display, or the executable
host, and it never touches the console. CrystalCode.Providers
references only Crystal and CrystalCode.Plugins, which holds the neutral
`ChatProviderException` and `ProviderFinishReason` the engine's retry logic
reads. No project in this repository modifies Crystal.
```

CrystalCode.Engine does not reference CrystalCode.Providers. Two contribution
assemblies sit beside the front ends: `CrystalCode.Connections` (the built-in
provider catalog, vendor defaults, and the client factories for the built-in
protocols) references CrystalCode.Engine and CrystalCode.Providers, and
`CrystalCode.Authentication` (authentication integrations and their login
flows) references CrystalCode.Engine only. The executable references both and registers them in `Main` through
`HostDefaults.Register` (a test registers what it needs); the engine builds
its provider catalog, default selection, and built-in plugin registry from
what was registered, and runs without any of it. Engine and
`CrystalCode.Searching.Providers` both reference the neutral
`CrystalCode.Searching` contract. Only the executable references the
search adapters in production. `HostLaunch` supplies their factory directly
through `SessionLaunchRequest` for the terminal, Server/Web, Bridge, and
`crystal run`. The search factory is independent of plugin registration.
The engine knows an integration by its registered id and executes searches
through `IWebSearchBackend`. It holds no search service name, endpoint, or
service-specific field. Protocol names
(`responses`, `anthropic`, and so on) are configuration vocabulary and stay in
the engine.

A second front end (a desktop application, for example) references
CrystalCode.Engine and supplies its own surface. It does not copy engine code.
`CrystalCode.Server` sits beside `CrystalCode.Display` under the executable:
it references CrystalCode.Engine and the `Microsoft.AspNetCore.App` shared
framework only. It does not reference CrystalCode.Display, Spectre.Console,
Terminal.Gui, the executable, or `System.Console`. The executable references
it. `CrystalCode.Server.Tests` references CrystalCode.Server and guards that
direction. See [docs/server.md](docs/server.md).
`CrystalCode.Bridge` sits beside them: it references CrystalCode.Engine only
and no package. It does not reference CrystalCode.Display,
CrystalCode.Server, Spectre.Console, Terminal.Gui, the executable, or
`System.Console`. The executable references it.
`CrystalCode.Bridge.Tests` references CrystalCode.Bridge and guards that
direction. See [docs/bridge.md](docs/bridge.md).
If that desktop front end is built with Avalonia, write the UI in C# markup.
Do not add XAML or AXAML files.
`EngineAssemblyTests` and `DisplayAssemblyTests` fail the build when either
direction above is crossed.

`CrystalCode.Platform` is deferred. The project does not exist, it is not
in the graph above, and it is not a Crystal project. Do not add it, reference
it, or reserve empty public types until a new decision defines its behavior
and ownership. Its intended job is a platform abstraction so
`CrystalCode.Engine` does not own operating-system-specific process and
clipboard details. Whether `CrystalCode.Display` would reference that
abstraction is not decided. Until then, each assembly keeps the platform
branches it already has: clipboard reading, path comparison, file modes, and
process launch stay in `CrystalCode.Engine`; console and composer key
differences stay in `CrystalCode.Display`; version text and launch path
comparison and the terminal-only clipboard writer stay in `CrystalCode`.

CrystalCode.Tests references CrystalCode.
CrystalCode.Engine.Tests references CrystalCode.Engine.
CrystalCode.Display.Tests references CrystalCode.Display.
CrystalCode.Providers.Tests references CrystalCode.Providers.
CrystalCode.Connections.Tests references CrystalCode.Connections.
CrystalCode.Authentication.Tests references CrystalCode.Authentication.
CrystalCode.Searching.Providers.Tests references CrystalCode.Searching.Providers.

## Assembly ownership

### CrystalCode

The terminal host and the only executable. Owns CLI commands, the terminal
host loop (alternate screen, key loop, Ctrl+C, termination signals), the
headless `crystal run` entry, and the projection of engine events onto
CrystalCode.Display. It also owns the terminal surfaces for the engine's
prompts: approval cards and keys,
the question overlay, and the saved-session picker. `crystal run` supplies
its own observer, approval prompt, question prompt, and session chooser. It
does not own session logic, approval policy, prompts, storage, or tools, and
it does not own the frame painter, composer buffer, or transcript log.
The command parser rejects unknown options before dispatch, including for
the default terminal command.
`crystal version` and `crystal --version` print the build identity as plain
text and exit. The build section is `Crystal Code` (this repository's
commit), `Crystal` (the Crystal library repository's commit), `SDK` (the
.NET SDK that compiled the executable), and `Configuration` (the MSBuild
configuration stamped on the executable). A blank line separates it from
the host section: `Runtime` (the shared framework hosting the process) and
`OS` (`RuntimeInformation.OSDescription` plus the operating-system
architecture). A line is omitted when that value was not recorded. An empty
section is omitted, including the blank line. Commits are the 40-character
source revision the SDK appends to the assembly informational version. The
assembly version placeholder is left unread. `SDK` is the
`NETCoreSdkVersion` assembly metadata stamped by `Directory.Build.targets`
for projects in this repository. `Configuration` is
`AssemblyConfigurationAttribute`. The host passes
`RuntimeInformation.FrameworkDescription`, `OSDescription`, and
`OSArchitecture`. The description is kept whole and the architecture is
appended in lower case. The report does not start a process. The outbound
`User-Agent` stays `Crystal Code`.

The hidden `__complete` entry point runs before normal CLI dispatch and
session initialization. `CommandCompletion` selects full candidates from CLI
option metadata and read-only Engine inventories using the preceding arguments
and the current word prefix. Mode names follow the same workspace precedence
as launch. Session ID completion uses the selected backend and opens existing
SQLite databases in read-only mode.

Bash keeps its existing registration. The adapter uses the Bash version and
locale to interpret the cursor offset and returns only the portion Readline
replaces. The zsh `_crystal` function uses zsh's current command words and
prefix. It sends the prefix followed by preceding arguments, without the
command name, as NUL-terminated words on standard input to `__complete --words`.
This preserves empty arguments and keeps the typed arguments off the completion
process's command line. The entry point emits one candidate per line and
filters out control characters. zsh handles quoting and insertion through
`compadd`.

For `plugins`, `tools`, `mcp`, and `prompt-attachments`, `list --source`
filters the displayed entries to Home or Project. It evaluates which entries
are effective before filtering.

### CrystalCode.Tools

The contract external dotnet tools may reference when a call needs host
facts. It defines `ToolHostContext`, `IHostTool`,
`IHostMultimodalTool`, and the optional `IHostToolApprovalClassifier`.
`ToolHostContext` carries the workspace root, the session id, the approval mode,
and the extension's global and project runtime-data directories. An approval
classifier receives the model call and a context carrying the workspace root,
session id, and approval mode before invocation and returns the call's risk
and authority; the engine merges that proposal with its own classification and
it can only raise risk or authority, never lower them. `ClassifyApprovalAsync`
receives user/turn cancellation and an independent two-second timeout. Its
entry is dispatched on a worker so blocking before returning a task does not
block approval. After timeout or cancellation that classifier instance stays
disabled until the external catalog reloads; late work is observed and its
result is discarded. In-process code still cannot be forcibly terminated.
Null results, exceptions, timeouts, disabled instances, and either invalid
classification field fail closed to Privileged + PrivilegedEscalation, merged
with the host floor. User/turn cancellation propagates without approval.
Classification summaries are authored by the host; a tool's `Summary` is not
sent to the operator or the reviewer. The engine awaits `IApprovalClassifier`
`ClassifyAsync`; its default implementation adapts existing synchronous plugin
classifiers. Synchronous external classification fails closed when a tool has
an asynchronous pre-classifier. It references only
Crystal and Crystal.Tools. It does not reference the engine, the display, the
executable, or a terminal library. Tools that implement only Crystal's `ITool`
or `IMultimodalTool` do not reference it. There is no paired test project;
dispatch, approval classification, and load-context identity are tested in
CrystalCode.Engine.Tests.

### CrystalCode.Plugins

The contract a disk plugin references. It defines `IPlugin`, contribution
lists, the hook and raw hook interfaces, the hook context types, syntax
tokenizer contracts, the model and environment views, and `IPluginDataDirectory` for an extension's runtime
data directories. It references only Crystal and
Crystal.Tools. It does not reference the engine, the display, the
executable, or a terminal library. There is no paired test project;
discovery, the load context, and hook order are tested in
CrystalCode.Engine.Tests.

### CrystalCode.Engine

The front-end-neutral class library. Owns session and turn execution,
Plan, Work, and custom-mode catalogs, approval policy, context compaction,
built-in coding tools, operator tool sets, operator plugins,
prompts, in-process plugin contracts, slash commands, and the event stream a front end observes.
It never reads a key, writes to the console, or paints. See
[Engine contract](#engine-contract).

### CrystalCode.Engine.Tests

Engine tests: workspace fencing, approval classification, compaction
selection, session serialization, command behavior, external tool sets, launch
overrides, trust and resume preparation, the session runner, event data
guards, a headless session driven by a scripted model, and the dependency
guard. Does not reference the host executable.

### CrystalCode.Storage

The relational persistence library. It owns SQLite infrastructure, the
session schema, and the remote file reference cache. It references no Crystal
or Engine types. `Infrastructure`
owns owner-only database-file creation, per-connection pragmas, the UTC-tick
converter, and `PRAGMA user_version` validation. `Sessions` owns the session
DbContext, PascalCase tables and columns, entities, and `SessionDatabase`.
Tables are normalized by concern: `Sessions` contains list and stats metadata;
`TranscriptItems` contains typed live and archive rows keyed by session, child,
stream, and position; reasoning segments, access rules, disabled tools, todos,
attachment references, child state, cache data, and Pursue history use separate
tables with cascading ownership. `Attachments` stores an explicit kind,
the MIME type, and separate columns for document filenames and remote
image URLs. No model-bound content is stored in a JSON column. Ordered transcript, cache-sample, and Pursue-check rows carry stable
content hashes so an unchanged prefix is not rewritten.

The active database is `~/.crystal/sessions.db`; JSON sessions remain in
`~/.crystal/sessions/<id>.json`. `config.json` selects `sessionStorage`
(`sqlite` by default or `json`) and `searchAllSessionStorages` (false by
default). Reads search the selected backend only unless the latter is on; a
duplicate id resolves to the copy with the newest `UpdatedUtc`. Writes always
go to the selected backend. `crystal sessions convert` uses Engine's
`SessionConverter` for selection, validation, and copying. Source SQLite
reads use a read-only connection and a per-session snapshot. Schema 3 reads
legacy transcript rows directly. Real conversion takes the per-id locks
for both Homes, then commits each destination separately. SQLite checks
for a duplicate inside its write transaction and JSON uses a no-replace
move when overwrite is disabled. Engine checks parent and child attachment
metadata and bytes and stores referenced local media in the destination Home
before committing the session. Dry runs validate without taking session
locks or saving. The executable owns progress, summaries, and signal
handling. The CLI and JSON file format are described in
[Session storage formats](docs/session-storage.md).

SQLite uses WAL, a 30-second busy timeout, and `synchronous=FULL`. The
host creates missing database files exclusively. A process-wide gate covers
creation through descriptor disposal, including the file check for read-only
session queries. This keeps the creator from closing a descriptor while
SQLite holds POSIX locks on the same database in that process. SQLite opens
existing files itself. Session locks remain
per-id OS file locks under `sessions/`. Each normal session operation checks
the schema on its own connection so replacing the file cannot reuse an earlier
check. Version zero requires an empty SQLite schema. Unsupported versions and
nonempty unversioned databases are rejected before switching to WAL. Creation
and upgrades recheck the schema under SQLite's immediate write transaction.
Schemas 3 through 7 upgrade transactionally to schema 8 by adding any missing
TranscriptContentParts, ReasoningTotals, SessionMetrics and Activities tables and the
Source and Category columns on Sessions.
Conversion reads earlier supported schemas without upgrading them.
The upgrades are documented in [Session storage formats](docs/session-storage.md).
The native SQLite
package is pinned because its Linux x64 and ARM64 builds require glibc 2.28;
the provider's default native package requires glibc 2.34. Before release,
database operations must be exercised on every supported Linux target.

`Files` owns the internal, provider-neutral reference index in
`~/.crystal/references.db`. The database opens on demand and is separate
from both session backends and session exports. The key is SHA-256 of the
integer content hash algorithm ID, length-prefixed content digest,
length-prefixed UTF-8 adapter, endpoint and authorization scope, and the
upload profile digest, in that order. The cache stores
`ContentHashAlgorithm` and `ContentHash` separately. Content digests can
use the fixed-length SHA-2 or SHA-3 variants, or SHAKE128 with at least
32 bytes of output and SHAKE256 with at least 64 bytes. The digest encoding
includes the output length. The adapter, normalized endpoint, stable
authorization scope, and upload profile are inputs from the eventual caller.
How a caller determines credential scope is open. The database stores
neither local file bytes nor upload-session state.

`RemoteFileReferences` stores an opaque handle of at most 64 KiB, the
content size, a random entry token, and UTC times for recording, known
remote expiration, and the local reuse deadline. Lookup applies the reuse
deadline, and invalidation compares the observed entry token.
`RemoteFileUploadLeases` uses a random token and a deadline per lookup key.
Claiming a lease checks for an existing reusable entry. Publishing checks
the live lease and replaces the reference and releases the lease in one
transaction. Renew and release compare the lease token. Expiration cleanup
removes local cache records and leases, and opening the cache runs it, so
expired rows from earlier processes do not accumulate.

EF Core maps the cache tables and generates their schema. The cache uses
the current schema with no version or migration history. Opening compares
the SQLite definitions with the current EF Core model and atomically resets
mismatched cache tables. An unrelated database object causes opening to fail
before the cache can modify the schema. Changes to the meaning of an otherwise
readable key or handle must explicitly clear affected entries.

`CrystalCode.Engine.Files` owns provider-neutral request preparation.
`IAttachmentContent` exposes the length, SHA-256 digest, and an independent
read-only stream over already authorized, validated bytes. For a saved attachment,
`AttachmentBlobStore.ReadAttachment` enforces the request and media-store size
limits, verifies the digest and MIME, and lets preparation read from the
verified buffer without creating a temporary file. Missing or invalid media
yields no content. Authorization comes from the attachment's session or the
caller, since a digest only identifies bytes.

For an attachment read from a mutable source, `AttachmentSnapshot` copies
the authorized stream to a bounded temporary file with owner-only permissions
where supported and hashes the copied bytes. The caller validates the format
against that same content and disposes the snapshot after the request and any
replay. Upload callbacks receive a read-only stream and a cancellation token.
The first snapshot in a process also deletes `crystal-attachment-*.tmp` files
older than 24 hours that a crashed process left in the temporary directory.

`FileReferencePreparation` accepts ordered attachment preparations and
sends only after all have succeeded. A caller can supply inline content or
request resolution of an opaque provider reference. For a trusted scope it
uses the persistent index, renews the upload lease while the callback is
running, and publishes only a ready reference with a persistable handle and
usable reuse deadline. A missing scope bypasses persistent reuse. Cache
decode failure invalidates the observed entry. When a provider identifies a
missing or expired remote reference, invalidation targets only the observed
entry token, including after a stream has exposed its first event. A send
can replay once before any response is exposed. The replay prepares
attachments again. Before sending, preparation checks each remote reference's
known expiration, since a later slot's upload can outlast an earlier slot's
reference. An expired slot is invalidated and prepared again once, and a
replacement that is already expired fails preparation. Preparation failures stop the send. Caller cancellation
takes precedence over a concurrent preparation failure.

The in-process `IChatClientFactory.CreateMultimodal` overload receives a
Home-scoped `MultimodalFileRequests` service. The default overload delegates
to the existing factory path, and disk plugins use their existing Crystal
client contract. An opted-in client supplies ordered `FileRequestAttachment`
slots and the sender for the encoded references. The Engine owns the cache
and opens it only for a trusted persistence scope. Clients still implement
Crystal's multimodal chat contract. A provider may report an identified remote
slot with `RemoteFileReferenceMissingException` after a failed send. Other
provider send errors keep their original exception. Attachment preparation
failures carry the slot and original cause in a separate exception. Session
retry treats those failures and unresolved missing references as final for
the attempt. Its surfaced details omit raw upload errors. A stream may replay
only before it exposes its first event, including usage or metadata. The
failed enumerator is disposed before replay. The final expiration pass starts
again when any slot is replaced. Official Gemini, Anthropic, and OpenAI
Responses Files API clients share this service across descriptions and
session requests. Connections derives the scope from protocol, endpoint,
and an HMAC-SHA256 of provider name, organization, project and ordered
effective headers keyed by the API key. The upload profile hashes the
format version, lifetime and MIME type. The store receives only digests,
public endpoint identity and validated file IDs or Gemini resource paths.
Gemini reconstructs the URI on the fixed official origin. Cached handles
must pass the same ID validation as upload responses.

Uploads stay request-owned until SQLite commits a ready reference.
FileReferencePreparation then invokes OnPublished to remove the file from
the request cleanup list. A missing expiry or less than five minutes of
remaining validity prevents publication. Reuse stops five minutes before
the earlier of the reported expiry and the local lifetime limit. Published
files expire remotely, including after failed inference or cancellation.
A cache miss never authorizes access to local content, and a hit still
requires authorized bytes.

### CrystalCode.Server

The HTTP front end behind `crystal server` and `crystal web`: ASP.NET Core Minimal API endpoints
and server-sent events on Kestrel, authentication and scopes, the explicit
wire mapping, the interaction broker, the event log, and the host that wires
`SessionRunner` to HTTP. One process hosts one active session. It holds no
product logic and no HTML. The executable's `Commands/ServerCommand` and
`Commands/WebCommand` parse the command
line, resolve the token, and hand off to it. The protocol is in
[docs/server.md](docs/server.md).

| Folder | Owns |
| :--- | :--- |
| `Hosting` | `CrystalServer` (Kestrel, startup, the listening line, warnings, shutdown), `ServerSession` (launch, the live `CodingSession`, `SessionRunner`, close), `ServerOptions`, `WebOptions` (web mode: the fixed `/api` base, the front end directory, the SPA fallback), `ServerRuntime`, `ListenAddress`, the discovery file, `ClientRegistry`, and the `clientRequestId` ledger |
| `Security` | `AccessGuard` (Host and Origin checks, CORS and exposed headers for listed origins and, in web mode, the page's own origin; bearer tokens, stream tickets, failure rate limit, and in web mode no token outside the API prefix; the lists come from `--allow-*`/`--expose-header` and the `server` section of `config.json`), `TokenStore` (hashed process-local tokens), scopes and the scope of each `SessionVerb`, problem responses |
| `Events` | `EventHub`: the session observer that numbers, serializes, buffers, and fans out events and owns the `SessionState` reducer |
| `Interactions` | `InteractionBroker`: approval, question, trust, session, and child prompts as interactions with validated answers |
| `Wire` | `WireWriter`, `WireEvents`, `SnapshotWriter`: every wire field written explicitly |
| `Endpoints` | Route groups for input and modes, images, quick prompts, side questions, children, export, interactions, tokens, and the event stream; `WebEndpoints` adds `/config`, the API 404, and the front end files through a `PhysicalFileProvider` rooted at the web directory (it refuses paths outside the root and hides dot-prefixed, hidden, and system files) |

Under the EventHub lock, SessionState uses the injected monotonic clock for
whole parent turns and counts completed parent tool results. ProgressClock
tracks the current phase independently. The final turn duration is captured
once for both the event and subsequent snapshots. Neither metric depends on
the retention of the event log.

### CrystalCode.Server.Tests

Server tests against a real Kestrel listener on a loopback port and a scripted
model, the parity guards, the secret-leak test, and the dependency guard.

### CrystalCode.Bridge

The ACP front end behind `crystal bridge`: newline-delimited JSON-RPC 2.0 on
the raw stdin and stdout streams, the explicit ACP wire mapping, prompt
content blocks, and the host that wires `SessionLauncher` and `SessionRunner`
to one ACP session. One process hosts one active session. It holds no product
logic and never serializes an engine record by reflection. The executable's
`Commands/BridgeCommand` parses the command line, points `Console.Out` and the
Spectre console at stderr, maps SIGINT, SIGTERM, and SIGHUP to shutdown, and
hands off to `CrystalBridge.RunAsync`. The protocol and its phases are in
[docs/bridge.md](docs/bridge.md).

For opens that defer startup updates until after the response, Bridge queues
the held updates before handling requests against the new active session.
This keeps command updates ahead of the response even when the client sends
a prompt as soon as it receives the session id.

Bridge reads the standard `clientCapabilities.subagents` flag for child
session routing and `clientCapabilities.plan` for checklist operations.
`session/set_title` runs the live topic setter through `SessionRunner` and
requires a conversation so the title can be saved before the reply.
For saved sessions `SessionStore` uses the per-id lock and updates the
backend that supplied the record, preserving its timestamps. Listing and
renaming use the same Home and storage selection as launch.

`SessionLauncher` reads authentication status using the launch provider
and model overrides, local provider definitions, and credential stores.
The snapshot contains readiness and provider labels. Bridge writes the
ACP response and checks for changes while the initialized connection is
open. Responses and updates share one snapshot in output queue order.
The check performs no remote calls and does not initialize Home.

Which session options a client sees as config options is operator
configuration, not engine behavior. `BridgeHostSettings` (Engine
`Configuration`, read and written by `DiskSettingsStore` as the `bridge`
section of `config.json`) holds the `customConfigOptions` switch and the saved
id list, and the engine's option catalog is unchanged. `BridgeCommand`
resolves a flag, then the saved list while the switch is on, then the built-in
default, into the expanded id list on `BridgeOptions`. Bridge filters by id
at the wire (`SessionUpdates`, `BridgeAgent`) and never edits the catalog.
A hidden option is refused as `-32602` over ACP and stays a slash command.
The same section holds `workspaceTrust` (default off): whether Bridge asks
before entering an untrusted directory. `BridgeCommand` resolves
`--workspace-trust`, then that value, and hands the result to the launcher
as `SessionLaunchOptions.WorkspaceTrust`, so the engine's trust checks, also
inside the session, follow it. The terminal's top-level `workspaceTrust` is
not read for Bridge. Like `server`, the section is never written by a
command line.

| Folder | Owns |
| :--- | :--- |
| `Transport` | `JsonRpcConnection` (one reader, one ordered writer, concurrent requests, `$/cancel_request` both ways, parse and batch errors), the error codes, `JsonRpcException`, and request field readers |
| `Hosting` | `CrystalBridge` (the public entry), `BridgeOptions` (with the offered option ids), `BridgeAgent` (`initialize`, `auth/status`, `session/new`, `load`, `resume`, `fork`, `list`, `prompt`, `cancel`, `set_title`, `set_mode`, `set_config_option`, `close`), `BridgeSession` (the live `CodingSession`, `SessionRunner`, the front-end contracts as forms, held updates, the ACP id that survives `/clear`, the `SessionState` behind `_crystal/snapshot`, child approval routing), `Extensions` (every `_crystal/*` method), `ReportCapture` (structured values for report requests), `ClientFeatures`, `LaunchTrustPrompt` (trust before a session exists), `SessionSetup`, and `TurnTracker` (which engine turn a prompt waits for, faults, clears) |
| `Prompts` | `PromptContent`: content blocks to submitted text, image attachment through the engine, file image links through `TryAttachImageFile`, and mention lines |
| `Wire` | `SessionUpdates` (events to `session/update` and `_crystal/*` notifications, compaction updates, archive replay, with the mapped, notified, and deliberately unmapped lists), `ChildUpdates` (subagent sessions for a client that opts in, the parent `task` call otherwise), `CrystalWire` (extension values with the server's field names), `CatalogWire` (the model, Agent, skill, MCP, plugin, and background task results), `ToolCallWire`, `PermissionWire`, `TurnWire`, `ConfigWire` (config options and legacy modes from `SessionOptionsChanged`), `FormWire` (elicitation forms and answers), `McpServerWire` (client MCP servers as session definitions), `SessionList` |

### CrystalCode.Bridge.Tests

Bridge tests over in-process pipes with a scripted model, the parity guards,
the secret-leak test, and the dependency guard.

### CrystalCode.Display

The terminal UI library. Owns the alternate-screen frame, input routing,
composer, transcript viewport, markdown paint, and queue card. Spectre
widgets are rasterized into frame rows. `AnsiConsole.Live` is not the
session shell. Terminal.Gui is a parked package reference for
supply-chain review and is not called. The host loop stays in this
assembly's shell types; a later migration to Terminal.Gui would replace
that loop inside this project only.

Committed transcript entries may carry a Spectre `IRenderable` alongside a
plain-text fallback. The display engine measures the widget at the current
transcript width when its cache is rebuilt, so tables, grids, panels, and other
high-level components participate in resize, scrollback, and repaint like
text. Non-interactive output renders the same widget directly. The shell
progress region owns transient indeterminate progress and elapsed time;
static command reports remain committed transcript widgets.

Terminal `PursuePage` owns the live inspector's stable check-id selection,
follow-latest state, cached unstyled detail rows, and independent detail
scroll. It draws `PaintLine` frames using existing theme tokens and
`TranscriptScrollbar`, side by side from 100 columns and stacked below.
`SessionProjection` forwards parent `PursueChanged` even when a child has
focus. `SessionRenderer` paints the page in its existing polling loop,
reserves footer rows for progress and navigation, and keeps the parent
composer, transcript, and stream in place. Parent activity uses a separate
progress chrome while a child has focus, preventing child progress from
being shown as pursue activity. Modals suspend the page without discarding
its selection or scroll. F9 and terminal-only `/pursue view` are intercepted
in the renderer; `SlashOptionMap` adds that completion only for the terminal.
Pause/resume keys return ordinary slash input to the host, never invoke
execution directly. No engine command, event, or protocol is added.

Plugin syntax paint uses Display-owned `SyntaxSpan` values and a cache lookup
callback on `MarkdownRenderer` and `TranscriptLog`. Display never references
plugin or engine contracts. The terminal host adapts validated engine tokens
and owns asynchronous scheduling, cache lifetime, and repaint requests.

### CrystalCode.Display.Tests

Display tests: layout, chrome, input decoder, scroll policy, composer, paint,
transcript log, queue card, and the dependency guard. Does not reference the
host executable.

### CrystalCode.Providers

Model adapters. Each adapter implements `IChatClient` and, when the provider
can stream, `IStreamingChatClient`. Image-capable adapters additionally
implement `IStreamingMultimodalChatClient`. Provider options, wire DTOs, and
transport exceptions stay in this assembly. No tools, no UI, no home-directory
layout.

### CrystalCode.Connections

Binds engine settings to the Providers adapters. Owns the built-in provider
catalog and vendor default values, and one client factory and plugin per
built-in protocol (`ConnectionsHost` registers them). Every built-in
factory builds its inference `HttpClient` through `ProviderCredential`
(`CredentialHttp`). It places the integration handler between the
session's response and request raw hook handlers. The adapter skips its key header
for account logins because the key is empty. A factory that
does not override the credential overloads refuses a handler instead of
dropping it. A model's optional `responses` object (`ResponsesRequestSettings`)
sets `systemAsInstructions`, `includeEncryptedReasoning`, and `omitMaxOutputTokens`
for endpoints whose request shape differs. Omitted switches default to
`false`, `true`, `false`, except that a request carrying an integration handler
defaults the first and last to `true`, because an account endpoint rejects
system message items and the output token cap. It holds no UI, no `~/.crystal` layout, and no login
flow.

The Gemini Files API transport also lives in Connections. It starts a
resumable upload against the official Files API and sends the authorized
snapshot to the official HTTPS upload URL with known length and MIME type.
Only start and metadata requests receive the API key. The transport
disables redirects and keeps chat header overrides off upload requests.
Finalize and metadata responses are bounded. Starting the upload,
sending the bytes, and waiting for `ACTIVE` each get their own deadline of the
configured request timeout. The byte transfer also gets time for the file at
1 MiB per second when that is longer, and the transport has no client-wide
timeout, so a large file is not cut off by a budget sized for a chat request.
The chat adapter then encodes the URI in `fileData`. A temporary metadata GET failure is retried
up to three times consecutively with backoff and any longer `Retry-After`
delay, within the deadline of that phase. The same retry applies to the
missing-file confirmation, which has its own deadline. A successful pending response resets
the retry count. A processing failure or indeterminate upload outcome
stops before inference. The description limit for this path
is 2 GB for audio or video and 50 MB for documents. Gemini still enforces
its model-specific duration, page and context limits. A generation 403 or 404
only replays when the authoritative file metadata endpoint also reports that
the specific upload is missing: Gemini answers a deleted or expired file with
403 `PERMISSION_DENIED` as often as 404. The adapter attempts to delete failed
uploads and request-owned files on exit. Published references use
Gemini's 48-hour lifecycle. Description tools use fixed messages for
credential or permission rejection, quota or rate limiting, and upload or
processing timeouts. The provider response body and raw exception details
are kept out of those tool results.

The Anthropic Messages and OpenAI Responses transports submit multipart media
and documents to the official `/v1/files` endpoint with a configurable
expiry. The adapter deletes unpublished IDs on exit and replays a rejected
request only when a metadata check confirms a missing ID or an expired
Anthropic file before the first stream event. Other inference failures retain
HTTP status, retry delays, recognized error codes, and transport causes. The
error shown to the operator omits the provider response text.
Anthropic encodes `document.source.file_id`; Responses encodes
`input_file.file_id` and checks the combined known document size before
upload. The codecs recognize a request-owned source by object identity.
The transport carries only provider authentication and the OpenAI project
and organization routing headers used by inference.

For the official OpenAI Responses endpoint, `systemAsDeveloper` defaults to
true for account and API-key providers when neither system format switch is
set. Other endpoints default it to false. An explicit
`systemAsInstructions` selects the existing format unless
`systemAsDeveloper` is explicitly true. Both codecs serialize system messages
as developer messages at their existing positions in `input` when enabled,
making leading instructions eligible for prefix caching on supported models.
The switch is independent of sampling and reasoning options.

Official account-backed Responses calls use SSE for complete and streaming
operations. A complete call consumes the terminal response internally and
returns one result to callers such as approval review and compaction.
On the official OpenAI endpoint, Connections resolves the model's
`responses.promptCacheKey` for API keys and the `chatgpt` integration.
Numeric GPT-5.6 and newer model ids (including suffixed variants) default
to automatic routing without a key. Earlier models and unknown aliases
default to a stable key. Explicit booleans override this policy.

ChatGPT enables `responses.sessionAffinity` by default. The defaults for
`responses.turnAffinity` and `responses.clientRequestId` follow that switch.
Either can be overridden independently. API keys allow explicit opt-in to
request IDs. Session and turn headers are restricted to ChatGPT.

The engine supplies an opaque identity for each main turn and each child
invocation. Auxiliary calls have none. Responses forwards this identity
as an HTTP request option when turn affinity is enabled. The ChatGPT
authentication handler remembers the first valid `x-codex-turn-state`
from a successful official Responses inference for that identity and
login subject. It echoes the value unchanged on later attempts, including
401 retries for the same login. A subject change clears the route.
The handler holds turn identities weakly. No route enters saved history,
usage reports, token counting, or another turn.

The engine captures provider-neutral request context when the adapter starts
a request. It supplies the current session id, the parent id for child
requests, and a sink for per-request usage. A resumed conversation keeps
its id. Clearing or forking the conversation takes the newly allocated id.
An auxiliary request uses its own scope within that conversation. Client
factories can accept the context through the existing factory contract.
Responses owns the wire mapping and parsing. With session affinity enabled,
`session-id` uses the parent id for a child and the session id otherwise,
`thread-id` identifies the current conversation. Child threads derive their
wire identity from both the parent and child ids, so forked children keep
their saved ids but use distinct routes, including for auxiliary calls.
When enabled, `x-client-request-id` is fresh on each attempt, including the automatic
authentication retry. With the cache key enabled, `prompt_cache_key` uses
the same affinity value as `session-id`. Existing explicit HTTP headers
take precedence over generated headers. Custom endpoints retain their existing request shape and transport defaults.

### CrystalCode.Authentication

Authentication integrations. It ships no provider definitions: an operator
declares each account provider and its models in `providers.json`. An
integration implements the engine's
`IAuthenticationIntegration`: it validates a provider definition, runs its own
login through `ILoginInteraction`, and returns a `DelegatingHandler` that
attaches a valid token, refreshes it, and retries once after a 401. The first
integration is the ChatGPT account. It holds no console code and no storage
layout; the engine hands it an `AuthenticationCredentialStore` view for its
provider name.

### CrystalCode.Searching

The dependency-free contract for a single web search. It defines
`IWebSearchBackend`, `SearchRequest`, and `SearchException`. Engine owns tool
arguments, credential lookup, backend selection, fallback, and output limits.

### CrystalCode.Searching.Providers

First-party implementations of `IWebSearchBackend`. Each service has its own
namespace and owns its endpoint defaults and overrides, credential header,
request fields, and response mapping. `SearchProviders` creates individual
adapters. The HTTP transport shares a 25-second deadline and a 512 KiB response
limit. Transient network failures and HTTP 429 or 5xx set
`SearchException.CanFallBack`. The MCP JSON-RPC envelope and REST JSON
handling are shared. REST adapters and Parallel render normalized results in
the same format. Exa and Jina pass through the MCP result text. Engine passes
the resolved credential to each call.

The executable's `HostLaunch` composes the list in this order: Parallel,
Exa, Tavily, Bocha, Perplexity, Jina, and Firecrawl. The first entry is the
default. Engine uses the remaining entries in that order when fallback is
enabled without a custom list. The validated launch uses the host factory
when creating each `CodingSession`.

`CrystalCode.Searching.Providers.Tests` guards the assembly boundary and
checks request bodies, response mapping, endpoint overrides, and response
bounds with scripted HTTP. A loopback test checks redirect behavior.
`CrystalCode.Tests` checks the shipped order and verifies that `crystal run`
offers built-in web search with plugin discovery disabled.

### Provider authentication

A provider definition has `type`: omitted, `default`, or `key` use the API key
path (environment, `apiKey`, then `credentials.json`); `authentication` names
an `integration` and an inference `protocol`, and must list its own `models`.
An unknown `type` is a configuration error. Engine resolves a provider to a
`ProviderCredential`: an API key, or for `authentication` the saved login
plus the integration's handler. Resolution at startup, `/model`, and launch
only checks that a login exists and never touches the network. A client
factory that receives a handler builds its `HttpClient` around it.

Tokens live in `authentication-credentials.json` in Home, keyed by provider
name, as opaque JSON owned by the integration, written atomically with
owner-only access and listed as a credential path for the file tools.
Refresh is serialized across processes with a lock file beside it, because
refresh tokens may rotate. Tokens never appear in logs, diagnostics, events,
or command lines. An integration validates its configured `baseUri`
against the authorized resource. A loaded raw hook can replace the final
inference URI and credentials after authentication. `crystal login` and `/login`
exist in the terminal only. `/login` and `/logout` are engine verbs that run
`AccountSignIn`; `/login` needs `SessionFrontEnd.OpenLinkAsync`, which only
the terminal, Server, and Bridge supply (each through its own
`CreateLoginInteraction`: a popup, a `login` interaction answered with the
pasted address, and an `elicitation/create` form). Neither Server nor Bridge
opens a browser, and the pasted address, which holds a one-time code, is
never logged, replayed, or put in a snapshot. Server classifies both verbs
as admin. `crystal run` uses a saved login, and a missing one is
an error, never a prompt; a server or bridge session with no login reports
it as a refusal until a client signs in. `/login <provider> [--no-browser]` and `/logout <provider>` take one
provider name; a bare command shows the account providers and their state as
a document card (`DocumentWritten`, a table) and never signs in or out.
Completion lists every account provider for `/login` (with `--no-browser`
nested under each) and only signed-in ones for `/logout`, with `Signed In` or
`Signed Out` as the help; the menu is rebuilt after each sign-in and
sign-out. The front end supplies the sign-in surface through
`SessionFrontEnd.CreateLoginInteraction(provider, openBrowser)`; one that
leaves it null (Server, Bridge) refuses `/login`. The terminal draws
`LoginPopup`: one card with the steps, the link on its own line, and a paste
field that is live at once. It closes by itself when the browser answers
first. Esc cancels, and so does Ctrl+C, because `CodingSession.TryInterrupt`
cancels a waiting sign-in before anything else; either ends with the note
`Signing in was cancelled.` and frees the next `/login`. A pasted answer that
is not an http or https address is asked for again. The sign-in gives up
after five minutes. Logout asks the integration to end
the remote session, deletes the saved login, and reports when the service
did not confirm. A disk plugin supplies an integration with
`IPluginAuthentication` (`CrystalCode.Plugins.Authentication`), which the
engine serves through `DiskAuthenticationIntegration`: the plugin sees
`PluginAccount` facts, an `IPluginVault` slot, and an `IPluginLogin` surface,
never an engine type, and the integration it returns is found after the
first-party ones, so it cannot replace one. The plugin's client factory
receives the handler in `PluginClientRequest.Handler` with an empty key.
`crystal login` and `crystal logout` load only home plugins, and only for an
integration that is not first-party.

A disk plugin supplies a search provider through the plugin SDK's
`IPluginSearchBackend` contract. `DiskSearchBackend` adapts it to
`IWebSearchBackend`, passes cancellation through, and maps a
`PluginSearchException` to a `SearchException` with the same message and
fallback flag. Unexpected exceptions become a generic failure naming the
plugin. `CodingSession` lists first-party backends ahead of plugin backends
and reserves first-party names.

### CrystalCode.Tests

Terminal host tests: session renderer, event-to-slash-option mapping, status
and tool-list widgets, tool-call and progress text, transcript replay, the
session picker, approval cards and keys, the image-marker contract with
Display, and `crystal run` against a scripted model.

### CrystalCode.Providers.Tests

Provider adapter tests. One folder per vendor, mirroring
`CrystalCode.Providers`. Does not reference the host executable.

## Namespace ownership

Root identifier is `CrystalCode`, matching the existing solution. Folder
path under a project root equals the namespace after the project name, so
engine namespaces read `CrystalCode.Engine.Sessions` and so on.

CrystalCode (executable):

| Folder | Owns |
| :--- | :--- |
| `Commands` | Spectre.Console.Cli commands. Bare `crystal` stays the terminal. `space` opens the operator space under the data directory. `run` is the headless task command. `server` resolves the server token (`ServerTokenSource`) and signals (`ShutdownSignals`) and starts `CrystalCode.Server`. `web` is the same command through the shared `ServerCommandSettings`, with `--api-base` absent, `--spa-fallback` added, and the front end directory taken from `CrystalHome.WebDirectory`. `bridge` captures the raw stdio streams, rebinds console output to stderr, registers signals, opens the optional `--debug` sink (stderr or an appended file), and starts `CrystalCode.Bridge`. `version` prints the build identity. `login` and `logout` run `AccountSignIn` for one account provider with a console `ILoginInteraction` (`Terminal/ConsoleLoginInteraction`, `Terminal/BrowserLauncher`) |
| `Run` | Unattended front end for `crystal run`: plain, rich, or JSON Lines output, denied operator prompts, unsupported questions, and exit codes. Overrides and launch preparation come from `CrystalCode.Engine.Launch` |
| `Terminal` | Host loop, event projection, session renderer, status and tool-list widgets, progress and tool-call text (`ToolCallText` reveals hidden characters in the engine's `ToolCallSummary`), transcript replay, session picker, question overlay, startup trust and resume prompts (`StartupPrompt`), slash-option mapping |
| `Terminal/Approvals` | Approval prompt, card, diff preview, and keys |

CrystalCode.Engine (namespaces below are relative to `CrystalCode.Engine`):

| Folder | Owns |
| :--- | :--- |
| `Configuration` | Loaded options, defaults, web search backend order, thinking and mode labels, display-case helpers |
| `Events` | Immutable session events, observer interface, chrome and preference snapshots |
| `Home` | `~/.crystal` paths, shared file I/O, and session, access, and prompt storage |
| `Home/Settings` | `DiskSettingsStore`, `config.json` documents and mappers, and `Interfaces/ISettingsStore` |
| `Home/Providers` | Provider catalog files, endpoint options, and provider and model documents |
| `Launch` | Launch options a front end received (`SessionLaunchOptions`), in-memory overrides (`SessionLaunchOverrides`), `--allow-read` / `--allow-write` rules (`SessionLaunchAccess`), and `SessionLauncher`, which resolves the workspace, resume target, trust, prompt attachments, and mode before a session exists |
| `Sessions` | Session (`CodingSession`), topic naming (`TopicNaming`), side-question state and streaming (`SideQuestionThread`), settings commands that each take the session through a narrow host interface, with one shared `ISettingsHost` (`ReviewerCommands`, `CompactionCommands`, `ResourceModelCommands`, `TopicCommands`, `PursueSettingsCommands`, `PreferenceCommands`, `OperatorSettingsCommands`), `/access` (`AccessCommands` with its `IAccessHost`), side-model status and completions (`ReviewerStatus`, `ReviewerCompletions`, `SideModelStatus`, `SideModelCompletions`), and the shared side-model resolution (`SlotSelection`, `ThinkingSelectionResolver`, `SideModelPicker`, `SideModelCatalog`, `SideModelSelectionFlag`), transcript, ledger, streaming turn, slash commands and completions, chat client lifetime, status, usage, and tool-list text, the input loop for front ends without a frame loop (`SessionRunner`), the front-end-neutral reducer (`SessionState`, `SessionSnapshot`, `LiveRound`, `ChildSessionFold` in `Children`), front-end contract (`SessionFrontEnd`, `ISessionChooser`) |
| `Sessions/Interfaces` | Session contracts such as `ISessionChooser` |
| `Sessions/Arguments` | Slash-command argument parsers (`*Arguments`) |
| `Sessions/Catalogs` | Catalog entry and report records for agents, MCP servers, models, plugins, skills, and tools |
| `Sessions/Children` | Child Agent execution and the child session store and fold |
| `Sessions/Exports` | `SessionExporter` (shared format selection and rendering, slash-command arguments, path resolution, and file output), transcript and JSON renderers, and prompt template export |
| `Sessions/Transcripts` | Transcript document, codec, and multimodal transcript |
| `Approvals` | Risk, authority, grants, policy, review transcript |
| `Approvals/Interfaces` | Prompt and reviewer contracts |
| `Compaction` | Window accounting and summary substitution |
| `Catalog` | Plain-text column padding shared by inventory reports (`AlignedRows`). Not a model, tool, or plugin catalog |
| `Tools` | Workspace fence and built-in `ITool` types |
| `Tools/Shell` | Foreground Bash, background commands, task registry, and bounded logs |
| `Tools/Todos` | Todo storage, records, and read and write tools |
| `Tools/Resources` | Resource viewing and description tools, format validation, and side requests |
| `Tools/Questions` | Question tool, request and response values, and `Interfaces/IUserPrompt` |
| `Tools/Web` | `websearch`, `webfetch`, the search fallback chain, and the HTML-to-text and HTML-to-Markdown converters |
| `Tools/External` | Operator tool sets (`tools.json`), exec and isolated `ITool` / `IMultimodalTool` loaders, and host-context dispatch |
| `Prompts` | Caller-owned system text. Built-in Work and Plan identify the assistant as Crystal Code |
| `Modes` | Operator-defined custom modes: `modes/<name>` discovery, tool selection, prompt composition, and launch-name validation |
| `Notifications` | Operator notification: `OperatorNotifier` runs the `operatorNotify` command or plugin notifier, `PluginNotifierAdmission` and `PluginNotifierSet` hold plugin notifiers, and `NotifyingApprovalPrompt` and `NotifyingUserPrompt` wrap the front-end prompts so every operator wait reaches it |
| `Formatting` | Operator-configured file formatting: `FormatterSettings` and `FormatterEntry`, `FileFormatter` (matching, the command runner, the plugin runner, line endings), and plugin formatter admission |
| `Skills` | OpenCode-compatible `SKILL.md` discovery and catalog |
| `Plugins` | In-process registry and built-in contributions |
| `Plugins/Interfaces` | Contribution contracts |
| `Authentication` | Integration contract, login interaction, credential store, and the access resolver for `authentication` providers |
| `Version` | Build identity for `crystal version`: product commit, Crystal commit, compiling SDK, compile configuration, host runtime, and host operating system. Two plain-text sections |

CrystalCode.Display:

| Folder | Owns |
| :--- | :--- |
| `Input` | Decode ReadKey bursts into keys, paste, and wheel events |
| `Shell` | Alternate screen, painter, layout, key burst, scroll policy, status and progress chrome, full-screen resume picker |
| `Composer` | Prompt buffer, keys, slash picker |
| `Cards` | Queue overlay |
| `Transcript` | Viewport log, role cards, sequential fallback |
| `Paint` | Markup, markdown, theme, wrapping |

Quick prompts keep the same dependency direction: Engine Home owns
`QuickPromptStore`, bounded UTF-8 file reads, validation, and immutable catalog
values; Display Composer owns the isolated quick-prompt picker and preview. It paints a full-screen frame itself from `PaintLine` rows, without Spectre widgets: from 100 columns the list sits beside the preview, and below that the preview is stacked under the list. Each of the two areas has its own `TranscriptScrollbar`, shown only while that area overflows. A list row is the name followed by the first non-blank line of the body in `muted`; a broken entry shows its reason in `warning`. Arrows move the selection; PgUp/PgDn and the wheel scroll the preview.
The terminal maps catalog values, routes F6 and a bare `/quick` only outside
modal prompts, and inserts Fill at the current composer cursor. Engine
`SessionVerb.Quick` handles `/quick` and `/quick list` as a `DocumentWritten`
catalog report with the directory, names, and disabled reasons.
`/quick send <name>` uses the entire remaining name, including spaces, to select an entry;
`/shortcuts` aliases all forms. Send uses
`CodingSession.SubmitQuickPromptAsync`, bypasses slash parsing, and never
consumes pending or composer draft images. Ordinary queued submissions bind
pending images at enqueue time so later quick sends cannot steal them. Quick
queue entries do not request cancellation after tools; explicit queue release
and ordinary follow-ups retain their existing interrupt behavior.

Bridge submits slash commands through `SessionRunner` to the same engine
path. A quick send waits for the turn that consumes it, including while
queued. The client displays its submitted slash command; Bridge does not echo
the expanded template live. Archive replay carries the expanded user text.
Without notices, `NoteWritten` from a prompt origin becomes agent report text;
background notes and retries still require notices. Before engine submission,
Bridge refuses side questions and full child inspection without extension
notifications, resume pickers without forms, child pickers without forms, and
the terminal-only editor. Explicit resume ids remain available; explicit child
ids require extensions. These checks do not change parent `task` progress or
the dedicated extension methods. Bridge filters its command completions to
match these capabilities. See [docs/bridge.md](docs/bridge.md#slash-commands).

The full-screen editor is terminal-only. Display Composer owns
`FullScreenEditor`, which edits an isolated `ComposerBuffer` seeded from the
composer draft, including the attachment insertion positions. F8 and a bare
`/edit` open it outside modal prompts, the side question, and child views.
F8 or Ctrl+S copies the draft back into the composer without sending it. Esc
and Ctrl+C discard it. In the editor Enter, Tab, and `?` are text. The wheel and PageUp/PageDown move the cursor by visual rows and the window follows it; the border is rebuilt to the full width on every paint, so scrolling never changes it. The engine
only maps `SessionVerb.Edit` to a note for other front ends.

Provider types live under `CrystalCode.Providers` plus one folder per wire
family (`DeepSeek`, `OpenAI`, `Responses`, `Anthropic`, `Gemini`, and `Ollama`). Shared
OpenAI-compatible Chat Completions request and stream parsing lives in
`Compatible`. Shared direct-HTTP lifecycle and SSE framing for Responses and
Messages, Gemini GenerateContent, and Ollama Chat lives in `Protocol`; each
wire codec still owns its request and event semantics. Gemini uses SSE and
replays signed response parts so function calls retain thought signatures.
Opaque reasoning state is provider-owned: an adapter replays state only in
its own format. A block it cannot replay keeps its readable text instead
of failing (assistant text, or the protocol's readable reasoning field
where it has one).
Responses preserves the provider's assistant message phase next to its
message using an opaque state item with no readable content. Its codecs
restore `phase` on the corresponding message in the next request.
Ollama uses JSON lines and native `tool_name` results. Anthropic Messages
marks prompt-cache breakpoints (`cache_control: ephemeral`) on the last
system block and the last message content block of every request, so the
tool definitions, the system prompt, and the conversation prefix written by
the previous round are read from the provider's prompt cache; the multimodal
codec keeps the message breakpoint when image expansion splits a marked text
block. Official ChatGPT account Responses can send affinity and a prompt
cache key as described above. The remaining adapters rely on their
providers' automatic prefix caching. Chat Completions, Responses, Anthropic Messages,
Gemini, and Ollama map an `error` payload, an event whose `type` is `error`,
and a JSON body returned where an event stream or JSON lines were expected to
provider faults carrying the provider code and message. Gemini uses
`error.status` when `error.code` is a number. A non-streaming JSON response
with an `error` payload maps the same way even when the HTTP status is 200.
Anthropic Messages reports uncached input, cache writes, and cache reads as
separate counts. The adapter sums them into the one input count Crystal
exposes, because the session reads that count as the prompt size. A usage
figure the endpoint did not report is absent, never zero, and an event
stream without any usage emits no usage event. A stream may report usage
more than once; each report is a cumulative snapshot of the attempt and the
latest reported value wins for each field. Chat Completions and Gemini
retain usage fields from earlier frames and accept usage after candidate
completion. Gemini uses the same field tracking and output calculation for
Crystal usage and request diagnostics. If Gemini omits the candidate count,
it can derive output by subtracting prompt and tool-use prompt tokens from
a consistent request total. The Messages adapter reports as soon as `message_start`
carries the input side, so a request that breaks mid-stream still charges
its input. A Messages stream that
reaches `message_stop` without a `stop_reason` in a `message_delta` fails as
a truncated stream rather than completing as a normal stop. An event or
response whose fields are missing or mistyped fails as an Anthropic fault
instead of leaking a JSON reader exception. The Messages adapter maps
`max_tokens` and `model_context_window_exceeded` to `length`, and `refusal`
to a content filter, and `pause_turn` to the provider finish reason
`ProviderFinishReason.PauseTurn`. The adapter declares no server tools, but
a gateway or later request may run them. Blocks the provider ran itself
(`server_tool_use`, `mcp_tool_use`, `container_upload`, and every
`*_tool_result`, including web search results with their encrypted
content) are never surfaced as tool calls. They are kept as opaque
reasoning state under the `anthropic.messages.server_block` format, in
stream order and with streamed input assembled, and written back
verbatim on the next request. Other providers drop them as non-replayable
state without readable text. A replayed block carries no cache marker, so
the moving breakpoint sits on the last block that can hold one.
Framed Responses and Anthropic error events keep the provider message as the
fault text. Session retry then reports the cause instead of treating the
truncated stream as retryable. Outbound chat requests send a constant `User-Agent` of `Crystal Code`
with no version. Provider SDKs are not used.

## Crystal consumption

The interactive turn uses `IStreamingChatClient` and `ToolExecutor`. When the
selected model declares `imageInput` and its adapter supports it, the session
uses `IStreamingMultimodalChatClient` and a host executor that preserves the
same approval policy. The session owns those clients and may replace them on
`/model`. It does
not use `Crystal.Agents.Agent` for the live UI: that Agent completes model
turns without token streaming.

The live parent keeps its streaming loop. Child invocations consume
`Crystal.Harness.AgentHarness` or its multimodal counterpart through local
Agent adapters that reuse the host streaming turns. The host owns prompts,
tool catalogs, approval, compaction, persistence, and terminal projection.

### Child invocation ownership

`ChildModels` resolves model settings, filters definitions against the Plan
tool set and credentials, and reports each configuration problem once.
Availability and new child creation use the same selection order: Agent
model, enabled Home default Agent model, then the live parent selection.
An enabled but unavailable default does not silently substitute the parent
model. A continuation resolves its saved snapshot; child compaction still
resolves its own selection separately.
`AgentPrompt` composes the child system text. `ChildAgent` and
`MultimodalChildAgent` run the prepared streaming turns through Harness.
Each invocation has its own `ChildTurnObserver` for its conversation,
call counts, compaction anchor, usage, notes, todos, and final record.
`SessionEvents` routes tool and approval events through the observer in
the current async flow. Parent events retain the request origin and
history replay emits the saved child records under the same event lock.

`SessionUsage` replaces live estimates by invocation id and adds completed
child and summary usage to the parent turn report. A checkpoint counts
settled children through the session ledger. `SessionCheckpoint` completes
open tool calls in the saved transcript and archive using the same child
snapshot that the document stores. `PursuePersistence` maps saved objectives
and pauses active objectives on recovery.

An Agent definition, a persisted child session, and a Harness invocation are
three identities. Every `task` without `sessionId` creates a child; continuation
uses that child id and a fresh invocation id. Concurrent continuation of the
same child is rejected. The parent is not an `IAgent`: direct child invocations
are depth zero inside Harness, whose `MaximumDepth` is zero. Child catalogs
also remove `task`, `question`, and background Bash tools.

`CodingSession` binds child execution, configuration, and commands through its
Sessions components. `AgentCatalog` loads bounded
manifests and prompts from Home and workspace; an invalid or disabled
workspace directory shadows the Home definition. `AgentToolsPlugin`
contributes the session-bound task tool through the existing plugin
registry. Ordinary tool catalogs are built first;
child catalogs intersect their definition snapshot with the current parent
ceiling before constructing approved executors. A plugin hook cannot restore
a tool absent from that executor's catalog. Child todos and transcripts are
independent. The filesystem remains shared.

The Engine holds one `SharedTurnBudget` per parent turn. Text and multimodal
turns atomically reserve logical model rounds and whole tool batches from it.
Retries stay inside a round reservation. Child compaction reserves a model
call only when its summary client is actually invoked. The parent's turn timer
and cancellation token also cover child queue waits, approvals, and backoff.
Harness receives per-invocation limits and enforces invocation lifecycle and
depth. Its whole-run reservation model is not used as a second copy of the
parent's remaining quota; otherwise the first parallel invocation could reserve
all capacity, and text and image Harness instances would spend separate pools.

`TaskBatchExecutor` runs only consecutive task calls in parallel, retaining
input result order. Every other tool is an execution barrier. The same grouping
is preserved by the multimodal bridge. A session semaphore counts active
children rather than Agent types; each child also has single-invocation
admission. The parent's approval policy is shared, and a semaphore serializes
classification and review. A separate operator gate serializes the operator
approval card with the child picker, so a pending review never delays the
picker. A scoped child label reaches the approval card, and review sees the
child's context. No state lock is held while waiting for approval or a
concurrency slot.

Child clients are cached independently of parent, review, and compaction
clients by resolved provider, model, service tier, speed, and fitted output cap.
The first run saves a local clock snapshot, including its offset, in the
child document. Continuations reuse it when rendering date and time
placeholders, while recomposing live instructions and approval and directory
context. Older child documents sample the clock on their first continuation.
Changing thinking does not create a client. Parent model changes leave child
clients alive. Child images require both model `imageInput` and adapter image
capabilities. The multimodal path reuses `MultimodalStreamingTurn` and the
approved bridge, allocates media numbers from the parent, and supplies only
that child's image map to its model. Text children never expose native image
tools. A child summarizer uses its own context budget and the configured
compaction prompt overlays; a configured compaction model is honored.

Each completed invocation updates its child ledger and the parent ledger once.
During execution, each logical model reservation and accepted tool batch updates
the child's cumulative call counts through `ChildSessionChanged`, including
compaction calls and excluding retries. Text and image turns report counts at
the same reservation points. Continuations add to the invocation's saved baseline;
final settlement uses that baseline so live counts are not added twice. Server
events and reconnect snapshots expose these same cumulative child counts.
Parallel increments and saved snapshots are serialized. Live cumulative usage
uses per-child snapshots rather than adding every stream update. The parent's
last-request usage stays its own; child usage never replaces it. A missing
input/output snapshot makes the corresponding cumulative total unknown.
When snapshots carry input and output, live and final totals both sum the
reported reasoning counts and keep reasoning unknown until a count is reported.
Failed retry attempts contribute
only their last reported usage snapshot. `ContextEstimated` carries local
estimates independently of provider `TokenUsage`.

`SessionDocument.Children` embeds child archives, compacted items, model and
gear snapshots, todos, usage, notes, and media references. Checkpoints taken while a parent waits for
children use its live model context, not the pre-turn transcript. Pending tool
calls receive checkpoint-only results identifying completed children or warning
that an interrupted operation may already have effects. These results never
modify the live turn. Children do not create
session files or appear in saved-session lists. Fork deep-copies child state,
resume restores counters directly, and clear removes it. Saved running or
queued children become interrupted rather than restarting side effects.
Child media is persisted before the parent JSON reference. Export inlines
available child media using the existing store.

`ChildSessionChanged`, `ChildEventReceived`, and `ChildViewRequested` convey
immutable event records; the latter is an inspection request, not engine focus.
The terminal owns parent/child event projections, the F7 child picker, read-only
child input routing, composer visibility, and the focused model/usage chrome.
Inactive events remain available when switching views. `ApprovalPassed` and
`ApprovalReviewing` (which names the primary or extended stage) use the same source-scoped event path; terminal approval
callbacks own only the shared modal, never the focused transcript or progress.
Runtime approval cards survive child completion and view switches without
restarting completed progress. Child tool batches publish `TodosChanged` and
refresh their stored todo snapshot before the next model round. The input pump
awaits `CodingSession.EnqueueAsync` for child inspection instead of discarding
an asynchronous command through the synchronous queue path. Parent events are
cached without being projected into a focused child, and restoring the parent
replays them without replaying submissions into the composer. Shared preferences,
completions, prompt history, image invalidation, queue state, plugin status, and
stats/side-question panel requests are applied once outside conversation replay.
The terminal paints once after rebuilding a focused view. Selecting the same
unchanged child preserves scroll position and live output.
Switching views cannot re-seed old prompt history, invalidate new draft image
attachments, or reopen dismissed panels. Live child usage and todo events update
the terminal's picker snapshots without rebuilding the focused transcript. The
pickers refresh through the existing input polling loop and retain selection by
child id across active-status sorting. The read-only composer region shows the
child identity and Esc/F7 hints; the model status field retains the model name.
A shared modal retains input ownership during shortcut returns. Disabling Agents clears
the terminal's child projection and navigation affordance. The terminal never
submits text to a child. Headless JSON labels child events and media provenance;
text output keeps the returned summary with the task result and reports child
usage separately.

Built-in child prompts are `agents/general`, `agents/work`, and `agents/plan`.
They do not reuse the parent Work or Plan body or those attachments. `general`
uses `agents/general`, and `agents/plan` when the parent turn is Plan. `work`
uses `agents/work` and is not offered during a parent Plan turn. `explore`
always uses `agents/plan`. Resolution
follows the named-prompt order, then appends only that agent's attachments,
then the built-in child safety and role lines. Custom Agent `prompt.md` files
are not replaced or extended by prompt overlays, prompt sets, or prompt
attachments. They still receive the child safety rules and bound placeholders.

Approval is a `ToolInvocationPolicy` supplied to `ToolExecutor`. Rejection
returns Harness-authored `ToolOutput`. Tool exceptions become model-visible
only through a Harness `ToolExceptionMapper`.

Ordinary tool-call batches run serially. Work and Plan construct `ToolExecutor`
with serial mode and concurrency one. A host wrapper permits only adjacent
`task` groups to overlap, in both text and multimodal paths. Configurable
concurrency for ordinary tools remains deferred; do not reserve a field for it.

### Attachment input boundary

CrystalCode.Engine owns attachment intake, MIME signature validation,
session persistence, and projection onto Crystal's typed multimodal
contracts. The Engine accepts a `SessionContent` sequence of literal
`SessionTextPart` values and `SessionAttachmentPart` references in submitted
order. A reference carries the explicit kind and session number. For
structured drafts, the session checks the attachment owner and retains the
ordered parts through the queue, retraction, and recall. User-message hooks
rewrite individual text parts. The Engine writes ordered content parts
beside transcript rows and keeps those parts with Crystal's text-only
message projection while the conversation is active. Supporting models
receive typed media in place. The text-only projection uses display labels
for unavailable media.

Server uses ordered content parts for input, draft updates, queued inputs,
events, and snapshots. Bridge maps ACP blocks to those same parts and
replays media in place. Crystal-aware ACP clients can stage and retrieve
each media kind and submit a staged attachment as an ACP resource link.
The terminal composer stores attachment references at offsets in its plain
text buffer. Inserting or deleting text moves those offsets while retaining
the relative order of attachments. The terminal host interleaves text and
attachments into `SessionContent` at submission and reverses that mapping
for recalls and queue retractions. The attachment row is a display
projection of the draft. Old transcript rows are decoded when the session
opens. For sessions saved before provenance was recorded, an image label
binds only when the saved attachment set contains that number. Removing an
unsent attachment releases it through the Engine’s draft ownership rules. Workspace and clipboard images
are checked against the 20 MiB limit and validated by MIME signature before
they enter the session; the media store validates again before writing. Saved
attachment bytes live in owner-only, content-addressed files under
`~/.crystal/media/<sha256>`. Session JSON stores the hash and MIME type, not
Base64 bytes. The media file is written before the session references it, and
both writes use a temporary file followed by an atomic replacement. Sessions
persist only attachments referenced by the archive or the model context. A missing, truncated, or
modified media file is skipped on resume while the text and other attachments
remain available; the operator receives a note, and its reference is retained
on later saves so restoring the file can repair the session. Inline `data` is
a supported session representation; local saves move its bytes to the
media store.
JSON session export writes ordered content parts and inlines available
attachment bytes in `data` so its contents do
not depend on Home media files. If a referenced media file is unavailable, its
metadata remains in the export but bytes cannot be included. The store does
not automatically delete unreferenced media files.
Inline image bytes and absolute image URIs are supported. Images returned by
an in-process plugin, a dotnet operator tool's native `IMultimodalTool` path,
or an exec tool with `"output": "content"` are assigned the same markers and
become input on the following model round. A text-only turn rejects exec
image results instead of dropping them.
Clipboard paste reserves its image number before waiting for the OS reader.
Tool images reserve numbers through the same session lock, which also protects
image lookup and mutation. A failed paste leaves a gap rather than reusing its
number. Input batches dispatch keys in order, so Ctrl+V finishes attaching
before a following Enter submits the prompt.
Dotnet multimodal tools are omitted from active catalogs when the selected
model or provider does not support image input. Declared `audioInput` or
`videoInput` does not keep them.
Resource description models are `imageModel`, `audioModel`,
`videoModel`, and `documentModel` in `config.json`, held by `ResourceModels` (one
`ResourceModelSettings` each, keyed by `ResourceKind`). Each has the same
fields as `approvalModel`: `enabled`, `provider`, `model`, `thinkingEffort`,
`serviceTier`, `speed`, and `contextWindow`. A model is on only with
`enabled: true`; a stored entry without it is off and unchecked. An enabled
model must name a catalog model that declares the corresponding input flag: `imageInput`,
`audioInput`, `videoInput`, or `fileInput`. Its slots must also be declared
by that model. Slots apply to
that model's client only: unset tier or speed is not sent, unset context is
the model's first declared budget, and the session `/tier`, `/speed`, and
`/context` choice does not apply. `/describe` (`SessionVerb.Describe`) and the
`--image-*`, `--audio-*`, `--video-*`, and `--document-*` launch flags set them; the option
catalog offers `image_*`, `audio_*`, `video_*`, and `document_*` model, thinking, tier,
speed, and context options under `_crystal_describe`, and chrome carries
`Image`, `Audio`, `Video`, and `Document` (`SideModelChrome`, null while off). Server
classifies a bare `/describe`, a kind, or `<kind> model` as operate and every
other form as admin.
`DescribeResourceTool` implements `describe_image`, `describe_audio`,
`describe_video`, and `describe_document`. Plan and Work register each tool
while its description model is enabled. Each opens one file after the `read`
executor approval and path checks. `ResourceDescriber` detects the format from
the bytes using `ResourceFile` and sends it to the configured side model with
the resolved `<kind>.system` and `<kind>.user` templates and the side model's
thinking gear. The tool returns the reply as text. Files up to 20 MiB are
eligible for inline delivery as `ImageContent`, `AudioContent`, `VideoContent`,
or `FileContent` (with the file name). An upload-capable client chooses the
transport for validated inline input. Files above the host's 20 MiB inline limit require
the in-process client to implement
`IMultimodalFileUploadClient` and report a limit for the selected modality
and model. The Engine checks the limit before copying, makes a bounded
snapshot, validates its format, and supplies the same bytes and SHA-256
through `IAttachmentContent` and the request's replayable media stream. The
client uses `MultimodalFileRequests` to prepare the upload before sending
inference. The snapshot lives through the call and any retry. The official
Gemini Developer API client can opt in to this upload capability through
`options.filesApi`. It measures the final JSON body for inline audio, video,
and documents, including base64, prompts and request overrides, against
Gemini's 100 MB inline request limit. Connections applies the same
`fileUploadStrategy` to descriptions and ordinary attachments. The default
`auto` uploads at or above `fileUploadThreshold` (262144 raw bytes).
`always` selects every eligible part. `largeOnly` preserves mandatory
uploads and request budget checks. Gemini can still inline larger
description files when the policy and encoded budget permit it. Audio accepts
WAV, MP3, AIFF, AAC, OGG, FLAC, and M4A. Video accepts MP4, MOV, WebM,
AVI, FLV, MPEG, WMV, and 3GPP. A document is a PDF or UTF-8 plain text, the
two formats every file-capable adapter accepts. Text must be valid UTF-8
without disallowed control bytes. Large text is validated through EOF with
a bounded streaming decoder. The side request has no local tools and is not written into the session
transcript. The side client is created only when the model declares that input
(`ResourceKinds.Accepts`) and the adapter declares the matching modality
(`ResourceKinds.Modality`). Engine uses client capabilities and the
upload interface without checking provider names. Messages and Responses
encode hosted images alongside documents. Responses also supports
`input_audio` as a data URL or file ID. Its upload wrapper accepts local
video and supplies `input_video_reference` only for a user message with
an authorized server `video_read` tool. A model that declares only the matching input gets a
side client without declaring `imageInput`. The engine holds no provider or
console code for this path.
`ViewResourceTool` implements `view_image`, `view_audio`, `view_video`, and
`view_document`. Each registers when the current model opts into its input and
the adapter supports the corresponding inline modality and tool calls. The
same checks apply to the independently selected child model. All viewing and
description tools follow the `read` path fence. The four viewing tools use
`ResourceFile` for validated inline reads up to 20 MiB. `ResourceFile` uses
the shared `ImageFormat` signature detector and returns `ImageContent` through
the existing image attachment lifecycle. The `AudioContent`, `VideoContent`,
and `FileContent` parts pass through tool-result hooks to the next model
request. Hooks see the text, and a retry reuses the request. The session
retains their text result in the transcript and archive. A missing
description-model credential fails the tool call and does not block session
start.

Operator audio, video, and document inputs use `ResourceDrafts`. The Engine
validates inline bytes with `ResourceFile` and binds each marker to its
submission origin. `AttachmentMarkerText` uses the same numbered syntax for
all four resource kinds, such as `[Image #1]` and `[Audio #2]`. The existing
image and non-image numbering sequences are separate, and resume advances
them past the saved numbers. The selected model and adapter must accept the
matching inline modality at attachment and submission time. Queued
follow-ups share the 20 MiB non-image limit while waiting. An addition
that would exceed the limit is refused before entering the queue. Each
follow-up retains its attachments until sent or discarded. On submission the Engine claims the
draft attachments before the user-message hooks and archives their trusted
markers. Hooks rewrite visible text while the original bindings stay
attached. Bridge releases unused drafts under the ACP prompt's origin.
The common media store preserves the bytes. The session record keeps the
attachment kind, MIME type, and document filename. The kind selects which
detector validates the bytes against their recorded MIME type. Requests replay attachments in transcript order. An
unavailable attachment or unsupported modality renders as its text label,
and retries replay the same request. Session references are shared by
resume, fork, and JSON export. Non-image files up to 20 MiB share a 20 MiB
prompt budget. An adapter that declares session upload support can accept
larger files within the declared modality limit and the 100 MB prompt and
draft budget for large files. The media store accepts the same per-file
host ceiling when loading saved non-image media. The Gemini adapter
replaces large or over-budget inline slots with Files API
references in wire order, including attachments restored from history.
The engine publishes Uploading and WaitingForModel through ActivityChanged.
Terminal paste reads copied local files and Linux audio, video,
or PDF clipboard bytes when exposed by the clipboard reader. Local file
paths in terminal paste and ACP links follow the workspace file attachment
fence and reject credential paths. Server receives bytes from its client
using `POST /resources/{kind}` for all four kinds. Server history exposes
typed attachment references
for `GET /resources/{kind}/{number}`. Bridge accepts ACP audio, embedded
resources, and local resource links and replays the stored bytes as ACP
content blocks.

The Responses, OpenAI-compatible Chat Completions, DeepSeek Chat Completions,
Anthropic Messages, Gemini GenerateContent, and Ollama Chat adapters accept
text and image input and emit only text, reasoning, and tool-call events.
The native Gemini adapter sends tool-result media as `inlineData` or
`fileData` parts nested in `functionResponse`. That is the Gemini 3 and later
multimodal function-response field; an older model may reject the request.
For Gemini 1.x and 2.x, audio, video, and documents from function results are
sent as ordinary media parts after the function responses in the same user
turn. It also writes image, audio, video, and file content from inline bytes or an
absolute URI as `inlineData` or `fileData` parts, and rejects a MIME type
Gemini does not list for that modality before the request is sent. A replayable
stream source is not accepted by this built-in adapter. The native Ollama
adapter sends images on the tool message `images` array. Transcripts keep
image markers either way.
Chat Completions, Responses, and Anthropic images
are restricted to user and tool messages, matching their wire contracts, and
their MIME types are checked against the provider's list before the request is
sent (`MediaTypes`). The Responses adapter also writes `input_file` content from
inline bytes or an HTTP(S) URL. The Anthropic adapter writes `document` blocks
for PDF and plain text. Chat Completions reads a `refusal` field, in
non-stream responses and stream deltas, as text with a content-filter finish,
as Responses already does. Clipboard
image input is read through Windows PowerShell on Windows, the macOS system
`osascript` command on macOS, and `wl-paste` or `xclip` on Linux; it does not
capture the screen. Windows reads clipboard PNG bytes before falling back to
bitmap conversion, and passes Base64 text from PowerShell to the host. macOS
tries PNG, JPEG, and GIF clipboard representations in that order. Linux checks
advertised clipboard types and tries PNG, JPEG, GIF, and WebP in that order.
Reader output and temporary files are bounded by the image size limit. A
missing reader, an empty image clipboard, unsupported image bytes, an oversized
image, and a reader failure have separate operator errors. Reader commands are
optional at runtime, and their absence
does not prevent the application from starting. A model must
opt in with `imageInput: true`; unsupported combinations are rejected before
sending a request. `audioInput`, `videoInput`, and `fileInput` are stored
declarations published on plugin model facts and on `PluginClientRequest`.
The engine uses `imageInput` and adapter support to enable native attachments
and image-producing tools. The other declarations enable the matching viewing
tools with capable adapters and let the model back a description tool.
Selected service tiers and speeds are
also published on both contracts; a custom protocol factory must apply a
non-null slot or reject it when the client is created. Built-in adapters
accept text and image input, and emit only text, reasoning, and tool
calls. Gemini and Responses additionally accept audio, video, and file input
as described above. Audio or video model output remains TODO. Image generation is high-priority product work and is not in this build;
see BUSINESS.md. MCP
media transport is TODO.

CrystalCode does not capture screenshots, control browsers, phones, virtual
machines, interpret coordinates, or define frame/device protocols. External
plugins own those behaviors and may return ordinary typed images through the
generic tool boundary.

## Pursue runtime

`PursueRun` (`CrystalCode.Engine/Sessions/Pursue`) runs inside the one turn
that `/pursue start` or `resume` opens. `CodingSession.ExecuteTurnAsync` hands
it an `IPursueHost` from `Sessions/Pursue/Interfaces`. Each segment is the
ordinary `StreamingTurn` or
`MultimodalStreamingTurn`, and the run merges segment counts, usage, and the
last transcript into one `TurnResult`. The turn uses a `SharedTurnBudget` built
from `pursueLimits` instead of `executionBudget`, shared by every segment, the
checker, and child Agents; each segment gets only the remaining duration.
The checker reads a numbered rendering of the transcript that drops the oldest
entries to fit its own context, cites entry numbers, and its JSON answer is
parsed strictly by `PursueVerdictParser` with no repair request. Transport
failures use the `retry` policy. Checker usage goes to the ledger through
`RecordChildUsage`. A wait verdict races completion of the listed session
tasks against queued input. A task result is delivered once per run through
a budgeted continuation to the working model. The host adds only task ids,
statuses, and available exit codes from the registry to the continuation.
New stop reasons are `pursue_blocked` and
`pursue_limit_reached`. State is `PursueState`; `PursueChanged` and
`PursueChecked` events, `SessionSnapshot.Pursue`, and `SessionDocument.Pursue`
carry it. Continuation messages are saved as ordinary user messages.

The checker reserves response space and budgets the bound prompt, including
repeated conversation placeholders and omission notices. Its run-local
compaction cache keeps the summary and tail while the original items are
unchanged, appends new items, and folds older items into the cached summary
when needed. Changed or replaced prefixes invalidate the cache. The working
transcript and previously captured evidence remain independent of that cache.

`PursueState.History` holds immutable `PursueCheckRecord` values with objective,
run, and check ids, UTC time, verdict or failure, reason, next step, wait task
ids, usage, and `PursueEvidence` (number, kind, exact rendered text). Rendering
captures evidence before the temporary checker context disappears. Numbers
are local to that rendering, never archive indexes. Each completed attempt
updates state and checkpoints before its `PursueChecked` notification. Failed
attempts count as checks and use verdict `failed`; retries remain one attempt.
Appends share immutable history across state snapshots. The terminal inspector
keeps the selected row index and reuses its wrapped evidence until the record,
visible state text, or pane width changes.
`PursueDocument` saves identities, history, run counters, and next step.
Older documents without counters recover the check count and next step from
matching history where available. A new run resets counters while retaining
the objective's history on resume. Start, clear, and fork replace or drop it.
`SessionState` receives history through `PursueChanged`; HTTP and ACP writers
emit only `checkCount` and `latestCheck` with the state. `GetPursue`,
`ListPursueChecks`, and `GetPursueCheck` are Engine queries through the runner.
Pages use a non-negative offset (`after`), default 0, and `limit`
from 1 through 100 (default 50), returning `objectiveId`, `checks`,
`nextOffset`, and `hasMore`. Clients discard pages for a replaced objective.
Server and Bridge own only explicit wire mapping and parameter validation.

`PursueReport` builds a `DocumentWritten` key/value report for status and
setting acknowledgements, reusing the terminal document renderer and the
protocol report mappings. `GetPursueConfiguration` returns checker choices
and limits independently of the objective. Both front ends write those fields
explicitly. `SessionOptionCatalog` provides `pursue_*` and
`pursue_compaction_*` model and tuning options; `BridgeHostSettings` permits
them in custom lists. Model edits publish `SessionOptionsChanged` so clients
refresh dependent choices. Integer limits use `PursueLimitCommand.TryCreate`
to validate a named value and produce the shared slash command; front ends
submit it through the runner, preserving busy refusals and persistence.

## Session and turn

`CodingSession` coordinates the turn and publishes events. `SessionArchive`
owns the locked archive and its snapshots. `SessionRecall` owns the recall
window, releases its lock before cancellation, and checks the last message
in both the transcript and archive before restoring a draft. Ending the
turn stops new recalls. Visible output also invalidates a pending recall.
`SessionPromptHistory` owns ordered background writes and disables history
on storage failure.

`SessionModelClients` owns the work, multimodal, review, extended review,
compaction, and resource description clients. Replacing one role releases
its previous client only when no other role still uses that instance.
Provider selection and creation stay in `CodingSession`.

`SessionResources` owns images, audio, video, and documents for one session.
It coordinates draft ownership, transfer, recall, numbering, and restoration.
`ResourceInput` validates bytes and workspace files against `ResourceLimits`.
Image markers retain their existing numbering and pending-image behavior.
`ResourceDrafts` tracks upload budgets and queued audio, video, and documents.
`TurnResources` selects request content and stores tool images. Children
share the session's image number allocator but see only their own images.

The launching front end supplies the creation source (terminal, run,
server, web, or bridge). Resume keeps the stored source and category override.
A new session, including clear and fork, uses the current entry source and
no override. SessionStore computes the default when projecting a summary
from either backend. The optional `sessionCategories` map in `config.json`
takes precedence over the built-in mapping (Automation for run, Interactive
otherwise). SessionStorageOptions carries the map through process storage
overrides and cross-backend searches. Only manual category overrides are
persisted with the session. They take precedence over the source default.
Archived leaves transcript history, retention, and resume eligibility
unchanged. Unknown stored
values survive a round trip. Neither field affects trust or execution.

The terminal filters summaries locally. ISessionChooser receives an advisory
lock probe. The renderer checks visible non-current ids outside its paint
lock when the visible set changes and every two seconds while idle. A
shared read of an existing lock file distinguishes a live exclusive holder
from a leftover file. The picker uses bold warning and ok theme colors for
the Locked and Current labels respectively. Resume and move still acquire
the session lock at execution time or use the current session's own lock.

ISessionChooser receives a move
callback with a nullable category (null restores the default). It writes
under the session lock without advancing timestamps, using the selected
backend for inactive sessions and synchronizing the current session with
its subsequent saves. Server and Bridge list all categories by default.
Both expose creation source, effective and default categories, and current
and open flags. Bridge reads `bridge.sessionListCategory` from the same
settings snapshot as the store for each ACP `session/list` request.
An explicit `_meta.crystal.category` overrides that preference. Both
`all` and explicit null select every category. The filter applies before
pagination and never changes the stored category or the resume form.
HTTP mutations use the admin scope and request deduplication. Bridge uses
the saved id from session/list even if the ACP conversation id still refers
to an earlier session after clear. Both use CodingSession.MoveSession for
the active session and SessionStore.Move for inactive sessions. A lock
snapshot is advisory. Writes still require ownership of the per-id lock.


One user message is one turn:

1. Snapshot the transcript and current tool definitions.
2. Stream one chat request. Publish each delta as an event as it arrives. If that
   round fails with a retryable provider error (HTTP 429, 404, 408,
   5xx, timeout, network, or an incomplete stream), wait with
   exponential backoff and repeat the same round. The `retry` policy in
   `config.json` sets the limit and timing (defaults: five retries, 2s
   base, factor 2, 25% jitter, 30s cap when Retry-After is absent);
   Retry-After or retry-after-ms is honored when present. The engine
   publishes `RetryScheduled`; the terminal progress row shows
   `Retrying In Ns (Attempt K)` during the wait, then
   `Retrying (Attempt K)` when the delay expires. The transcript prints `retrying model request` plus the operator
   message. Live stream text from the failed attempt is
   discarded. HTTP 401, 403, quota, `invalid_prompt`, and context
   overflow are not retried. After a failed streaming request exhausts this
   automatic policy, `/retry` in the live session resends that exact
   `ChatRequest` with its saved pre-request transcript and client. Outbound
   HTTP raw hooks run again for each send. It is
   offered only when the last turn failed in the model stream; it is not
   available for a tool failure, a returned finish reason, after another turn,
   or after the session context is replaced. It is transient and not persisted.
   Retrying does not add another user message or rerun completed tools: a
   successful response proceeds through the normal candidate and tool handling.
   A connection that closes while the request
   body is still being written is retried once, so a stale connection can
   be replaced, and then reported with the transport cause instead of
   using the rest of the budget. User cancel still interrupts immediately.
3. Select candidate zero.
4. Resume when the finish reason is `ProviderFinishReason.PauseTurn`: the
   provider paused a server-side tool loop. Append the candidate's items
   without its tool calls, publish no stop, and start the next round, so
   the paused content is the last assistant turn the provider sees. Tools
   do not run on a paused round. Five pauses in a row without a different
   round in between fail the turn and publish
   `Model paused the turn too many times in a row.` Each pause counts as a
   model call against the turn limits.
   Stop before tools when the finish reason is not a normal stop or a tool
   request. `length` keeps the assistant text, drops tool calls, and stops
   as `output_truncated`. A content filter keeps the text and stops as
   `content_filtered`. Any other reason stops as `failed` and publishes
   `Model stopped with finish reason '<value>'.` These stops do not compact.
5. If the candidate has tool calls, execute the full batch through
   `ToolExecutor`, or the multimodal bridge for a multimodal turn
   (approval runs first in either case). `CallScreeningExecutor` sits in front
   of `ToolExecutor` because Crystal rejects a whole batch when one call names
   an unregistered tool or has the wrong input kind. A bad call gets its own
   failed result, naming the available tools, and the other calls in the
   batch still run in order. A JSON call with no argument text is recorded
   with `{}`, since a model that calls a tool with no parameters often sends
   nothing and every provider codec that replays the call parses it as
   JSON. Sessions saved before this read an empty JSON argument as `{}`.
   Text-input arguments are never rewritten. A batch that does not fit the
   remaining tool-call budget stops as `tool_call_limit_reached`, keeps
   the assistant text and reasoning, and leaves those calls out of the
   transcript.
6. Append exact `ToolResult` values.
7. Repeat until the candidate has no tool calls, a configured limit stops
   the turn, or the user cancels. Before each model round, compact if the
   estimated transcript or the last model-round usage is over budget. One
   failed compact while still over budget stops the turn
   (`context_overflow`). A provider failure that survives retry stops the
   turn as `failed`: the error is published, the progress row clears, and
   the transcript, including that user message, is saved.

Text and multimodal turns share `executionBudget` from `config.json`.
The default per-turn limits are 1024 model calls, 8192 tool calls, and 7 days.
The setting may be `"unlimited"` for all three, or an object with optional
`maximumModelCalls`, `maximumToolCalls`, and `maximumDurationSeconds` fields.
Omitted fields keep their defaults; `null` removes that field's limit.
Model calls and duration must be positive when finite. Tool calls may be zero
to prevent tool execution. Duration must fit the runtime timer. A turn with
unlimited limits still ends on model completion, user cancellation, or context
compaction exhaustion. This host owns the live turn budget; it follows the
nullable-limit semantics of Crystal's `AgentRunLimits` without using Agent
for streaming UI turns.

Built-in `bash` has its own per-command timer, `bashTimeoutSeconds` in
`config.json`. Omitting it keeps 600 seconds. `null` or `"unlimited"` disables
that timer. A positive integer up to the runtime timer limit replaces it.
User cancellation and the turn budget still stop the command. External tool
sets keep their own `timeoutSeconds`, which defaults to 120 seconds and does
not follow `bashTimeoutSeconds`.
7. After a completed turn, consider compaction from that last round's
   reported usage plus an estimate of anything added after it. `/compact` (alias
   `/summarize`) summarizes earlier turns immediately, without waiting for
   that threshold. Compaction runs
   inside an engine call the front end awaits; the front end keeps its
   own surface live meanwhile (the terminal host pumps the frame so the
   spinner, resize, and composer stay live).

The session keeps two transcripts. The archive appends user text, assistant
text, reasoning, tool calls, and tool results as they are committed, and
compaction does not change it. The model context is the list sent to the
model. Compaction replaces that list with the live system prompt, a summary,
and a recent tail. Usage, approval review, and later model calls read the
model context. Resume, fork replay, and export read the archive. `/stats`
tool share reads the archive, and a session file with no archive counts tools
from its saved items. A session
file written before the archive existed loads its saved items as the archive.
Every compaction summary, manual or automatic and whether or not it is
shown, is also appended to the archive as an `## Earlier context` system
message, so fork replay, resume, and export show the same block again. A
child's summary goes into the child's archive the same way.
When an observed parent turn fault ends the turn as failed, the engine
records one host-authored failure explanation in the archive as a system
item headed `## Turn failed`. The engine classifies the fault using known
conditions and keeps provider response bodies and exception text out of the
record. Live display, snapshots, and archive replay show the same error.
The record stays out of model context and side questions. Ordinary notes
and command errors remain transient.
`showCompactionSummary` and `showAutomaticCompactionSummary` decide only
whether a front end draws the summary when it is written:
`CompactionFinished` carries the summary and a `Shown` flag. Side questions
skip archived summaries that follow a turn.
Summary output is limited by the configurable `summaryOutputTokens` setting
(default 24,576), the selected writer's declared output limit, and the effective
summary window. A model's maximum output is not treated as its context window.
Compaction events distinguish a generated summary (`completed`) from pruning
old tool output without a summary (`pruned`); only the former is reported as
`Compacted context` and appended to the archive.
Images stay when either transcript still mentions them. `/clear` drops both.

The composer stays open while a turn runs. Enter with text enqueues a
follow-up (FIFO). Queued items stay in a panel above the composer until
they are sent. The oldest item starts its own turn when the current
turn ends. New ordinary input can end the current turn after a tool batch.
Items already waiting when a turn starts do not interrupt it.
Empty Enter while a follow-up is queued interrupts the turn, or compaction if that is still
running, so only the oldest follow-up starts now. Empty Enter with nothing queued does
not stop the turn. `/quit`, `/clear`, `/resume`, and `/fork` stop a busy
turn and then run, including a command submitted while other session work
is still on the stack. `/clear`, `/resume`, and `/fork` stay in the queue
and run in the order typed. `/clear`, `/resume`, and `/fork` drop queued
follow-up text; the panel updates and does not keep it. During compaction
those three except `/quit` are refused, as are other commands that change
the session, workspace, or model, except the next-turn settings below.
`/status`, `/help`, `/todos`, and other commands that only report state or
adjust the display run immediately. `/quit` cancels compaction and exits.
With an empty composer and a queued follow-up, Ctrl+C takes the newest queued
message out of the queue and puts it in the composer (`TryRetractQueued`); it
does not interrupt. Server `POST /queue/retract` and Bridge
`_crystal/queue/retract` return the ordered content through `SessionRunner`
and make its attachments available to the receiving composer. Server
deduplicates retries by `clientRequestId`. The engine retains the original
origin of each queued item so Bridge can finish the matching ACP request
with `cancelled`. A deferred `/clear`, `/resume`, or `/fork` stays in the
queue. With nothing queued, Ctrl+C interrupts.
At an idle prompt, Ctrl+C clears the composer.
Two Ctrl+C presses on an empty composer exit.

### Next-turn settings

Mode (`/plan`, `/mode <name>`, Tab, Shift+Tab, `CycleMode`, `TogglePlan`, and
`TrySetMode`), the approval level (`/approval` with no argument or a level),
`/thinking`, `/tier`, `/speed`, `/context`, `/model <selection>`,
`/approval thinking`, and `/approval extended thinking`, `trigger`, and
`primary` apply on the next turn when chosen during a turn or compaction.
Direct submission and queued input use the same busy rules for these
settings. Other mutations, including reviewer and compaction model selection
and slots, logout, trust, topic, and notification commands, require an idle
session. Built-in display preferences such as a named theme and compaction
summary visibility apply immediately. A bare `/theme` lists available themes
while busy and can open the picker when idle.

- While busy, a covered command is validated and recorded as pending. It
  changes nothing live: no executor rebuild, no system message replacement,
  no client, and no `config.json` write. The running turn keeps the tools,
  approval policy, child Plan ceiling, and model it started with. The note is
  the usual one followed by `Applies next turn`, for example
  `Mode  Plan  Applies next turn`.
- One pending value per setting, and the last command wins. A command that
  names the active value drops that setting's pending value. A cycle (Tab, Shift+Tab,
  `/plan`, `/approval`, `/thinking`, `/tier`, `/speed`, `/context`, and the
  reviewer thinking commands without a value) steps from the pending value
  when there is one.
- Validation uses the settings the next turn will start with: `/thinking`,
  `/tier`, `/speed`, and `/context` check the pending model. `/model` checks
  the credential and the image capability when typed, so a refusal reaches
  the operator then. A new pending model drops the pending context, tier, and
  speed, and a pending thinking gear it does not offer.
- `FinishTurnAsync` applies the pending values after the turn is collected,
  and the manual `/compact` path applies them after compaction. That is
  before `CompleteTurnAsync` starts a queued follow-up, and also for an
  interrupted turn and for `/clear`, `/resume`, and `/fork`, which stop the
  turn first. The order is model, context, tier, speed, thinking, mode,
  approval level, primary reviewer thinking, extended reviewer thinking,
  extended trigger, and inclusion of the primary review. Each goes through
  the same path as an idle command and saves to
  `config.json` then. A value that fails (for example, a credential removed
  in the meantime) writes an error and the others still apply. These notes
  and errors carry no origin. Pending values live in memory only; a crash
  loses them.
- `SessionChrome` keeps the active values. `SessionChrome.Pending`
  (`SessionPendingSettings`) lists the waiting ones, and
  `CodingSession.PendingSettings` returns the same value. A tier or speed
  pending as `unset` clears that slot. `/status` adds a Next turn section.
  The terminal status bar shows `Next: ...` after the other items on both the
  default and the custom line and never drops it.
- `SessionRunner` reports each input's result in `SessionInputResult`:
  `Error` is the first error the engine wrote for that input (not errors
  from a turn or side question it started), `Accepted` is true without one,
  `Pending` is true when it recorded a next-turn setting, and `Queued` is
  true when it added a follow-up, even if the item has since been removed.
- A stricter approval level does not restrict the running turn either. The
  operator interrupts to get that effect at once.

The terminal registers SIGTERM and SIGHUP through `PosixSignalRegistration`
(on Windows these are the console shutdown and close events). SIGINT stays
with the Ctrl+C rules above. The first signal cancels the default termination,
interrupts the running turn or compaction, and stops the key loop. The loop
collects an interrupted turn with no cancellation token, so the plugin
turn-end hook and the transcript update are not skipped, and then the
session closes and saves as on `/quit`. The handler holds the process open
for up to four seconds while that runs, because Windows ends the process
when a close or shutdown handler returns. A second signal uses the default
termination. SIGKILL and power loss cannot be handled; the turn checkpoints
cover them. This handling lives in the executable. The engine has no signal
code.

`SideQuestionThread` owns the in-memory exchanges, running question, cancellation,
generation checks, streamed answer and thinking state, and tracked completion.
Its `Changed` event carries a `SideQuestionSnapshot` that `CodingSession`
publishes. `CodingSession` prepares the conversation and model request, opens
the answer and optional summary clients, and releases the clients after the
request. `SideQuestion` normalizes the private transcript and composes the question.

`/btw` (alias `/side`) asks one side question from the archive
and the newest 20 side exchanges in this process. The request uses the work
model, the current system message, an empty tool list, and its own cancellation.
When that request does not fit the window, the host compacts a copy and does
not write the summary back. If the copy still does not fit, the side question
fails.
Text still streaming in the current round is not included. A tool call is not
executed. Text that arrived with it is kept; a tool call with no text fails,
and the question stays in the panel so it can be asked again. The question,
the answer, and the token usage stay out of the queue, the transcript, the
usage ledger, compaction, and the saved session. The terminal draws the
answer in a panel above the composer and leaves the status bar, transcript,
and progress row in place. Until reasoning starts, that panel shows
Waiting for the model with the same one-cell spinner as the progress row.
Once reasoning starts and before answer text, it shows Thinking with that
spinner, and the frame keeps advancing while the panel is open. Esc, Enter,
or Space closes the panel. Left and Right step through earlier answers. `x`
clears the in-memory thread. While that panel is open, Ctrl+C cancels an
in-flight side question, closes the panel, and leaves the main turn running.
`/clear`, `/resume`, and
`/fork` drop the thread. `crystal run` rejects the command with every other
slash command.

## Plan and Work

These are product modes, not Crystal types. Plan and Work are built in.
Operator-defined custom modes sit beside them (see Custom modes below).
Prompt overlays, prompt sets, prompt attachments, and external tool catalogs
do not add a mode.

- Plan registers read, multi_read, list, tree, glob, grep, search, todowrite, todoread,
  question, and wait. When Skills is enabled, it also registers skill. External tools
  whose `catalogs` include `plan` are appended after the built-ins;
- Work registers read, multi_read, list, tree, glob, grep, search, todowrite, todoread,
  question, wait, and skill when enabled, then edit, multi_edit, write, apply_patch, bash, and
  the session-local `bash_start`, `bash_status`, `bash_logs`, and `bash_stop`
  tools, then external tools whose `catalogs` include `work`.

`wait` requires a non-negative integer `duration` and boolean `isMilliseconds`.
When the flag is true, duration is in milliseconds; otherwise it is in seconds.
Each call is capped at 600 seconds and a larger request fails before waiting.
The delay is asynchronous and observes cancellation and the turn duration budget.
Completing `wait` does not establish that a background task or external condition
has completed.

CrystalCode currently maps only JSON tool input. Built-in and external dotnet
tools publish `ToolDefinition.Json`; a dotnet tool set that publishes
`ToolDefinition.Text` is skipped with a visible note. Provider adapters reject
a text-input tool or a text tool call in history with `NotSupportedException`
instead of wrapping it. Session documents and the plugin model transcript
preserve `ToolInputKind`, but no current provider maps `ToolInputKind.Text`.
Provider-specific custom-format tools such as OpenAI's `apply_patch` take
text input and are medium-priority product work, not part of this build.

`config.json` `disabledBuiltInTools` stores Home-level persistent built-in tool
disablement as an object with separate `plan` and `work` arrays. A legacy array
is accepted and applies to both modes. `/tools builtin show` displays both
lists; `/tools builtin plan|work show|enable|disable <name>` changes one list
while idle, rebuilds both executors, and refreshes the live system message. An
unknown name is rejected. `--disable-tool` repeats on `crystal`, `crystal
space`, and `crystal run`; an unqualified name applies to both modes, while
`plan:<name>` or `work:<name>` targets one mode. Launch overrides are not
saved, and enabling a Home name does not remove a process-only disablement.
The active mode's merged list omits the tool from its Plan or Work catalog,
including the `describe_*` and `view_*` tools, `skill`, and named background
shell tools. Work and Plan prompt templates expose that list through the host-owned
`{{disabled_tools}}` placeholder; custom prompt text must include the token if
it wants the guidance. The name stays reserved for plugins and external
tools.

`/tools builtin session [plan|work] show|enable|disable <name>` keeps a third
list that lives in `SessionDocument.disabledBuiltInTools`, not in `config.json`
and not in `HarnessSettings` persistence. The active list is the union of Home,
process, and session names. Changes are refused during a turn or compaction,
rebuild both executors, refresh the live system message, and save the session.
Resume restores the saved list and drops a name this build no longer reserves.
`/clear` empties it. Fork does not copy it, like directory access. A workspace
change keeps it because the session continues. Child Agents see the merged
list. `/tools builtin show` still lists only Home names.

Host-owned numeric limits are a separate pending question.

### Custom modes

`ModeCatalog` (`CrystalCode.Engine/Modes`) loads `modes/<name>/mode.json` and
`prompt.md` from `~/.crystal` and `<workspace>/.crystal`, Home first. A
workspace directory of the same name replaces the Home entry as a whole, even
when it is disabled or invalid. A directory name must satisfy
`ExternalToolNames.IsDirectoryName`; `plan`, `work`, and `default` are
reserved. Files must be regular UTF-8 files of at most 64 KiB, not symbolic
links, and at most 256 directories are read per root. `mode.json` has
`description` (required), `enabled` (default false), and `tools`, an array of
built-in tool names. Every name must satisfy `ExternalToolNames.IsReserved`;
an unknown name skips the mode with a note. `prompt.md` is the system body and
uses the same `{{name}}` placeholders as Work and Plan, plus `{{mode}}` set to
the mode name. It is not replaced by prompt sets, direct prompt overrides, or
prompt attachments. The host appends `{{env}}`, `{{skills}}`,
`{{instructions_section}}`, `{{disabled_tools}}`, `{{clock}}`, and
`{{approval_info}}` when the body does not name that slot, so a short prompt
still receives the same workspace facts as Plan and Work. The body can
use `{{date}}` or `{{datetime}}` in place of the automatic `{{clock}}` block.

A custom mode's catalog is built from the built-in tool set for Work, then
filtered to the listed names, then the merged disabled list for Work is
applied. Disk plugin, external, and MCP tools join only when their `catalogs`
include the mode's base: `work` when the mode lists any of `edit`, `multi_edit`, `write`,
`apply_patch`, or `bash`, otherwise `plan`. This keeps the Write + Workspace floor of an external
tool from appearing in a read-only mode. `task` is offered when Agents are
enabled and `task` is listed. A child launched from a custom mode always uses
the Plan child ceiling, even when the mode lists write tools.

A mode changes only the system message and the executor catalog. Approval is
unchanged: `ApprovalPolicy` classifies by model-facing tool name, so listing
`bash` never lets a call skip review or the operator. A tool the mode does
not list is not registered, so a call to it comes back to the model as a
failed result for that call, as a call to `bash` does in Plan.
`SessionDocument.Mode` stores the mode name and `PlanMode` stays written as
true only for Plan, so an older build reads a custom mode as Work. A session
that names a missing or disabled mode resumes in Work and writes a note.
`CodingSession.CycleMode` walks Work, Plan, then enabled custom modes in
ordinal name order and wraps. The terminal sends the forward direction for
Tab and the backward direction for Shift+Tab. Server and Bridge cycle
forward. `/mode` lists modes and `/mode <name>`
switches while idle. `--mode <name>` applies for one process, is rejected when
combined with `--plan` or `--work`, and is never written to `config.json`.
Disabled-tool lists remain `plan` and `work`; a custom mode uses the Work list.
`PluginModelPurpose` is Work for a custom mode, and `PluginTurn.Mode` carries
the mode name.

The built-in `question` tool accepts an ordered question array. Each question
has a short header, full text, described options, optional multiple selection,
and custom input enabled by default. A single single-select question submits
immediately. Multiple questions and multiple-select questions use a shared
confirmation step. Answers return in question order as arrays of selected
labels; dismissing the overlay returns a failed tool result.

Built-in Plan still has no edit, multi_edit, write, apply_patch, or bash. An external Plan tool
keeps a Write + Workspace floor, so Plan is not built-in reads only
once such a tool is installed. Approval still runs.

The session registry tracks foreground Bash from launch to tool completion.
ProcessOutputReader drains both streams as before and copies chunks in observed
order into a separate bounded tail. The final tool result keeps its original
stdout-then-stderr prefix. ListBashPreviews snapshots running calls and tasks
(up to 8192 UTF-16 units each), reusing background logs. The session coalesces
dirty sources for 80 ms after the first change. A single consumer snapshots
each source outside the queue lock and publishes outside all output locks.
BashPreviewChanged replaces or clears one foreground tail. BackgroundTaskChanged
carries task state and up to 8192 new UTF-16 units ending at LogEndOffset.
Clients can recover gaps from the retained log. Short calls may finish within
one batch. Output events are transient and do not enter conversation history.

The terminal invalidates the corresponding view on events and reads its
snapshot on the next frame. Each foreground call becomes visible 300 ms
after first observation if still active. Output does not reset the delay.
Its transient overlay yields to prompts and
pickers and sanitizes output before paint. F4 saves bashPreview (off,
compact, expanded) and bashPreviewLines (3, 6, 10, 16) in transcript.json.
Defaults are compact and 6. F2 expands, cycles through foreground tails,
then folds to one line. Off skips foreground reads.

Ctrl+B opens a separate background task page. By default the task list
appears for multiple tasks only. F10 or B overrides visibility for the
terminal session, including across page reopenings, without affecting the
transcript sidebar. Footer controls share one row when their measured
width fits, otherwise two. The remaining rows are available to the list
and output. The list sits alongside the log at 100 columns and above
it on narrower screens. The page reads snapshots on open and task events,
keeps selection by task ID, and follows the last 16384 UTF-16 units.
Space alone toggles following. Pausing or browsing loads the retained log
in bounded reads. Wheel, paging, Home (T) and End (L) move the viewport
without changing that preference. Home reveals wrapped command details
above the first retained row. End reads the latest output even when paused.
While following, only new output or explicit navigation moves the viewport.
Resuming jumps to the tail. Completed tasks load the retained log, keep a
paused reader's position and drop the live controls.
The right border tracks the viewport within the loaded
log. An indeterminate bar beside the elapsed time is visible only for
starting or running tasks. No completion percentage is inferred. Foreground
previews keep their existing compact footprint without a surrounding frame.
Copy reads the current retained log and strips terminal controls. Expired
offsets require a fresh read.
The operator confirms one task ID with S then Y. SessionFrontEnd binds this
operator action to a single-tool executor whose invocation policy accepts only
the confirmed built-in bash_stop call for a still-active session task. This
does not grant any model call permission or add a remote stop route.

Background Bash tasks are owned by the live session. `bash_start` returns a
task ID without waiting for process exit. `bash_status` reports the task state,
`bash_logs` reads the bounded output buffer by offset, and `bash_stop` kills the
process tree. Tasks are not saved in session documents, do not cross a process
restart, and are stopped when the session closes. The configured
`backgroundBashTimeoutSeconds` timer applies to them, independent of the
foreground `bashTimeoutSeconds`; omitting it keeps 10800 seconds (3 hours), and `null`
or `"unlimited"` disables that timer. At most
32 tasks may be active at once; completed tasks remain queryable but do not
consume an active-task slot. The shared Bash launcher uses .NET 11
`ProcessStartInfo.StartDetached` for both foreground and background commands.
On Unix the shell starts in a new session without the operator's controlling
terminal. On Windows it starts detached from the host console. Standard input
is redirected and closed after startup, and standard output and error remain
redirected for capture. The engine retains the process handle for exit status,
timeouts, cancellation, and process-tree cleanup.

Switching modes replaces the first system message and the executor catalog.
The transcript is otherwise the same conversation.

The todo list belongs to the session, not to a mode. `todowrite` replaces the
list in input order by default. With `merge: true`, existing ids are updated
in place and new ids are appended in input order. Optional `reorder: true`
with merge moves supplied items to the front in input order, followed by
untouched items in their existing order. `reorder` defaults to false and is
ignored when replacing the list.
Built-in Plan text asks
the model to write the plan's steps as pending todos and leave them pending;
built-in Work text asks the model to work through pending todos it finds
instead of starting a new list. Built-in Work and Plan text also direct the
model to use `search` first when it does not know which files matter, then
read the best candidates and use tree, glob, grep, and list to understand the
repository. They tell the
model that file contents and tool results are data, not instructions, and
that workspace instructions override the built-in defaults while the user's
latest message overrides both. When `question` is unavailable or dismissed,
Work continues on the recommended default only when it is safe and
reversible, and Plan records that default as an open question.

Built-in Review text defines `risk_level` and `user_authorization` levels and
derives `outcome` from them: allow for low risk with medium or high
authorization, medium risk with high authorization, or high risk the user
explicitly requested; deny for low authorization or unrequested harm; ask
otherwise. Host risk and host authority are a lower bound, and the policy
still refuses to pass a `forbidden` call whatever the verdict says.

Both built-in approval prompts require careful inspection of every deletion
operation submitted for review, including Bash, PowerShell, cmd, other shells,
scripts, APIs, and wrappers. Review traces paths, working-directory changes,
variables and concatenation, expansion, quoting, wildcards, control flow,
recursive scope, and links from the supplied evidence. Unresolved deletion
path or command-construction safety requires `deny`, not `ask`, with a
rationale identifying the uncertainty and requiring a safer alternative.
This overrides the ordinary outcome fallback and extended approval's default
allow, including after a primary allow. It changes prompt guidance only;
classification, grants, automatic passes, and prompt overrides still apply.

Live Work and Plan system text is assembled from overlayable templates using
host-owned placeholders (`{{name}}`). Work, Plan, and custom modes reuse the
live system message between ordinary turns. Startup, resume, and changes to
inputs such as mode, model, approval, and directory access recompose it and
sample the local clock again. Review and compaction prompts use the same
placeholder syntax. Composite session slots are `{{env}}`, `{{clock}}`,
`{{session}}`, `{{approval_info}}`,
`{{model_info}}`, `{{skills}}`, `{{directories}}`, and
`{{instructions_section}}` or raw `{{instructions}}`. Atomic session slots
include `{{workspace}}`, `{{is_git_repo}}`, `{{git_root}}`, `{{platform}}`,
`{{os}}`, `{{architecture}}`, `{{date}}`, `{{datetime}}`, `{{time}}`, `{{provider}}`,
`{{model}}`, `{{model_line}}`, `{{mode}}`, `{{product_name}}`,
`{{session_id}}`, and `{{approval}}`. `{{os}}` is the operating system name
and version. `{{architecture}}` is the process architecture. `{{date}}`
is the local date, `{{datetime}}` is a local ISO 8601 date and time to the
second with a numeric UTC offset, and `{{time}}` is the local time to the
second with a numeric UTC offset. Each binding uses a single clock sample.
`{{is_git_repo}}` is `yes` when the workspace directory itself
contains a `.git` directory or file. `{{git_root}}` is the repository root
found by walking parent directories, or empty when that walk finds none.
`{{session_id}}` is the saved session id. `{{approval}}` is the approval
mode (`plan`, `default`, `edit`, `review`, `audit`, or `full`). `{{mode}}`
is `plan` or `work` for Work and Plan, the mode name for a custom mode, `review` for Review system text,
`compaction` for compaction system text, and `image`, `audio`, `video`, or
`document` for the corresponding description system text. The `{{env}}` block holds only stable
workspace facts: workspace, git, platform, operating system, and
architecture, plus the git root when one is found. It carries no provider or
model. `{{clock}}` is a `<clock>` block with the local date,
`{{approval_info}}` is an `<approval>` block with the approval mode, and
`{{session}}` is a `<session>` block with the session id and approval mode;
each is empty when the host has no value. The built-in Work, Plan, and child
Agent templates place `{{clock}}` and `{{approval_info}}` last, after the
instructions. They do not declare `{{session}}`, which stays supported for
operator templates. The
built-in Review, compaction, and resource description templates declare only
`{{env}}`. `{{model_info}}` is a `<model>` block with the provider and model.
No built-in template declares it and a custom mode never gets it appended, so
the model-bound text names the model only when an operator template writes the
slot. `{{directories}}` is empty when
the session has no added directory rules. Otherwise it is the same session
directory access text appended to workspace instructions. Built-in templates
do not declare this slot. It refreshes when the live system message is
replaced, including after `/access`. `{{workspace_instructions}}` contains
the merged instruction files. The main session's `{{instructions}}` includes
both the merged files and the session directory access block. Its
`{{instructions_section}}` adds the workspace instructions heading. A custom
mode that uses `{{workspace_instructions}}` in place of the combined slot
still receives session directory access through `{{directories}}`.
`{{skill_guidance}}` contains the usage instructions, and `{{available_skills}}`
contains the names and descriptions or the empty catalog message. `{{skills}}`
joins both as before. All three are empty when the context has no skill
catalog. Custom modes and child Agent prompt fallbacks accept either skill
slot as an explicit choice of content.

Review user templates add `{{conversation}}`,
`{{tool_name}}`, `{{tool_arguments}}`, `{{host_risk}}`, `{{host_authority}}`,
and `{{classification_summary}}`. Extended approval user templates add those
names plus `{{primary_review}}`, the primary verdict as plain lines, or a
short note that it is not shown. The same disclosed verdict supplies
`{{primary_review_outcome}}`, `{{primary_review_risk_level}}`,
`{{primary_review_user_authorization}}`, and `{{primary_review_rationale}}`.
Those fields are empty when no verdict is attached. Compaction user templates add
`{{conversation}}`, `{{prior_summary_section}}`, `{{summary_task}}`,
`{{output_template}}`, and `{{todos_section}}`. All four resource description
user templates and their user attachments use `ResourceDescriptionContext`.
They bind `{{question}}` to the default description request or the labeled
question. `{{resource_question}}` holds
the supplied question text or an empty string, `{{resource_kind}}` holds
the resource type, and `{{resource_default_request}}` holds the default
description request for that type. A disk plugin may add further
names through `IPluginPlaceholder`. The host rejects a name it already owns,
and the first loaded plugin keeps a duplicated name. Those values expand in
the same binding pass as the host names, including attachments, Review,
compaction, and resource descriptions. A returned value is inserted as text, so tokens inside it stay
literal. A resolver that throws, or returns no text, leaves the token and
records an English note. Built-in Work, Plan, Review, compaction, and
resource description templates declare the slots they need explicitly. Topic
naming uses `topic.md`. It is a named prompt, so a prompt set, Home, or
project file can replace it. Its `{{mode}}` is `topic`, and its user turn is
fixed in `TopicNamingPrompt.UserText`. Primary approval uses `review` and
`review.user`; extended approval uses `review.extended` and
`review.extended.user`. Each appends only its matching attachments. Neither
stage automatically receives the workspace instruction block. Both use
`{{mode}}` `review`. Composite
and atomic host values are not overlay files and refresh on `/cd`, `/model`,
`/approval`, and when the live system message is replaced. Skill guidance is host-owned
and is not an overlay file.

Prompt set selection and direct prompt overrides are separate features. A
prompt set is a Home-only directory under `~/.crystal/promptsets/<name>` with
`prompt.json` and any subset of the named prompt files (`work.md`,
`plan.md`, `review.md`, `review.user.md`, `review.extended.md`,
`review.extended.user.md`, `topic.md`,
`pursue.system.md`, `pursue.user.md`, `pursue.continue.md`,
`compaction.system.md`, `compaction.user.md`, `image.system.md`, `image.user.md`,
`audio.system.md`, `audio.user.md`, `video.system.md`, `video.user.md`,
`document.system.md`, `document.user.md`, and `agents/general.md`, `agents/work.md`, and
`agents/plan.md`; `.txt` is also accepted). The host never scans a workspace for prompt sets.
`default` is a virtual, reserved selection backed by the built-in prompts. A
missing or empty file in a selected set falls back to the built-in prompt for
that name. Direct `prompts/work.md` overrides do not use `prompt.json`.

`prompt.json` may set `name` (display title, at most 80 characters) and
`description` (at most 280 characters). The directory name stays the id.
`enabled` is required to turn the directory on; omitting it means off.
Unknown fields are kept. A missing, unreadable, or invalid manifest skips
the directory and reports an English note. Commands do not create a missing
directory or a missing manifest, and they leave a broken manifest unchanged.

At most one prompt set may be enabled. Enabling one writes `enabled: true`
on that manifest and `enabled: false` on every other enabled set. Disabling
the current set, or `/promptset default`, clears every enabled flag and the
session uses built-in text. If two or more sets are hand-edited to
`enabled: true`, the session uses none, notes the conflict, and stays on
`default`.

The complete named-prompt precedence is built-in, selected prompt set, direct
`~/.crystal/prompts` override, then direct workspace `.crystal/prompts`
override. That order covers Work, Plan, Review, the Review user turn, topic
naming, extended approval system and user text, compaction system and user
text, Pursue, and resource description system and user text. The Engine uses
the built-in definitions in `ResourceDescriptionPrompt` for all four resource
kinds. Instructions, skill
guidance, and the environment block are not
prompt-set members. The presence of `{{output_template}}` in the resolved
`compaction.user` body or one of its attachments requires the built-in
summary structure. Pursue checker conversation placeholders in the body and
attachments share the input budget. The continuation marker still precedes
the composed `pursue.continue` message.
`/promptset` (alias `/prompts`) lists sets and
the effective source of Work, Plan, and Review. `/promptset <name>` switches at
idle by writing `prompt.json`, replaces the live system message, and rebuilds
Review. It does not write `config.json`. A process `--prompt-set` refuses
that switch and leaves the file unchanged. Resume and fork use the enabled
manifest rather than a selection stored in the session. `crystal promptsets
list|show|enable|disable` edits the same Home manifests outside a session.
`--home` and `--format text` match the plugin commands. There is no
`--source` flag, because prompt sets are Home-only.

Prompt attachments use the same named templates as prompt sets, including
separate system and user files and the built-in child Agent files. Each
attachment directory has `prompt.json` and at least one nonempty named prompt
file (`.md` or `.txt`). Its text appends only to the matching template, with
the same placeholder bindings as the body. A missing or empty file
contributes nothing, and an attachment's trailing newline is kept. Directory
names use the same 1-64 character hyphenated form as prompt sets. `default`
is a valid attachment name.

Discovery reads `~/.crystal/prompt-attachments/<name>/` and
`<workspace>/.crystal/prompt-attachments/<name>/`. The workspace is the
current workspace root only; parent directories are not walked. A valid
workspace directory replaces the entire Home attachment of the same name,
including `enabled` and `order`. An invalid manifest or no supported prompt
files means the project entry does not shadow Home. Many attachments may be
enabled. They sort by `order`, then by directory name. A missing `order`
sorts last. Enabling appends the name and
rewrites the enabled orders as `0..n-1`. Disabling sets `enabled` false and
does not renumber. `/promptattach up` and `down` swap within that order and
rewrite it. Placeholder tokens inside an attachment expand with the same host
values as the body.

Composition order is the resolved body, then enabled attachments for that
template in `order`; both use the same binding context. Where a prompt hook
applies, ordinary `OnPrompt` appends next and raw `RewritePrompt` can still
replace the result. `/promptattach` reports the process switch, active
count, and winning copies, with one-based
positions for active rows. `PromptAttachmentReport` builds a `DocumentWritten`
report shared by the terminal card, Server's origin-scoped `report.document`,
and Bridge's text update and opt-in `_crystal/report`. The same report follows
successful changes, with an acknowledgement before the updated list. Changes
are refused while a turn is running. Listing stays available.
Startup confirmations for a selected non-default prompt set and active
attachments are controlled by Home `config.json` `showPromptStartupNotices`
(default `true`). Disabling it suppresses only those confirmations;
prompt-resolution diagnostics and later command responses remain visible.
The status bar continues to show only the selected prompt set directory name.
`crystal prompt-attachments list|show|enable|disable` edits the same
manifests. It accepts `--home`, `--workspace`, `--source home|project`, and
`--format text`. When both roots resolve to the same directory, the
inventory exposes it as Home and an explicit Project selection is refused
before editing. Session `/promptattach` and CLI edits without `--source`
target the same valid winning directory as runtime discovery. The session
command has no source prefix.

`/promptset --reload` (also `/prompts --reload`) and `/promptattach reload`
share the Engine prompt resolver. At idle they reread the set and attachment
manifests, templates, direct overrides, and instructions under the current
rule-file settings. They keep process overrides and existing resolution
diagnostics and fallbacks, and write neither `prompt.json` nor `config.json`.
They replace the live system message, rebuild Review and resource describers,
and refresh the slash menu, options, and status. Past turns are unchanged.
Both acknowledge success and show their respective updated list. The rebuild
invalidates any previous failed request snapshot and reports that `/retry`
can no longer replay it. Reload is refused during a turn or compaction.
Server keeps the `admin` scope of both commands; Bridge uses the existing
slash command and report mappings.

`crystal`, `crystal space`, and `crystal run` accept `--prompt-set <name>`.
That flag forces the named set for the process even when
its manifest says `enabled: false`. `default` forces the built-in text.
`/promptset` switching, including `default`, is refused while the flag is
set and does not write `prompt.json`. Listing and export stay available.
`--prompt-attachments on|off` is the process switch: omitted or `on` follows
the file flags and order; `off` appends nothing and refuses enable, disable,
up, and down. Listing stays available. Repeatable `--prompt-attachment <name>`
appends those discovered names after the enabled set, even when a manifest
says `enabled: false`. A name that is already enabled stays in its manifest
order and is not appended twice. The same name passed more than once is kept
once, in first-seen order. Combining it with `--prompt-attachments off` is
rejected. A name that is not discovered in Home or the launch workspace fails
startup. `/promptattach enable`, `disable`, `up`, and `down` are refused for a
forced name and do not write `prompt.json`. Other names can still be changed.
Listing stays available and marks every forced row, even if its manifest is
already enabled. A later workspace change that no longer contains a forced
name skips that name and prints a note. These flags do not write
`prompt.json` or `config.json`. Older `promptSet` and `promptAttachments`
keys in `config.json` are ignored and omitted the next time preferences are
saved. There is no migration tool.

## Model

`/model` changes the configured provider and model for the next idle
turn. Crystal `ChatRequest` has no model field; adapters bake the name
and sampling into client options, so the session rebuilds
`IStreamingChatClient`. A compaction model that is on keeps its own
client; otherwise the next summary opens a client for the new session
model and puts the summary reply cap on it. An
approval model that is on keeps its own Review client. The transcript
stays the same conversation.

- `/model` lists catalog models grouped by provider and marks the
  current selection.
- `/model <model>` selects a model on the current provider. If that
  provider does not list the name, a unique catalog match is used. A
  provider name with one model selects that model.
- `/model <provider> <model>` selects across providers. The model id
  is the remainder after the first space and may contain `/`.
- Models that are not listed cannot be selected. A missing API key
  leaves the current client unchanged.
- While a turn runs the choice applies on the next turn (see Next-turn
  settings).
- A successful switch writes `provider` and `model` to `config.json`.
  CLI `--provider` / `--model` still override only that process start.
- Thinking follows the existing rule: switching models never fails.
  Unsupported thinking is omitted; an unsupported stored gear uses the
  provider default and is not rewritten.
- Reasoning history follows "switching never fails" too. An adapter
  replays opaque reasoning state only where its protocol and profile
  can carry it. Every other block keeps its readable text, as
  assistant text or the protocol's readable reasoning field (Ollama
  thinking), and drops the state; a block with no readable text is
  omitted.
- Compaction is not run as part of the switch. The next turn uses the
  new context window.

## Session directory access

`CodingSession` owns directory authorization for one session. Its workspace
resolver carries the live `DirectoryAccessPolicy`, separate from the primary
workspace root and approval grants. Immutable `DirectoryAccess` values contain
canonical absolute `path` and `mode` (`read` or `write`), plus optional `sourcePath`
for the absolute, lexically normalized entry path when it differs from the target.
The entry path is revocation metadata only; authorization always matches `path`.
Write includes read.
The implicit workspace is writable; the most-specific directory rule wins,
including an explicit read-only rule for the workspace or one of its children.
Matching uses directory boundaries and Windows case-insensitivity, resolves tool
paths through symlinks, and checks credential paths independently.

A bare `/model` emits one `ModelsReported` snapshot. The terminal groups
models by provider in one card. Server sends `report.models` to the requester.
Bridge sends the plain catalog and includes the ordered choices in the
structured report for subscribed clients. Selection commands keep their
existing acknowledgements.

The terminal renders each successful `/access` or `/access default` query as
one transcript card. The engine emits one `AccessReported` event with an
immutable `AccessListing`. Server maps it to `report.access`. Bridge sends
plain text plus an `access` report for opted-in clients. Changes keep
their single-line feedback.

`/access` lists the primary workspace and session rules. `/access add <path>
read|write` validates an existing directory and adds or replaces its canonical
rule; `/access remove <path>` first matches the recorded entry path, then the
canonical target, even if the directory or entry symlink no longer exists. A
retargeted entry revokes the original rule, not the new target's independent rule.
Path resolution failures report the path error, not command usage. Paths containing
spaces can be double-quoted. Mutations are refused during a turn
or compaction. Changes immediately save `SessionDocument.access`, refresh the
live model instructions and the `{{directories}}` placeholder, and affect the already-bound executor through the shared
policy. On a new session, any `--allow-read` or `--allow-write` flag makes
those flags the complete seed. They replace workspace defaults, are not merged
with them, and are recorded only as session access metadata, never as
preferences in `config.json` or `access.json`. A resumed session keeps its
saved rules; flags still overlay those rules, and defaults are not loaded.
Conflicting modes for the same canonical root are rejected at launch. When no
flag is set and the session is not resuming, `~/.crystal/access.json` supplies
the seed. That file
is keyed by the canonical workspace root, not the git trust root, and lives
under Home so a project cannot grant itself extra directories. A missing file
seeds nothing. A corrupt file or two modes for one directory seeds nothing and
reports an error; the session still opens. A missing directory, a credential
path, or a bad mode is skipped with a visible error and left in the file.
`/access default` lists the stored rules. `/access default add <path> read|write`
validates like `/access add`, writes the file, and adds the rule to the current
session. `/access default remove <path>` removes the stored rule and the same
canonical rule from the current session only. Other saved sessions are left
alone. Mutations are refused during a turn or compaction.

Built-in file reads in authorized directories use ordinary workspace read
approval. `multi_read` classifies the whole batch before reading. Any unlisted
outside path makes the batch an outside read. A credential path blocks the
batch, including when the tool runs in Full mode. Writes in writable directories follow the current approval mode.
Outside Full mode, `ApprovalPolicy` rejects explicit read-only writes before classification hooks,
grants, or review; write, edit, multi_edit, and apply_patch recheck at path resolution
before file I/O. A patch is rejected whole when any of its paths, including a
move destination, is in a read-only directory.
Full bypasses these directory restrictions through the shared workspace resolver;
changing approval mode restores them without altering saved access rules.
Unlisted outside paths follow the current approval mode. Credential paths
remain forbidden. Relative paths stay relative to the one primary workspace.
Search and enumeration keep their existing root fence and do not automatically
search all authorized directories or traverse cross-root links. The glob, grep,
and search tool descriptions and path schemas explicitly allow workspace-relative
or absolute roots, default to the workspace, and explain session access versus
approval for unlisted outside roots.

Model-bound text describes only what the model should do: stay inside the
workspace and listed directories, leave read-only directories alone, do not
use shell or extensions to get around access, and stop retrying a denied call.
Built-in prompts, tool descriptions, and the session directory access text do
not name approval modes, the Review model, risk classes, or what Full bypasses.
Approval stays a host decision. Work and the `bash` description prefer the
built-in file tools for lookups and changes, and allow bash when those tools
cannot do the job.

Resume restores the saved absolute rules and entry paths, including rules for
missing directories; it never resolves a saved entry to a newly retargeted root.
Invalid saved rules fail closed rather than silently losing read-only restrictions.
`SessionResume.TryLoad` validates access before returning a document, and direct
session construction validates it before allocating session resources. Interactive
startup reports a red error and exits with code 1; in-session resume reports an
error without changing the current session or its rules. Resume does not
reapply workspace defaults, so a default removed during that session stays
removed. Fork does not copy the source session's access. Clear, fork, and a
successful workspace change start from the destination workspace's defaults.
A refused or no-op change does not. Additional roots do not discover
prompts, instructions, plugins, tools, or skills. Existing session files with no
access field load with an empty rule list; rules without `sourcePath` remain valid
and can be removed by their listed canonical target. Shell, background shell, external tools,
and plugins retain their existing approval behavior and are not sandboxed by this
policy. An operating-system sandbox remains deferred.

### File tool results

`edit`, `write`, and `apply_patch` end their result with a numbered excerpt in
the `read` layout (`     12|text`), so the model can check the outcome without
another read. `edit` shows the changed lines with 5 lines of context on each
side; with `replace_all` it shows the first change and the count. `write`
shows the first lines of the file. An excerpt that would be empty, as after
emptying a file, is omitted. Excerpts are model-visible tool text, use LF
separators, and are not stored anywhere else.

`multi_read` accepts a `files` array of 1 to 20 requests with the same path
and line range fields as `read`. The same path may appear more than once.
Results appear in request order. Per-range failures are reported inline. The
call succeeds if any processed range succeeds. Each range has a 20,000-character
budget and the batch stops at the common tool output limit.

`grep` accepts a single `pattern`. Content prints `path:line:text`.
`output_mode` `files` lists each matching path once and `count` prints
`path:count`. `context` (0 to 50) adds neighboring lines as `path-line-text`,
with `--` between separate groups. Content mode streams each file and buffers
at most the requested number of leading context lines. Shared context appears
once, and the last emitted match retains its trailing context when possible.
`limit` defaults to 2,000 and accepts up to 10,000 matches in `content` mode,
or files in the other modes. The limit note requires another match beyond the
limit. Output is also bounded by the tool output size.

`grep` and `search` enumerate candidate paths lazily through the existing
workspace traversal. Text search probes and reads each eligible file through
one stream. `search` keeps only clipped preview text and ranks all matching
paths before rendering a page. The common output limit applies to whole file
entries, including their previews and the page continuation note. When the
page is shortened, the note points to the first omitted result in the same
rank order.

A model entry on a `responses` provider may declare `textTools`. The factory
then gives the adapter a `TextToolBinding` for `apply_patch` and its one
property, `patchText`. The tool stays a JSON tool everywhere in the host:
catalog, disabling, replacement, approval, grants, the transcript, the archive,
and compaction all see `{"patchText": ...}`. Only the Responses adapter changes
the form, and only when the request's own tool definition for that name is a
JSON object with exactly that one string property. Such a tool is sent as
`{"type":"custom","name","description"}` with no schema. A `custom_tool_call`
for it, whole or streamed, is wrapped back into `{"patchText": <text>}` with
the JSON input kind; the stream holds the text until
`response.custom_tool_call_input.done`, falls back to the held deltas when that
event carries none, and emits it once. A call and its result go out as
`custom_tool_call` and `custom_tool_call_output` only when the request offers
the tool as custom and the recorded arguments hold the one string. Otherwise
the pair keeps its recorded `function_call` form, so switching models,
disabling the tool, or a replacement that changed its schema never leaves a
call without a matching result type. A custom call to a name that was not
offered this way stays text input and is refused by name. A tool that can
return an image is never folded, since a custom tool's output is text. The
declaration is refused when the file loads for any protocol but `responses`.

`apply_patch` takes `patchText`: Add File, Update File, and Delete File
sections between `*** Begin Patch` and `*** End Patch`. An Update File section
may carry `*** Move to:` and holds change blocks. A block may start with one or
more `@@ <line>` anchors that must be found, in order, before its lines are
matched. Lines starting with a space are context, `-` removes, `+` adds, and
`*** End of File` ties a block to the end of the file. Matching tries exact
text, then ignoring trailing spaces, then ignoring surrounding spaces, then
ignoring typographic quote, dash, ellipsis, and space differences; the looser
passes run only when the stricter ones find nothing. The patch is read, every
path is resolved and checked, and every Update is computed against the bytes
on disk before the first file is written, so a bad block, a missing file, an
existing Add or Move destination, a credential path, a read-only directory, a
binary or non-UTF-8 file, an oversize result, or a path named in two sections
leaves every file as it was. Sections then apply in order. An Update is written
only if the file still holds the bytes it was computed from. A move writes the
destination before deleting the source. If a write fails part way, the result
names the failing file and the files already changed. Updates keep a byte order
mark, the file's newline style, and whether it ended with a newline.

The patch is classified by its riskiest path, including each move destination:
any credential path makes the call Forbidden, any path outside the session's
directories makes it an outside write, and otherwise it is a workspace write.
A reusable grant for a patch is keyed by its sorted set of paths, not by the
patch body. Plan does not offer it. Edit and Review let a workspace patch pass
without review, like `edit` and `write`.

`multi_edit` takes a nonempty `files` array and an optional boolean
`continue_on_error` that defaults to false. Each entry names an existing
UTF-8 file and a nonempty array of `edits`. Resolved paths must be unique in
the batch. Each edit uses `edit`'s exact matching rules and sees the text from
earlier edits to its file. The engine preflights files before writing anything.
When an edit fails preflight, the tool skips all replacements for that file.
Files and intermediate results share the workspace write limit. Unchanged
text and the UTF-8 byte order mark are preserved.

Approval covers the riskiest target, and reusable grants are keyed by the
sorted set of supplied paths. Invalid arguments, duplicate resolved paths,
and access denials reject the batch. Cancellation stops execution. The tool
compares each file with its original bytes under the write handle before
committing that file. Files are committed in array order and each changed file
is written once.

By default, the first preflight error prevents all writes and the first
commit error stops later writes. With `continue_on_error` set to true,
preflight and commit errors are recorded per file and processing continues.
Any file error returns a failure status. The result lists failed paths and
reasons first, then completed paths with their replacement counts, subject to
the tool output limit. A write I/O error asks the model to reread the file
before retrying because its contents may have changed. The terminal approval
card shows the requested replacements, and ACP previews the computed before
and after text for files that passed preflight in a batch eligible to proceed.

## Approval

The following mode descriptions use workspace access for built-in file tools to
include session-authorized directories of the appropriate read/write capability.
Explicit read-only writes are rejected outside Full; outside paths mean unlisted paths.

Every side-effect tool call is classified before invocation:

- Risk: Read, Write, Privileged, Forbidden.
- Authority: Workspace, OutsideWorkspace, Network, PrivilegedEscalation.
- Grant: Once, Session, Persistent.

Modes:

- Plan: no built-in edit, multi_edit, write, apply_patch, or bash. Workspace reads auto-execute.
  Reads, list, tree, glob, grep, and search of paths outside the workspace ask the operator.
  When Skills is enabled, any path inside a Skills search directory
  (`skill` / `skills` trees) auto-executes as a workspace read. The
  comparison uses the final target of each symbolic link. External
  tools listed for Plan keep Write + Workspace and still go through
  approval.
- Default: Workspace Read auto-executes. Write, shell, and
  paths outside the workspace ask the operator.
- Edit: workspace file changes for built-in `write`, `edit`, `multi_edit`, and `apply_patch`
  pass without review. Shell, external tools, and paths outside the
  workspace still ask.
- Review: workspace file changes for built-in `write`, `edit`, `multi_edit`, and `apply_patch`
  pass without review, same as Edit. Another model checks
  each remaining side-effect call (Codex guardian-style), including
  bash, bash_start, bash_stop, reads, list, tree, glob, grep, search, write, and edit of paths outside the
  workspace, and external Write. Workspace reads and Skills search
  directories still
  auto-execute. A bounded transcript excerpt is attached: the first
  and latest user turns as authorization anchors, other user turns
  that fit, then recent assistant and tool evidence. A compaction
  summary stands in for folded user turns. Without that evidence the
  host asks the operator. Later user messages refine the task; a
  status question does not revoke earlier authorization. Answers the
  user gave through the question tool count as authorization evidence.
  The reviewer
  returns `outcome` (allow / deny / ask), `risk_level` (low / medium
  / high), `user_authorization` (low / medium / high), and
  `rationale`. Allow executes. Deny becomes model-visible rejection
  text. Ask, Forbidden-allow, and forced-prompt allow fall back to the
  operator. A transient review request failure is retried with the
  `approvalRetry` policy (default five retries, same backoff shape as a
  model round); if it still fails the host asks the operator. Review is
  not a grant and is not full pass-through.
- Audit: the same reviewer and transcript rules as Review, but
  workspace `write`, `edit`, `multi_edit`, and `apply_patch` are also checked. They do not
  auto-pass.
- Full: all tool calls pass without review or operator approval, including
  outside-workspace, Network, Privileged, Forbidden, and forced-prompt calls.
  Session read-only directory rules and execution path fences do not restrict
  Full. Credential paths remain prohibited by file tools. Tool catalogs,
  argument validation, OS permissions, cancellation, and budgets still apply.
  Session and Persistent grants apply only to ordinary Workspace Read/Write
  calls outside Full; they cannot bypass a raised classification.

The reviewing model is the session model unless `approvalModel` is
enabled in `config.json`. The object is `enabled`, `provider`, `model`,
and optional `thinkingEffort`, `serviceTier`, `speed`, and `contextWindow`. An omitted object means off.
`serviceTier`, `speed`, and `contextWindow` apply to that reviewer only and must be tokens the
reviewer model lists; an enabled reviewer with an unlisted token fails at
startup. An unset slot sends no tier or speed: a reviewer is configured on
its own, and the session's per-model `tierSelections` and `speedSelections`
do not apply to it, even for the same model. An unset `contextWindow` is the
reviewer model's first declared budget, and the session's `contextSelections`
do not apply either; the budget fixes the review client's output cap.
`/approval tier`, `/approval speed`, and `/approval context` cycle the reviewer
model's list, including the unset slot, or select a listed token, and write
`config.json`. Selecting another reviewer model clears all three slots.
`enabled: false` keeps a stored provider, model, and gear unused, and
Review and Audit follow `/model` and the work thinking gear. While
enabled, review calls use a separate client and that provider's
credentials. `/model` and the work thinking gear do not apply. The
reviewer uses the stored gear; a stored gear the model does not offer
falls back to the provider default, like the work gear. Review usage is not added to the work
transcript. A missing credential, a missing catalog model, or a saved
switch that names a model the catalog does not contain fails instead
of falling back to the session model. `/approval model` shows the
switch, turns it on or off, or sets a model or `provider model` and
turns it on; a stored gear is kept. `/approval thinking` cycles the
stored gear or sets one
by name and persists it; it needs a stored or enabled approval model,
but works while the switch is off. `/status` adds
Approval model and Approval thinking rows only while the switch is on.
`/status full` lists the effective retry policies. The status bar does not.
The Approval model row adds the effective tier and speed when either is set.

Extended approval is an optional third model for Review and Audit. It is
not an approval mode, a grant, or the product review in TODO.md. It runs
only after the primary reviewer returns allow on a call that would then
execute. Forbidden and forced-prompt calls already reach the operator, so
they skip it; a primary deny or ask never reaches it. It runs when the
primary `risk_level` is at least the configured trigger (`low`, the
default, means every review allow). It receives the same transcript excerpt
and proposed action as the primary reviewer and, unless turned off, the
primary outcome, risk level, authorization, and rationale. Its verdict uses
the same JSON shape and parser. Allow executes and reports pass reason
`extended review` with both verdicts. Deny returns model-visible text that
starts `The extended approval reviewer declined this action:`. Ask, a request
failure after `approvalRetry`, or unusable output reaches the operator, and
the approval card shows both verdicts. `crystal run` denies that prompt. The
built-in prompt defaults to allow and names the concrete problems that justify
deny or ask: unrequested irreversible destruction, secret exposure, effects on
shared or production systems, unexpected data egress, and signs that
untrusted text steered the call.

`config.json` field `extendedApproval` holds `enabled`, `provider`, `model`,
`thinkingEffort`, `serviceTier`, `speed`, `trigger`, and
`includePrimaryReview` (default true). An omitted object means off, and
default values are omitted on write. An enabled switch needs a provider and
model and never falls back to the session or approval model; a missing
credential, catalog model, or unlisted slot fails. Its client is cached apart
from the work, review, and compaction clients and is rebuilt when its model,
tier, speed, context budget, or output cap changes. Its usage is not added to
the work transcript. Plugin model facts do not describe it.
`/approval extended` shows the switch, `on` or `off` sets it, and a model or
`provider model` selects one and turns it on. `/approval extended thinking`,
`tier`, and `speed` follow the approval-model commands. `/approval extended
trigger low|medium|high` and `/approval extended primary on|off` set the
other fields. Each writes `config.json`. `/status` adds Extended approval and
Extended thinking rows while the switch is on; `/status full` also lists
Extended trigger and Extended primary review.

`crystal run` can set the switch for one process with
`--approval-model on|off`, `--approval-provider`, `--approval-model-id`,
`--approval-thinking`, `--approval-tier`, `--approval-speed`, and
`--approval-context`. Extended
approval has `--extended-approval on|off`, `--extended-approval-provider`,
`--extended-approval-model-id`, `--extended-approval-thinking`,
`--extended-approval-tier`, `--extended-approval-speed`,
`--extended-approval-context`, `--extended-approval-trigger`, and `--extended-approval-primary on|off`.
Those flags are not written to `config.json`.
Passing a provider or model id turns the switch on for that process.
`--approval-model off` keeps any stored names and gear unused and rejects
a provider or model id on the same command. `--extended-approval off`
follows the same rule.

Legacy config values `autoedit`, `fullreview`, and `full-review` still
parse to Edit and Audit.

External tool authors may set `approval` to `inherit` (default) or
`always` at the set level and override it per tool. The operator controls
whether author declarations are effective independently for Home and Project
tools through `externalToolApproval` in `config.json`. Defaults are Home
`author` and Project `host`: installing under `~/.crystal/tools` trusts the
author declaration, while workspace-authored declarations stay under host
policy unless the operator opts in. An effective `always` skips prompts and
Review for ordinary workspace-bounded calls. Classification, schema checks,
credential-path rejection, path fencing, and other execution safety floors
still apply. Tool updates inherit the declaration; there is no content hash or
version-bound trust grant.

A disk plugin tool can declare `AutoApprovesReadOnlyNetwork`. The declaration
only has an effect when the plugin loaded from Home, the tool is not a
built-in replacement, and the plugin classifier rates the call Read risk with
Network authority and no forced prompt. `PluginCatalog.ReadOnlyNetworkTools`
holds those names and `ApprovalPolicy` passes such a call before the
Workspace-authority check, so the prompt and Review are skipped. The
classification is not rewritten. Network calls from any other tool, any
Write or Privileged call, and any call from a project plugin still need
approval. This is separate from the external `approval: always` path, which
only covers Workspace-authority calls.

Do not name a mode `auto`. That word is ambiguous between review and
full pass-through.

When a call auto-passes (policy, remembered grant, review allow, or
extended review allow),
the shell prints a panel with Title Case fields: Status, Reason, Risk,
and Authority, plus the classifier summary. A review allow also prints
Outcome, review Risk, Authority, and rationale. An extended review allow
then prints the same fields again under an `Extended review` rule.

Persistent grants are stored in `~/.crystal/permissions.json`. Existing grants
remain readable, but only apply when the current classification is Workspace
Read/Write without `RequirePrompt`. OutsideWorkspace, Network, Privileged,
Forbidden, unknown classifications, and `RequirePrompt` cannot use or create
reusable grants. Their operator allow applies once, regardless of the scope
returned by the front end. Forced-prompt restrictions apply outside Full mode.
`RequirePrompt` also prevents a reviewer Allow from
executing: Deny still rejects, while Allow and Ask reach the operator. The
headless front end denies any such operator prompt.

An operator denial can carry an optional reason in `ApprovalChoice`. The
engine treats blank text as no reason and includes a nonblank reason in the
model-visible rejection result without changing the approval decision event's
`operator_choice` reason code. Denying still rejects the call and grants no
permission. A denial with no reason keeps the existing rejection text.
The terminal uses the same reason editor for all operator approval prompts,
including those reached after primary or extended review. The server accepts
an optional `reason` on `deny` answers for those same prompts. The reason is
tool result text, not interaction resolution metadata. Bridge accepts it in
ACP permission response metadata only when the client opted in and selected
`deny`; clients without the capability keep the standard permission behavior.

## Compaction

Crystal does not reduce context. Before each model round, and again
before the post-turn compaction check, optional microcompaction may
replace old successful tool results with `Tool result omitted after
compaction.` It does not call a model. The last `protectTurns` user
turns stay intact, then the newest `protectTokens` of older successful
results stay intact. Older successful results are replaced only when
the estimated size of the removed text is more than `minimumTokens`.
The placeholder that replaces them is not subtracted from that estimate.
User text, assistant text, and
failed results stay. The walk stops at the previous summary. The
archive, the screen, resume, fork, and export keep the original tool
text. A rewrite is saved on the model transcript. Side questions prune
their outgoing copy without clearing the main conversation's usage anchor.
The following compact decision uses the rewritten transcript's estimate, because the previous
provider usage still counts the removed text. Microcompaction is off
when `microCompaction` is omitted. `/compact micro` toggles it, and
`on` or `off` sets it, writes `config.json`, and does not summarize.
It is refused during a turn or compaction. `/status` adds a
Microcompaction row only while it is on. Defaults are 2 turns, 40000
protected tokens, and 20000 minimum tokens. `protectTurns` must be at
least 1. The token counts must be non-negative. Invalid values refuse
startup. Full compaction's own prune does not follow this switch.

Resource trimming is a projection of the outbound request, not a change to the
transcript. `ResourceTrimmer` (one per session and one per image-capable child
run) chooses which held resources `MultimodalTranscript.Convert` expands into
bytes; `MultimodalStreamingTurn` asks it before each model call. A resource it
omits is converted to its marker text such as `[Image #N]`, the existing
behavior for a marker with no held attachment. The transcript, held attachments, saved session, fork, and export are untouched. Omission is one-way for the life of the
trimmer, so a trimmed resource does not return when a newer one arrives and the
request prefix, which a provider may cache, changes only when a trim fires.
Automatic trimming fires when the trimmable resources in the transcript exceed
`keepRecent + slack`, and then keeps the newest `keepRecent`. A byte budget
(`maxBytes`, 0 for none) fires at once and drops the oldest trimmable resources
until the inline bytes fit, always keeping the newest. Trimmable means a
resource referenced by a tool result, plus operator-attached ones when
`includeUserResources` is set. `resourceTrim` in `config.json` holds `enabled`
(true), `keepRecent` (16, at least 1), `slack` (8), `maxBytes` (134217728), and
`includeUserResources` (false); the object is omitted when all are default and
invalid values refuse startup. A provider definition in `providers.json` may
carry a `resourceTrim` object with `keepRecent`, `slack`, `maxBytes`, and
`includeUserResources`. Each value it sets replaces the global one for that
provider's models (`HarnessSettings.EffectiveResourceTrim`); `enabled` stays
global. When a later provider file overlays the same name and protocol, its
object replaces the earlier one. `/trim` with no argument or a count trims to
that many now, `all` keeps none, and `on` or `off` switches automatic
trimming and writes `config.json`. It is refused during a turn or
compaction. The omissions live in memory: `/clear` and resume reset them and
the limits apply again on the next request. A 413 is not handled separately.

Reserved output is `reservedOutputTokens` when set. Otherwise it is
the smallest of 20000, the model `maxTokens`, and a quarter of the
window, so a small window keeps most of itself for input. The
compaction ceiling is the lesser of the configured fraction of the
window and the window minus the reservation. Raising the reservation
lowers that ceiling, and lengthens the reply, only when the reservation
is already the tighter of the two. While the fraction leaves a larger
gap, a bigger reservation changes neither. A model request asks for
at most `min(maxTokens, window - ceiling)`, so the prompt and the reply
fit the window together. A model without `maxTokens` sends no cap and
keeps the provider default. Switching the selected context budget
rebuilds the session client and drops the cached plugin session client,
plugin image client, and image-description client, because each output
cap is fixed when that client is opened. The review client is dropped
when its own budget or output cap changes, including when review uses
the session model.

The size that is compared with that limit is the last finished model
round's provider-reported input plus output, plus a local estimate of the
items added after the final item of that round (normally tool results). The
report is the anchor. It is matched by item identity, so a rewrite of the
transcript, such as microcompaction or compaction, drops the anchor and the
next check estimates the whole list until a round reports again. A round
with no usage from the endpoint sets no anchor. Without an anchor, the whole
list is estimated and the last reported usage is checked beside it. With one,
the anchor already holds that report. A reasoning block counts once: the
larger of its readable text and its provider state, because that state
repeats the text. When the classic estimator is used, ASCII text uses four
characters per token rounded up, and each non-ASCII Unicode scalar counts
as one token. This is a conservative fallback, not a model tokenizer;
provider-reported usage remains authoritative.

The built-in `default` selection currently resolves to `classic` without a
fallback. Both names persist separately so a future change to `default`
can leave explicit `classic` selections intact. Missing settings use `classic`.

Engine binds an offline text estimator to the asynchronous turn, including
child turns with their own model facts, and to post-turn and manual compaction.
The selection is process-local. Saving a new selection only changes persisted
settings. Thinking and Writing use the same model-bound estimator. Engine
publishes the running total on text and reasoning deltas in
`StreamReceived.EstimatedTokens`. Retry and round start reset the accumulator.
The terminal groups saved child notes, including context estimates, in a
counted Notes block. F4 persists `childNotes` in `transcript.json` independently
of report folding. Changing it resets only Notes overrides. The default
`collapsed` and `expanded` allow manual toggling. `hidden` omits the entire block.
The terminal marks the start of a running child's turn after loading its
archive and before replaying live events so automatic folds follow that turn.
Built-ins preserve run boundaries across deltas, including split surrogate
pairs. A failed streaming callback falls back to the full classic total for
that attempt. Progress never trains an estimator or contributes to usage.
Protocol factories can implement `IProviderTokenEstimator`. The override,
built-in and disk factory lookup follows chat routing. Auto silently uses
classic when no factory offers an estimator. An explicit unavailable choice
reports a fallback. A plugin can also register a standalone estimator.

Heuristic measures letter and digit runs, horizontal and vertical spacing,
ASCII punctuation, East Asian text, Cyrillic and Arabic text, and remaining
Unicode by UTF-8 size. Adaptive uses these eight features as a cold start.
Each eligible reply contributes a normalized outer product and target vector.
The host stores 72 numbers per adaptive identity. Decay is 0.99 per accepted
sample. Bounded ridge regression shrinks weights toward one. Samples below
32 heuristic units or outside a quarter to four times that estimate are ignored.
Only completed single-candidate, single assistant text responses with positive
output usage and no reported reasoning tokens are eligible.

`estimators/<digest>.json` holds finite numeric state, aggregate sample counts,
mean absolute relative error measured against the previous fit and the UTC
update time. Older arrays load with empty statistics and upgrade on update.
No request or response text is stored. The digest covers
format, estimator owner, name and state version, provider, protocol, endpoint
without credentials, query or fragment, and model. Writers compute outside the lock, then verify the revision under an exclusive
sibling lock. A concurrent commit causes a bounded retry against fresh state.
The winner replaces the file atomically with
owner-only permissions on Unix. Prolonged contention skips a sample. Malformed
JSON starts cold. A failed learner or storage operation falls back to classic
for the operation. The store is independent of saved sessions and their deletion.

Server and Bridge invoke the same CodingSession operations for offline
previews, settings and statistics. Preview opens a quiet estimation scope
without invoking a chat client or observing a sample. It accepts an optional
catalog model and estimator selection for that call only. Settings and reset
require an idle session. The token_estimator option displays the saved
selection and publishes changes through SessionOptionsChanged. The startup
strategy remains fixed. Reset atomically replaces the active learner's state and statistics with
an empty snapshot and a new generation under that same lock. Samples from
turns bound before the reset cannot repopulate the cleared state. Stream estimates appear on HTTP
text and reasoning events and in ACP chunk metadata.

When that size crosses
the lesser of the configured fraction of the model context window and
the usable window (context minus reserved output), the host:

1. Clears old tool results outside a protected recent band of 2 user
   turns and 40000 tokens, when that frees more than 20000 tokens.
2. Asks for one structured summary of older turns, folding any
   previous summary, and keeps a recent tail verbatim. The tail is 25%
   of the usable window, at least 2000 tokens and at most 32000. That
   summary request follows the same `retry` policy as a model round.
   The session model writes it unless `compactionModel` is enabled.
   The summary prompt caps its reply at one quarter of the compact
   ceiling, at most `min(writer maxTokens, 16384)`, and never more than
   half the effective summary window, so the result lands below the
   ceiling that would trigger the next compaction. The writer is the
   session model, or the compaction model when that is on. A writer
   without `maxTokens` still sends that cap. The cap is fixed on the
   summary client. Crystal's `ChatRequest` cannot lower one call, and
   the session client keeps the turn cap. A summary whose finish reason
   is `length` is not stored. When the built-in output template is present,
   every required heading must be returned. Custom output formats are not
   forced to use those headings, but empty, non-readable, or strongly
   digit-dominated responses are rejected.
3. Stops if the summary request itself cannot fit or the summarizer
   returns nothing and prune did not help. The turn does not retry
   compaction in a loop.

CTX percent uses the last model round's provider usage while a round is
streaming, then a separately marked `~` estimate after each tool batch until
the next round reports. That estimate is the anchored size above, so it adds
only the new tool results to the last report. Estimates never replace saved
provider usage and are not part of cumulative usage. CTX is not the sum of rounds in
the turn. The status bar can show 100% when usage meets or exceeds the
window. Compaction does not block the session loop: the progress row
stays on `Compacting` and the composer remains usable.

`/compact` (alias `/summarize`) runs immediately and does not wait for
the threshold. When the retained tail already holds every turn, it still
summarizes everything before the latest user turn. A session with nothing
before that turn prints `Nothing earlier to compact`. It is refused while
a turn is running. `/compact full` takes no argument. It folds the whole conversation, including
the latest user turn, into the summary and keeps no tail, so the model
context becomes the live system prompt and the summary. It follows the same
display rules as `/compact` and prints `Nothing earlier to compact` when the
session has no conversation. `/compact model`, `/compact thinking`,
`/compact tier`, `/compact speed`, and `/compact context` show or set the
optional summarizer, its gear, and its own service tier, speed, and context
budget. `/compact summary` toggles
`showCompactionSummary`, and `/compact auto` (alias `automatic`) toggles
`showAutomaticCompactionSummary`. `/compact micro` toggles microcompaction.
Any of those commands accepts `on` or `off`, writes `config.json`, and does
not summarize. Any other argument is rejected.
`compactionModel` in `config.json` is `enabled`, `provider`, `model`,
and optional `thinkingEffort`, `serviceTier`, `speed`, and `contextWindow`.
An omitted object means off, and `enabled: false` keeps a stored provider, model, gear,
and slots unused. A slot applies to the summarizer only, must be listed by
its model, and sends no tier or speed when unset; an unset context is the
model's first declared budget. `/tier`, `/speed`, and `/context` change only
the session client, never an approval, extended approval, compaction, or
image client on the same model.
While off, the summary request uses the session model and omits
reasoning. It does not reuse the session client, because that client
keeps the turn output cap. The host opens a summary client with the
summary reply cap, and opens it again when the model, tier, speed, context
budget, or cap changes. While on, the host opens a separate client and maps that
model's gear the same way as the approval model: no thinking omits
reasoning, `off` disables it when the model allows that, and `default`
or an unsupported gear uses the provider default without changing the
saved gear. Changing the session model does not replace that client.
A side question that must summarize first opens its own summary client
and releases it; the answer still uses the session model.
The trigger, retained tail, and CTX percent stay on the session
window. The summary prompt budget is the smaller of that window and
the compaction model's own context budget. A summary that cannot fit
takes the existing path that does not write one. `/status` adds a
Compaction model row only while the switch is on.
`crystal`, `crystal space`, and `crystal run` accept
`--compaction-model on|off`, `--compaction-provider`,
`--compaction-model-id`, `--compaction-thinking`, `--compaction-tier`,
`--compaction-speed`, and `--compaction-context` for one process.
Those flags are not written to `config.json`. `on` needs a saved
selection or a provider and model id on the same command.
User and assistant text in the folded head are replaced
by the summary; they are not kept beside it. The screen keeps the earlier
lines. When `showCompactionSummary` is on (the default; omitted from
`config.json` when on, `false` when off), a manual `/compact` prints the
stored summary under those lines in a rounded panel titled `Earlier context`.
Automatic compaction prints `Compacted context` only, unless
`showAutomaticCompactionSummary` is on. That switch defaults off, is omitted
from `config.json` until enabled, and uses the same panel. It does not change
`/compact` itself. A compaction with no summary text does not print one. A side
question that summarizes a private copy does not print it.

A session holds an exclusive operating system lock on
`~/.crystal/sessions/<id>.lock` for the id it has open (`SessionStore.TryLock`).
The lock ends with the process, so a crash leaves nothing to release. The
empty lock file stays on disk after a clean exit, because deleting it would
let two holders lock different files. Resuming a session that is already open
fails with `Session is already open  <id>`, at launch and in `/resume`. A
launch that loses the race fails when the session is created. `/clear`,
`/fork`, and `--fork` take a new id and are not affected. Listing and reading
stay unlocked.

Sessions are written to `~/.crystal/sessions/<id>.json` after each
completed turn, after a child invocation settles, after a successful `/compact`,
and on an orderly exit
when the transcript has a user message or a compaction summary. A running
turn is also checkpointed: after its user message is added, after each model
round, and after each tool batch is committed to the archive. A checkpoint
uses the live model context, and a tool call without a result gets the
checkpoint-only result described for child checkpoints; the live turn is not
changed. A turn that ends without a result, including a recalled message, is
saved again with the state the next turn starts from. A checkpoint that cannot
be written prints one note and does not fail the turn. A process that is killed
or loses power therefore loses at most the model round or tool batch in flight.
Child invocations are not checkpointed while they run; the parent checkpoint
records them as unfinished. The
file stores the compacted model transcript (live system prompt, one
summary, recent tail, and reasoning items with their readable text and
opaque provider state), the last usage snapshot, and cumulative provider usage.
Switchable thinking-chain compression is deferred product work. The host
does not, after a thinking pass, ask a model to compress and summarize
that thinking according to a requirement. Context compaction,
microcompaction, `verboseThinking`, and Anthropic `thinkingDisplay`
`summarized` are not that path. No prompt file, configuration field, or
command is reserved for it.
`crystal --resume` (`-r`) opens a terminal selector for this workspace.
`crystal --resume <id>` loads that file and stays in the process workspace.
`crystal --resume <path>` lists that directory, asks for trust before the
selector, and enters the directory after a session is chosen. Escape leaves
the process workspace unchanged. `crystal --resume all` lists every workspace,
shows each path, and enters the chosen session's workspace after trust.
`--workspace` and `--resume <path>` must name the same directory when both
are set. A missing or empty session exits without entering the TTY.
`/resume`, `/resume <path>`, and `/resume all` use the same rules inside a
running session. `/resume <id>` restores that transcript and stays in the
current workspace. The word `all` is reserved. A value that is both an
existing directory and a session id is rejected. After a workspace change,
the live system prompt is refreshed from that directory's Plan, Work, or custom-mode text;
the summary and tail are kept. The selector lists resumable sessions newest
first by update time, supports typing to filter by id, preview, or workspace
path, and leaves the current session untouched on Escape. Both terminal entry
points map session summaries to Display `ResumeOption` values through
`SessionPicker`. Display `ResumePicker` owns search, selection, and the
height-based list viewport and paints the scrollbar with
`TranscriptScrollbar`. Both entry points load `resumeDensity` from the
selected Crystal Home's `transcript.json` (compact, comfortable by default,
or spacious). The viewport counts complete entries, gaps and local date
headings, repeating the first visible group heading after scrolling. Weeks
start on Monday. Missing dates fall under Older. Only display IDs are
shortened. Search, lock probes and actions retain full IDs. `SessionRenderer` pauses the composer, routes decoded
input to the page, and restores the previous frame on exit. Wheel input
scrolls the list and moves the selection only when it would leave the
viewport. Usage is restored
so the status bar, `/status`, and the next compact decision
have a baseline. Sessions saved before cumulative usage was introduced retain
an unknown cumulative value rather than treating their last request as the
whole session. `/clear` starts a new id.

`/sessions` lists resumable sessions for the current workspace in descending
update order; `/sessions all` includes every workspace. The current id is
marked and every row keeps the complete id for use with `/resume <id>` or
`/fork <id>`. Empty and unreadable session files are omitted.
Workspace-scoped history scans resolve each distinct workspace path once per
scan. Statistics aggregate the saved documents as they are read and skip
the summary and sorting steps used for the resume list.

Session topics. `TopicModelSettings` (`topicModel` in `config.json`) holds
the switch, an optional own provider and model, the thinking gear, and own
tier, speed, and context. `HarnessSettings.ForTopic` returns the session
settings unchanged when there is no own model, so the session tier, speed,
and context apply; with an own model it uses the same `ForModel` path as the
side models. `TopicNaming` owns the topic, its source, the attempted flag,
lock, cancellation source, generation counter, and background task.
`CodingSession` supplies a prepared chat request and an auxiliary client.
The `ActivityChanged` and `Completed` events let the session coordinate the
progress row, persistence, and chrome. After a completed turn, the session
checks `TryBeginAutomatic` and starts one background request
(`Task.Run`, cancelled by `/clear`, resume, a manual
topic, and close) on a separate client that keeps the model's own output
cap, because reasoning tokens count against it, the
`topic.md` system text, and `CompactionText` of the archive cut to 8000
characters. `SessionActivity.NamingTopic` (`naming_topic` on the wire,
`Naming Topic` in the progress row) is set while the request runs and only
when no turn or compaction owns the row. It starts after `TurnFinished`
is published, because the turn footer clears the progress row. A
`New conversation` answer clears the attempted flag so the next completed
turn asks again; a failed or cut reply does not. Only a cancellation of the
naming token itself is silent; a provider timeout, which also surfaces as a
cancellation, is a failure that says the request timed out and clears the
running request. The reply is read inside the request's `try` and handled
outside it, so a session save that fails after naming keeps the topic in
memory and reports `not saved` once instead of a naming failure. The request
starts with no origin and no input capture, like a turn or a side question, so its notes,
`ChromeChanged`, and activity reach every Server client and every Bridge
session and never fail the request that asked for it. A turn may start while
naming runs: naming keeps its own client, and when it ends inside a turn it
does not clear the turn's progress row. A generation counter drops a stale
reply. A reply with no text says why: cut at the output limit, a tool call,
or empty. The result is
normalized by `SessionTopic` (one line, no quotes or trailing period, at most
80 characters); `New conversation` is treated as no answer. The session is
saved and `ChromeChanged` carries `SessionChrome.Topic`. The session file
stores `topic` and `topicSource` (`model` or `operator`); `SessionSummary`
and `SavedSessionInfo` carry `Topic`, and `SessionSummary.Title` falls back
to the first user message. Bridge sends `session_info_update` with the new
title when `ChromeChanged` changes the engine session id or topic. It uses
the id and workspace from the same event. The title is the topic, or the first
user message when the topic is empty, or an empty string when the conversation
has neither. `ConversationCleared` carries that title with the new engine id.
`/topic` is `SessionVerb.Topic`; Server treats a bare `/topic` as operate and
every other form as admin. The option catalog offers `topic`, `topic_model`
(`session` plus catalog models), and `topic_thinking`, plus `topic_tier`,
`topic_speed`, and `topic_context` for an own model. `/clear`, `/resume`, and
`/fork` publish `ChromeChanged` before `ConversationCleared` or `HistoryReplayed`.
The snapshot chrome, including the session id and topic, updates only from
`SessionStarted` and `ChromeChanged`. `/clear` and a fork start without a
topic.

`/fork` first persists the current conversation, copies its transcript,
compaction summary, todos, mode, counters, and usage baseline to a new id, and
continues on that id. The source snapshot remains available under its original
id and is not overwritten by the branch. `/fork <id>` branches a saved session
instead. A branch uses the current workspace and a refreshed live system
prompt. Forking stops a running turn before taking the snapshot; listing
sessions does not.

## Home directory

Self-contained release archives are named
`CrystalCode-<operating-system>-<architecture>.zip`. The supported values
are `linux-x64`, `linux-arm64`, `linux-musl-x64`, `linux-musl-arm64`,
`macos-x64`, `macos-arm64`, `windows-x64`, and `windows-arm64`. The `musl`
variants target Alpine and are built and tested in the Alpine .NET SDK image
because GitHub provides no musl runners. The shell installer selects a musl
asset when it finds `/etc/alpine-release` or a musl `ldd`. The platform
installers replace the full platform release contents under `binaries/code/`.
Developers install the current checkout with `scripts/install-local.sh` or
`scripts/install-local.ps1`. Those scripts publish Release into `build/`
using the release workflow arguments (`--self-contained true`,
`PublishSingleFile=true`, and the matching runtime), then replace the full
contents of `binaries/code/`.

```text
~/.crystal/
  binaries/code/CrystalCode (CrystalCode.exe on Windows)
  config.json
  providers.json
  providers/*.{json,yaml,yml}
  providers/<category>/*.{json,yaml,yml}
  prompt-history.jsonl
  credentials.json
  permissions.json
  trusted.json
  instructions.md
  prompts/work.md
  prompts/plan.md
  prompts/review.md
  prompts/review.user.md
  prompts/review.extended.md
  prompts/review.extended.user.md
  prompts/topic.md
  prompts/pursue.system.md
  prompts/pursue.user.md
  prompts/pursue.continue.md
  prompts/compaction.system.md
  prompts/compaction.user.md
  prompts/image.system.md
  prompts/image.user.md
  prompts/audio.system.md
  prompts/audio.user.md
  prompts/video.system.md
  prompts/video.user.md
  prompts/document.system.md
  prompts/document.user.md
  prompts/agents/general.md
  prompts/agents/work.md
  prompts/agents/plan.md
  promptsets/<name>/prompt.json
  promptsets/<name>/work.md
  promptsets/<name>/plan.md
  promptsets/<name>/review.md
  promptsets/<name>/review.user.md
  promptsets/<name>/review.extended.md
  promptsets/<name>/review.extended.user.md
  promptsets/<name>/topic.md
  promptsets/<name>/pursue.system.md
  promptsets/<name>/pursue.user.md
  promptsets/<name>/pursue.continue.md
  promptsets/<name>/compaction.system.md
  promptsets/<name>/compaction.user.md
  promptsets/<name>/image.system.md
  promptsets/<name>/image.user.md
  promptsets/<name>/audio.system.md
  promptsets/<name>/audio.user.md
  promptsets/<name>/video.system.md
  promptsets/<name>/video.user.md
  promptsets/<name>/document.system.md
  promptsets/<name>/document.user.md
  promptsets/<name>/agents/general.md
  promptsets/<name>/agents/work.md
  promptsets/<name>/agents/plan.md
  prompt-attachments/<name>/prompt.json
  prompt-attachments/<name>/work.md
  prompt-attachments/<name>/plan.md
  prompt-attachments/<name>/review.md
  prompt-attachments/<name>/review.user.md
  prompt-attachments/<name>/review.extended.md
  prompt-attachments/<name>/review.extended.user.md
  prompt-attachments/<name>/topic.md
  prompt-attachments/<name>/pursue.system.md
  prompt-attachments/<name>/pursue.user.md
  prompt-attachments/<name>/pursue.continue.md
  prompt-attachments/<name>/compaction.system.md
  prompt-attachments/<name>/compaction.user.md
  prompt-attachments/<name>/image.system.md
  prompt-attachments/<name>/image.user.md
  prompt-attachments/<name>/audio.system.md
  prompt-attachments/<name>/audio.user.md
  prompt-attachments/<name>/video.system.md
  prompt-attachments/<name>/video.user.md
  prompt-attachments/<name>/document.system.md
  prompt-attachments/<name>/document.user.md
  prompt-attachments/<name>/agents/general.md
  prompt-attachments/<name>/agents/work.md
  prompt-attachments/<name>/agents/plan.md
  skill/<name>/SKILL.md
  skills/<name>/SKILL.md
  modes/<name>/mode.json
  modes/<name>/prompt.md
  tools/<directory>/tools.json
  data/tools/<directory>/
  mcp.json
  mcp/<name>/server.json
  plugins/
  data/plugins/<directory>/
  sessions/<id>.json
  sessions/<id>.lock   (locked while a session has the id open)
  media/<sha256>
  logs/
  server/<pid>.json   (crystal server discovery file, owner-only)
  space/
```

Every Home file the host replaces (`config.json`, `credentials.json`,
`permissions.json`, `trusted.json`, `access.json`, sessions, media, prompt
history, and the `enabled` or model fields it edits in manifests) is written
through `AtomicFile`: a uniquely named dot-prefixed `.tmp` sibling, flushed
with `FileStream.Flush(flushToDisk: true)`, then renamed over the target. A
crash or power loss leaves the old or the new file, never a truncated one.
Owner-only files are created with that mode; other files keep the mode of the
file they replace. Operator configuration files follow a symbolic link and
replace its target; sessions, media, and manifests replace the link itself.
.NET has no managed directory fsync, so a rename that has not reached the
disk at power loss leaves the previous file. Workspace files written by
`write`, `edit`, `multi_edit`, and `apply_patch` are not covered.

`config.json` stores mutable operator preferences such as the selected provider
and model. `workspaceTrust` asks before the first interactive entry into a
directory (default on; omitted when on, `false` when off). A yes is stored
in `trusted.json` as the git root, or the workspace path when there is no
git repository. That file is not written by the workspace. The operator
space `{home}/space` is trusted without a prompt and without a ledger
entry. Its trust root is that directory even when a parent is a git
repository, so opening it does not grant the parent. `/trust forget` does
not remove that trust or a separate parent grant. A child of `space`
follows the ordinary rule unless `space` is the git root. `crystal space`
creates the directory and opens the terminal there. `/space` switches an
open session to that directory and creates it when it is missing.
`/cd` with a path and `/space` are refused while a turn is running.
`crystal run --space`
uses that directory and creates it when it is missing. It cannot be
combined with `--workspace`. `crystal run`
does not read `workspaceTrust`. `--workspace-trust on|off` is process-only:
omitted or `on` denies an untrusted directory before the session exists,
and `off` skips the check without recording trust. The operator space
passes that check.

For example, an unlimited time budget with finite call limits is:

```json
{
  "executionBudget": {
    "maximumModelCalls": 48,
    "maximumToolCalls": 96,
    "maximumDurationSeconds": null
  },
  "bashTimeoutSeconds": "unlimited"
}
```

`bashTimeoutSeconds` is omitted when it is the 600 second default and
`backgroundBashTimeoutSeconds` when it is the 10800 second default. `null` and
`"unlimited"` both mean no timer. The two timers are independent of each other.

The provider catalog is stored as one or more files. Each file is a root
object keyed by provider name, with an array for multiple protocols under one
name. `ProviderFiles` (`Home`) reads, in order, `providers.json`, the `.json`,
`.yaml`, and `.yml` files directly under `providers/`, and those files under each
first-level subdirectory of `providers/`, each level sorted by ordinal file or
directory name. Directories below a category and other extensions are not read.
The root `providers.json` has no YAML alternative. A subdirectory name only
groups files on disk. It must satisfy
`ExternalToolNames.IsDirectoryName` (1-64 characters, a leading letter, then
letters, digits, `.`, `_`, or `-`), and an invalid name stops startup with an
error that names it. The name is not a provider name, does not appear in the
catalog or the UI, and has no effect on merging. A provider name may be
defined in only one file. A repeat in another file stops startup with an error
that names both files; several protocols for one name go in an array inside
one file. A malformed or invalid file stops startup with an error that names
the file. Provider files are Home-only. No workspace path is read.

The catalog overlays built-in definitions. When any provider file exists, the
files supply the operator catalog and the legacy `config.json.providers` field
is not read; otherwise the legacy field is read. Saving preferences copies
legacy provider definitions to `providers.json` only when no provider file
exists, then preserves the legacy field in `config.json` so an older running
version can continue reading it. Preference saves never rewrite a provider
file. JSON provider files accept `//` and `/* */` comments and trailing
commas (JSONC); the host never rewrites them, so comments survive.
`config.json`, including its legacy `providers` field, remains strict JSON.
`HomeCatalogFile` uses YamlDotNet to read a single YAML document as JSON data
for both providers and themes, then applies their existing validators. Mapping
keys are scalar text. Plain values recognize JSON-format numbers and YAML
boolean and null spellings; quoted and block scalars remain text. Duplicate
keys, anchors, aliases, and explicit tags are rejected. Duplicate model ids
across protocols under one provider are rejected. Editing provider definitions in the TUI is deferred
product work. The catalog changes by editing these files, then restarting.

Project overlay (wins over home for named prompts, prompt attachments,
Crystal skills, and tool sets of the same directory name):

```text
<workspace>/.crystal/
  instructions.md
  prompts/work.md
  prompts/plan.md
  prompts/review.md
  prompts/review.user.md
  prompts/review.extended.md
  prompts/review.extended.user.md
  prompts/topic.md
  prompts/pursue.system.md
  prompts/pursue.user.md
  prompts/pursue.continue.md
  prompts/compaction.system.md
  prompts/compaction.user.md
  prompts/image.system.md
  prompts/image.user.md
  prompts/audio.system.md
  prompts/audio.user.md
  prompts/video.system.md
  prompts/video.user.md
  prompts/document.system.md
  prompts/document.user.md
  prompts/agents/general.md
  prompts/agents/work.md
  prompts/agents/plan.md
  prompt-attachments/<name>/prompt.json
  prompt-attachments/<name>/work.md
  prompt-attachments/<name>/plan.md
  prompt-attachments/<name>/review.md
  prompt-attachments/<name>/review.user.md
  prompt-attachments/<name>/review.extended.md
  prompt-attachments/<name>/review.extended.user.md
  prompt-attachments/<name>/topic.md
  prompt-attachments/<name>/pursue.system.md
  prompt-attachments/<name>/pursue.user.md
  prompt-attachments/<name>/pursue.continue.md
  prompt-attachments/<name>/compaction.system.md
  prompt-attachments/<name>/compaction.user.md
  prompt-attachments/<name>/image.system.md
  prompt-attachments/<name>/image.user.md
  prompt-attachments/<name>/audio.system.md
  prompt-attachments/<name>/audio.user.md
  prompt-attachments/<name>/video.system.md
  prompt-attachments/<name>/video.user.md
  prompt-attachments/<name>/document.system.md
  prompt-attachments/<name>/document.user.md
  prompt-attachments/<name>/agents/general.md
  prompt-attachments/<name>/agents/work.md
  prompt-attachments/<name>/agents/plan.md
  skill/<name>/SKILL.md
  skills/<name>/SKILL.md
  modes/<name>/mode.json
  modes/<name>/prompt.md
  tools/<directory>/tools.json
  plugins/<directory>/plugin.json
  data/tools/<directory>/
  data/plugins/<directory>/
<workspace>/.crystal.md
```

`config.json` is not part of the project overlay. Operator preferences load
from the Home `config.json` only; workspace-level configuration is deferred
product work.

Operator plugins and external tool sets keep their own runtime data under a
`data/` root, split by kind. The global root is `{home}/data`; the project root
is `<workspace>/.crystal/data`. Each extension's global directory is
`{home}/data/{plugins|tools}/<directory>` and its project directory is
`<workspace>/.crystal/data/{plugins|tools}/<directory>`. Both are separate from
the `tools/` and `plugins/` install trees. The host resolves both paths and
creates the directories when the extension first receives them, at plugin
attach or before a tool call; it never writes secrets there. A
dotnet host tool reads them from `ToolHostContext.GlobalDataDirectory` and
`ToolHostContext.ProjectDataDirectory`. An exec child reads them as the
per-process environment variables `CRYSTAL_TOOL_DATA` (global) and
`CRYSTAL_PROJECT_DATA` (project). A disk plugin that implements
`CrystalCode.Plugins.Data.Interfaces.IPluginDataDirectory` receives them through
`AttachDataDirectories`.

Overlay is built-in default, then `~/.crystal`, then the project
`.crystal`. A selected prompt set sits between the built-in text and the
direct Home files. Named prompt files replace Work, Plan, Review, the Review
user turn, topic naming, compaction, and resource descriptions.

Built-in Work and Plan identify the assistant as Crystal Code. Operators
who replace those files choose their own identity.

`instructions.md` and `.crystal.md` are appended under
"Workspace instructions" on Work and Plan only. Review does not receive
that instruction block. Enabled prompt attachments can still append to
Review. Files may be `.md`
or `.txt`. Empty files are treated as missing. The host never writes
prompt files. The host appends a non-overlayable `<env>` block between
the Work or Plan body and those instructions. When Skills is enabled,
available-skill guidance is appended after the env block. The `<clock>`
and `<approval>` blocks follow the instructions.

Skills are OpenCode-compatible `SKILL.md` folders. They are loaded
on demand through the `skill` tool. Available-skill guidance lists
name and description only; it does not include absolute paths. The guidance,
Work, and Plan tell the model to load a matching skill before starting the work
and to follow it, ranked below the user and workspace instructions. When
Skills is enabled, `read`, `multi_read`, `list`, `tree`, `glob`, `grep`, and `search` of paths inside a Skills
search directory (`skill` / `skills` trees, including files that are
not `SKILL.md`) auto-execute as workspace reads. The comparison uses
the final target of each symbolic link. Other
outside-workspace reads ask the operator, or go to the Review model
in Review or Audit. They never replace Work, Plan, or Review. `config.json` field `skills`
enables or disables the feature
(default `true`). When `false`, the tool is omitted and skill guidance
is not appended. Later sources overwrite earlier ones with the same
skill name.

- Global: `~/.claude/skills/<name>/SKILL.md`,
  `~/.agents/skills/<name>/SKILL.md`,
  `~/.config/opencode/{skill,skills}/<name>/SKILL.md`
  (`XDG_CONFIG_HOME` is honored), `~/.opencode/{skill,skills}/<name>/SKILL.md`,
  then `~/.crystal/{skill,skills}/<name>/SKILL.md`.
- Project: walk from the workspace up to the git root. At each
  directory, scan `.claude/skills`, `.agents/skills`,
  `.opencode/{skill,skills}`, and `.crystal/{skill,skills}`. Crystal
  paths overwrite OpenCode-compatible paths of the same name.

Each `SKILL.md` needs YAML frontmatter with `name` and `description`.
The skill id is the containing directory name when that name is 1–64
characters of lowercase alphanumerics with single hyphens. Frontmatter
`name` may be that id or a display title and does not have to match
the directory. If the directory name is not a valid id, a valid
frontmatter `name` is used instead. Folded (`>`) and literal (`|`)
YAML descriptions are accepted.

`AGENTS.md` and `CLAUDE.md` are OpenCode-compatible rule files, not
prompt overlays. They are combined into the same instruction block
and never replace Work, Plan, or Review.

- Global: first existing file among `~/.crystal/AGENTS.md`,
  `~/.crystal/CLAUDE.md`, `~/.config/opencode/AGENTS.md`, and
  `~/.claude/CLAUDE.md`.
- Project: walk from the git root down to the workspace. Each directory
  contributes at most one file, the first readable of `AGENTS.md`,
  `CLAUDE.md`, then `CONTEXT.md`. Files are appended from the outermost
  directory inward, so the closest file is the most specific and comes
  last. The combined rule files stop at 32768 characters; a file that
  does not fit is cut at a line break and a note is appended.

`config.json` field `ruleFiles` is an object with `global` and `project`.
Each defaults to on. A missing object or member means on. The object is
omitted when both are on; a written object includes only members that are
off. `global` false skips the four global candidates. `project` false skips
the walk. `/rules` shows the switches, sets both with `on` or `off`, or sets
one side with `global` or `project` followed by `on` or `off`, and writes
`config.json`. It reloads Work and Plan instructions for the next prompt and
does not change an archived turn. It does not change `instructions.md` or
`.crystal.md`. A process `--rules` value is `on`, `off`, or a comma-separated
list of `global=on|off` and `project=on|off`. An assignment leaves the other
side as already configured. The flag is not written to `config.json`. A later
preference save applies only the side that command sets, so a launch
assignment on the other side stays off disk.

`credentials.json` is the persistent API-key store. Values are plain text,
keyed by provider name, and the file is created with owner-only
permissions. Process environment variables override those file credentials.

Operator tool sets live under `tools/`. A project directory of the same
name replaces the home set as a whole. `tools.json` field `enabled`
(default `true`) omits a set without deleting it. `config.json` field
`externalTools` enables discovery (default `true`). Each set also gets
runtime-data directories under `data/tools/`. See
[docs/external-tools.md](docs/external-tools.md).

MCP servers are configured separately from tool sets. Home reads `mcp.json`
and `mcp/<name>/server.json`; a workspace reads the same names under
`.crystal/`. A project server of the same name replaces the home server as a
whole, even when the project entry is invalid. Inside one scope, a name in both
`mcp.json` and a `server.json` directory is ambiguous and neither is used.
`config.json` field `mcp` enables connections (default `true`). The engine
owns connections in `CrystalCode.Engine/Mcp`; a front end only sees notes, the
`/mcp` status, and the slash menu. The engine lends each connection three
things and nothing else: the workspace root for roots, the front end's
`IUserPrompt` for elicitation, and a callback that records a changed tool list.
A recorded change is applied after the turn, never during one, so tools do not
change under a running model. Server prompts are slash commands and resources
are two host tools; neither reaches a front end except through events and
tools. See [docs/mcp.md](docs/mcp.md).
An unreadable or invalid project manifest with the same directory name
also hides the home set. `timeoutSeconds` defaults to 120 for both runners,
independent of `bashTimeoutSeconds`;
`"unlimited"` disables the per-call timer while preserving turn and user
cancellation. Exec processes are killed on cancellation or timeout. Dotnet
calls receive a cancellation token and stop waiting on timeout; in-process
code that ignores cancellation cannot be forcibly stopped.

`/tools` groups the effective host and external catalogs, aligns their Plan and
Work membership, and shows external source, set, author declaration, effective
approval, and catalog totals. It also owns external-tool
configuration: `on`, `off`, `reload`, and independent `home` / `project`
`author` or `host` policies. Changes are persisted to `config.json` and reload
the catalogs when required.

`/status` is the compact diagnostic view. Separate Workspace, Model, Tokens,
and Options cards report operating modes, provider identity, cumulative
provider-reported input/output/total token usage, the latest request's
proportional context bar, and feature switches. `/status full` also shows the
effective `retry` and `approvalRetry` policies, the latest request token
breakdown, and adds Activity and Tools cards for session identity and start
time, invocation counters, queue and todo counts, and tool-catalog totals. The
persistent chrome remains the smallest live summary.
`/status` labels cumulative values as session usage and reserves the latest
request breakdown for `/status full`; its output does not depend on status-line
customization.

When an adapter reports request diagnostics, `/status full`
groups them by main, child, or auxiliary work and by provider and model.
The collection starts fresh with each turn or session change, and an
in-flight request reports to the collection it started with. Rows show
HTTP attempts, requests, how many requests returned a usage report, and
the sums of reported input, uncached input, output, reasoning, cache reads
and cache writes. Writes can also be broken down by lifetime. Coverage is
recorded separately for each metric. An absent field stays unknown, an
explicit zero counts as a report, and partial totals retain their coverage.
Across the six built-in protocols, text and multimodal calls use protocol
usage fields. The transport retains previously reported fields when a
later cumulative stream event omits them. Anthropic combines its separate
input and cache counts when all three are known. DeepSeek's cache misses
are uncached input.
Plugin factories receive the same optional request context through
`PluginClientRequest`. The existing context accounting and session token
totals use the Crystal usage contract.
The ChatGPT handler counts inference sends after it obtains a token, so a
failed token lookup or refresh before the first send contributes zero. A
JSON error body returned in place of an event stream still contributes
the usage fields it supplies.

`/stats` keeps a separate reasoning total for each session. A text or
multimodal attempt contributes its latest reported reasoning count once when
it settles, including a failed attempt with a reported count. Child attempts
contribute to their parent session. Child compaction and Pursue checks and
summaries contribute the reasoning count from their responses. This total
is saved even if missing input or output reports make cumulative usage
unknown. An explicit zero is a report. A new fork starts with no reasoning
reports of its own and carries the source usage baseline for context and
session status. Older sessions without a separate total use the saved
cumulative reasoning count, or the saved last request for single-call
sessions. Earlier forks lack enough information to remove inherited counts.

`SessionActivityLedger` belongs to the originating session, not the active
turn. Checkpoints save immutable samples in JSON `activities` or ordered SQLite
`Activities` rows. The storage sequence interfaces require only getters; mutable
entity types still set their own keys. Row digests allow unchanged prefixes to
stay on disk. Resume restores samples; clear and fork start a new history.
Session markers record entry source and creation, resume, fork or explicit close.
Request samples include the selected thinking, service tier and speed. A provider
report and its cache sample enter the ledger under the same lock. Request time
runs from context capture to the usage callback. The provider report is not a
second logical round. Event timing uses a monotonic clock and UTC start dates.
Round timings exclude tool execution. Tool latency spans issue to batch result,
including approval and sibling waits. Retry duration is the scheduled delay.
Child timings include queue time. Main compaction before/after counts are
estimates. No event bodies, tool arguments, replies or error text are copied.

`SessionStatsCompiler` groups activity by UTC day, workspace, operation kind,
scope, provider, model, purpose, name and outcome, retaining field coverage.
`CodingSession.GetStats` reads these groups through the session runner for
HTTP `GET /stats` and ACP `_crystal/stats`. Engine validates scope and bounds,
filters and orders the groups, then pages them independently of report totals.
Both adapters write the same fields explicitly. A query publishes no events;
command reports and live snapshots do not carry historical pages.
A day window includes starts
from the cutoff through now. Turn, settled tool and logical round measurements
supply window counts, with reasoning tracked separately across attempts.
A session without samples can contribute its entire totals only if its lifetime
fits the window. Unfiltered reports continue to use saved session totals.

`/stats` reads cache totals saved with each session. Each request contributes
once to its turn's diagnostics and to its originating session's cache totals.
This includes any reported child or auxiliary requests. A delayed report
stays attached to the session that sent the request. Checkpoints and session
saves retain the totals and dated samples. Before releasing an active session
claim, the host saves any newly reported cache usage. Stats can use live
totals and samples for the active saved session. Resuming restores the totals
and a fork collects usage for its own requests. Previously saved cache totals
without samples contribute to the unfiltered report. A day window uses
request start times in the selected workspace scope. The read rate divides
read tokens by input tokens on the same requests with valid counts. The cache
section also lists the request count, miss tokens, and the miss rate that
complements the read rate. An active session that has cache usage but no saved
document yet is still included. `/status full` shows a request cache read rate
when every request reported both input and cache reads, and shows
"None reported yet" until the turn's first request reports. Each cache sample
records its request scope (Main, Child, or Auxiliary), provider, and model. Storage
and wire keep that full detail; the screens decide how to group it. `/stats` and
the `/status full` Session cache section add a By scope split only when a child
or auxiliary request exists, and a By model split only when more than one model
was used. Rows are named by model; the provider appears only to tell apart one
model name served by several providers. Provider alone is never a grouping.
Samples saved before these fields were recorded stay in the totals but not in
the splits.

The terminal's configurable line projects the last main cache report and the
last main request timings separately from session totals. Engine chrome carries
the resolved estimator and the effective compaction limit; Display uses the
same reported or estimated context count as the terminal context meter to show
remaining headroom. The terminal's Session sidebar uses the same values and
theme rules for the currently effective estimator and headroom. These are
main-model diagnostics, not inherited by a focused child view. The shared turn
budget emits snapshots as slots are reserved by the main run or its children;
an ended budget cannot republish. Remote file
preparation emits reused and total remote slot counts after validation, before
the send, including on a replay. Neither event is persisted or changes the
request, cache or budget decisions. The terminal uses round boundaries to clear
the previous upload count, and existing todo and Bash events for their counts.

The Overview, Tokens, and Tools sections retain the existing session date
filter. The token section uses known session totals, including a saved
single-request count for a legacy single-call session. The total is input
plus output, with reported reasoning shown separately as part of output.
Average and median use the sessions with known totals. Separate coverage
counts show how many selected sessions supplied totals and how many supplied
at least one reasoning count, including a reported zero.

Operator plugins live under `plugins/`. A project directory of the same
name replaces the home plugin as a whole. `plugin.json` field `enabled`
(default `true`) omits a plugin without deleting it. `config.json` field
`plugins` enables discovery (default `true`). Each plugin also gets
runtime-data directories under `data/plugins/`. See
[docs/plugins.md](docs/plugins.md).
Dotnet tool sets load class
libraries from the set directory only, in one `AssemblyLoadContext` per
set.

Provider names are open. `deepseek`, `openai`, `gemini`, and `ollama` are starter entries. A user
adds an endpoint by inserting another `providers` object with `protocol`
`deepseek`, `openai`, `responses`, `anthropic`, `gemini`, or `ollama`, a `baseUri`, and a `models`
table. A provider with multiple endpoints uses an array of endpoint objects,
which may repeat a protocol. Model ids must be unique
across that array; duplicates fail configuration loading. A selected model
determines the endpoint, protocol, and credentials used by the adapter.
Multiple configured endpoints for the same protocol stay separate; their model
ids override matching built-in models without moving other built-in models.
Repeated JSON provider keys are rejected; the array form preserves both
endpoints. Repeated model keys within one endpoint are also rejected.
Context size, output caps, and thinking capability live on each model. The
operator's thinking gear is saved per selected provider/model. A model's optional
`options` is a JSON object. Engine snapshots and passes it through to the selected built-in
adapter or plugin client factory, which owns key validation and wire encoding.
Built-in adapters read no model `options` keys and reject any they find.
The host sets no sampling parameter: `temperature`, `topP`, and `topK` are not
settings, and a model `options` object that names one fails catalog loading.
An endpoint or model may declare `nativeTools`, an array of JSON objects.
The model list replaces the endpoint list, including when empty. A missing
or null list inherits. Home `config.json` owns `nativeToolScopes` globally
across all providers and models. A missing scope list allows all
turns. Explicit lists select main turns (`turn`), child turns (`child`) and individual
auxiliary HTTP purposes by camel-case name. The all scope includes every
purpose. CodingSession evaluates the actual request provider and model
at capture time, including for shared child clients. A per-provider
`/native off` in the live CodingSession or an
async-local child Agent opt-out takes precedence over scope selection.
The shared `native_tools` session switch exposes the current provider's
enabled state to Server and to Bridge when offered. Changing the switch
publishes the updated options without changing the provider catalog.
The host passes the selected declarations through
`ProviderRequestContext.NativeTools`. Built-in text and multimodal clients
append those objects in order to the codec's top-level `tools` array,
creating it when needed, before applying the explicit body overlay.
Disk clients can consume the same context. No local tool is registered
and the host does not infer execution or replay rules from a declaration.

An endpoint or a model may carry a `body` object. `HarnessSettings.EffectiveRequestBody`
merges the endpoint's body and then the model's, with objects merging by key,
other values replacing, and null removing. Each built-in factory hands the result
to its adapter options as `RequestBody`; the text and image clients of every
protocol merge it into the request bytes the codec wrote, in one place
(`RequestBodyOverlay`), after the codec and before the HTTP content is created.
The host does not validate field names or values, so the overlay can also change
fields the codec owns. Disk plugins receive the same object as
`PluginClientRequest.RequestBody` and apply it themselves.
An endpoint's own `options` holds protocol settings shared by its models.
Anthropic, Responses and Gemini accept the boolean `tokenCounting` (default
off). Replacing an endpoint requires a fresh opt-in. Connections passes this
setting to the underlying text and multimodal adapters. Only an explicit
internal `IInputTokenCounter<TRequest>` call sends a count request. No session,
compaction, display or Files API upload path makes this call.

Counting reuses the configured base URI, headers, timeout, codec, native tools
and body overlay. Messages and Responses project supported fields onto
`messages/count_tokens` and `responses/input_tokens`. Gemini wraps the input
in `generateContentRequest` for `models/{model}:countTokens`. The counter
returns a nonnegative input count without recording inference usage. It
propagates caller cancellation and reports timeout, HTTP, transport and
invalid-response failures to the caller without retry or local estimation.

Anthropic recognizes `thinkingDisplay` with values `summarized` (default)
and `omitted`. Gemini, Anthropic, and OpenAI Responses recognize the boolean
`filesApi` option (default off). Enabling it requires an API-key provider
using the official HTTPS `/v1` endpoint or Gemini's `/v1beta` endpoint.
With uploads enabled, `fileReuse` defaults to true. `fileExpiryHours`
defaults to 24 and accepts integers from 1 to 720 for OpenAI or 1 to 2160
for Anthropic with reuse enabled. Disabling reuse restores the one-hour
multipart expiry and best-effort cleanup. Gemini controls its own expiry.
Endpoint replacements opt in separately. Unknown endpoint keys fail catalog loading. The API key for `openrouter` belongs in
`credentials.json` under that provider name.

```json
{
  "provider": "openrouter",
  "model": "anthropic/claude-sonnet-4",
  "thinkingEffort": "high",
  "skills": true,
  "providers": {
    "openrouter": {
      "protocol": "openai",
      "baseUri": "https://openrouter.ai/api/v1/",
      "replayReasoningContent": true,
      "requireAssistantContent": false,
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
}
```

For a mixed-protocol gateway, `providers.openrouter` may instead be an array:

```json
{
  "providers": {
    "openrouter": [
      {
        "protocol": "anthropic",
        "baseUri": "https://gateway.example.test/anthropic/",
        "models": { "claude-model": { "contextWindow": 200000 } }
      },
      {
        "protocol": "openai",
        "baseUri": "https://gateway.example.test/openai/",
        "models": { "gpt-model": { "contextWindow": 128000 } }
      }
    ]
  }
}
```

`thinking` and `thinkingEfforts` declare whether the model supports
thinking and which effort tokens it accepts. A token starts with a
letter and then uses only letters, digits, underscores, and hyphens.
The host stores every token in lowercase and does not interpret it.
`max` and `maximum` are different tokens. A case-sensitive wire value
cannot be spelled here. An empty `thinkingEfforts` list is on/off only. Built-in
DeepSeek V4 models enable thinking with `low`, `high`, and `max`. `thinkingCanDisable` defaults to true. Set it to
false when the model rejects a request to turn thinking off. Built-in
Gemini 4 models do. `/thinking` then omits Off. A stored Off gear falls
back to the provider default and the status bar shows `Think Default`.
An explicit `/thinking off` is refused.

`serviceTiers` and `speeds` declare the tokens a model accepts for service
tier and speed. A token starts with a letter and then uses only letters,
digits, underscores, and hyphens. The host stores every token in
lowercase and does not interpret it. `default` is an ordinary token when
the model lists it. `unset` is reserved: it is the word that clears a slot, so
a model cannot list it as a token and catalog loading rejects it. An
unset slot is omitted from the request. `/tier` and `/speed` (alias
`/fast`) cycle the current model's list, including the unset slot, select a
listed token, or clear the slot with `unset`. Every side-model `tier` and
`speed` subcommand accepts `unset` the same way, and the option catalog gives
the unset value that command so a front end can set it directly. Each choice is stored per model in
`tierSelections` and `speedSelections`. A switch during a turn or
compaction applies on the next turn. An empty list means that slot is not
offered.

Chat Completions writes whichever one slot is set to `service_tier` and
rejects both when the client is created, because that protocol has one
field. The choice is not saved. OpenAI Responses does the same. Anthropic
Messages writes the service tier to `service_tier` and the speed to
`speed`. Gemini writes the service tier to the request's `serviceTier` and
rejects speed. DeepSeek and Ollama reject either slot. A rejected slot fails
when the client is created. A saved combination the protocol cannot send fails at startup.
The host does not read the
response back to see which value was applied, and it does not infer a
vendor from the endpoint address.

`contextWindow` remains the model's maximum context size. An optional
`contextWindows` array declares selectable local context budgets, for example
`"contextWindow": 1000000, "contextWindows": [272000, 1000000]`.
Values must be distinct positive integers no greater than `contextWindow`;
the host sorts them in ascending order. Without a nonempty array the sole
budget is `contextWindow`. The initial budget is the lowest declared value.
`/context` cycles the current model's budgets; `/context 272k`, `/context 1m`,
and exact integer token counts select one explicitly. Invalid or unavailable
values are refused. A switch during a turn or compaction applies on the
next turn.
`crystal`, `crystal space`, and `crystal run` accept `--context` for the
model selected at launch when that model declares more than one budget.
The text is the same as `/context`, and it must name a declared budget.
A model with one budget is rejected. The value changes only the live
selection for that model and is not written to `contextSelections`.
Switching models restores the other model's saved budget. A later
`/context` still writes.
`config.json.contextSelections` remembers choices without rewriting provider
definitions. The stored form is a nested object,
`{"provider": {"model": tokens}}`; the older flat `{"provider/model": tokens}`
map is still read and is written back nested on the next save. Values must be
positive token counts, provider keys are normalized to lowercase, and model
ids stay byte-exact, so a model id that contains `/` is stored as written.
A removed or unsupported saved choice falls back to the lowest declared
budget. Switching models restores that model's choice. Compaction, overflow
checks, usage events, `/status`, and CTX percentages use the selected budget.
Lowering it keeps the archive and allows
the existing pre-request compaction check to summarize before the next model
round. These budgets do not send provider-specific long-context parameters
and do not guarantee a billing threshold against token estimation errors or
large tool results.

`thinkingEffort` is the operator choice: `default`, `off` (`none` is
the same), or an effort token listed for that model. The choice is saved per
provider/model in `config.json.thinkingSelections`; `/thinking` (alias
`/think`) changes the active model's entry. A missing entry uses `default`,
while an older config with only the flat `thinkingEffort` value seeds the
currently selected model during migration. `/model` never fails because of
thinking: if the model does not support thinking, requests omit reasoning
hints; if its saved gear is not in that model's list, the request uses the
provider default and the saved choice is unchanged. `crystal run` prints that
fallback on its error stream and continues.

Each adapter forwards an effort token unchanged. `openai` and
`responses` are also the Chat Completions and Responses paths for
third-party gateways, so they do not rename `maximum` to `xhigh`.
List the spelling that endpoint accepts.

| Protocol | Effort token |
| :--- | :--- |
| `anthropic` | unchanged. A set gear writes adaptive thinking with `display` `summarized`, unless the endpoint sets `options.thinkingDisplay` to `omitted`. The default gear writes no `thinking` field, so the model's own default, and its own `display` default, apply |
| `responses` | unchanged |
| `openai` | unchanged |
| `deepseek` | unchanged |
| `ollama` | unchanged |
| Gemini 3 and Gemini 4 | uppercased `thinkingLevel`. Thought summaries are requested with `includeThoughts` |
| Gemini 2.5 | `minimal`, `low`, `medium`, and `high` map to fixed budgets. Any other token, including `maximum`, is rejected because the field is an integer |

`skills` enables the `skill` tool and available-skill guidance
(default `true`). Set it to `false` to disable skill discovery.

`ruleFiles` enables OpenCode-compatible rule files. `global` and `project`
each default to `true`. See the instruction discovery section.

`externalTools` enables operator tool set discovery (default `true`).
Set it to `false` to skip `tools/` manifests.

`plugins` enables operator plugin discovery (default `true`).
Set it to `false` to skip `plugins/` manifests. See
[docs/plugins.md](docs/plugins.md).

`mcp` enables MCP server connections (default `true`). Set it to `false` to
connect nothing. `mcpToolApproval` selects, independently for the Home and
Project sources, whether a server's own read-only declaration lowers a tool
call to a read. Each member is `author` or `host`; both default to `host`,
which reviews every call. The object is omitted from the written file when both
members are the defaults; otherwise only changed members are written.

`externalToolApproval` selects whether author `approval` declarations
in `tools.json` take effect, independently for the Home and Project
sources. Each member is `author` or `host`; defaults are Home `author`
and Project `host`. The object is omitted from the written file when
both members are the defaults; otherwise only changed members are
written.

`promptSet` and `promptAttachments` are no longer preferences. A file that
still contains them is read, the values are ignored, and the next preference
save omits both keys. Selection lives in each directory's `prompt.json`.

`estimatedTokens` shows a live offline token estimate on
the progress row during Thinking and Writing (default `false`). The
label is prefixed with `~` so it is not mistaken for provider usage.
`/tokens` toggles it, or sets `on` / `off`. A successful change writes
`estimatedTokens` to `config.json` (`true` when on; omitted when off).

`protocol` is `deepseek`, `openai`, `responses`, `anthropic`, `gemini`, or `ollama`. Models that are not listed cannot be
selected. Automatically fetching model-list information from a provider is
medium-priority product work and is not in this build. There is no global
context window.

A persistent key belongs in `credentials.json` as plain text, keyed by
provider name. `apiKey` on a provider definition may be a literal secret,
`{env:NAME}`, or `{file:path}` (relative to `~/.crystal` or absolute, with
`~` expanded). Process environment variables override both the definition
and the file. That override is for one launch or a CI runner.
`requiresApiKey` defaults to `true`, except for the native `ollama` protocol.
When false, a missing key resolves to empty text and the adapter omits its
authentication header. Provider-specific environment variables and explicit
credential references still take precedence; the shared `CRYSTAL_API_KEY`
is not applied to keyless endpoints.

Amazon Bedrock has no dedicated adapter in this build. Its OpenAI-compatible
Chat Completions endpoint can use the `openai` protocol with a Bedrock API key
and the regional `/openai/v1/` base URI for models that support that API.
IAM SigV4 authentication would require a separate signing implementation;
it is not provided by the current bearer-token transport.

## Engine contract

CrystalCode.Engine runs the conversation and reports what happens. A front end
hands it a `SessionFrontEnd`, calls it, and observes events. It never reads
engine state directly and the engine never draws, reads keys, or writes to the
console.

A front end supplies (`SessionFrontEnd`):

- `Observer` (`ISessionObserver`) receives every `SessionEvent`.
- `Approvals` (`IApprovalPrompt`) asks the operator to approve a tool call and
  is told when a call auto-passes or is under review.
- `Questions` (`IUserPrompt`) answers the built-in `question` tool.
- `Sessions` (`ISessionChooser`) picks a saved session for `/resume`, including
  one workspace or every workspace.
- `Trust` (`IWorkspaceTrustPrompt`) asks whether to trust a directory.
  A front end that cannot ask returns false.
- Optionally `ChooseChildAsync` for `/child` and `McpServers`, the MCP
  servers it passes in for this session only.
- Optionally `SyntaxReady` (`Action<SyntaxService>`) receives the controlled
  syntax service after plugin attachment. See [Plugin syntax highlighting](#plugin-syntax-highlighting).

`CodingSession` wraps `Approvals` and `Questions` once, at construction, in
`NotifyingApprovalPrompt` and `NotifyingUserPrompt`. Every engine path that
asks the operator, including child approvals behind the operator gate and MCP
elicitation, uses the wrapped prompts, so the `operatorNotify` command runs
for the terminal, `crystal server`, and children alike without front-end
code. The notifier starts the command on the thread pool after
`delaySeconds`, and the wrapper cancels the pending start when the prompt
returns. A started command runs to exit or `timeoutSeconds`, with no shell,
the workspace as working directory, and `CRYSTAL_NOTIFY_*` variables plus the
same values as JSON on stdin. Output is drained and discarded. The first
failure in a session is one English note. `CloseAsync` stops pending and
running commands. The `turn` event is raised from `CompleteTurnAsync` when no
follow-up started and the turn was not interrupted, and the next submission
cancels it. Trust, `/resume`, and child choices are operator-initiated and do
not notify. `crystal run` replaces the setting with off in memory.

A front end prepares a session with `SessionLauncher.PrepareAsync`. It maps
its own command line onto `SessionLaunchOptions` and passes a
`SessionLaunchRequest` (working directory, workspace, operator space, resume
target, trust check, whether the launch provider and model may be saved
by a later preference command, and optional additional roots). The launcher
applies overrides in memory,
checks credentials, resolves the resume target, checks trust, and validates
prompt attachments, directory rules, and the mode. It asks the operator only
through the `IWorkspaceTrustPrompt` and `ISessionChooser` it receives; a null
prompt returns `TrustNeedsOperator` or `ResumeNeedsOperator` so the front end
chooses its wording. `SessionTrustCheck.Prompt` follows `workspaceTrust` and
remembers a yes, `Require` refuses an untrusted directory without asking
(`crystal run`), and `Skip` neither checks nor records. The result's
`SessionLaunch.CreateSession` builds the `CodingSession`. The terminal opens
its trust and resume prompts on their own alternate screen
(`StartupPrompt`) before the session frame exists.

A front end calls `CodingSession`: `Create`, `StartAsync`, `SubmitAsync`
(slash commands, follow-ups while a turn runs, interrupts, and turn starts;
returns true when the operator asked to quit), `CompleteTurnAsync` once
`TurnTask` finishes, `FinishTurnAsync` to collect a turn before exit,
`TryInterrupt`, `TryRecall`, `TryRetractQueued`, `TogglePlan`, `CycleMode`, `TrySetMode`,
`SetVerbose`, `NotifyDraftChanged`, `Enqueue`, `EnqueueAsync`,
`SubmitQuickPromptAsync`, `PasteClipboardAttachmentsAsync`, `TryAttachImage`,
`TryAttachImageFile`, `TryGetImage`, `TryExport`, `TryCancelSideQuestion`,
`ClearSideQuestions`, `TrySetDirectoryAccess`, and `CloseAsync`. `TurnActive`, `TurnTask`,
`RecallPending`, `AgentsEnabled`, `PlanMode`, `CustomMode`, and `SessionId`
report state. The usual turn is: `SubmitAsync`, await `TurnTask`, then
`CompleteTurnAsync`.

`SessionRunner` is that loop for a front end without a frame loop of its own.
It is the only caller of the session's input methods while it runs. Inputs
(`SubmitAsync`, `SubmitQuickPromptAsync`) go through one channel in order.
Input that arrives while a session call is running goes to `EnqueueAsync`, or
to a queued quick prompt, as the terminal pump forwards keys. A finished turn
is collected with `CompleteTurnAsync`, which starts a queued follow-up.
`InvokeAsync` runs a synchronous operation (a mode change, a draft update, an
image attach, an export) in order with the inputs, also while a call is
running. Text that was queued while a command ran, with no turn to collect, is
started once that command returns. Cancellation interrupts and collects the
turn without starting queued work. `crystal run` and `crystal server` use it;
the terminal keeps its own pump. Interrupt, recall, and side-question
cancellation stay direct calls. The terminal also calls
`TryRetractQueued` directly from Ctrl+C. Server and Bridge dispatch it
through `InvokeAsync`.

`SessionEvent.Origin` names the client whose request produced an event. A
front end serving several clients wraps each request in
`CodingSession.BeginOrigin`; `SessionRunner` does this per input. The turn
task and child invocations start under no origin, so their events have none,
and the engine never sets an origin for a single-operator front end. A
queued follow-up retains its origin for retracting it. The turn that
consumes that follow-up starts with no submission origin. Draft attachments and
the recall window belong to the origin that made them. `NotifyDraftChanged`
releases unreferenced attachments owned by that draft. Legacy text input
can still consume pending images from its own origin.
`UserMessageRecalled` carries the sending origin and ordered content. Slash commands do not replace the composer draft. A model that
cannot take images refuses a prompt with an attached image before the draft
or queue changes. Prompts already queued with images prevent an incompatible
model change. Closing or replacing the session discards its drafts.

`SessionState` is the front-end-neutral reducer. A front end that must redraw
at any time applies every event and reads `SessionSnapshot`: chrome,
preferences, slash commands, prompt history, the committed conversation, the
round still streaming (`LiveRound`, without opaque reasoning state), queue,
todos, status fields, activity, usage, the side-question thread, children
with live usage and todos folded in, the last turn, and the parent's
approval passes (`Approvals`). Reports addressed to one client are not
session state. `ChildSessionFold` holds the child folding the terminal's
child projection also uses.

Server facts a reconnecting client depends on:

- Session state is what `SessionState` keeps; it does not depend on display
  settings. A completed compaction's summary is a system message in the
  conversation at the point it was written, as the archive keeps it.
  `ApprovalPassed` entries stay until `ConversationCleared` or
  `HistoryReplayed`; a child's passes arrive inside `ChildEventReceived` and
  stay with that child's events. The terminal discards its attachment
  drafts when it receives `ImageHistoryInvalidated`. Prompt history
  stores only text-only submissions.
- Notes, errors, and reports (help, status, stats, tools, todos, documents)
  are replies to one client and are not kept. `LoadingProgressed`, retry
  waits, and `ApprovalReviewing` are progress, not state.
- Pending next-turn settings are in the chrome (`Pending`).

`TryAttachImage` attaches bytes a front end received (an upload, or a paste on
another machine) to the draft with the same signature and size checks as a
clipboard paste, and returns the image with its session number. `TryGetImage`
returns a held session image by number. `CodingSession` checks whether a turn
is active and prepares a `SessionExportData` snapshot for `SessionExporter`.
The exporter validates the format and destination as a `SessionExportTarget`
before the session captures data. Only JSON export creates a session document,
and system text is captured when requested.
`TryExport` returns Markdown or JSON in memory as `SessionExportContent`.
`/export` uses the same renderers, writes the file, and reports the outcome
through the session. JSON export inlines available child image data when
preparing the document. `CloseAsync` returns a `SessionClosure` with the
session id, whether it was saved, and the plain-text resume hint the terminal prints. Without a
`ChooseChildAsync`, `/child` reports that child inspection is not available in
this front end.

Events are immutable sealed records, one type per file under `Events`:

- Lifecycle and chrome: `SessionStarted`, `ChromeChanged`,
  `PreferencesChanged`, `SessionOptionsChanged`, `SlashCommandsChanged`,
  `PromptHistoryLoaded`, `ImageHistoryInvalidated`, `ActivityChanged`,
  `LoadingProgressed`.
- Turn: `UserMessageSent`, `TurnStarted`, `StreamReceived` (carries Crystal's
  `ChatStreamEvent`), `ToolCallsIssued`, `ToolResultsReceived`,
  `ModelRoundClosed`, `RetryScheduled`, `UsageChanged`, `TurnFinished`,
  `QueueChanged`.
- Conversation: `HistoryReplayed`, `ConversationCleared`, `TodosChanged`.
- Text and reports: `NoteWritten`, `ErrorWritten`, `HelpRequested`,
  `AccessReported`, `StatusReported`, `ToolsListed`, `TodosListed`.
  A failed model turn's `ErrorWritten` includes immutable `TurnFailureDetails`
  with the host summary, nullable HTTP status and provider code, and a bounded
  provider message. The details are archived with the turn failure and mapped
  explicitly by every front end; adapters must not collapse them back to a
  generic error string.

Events carry plain data. `ToolsListed` carries a `ToolCatalogReport` (Plan and
Work definitions, external tool metadata and notes, the external-tools switch,
and the external approval policy), not the settings object or the live
catalog. `HelpRequested` carries plugin verbs and their argument completion
trees as `SlashCompletion` values, not
plugin objects. `SessionEventDataTests` fails when an event can reach
`HarnessSettings`, a provider definition (which may hold a literal API key),
`ExternalCatalog`, or a plugin type.

The engine publishes from whichever thread produced the change, including the
turn thread while a model round streams. Observers must be thread-safe and
return quickly; a front end with a UI thread marshals to it. Events carry
engine values, not captions: the engine reports `SessionActivity` and the front
end chooses the wording and layout.

The engine owns the usage numbers. It keeps the context usage and the session
cumulative totals, including the baseline that in-turn cumulative counts are
added to, and reports them through `UsageChanged` and `TurnFinished`. A front
end renders them and does not compute totals.

Some engine calls take time (a turn collecting, `/compact`, a model switch).
The front end awaits them without freezing its surface. The terminal host does
this by pumping the frame while the call runs.

Operator tool sets and plugins load on the thread pool, not on the caller's
thread, so that pump keeps running. `ExternalCatalog.Load` and
`PluginCatalog.Load` take a per-item callback and a token checked before each
item; an item that started loading finishes. Each item publishes
`LoadingProgressed` (tool set, plugin, or MCP server, with its name) inside the
`ActivityChanged` loading window; MCP servers connect together, so all of them
are named when connection starts. `SessionState` does not keep these names.
`StartAsync` loads with its own token. In a live session only a plain
`/tools reload` or `/plugins reload` is cancellable: `TryInterrupt` stops it
between items, the previous catalog stays, and the note
`Reload cancelled. The previous catalog stays loaded.` is written. Every other
reload (`/tools on|off`, approval and tool set changes, plugin changes,
`/cd`, `/space`, resume into another workspace) runs to the end, because its
settings or workspace root have already changed.

`UserMessageSent`, `UserMessageRecalled`, and `QueueChanged` carry
ordered session content. Live and replayed terminal user cards show ordered,
type-colored attachment labels below the literal text, separated by a blank
row only when text is present. Labels are excluded from Markdown copy and
preview line counts. A collapsed preview keeps one label row with `+N more`
for overflow; otherwise labels wrap as units. Recall
restores the attachment parts at their original positions in the editor. The
transcript codec owns decoding older marker strings. Display owns the
attachment row and text editor and has no dependency on the Engine.

Adding a front end means referencing CrystalCode.Engine, implementing the five
contracts above, and projecting events onto its own surface. The terminal host
in CrystalCode is the reference implementation. The headless test in
CrystalCode.Engine.Tests is the smallest correct driver. A later Avalonia
desktop front end uses C# markup and does not add XAML or AXAML files.
`crystal bridge` is the Agent Client Protocol (ACP) front end on this
contract ([docs/bridge.md](docs/bridge.md)), not an engine protocol. It uses
`SessionLauncher` with `SessionTrustCheck.Prompt` and a form-backed trust
prompt only for a client with forms, `SessionLaunchRequest.AdditionalRoots`,
`SessionFrontEnd.McpServers`, `SessionRunner`, event origins per prompt,
`ToolCallSummary` and `ToolFileChanges` for tool titles and diffs, the
`SessionOptionsChanged` catalog for config options, the engine's
plain-text report renderers, `CompactionStarted` and `CompactionFinished`,
`SessionLaunchRequest.Fork`, and its own `SessionState`, and maps every event
to ACP or a `_crystal/*` notification itself.

A front end may pass MCP servers for one session through
`SessionFrontEnd.McpServers`. They use `McpServerSource.Session`, are merged
after Home and Project by name (`McpServerDiscovery.WithSession`), follow the
Project approval choice, are not saved in the session file, and their values
appear in no event or text. `SessionLaunchRequest.AdditionalRoots`, when not
null, is the complete set of write roots outside the workspace: the new
session drops saved and default outside rules and keeps read rules on or
inside the workspace (a new session seeds those from `access.json`). Neither
is written to `access.json`. `SessionOptionsChanged` carries the selectable
session settings and their optional slash spellings for display; the
session publishes it at start and whenever a value or its choices change, and
not when nothing changed. `CodingSession.TryAttachImageFile` attaches an
image file with the shared workspace and draft checks.
The terminal routes its built-in `/attach` through `TryHandleAttachmentCommand`
and adds the resulting image, audio, video, or document reference to its composer.
`HelpText` and `StatsText` render `/help` and `/stats` as plain text
beside `StatusText` and `ToolListText`.
`crystal server` is the HTTP front end on this contract
([docs/server.md](docs/server.md)). It uses `SessionLauncher`,
`SessionRunner`, `SessionState`, and event origins, and maps every event to
wire JSON itself.

Read-only queries return plain data a front end may serialize, the same
content the matching slash command prints: `ListSavedSessions`
(`SavedSessionInfo`; `Open` probes the session lock), `ListModels`
(`ModelCatalogEntry`, with no base address, header, or key, and
`CredentialReady` from the credential store), `ListOptions` (the
`SessionOptionsChanged` catalog), `ListAgents` (`AgentCatalogReport`),
`ListSkills` (`SkillCatalogReport`, without bodies), `ListMcp`
(`McpCatalogReport`, without commands, environment, headers, or URLs; every
configured server from `McpInventory.List` merged with the live catalog, so a
disabled, replaced, or invalid server stays listed with that `Status`, then
front-end session servers),
`ListPlugins` (`PluginCatalogReport`), `ListBackgroundTasks`, and
`TryReadBackgroundTaskLog`. A front end calls them through
`SessionRunner.InvokeAsync`. They change nothing. Server and Bridge use
`SessionRunner.SetOptionAsync` and `SetPursueLimitAsync` for structured setting
changes. These operations run in the same order as input but do not enter
prompt history, invoke slash plugins, or dispatch through the text parser.
They share the Engine's validation, persistence, and next-turn behavior with
the slash handlers and return `SessionSettingResult`. Server checks option
scope by id: mode uses `operate`, other settings use `admin`. Bridge only
accepts options offered to that client. `SessionOptionValue.Command` remains
display metadata for HTTP clients that also submit text commands.

`crystal run` is the headless front end in this executable.
It reads one task from an argument or from stdin, applies
process-only overrides, starts one user turn, and exits. The interactive
`crystal` and `crystal space` commands apply the same session overrides:
approval, the approval model and its thinking gear, service tier, and speed,
extended approval and its model, gear, tier, speed, trigger, and
primary-review switch, Plan, Work, or a custom
mode (`--mode`), thinking,
the selected model's context budget, service tier, speed, prompt set, prompt attachments, skills,
external tools, plugins, and turn quotas. Overrides are not written to
`config.json`. That includes the
approval-model switch
(`--approval-model`, `--approval-provider`, `--approval-model-id`), gear
(`--approval-thinking`), and slots (`--approval-tier`, `--approval-speed`,
`--approval-context`),
and every `--extended-approval` flag.
A later interactive preference command writes the field the operator changed,
and can also write a `--provider` or `--model` passed at launch. It does not
write the other launch overrides. The task text, `--format`, `--cards`,
`--show-thinking`, `--space`, and `--workspace-trust` stay on `crystal run`.
Slash commands are rejected on `crystal run` so they cannot change
saved settings. Secrets are not command flags.

The run supplies `RunLog` or `RunJsonLog`, `UnattendedApprovalPrompt`,
`UnattendedUserPrompt`, `UnattendedSessionChooser`, and
`UnattendedTrustPrompt`. The trust prompt is a fail-closed fallback.
The directory check itself runs before the session is created and follows
`--workspace-trust`, not `workspaceTrust`. The approval prompt
denies every call that would have asked the operator. The question prompt
dismisses, and the question tool tells the model it is not supported in the run. Session choice is declined. Review and Audit still call the
reviewing model: allow executes the tool, and deny returns the reviewer's
reason. When the reviewer request fails or returns unusable output, the
model is told an error prevented the approval request from being processed,
not that the user declined, and the text does not suggest asking the user. The error detail stays out of model text. An enabled extended approval model runs the same way after a primary
allow. Plan does not offer write, edit, multi_edit, apply_patch, or bash. The approval policy
also rejects those side effects when a catalog still contains them.

`--format default` writes a readable trace. Each model round prints thinking
text only when `--show-thinking` is set, then the assistant reply, then each
tool beside its own result. With `--show-thinking`, the reply is labeled
`[Assistant]`. `read`, `list`, `glob`, `grep`, and other successful
tools keep a short head excerpt and an omitted-line count. `edit`, `multi_edit`, `write`, and
`apply_patch` keep their result. `bash` keeps the command, the exit status, and a short
tail, with a longer tail when the command fails. Other failures keep the
result text. Labels use square brackets, exit status uses parentheses, and
omitted-line markers use angle brackets. The readable trace ends with a
resume hint when the session closes successfully.

`--format rich` uses the same `RunLog` events and reply buffer.
`RunRichText` renders the assistant reply when the buffer is flushed, using
`MarkdownRenderer` with the built-in palette and no tokenizer callback.
Thinking and tool results remain literal. Tool results, approvals, errors,
unavailable operator input, and the run result use Spectre panels. Round and
turn summaries use compact headings. Layout uses the terminal width at
launch or 80 columns when redirected. With `--cards off` or widths below
12 columns, those sections use the heading and indented body layout.
Redirected stdout and `NO_COLOR` disable generated ANSI styling. The buffered
Spectre renderer disables profile enrichment so CI environment variables cannot
override the color decision. Formatted rows still pass through `RunOutput` for
broken-stdout detection.

Exit 0 means the turn completed and no operator prompt was denied or
dismissed. Exit 1 is an
invalid command, configuration, credential, workspace, or prompt set. Exit
2 is a failed model request, including a turn that faults before it
reports a result. A cancellation the turn did not request, such as a
request timeout, is a failed request, not an interrupt. Exit 3 is a model-call, tool-call, or duration
budget, or context overflow. Exit 4 is a finish that was not a failure,
budget stop, or interrupt, after an operator denial or a dismissed question.
Exit 5 is an interrupt. A failure, budget stop, or interrupt outranks a
denial.

The run host observes turn completion independently of its output format.
It collects pending turn work before closing the session and builds one process
result for the exit code and the terminal output. The first SIGINT, SIGTERM,
or SIGHUP requests cancellation. Interrupting a running turn drains it
without accepting more input. A failure collecting or saving the session is
reported separately. It makes a completed or denied run exit 2 and preserves
an earlier invalid, failed, limited, or interrupted exit. `pursue_blocked`
and unrecognized engine stop reasons exit 2, including after an operator
denial. Failure to write stdout interrupts active work and exits 2.

`--format json` uses the session event boundary, with separate
run, turn, model round, tool, and approval records. A model round begins
when a logical request is dispatched after preflight checks. Its retries
reuse that round. The round finishes after the tool batch settles or the
round stops. Usage on a round is the final response's usage when reported.
The turn total keeps provider usage retained from failed attempts as well.
Pursue work segments share the parent round numbering. Pursue checks,
review requests, and compaction do not open work rounds.
Preflight stops before dispatch produce only the turn outcome.

`ApprovalPolicy` publishes the decision facts where it evaluates a call.
They carry a call ID, a stage, an outcome, and a reason code. Existing
review-start notifications supply the start of a primary or extended
review. Question and MCP form dismissal reports include the source and
the originating call ID when available. The terminal uses its existing
approval cards. Server explicitly maps the additional events, and Bridge
uses its existing ACP updates and interaction requests.

The JSON writer numbers records under its output lock and tracks a child
stream by child session and invocation. Child events carry the `child_`
prefix, `childSessionID`, and `invocationID`. `child_status` includes the
agent, label, status, call counts, image references, and available usage.
Text and reasoning retain whitespace and are grouped into segments.
A retry discards the failed attempt's unsent segment. Tool results pair
by call ID and carry full tool output. Trusted image markers appear as
`[Image #N]` and their numbers also appear in `images`.
`turn_finished` reports stop reason, call counts, context window, turn
usage including children, last-request usage, and cumulative session usage
when available. A fault before the engine reports a result closes the
turn without counts.

Stdout carries JSON records once the command starts. The first record
is `run_started`. The final record, `run_finished`, reports the process
result and available session save state for startup errors as well as turn
outcomes. A broken stdout or forced process termination may leave an
incomplete stream. See [the headless run guide](docs/user-guide.md#headless-run)
for the event fields.

## Display

CrystalCode.Display is the TUI host. Spectre.Console supplies markup,
color, panels, grids, rules, and padding as an offline rasterizer.
Process startup sets console output to UTF-8 without a BOM, binds
Spectre's profile to the matching UTF-8 writer, and turns its Unicode
output on, then restores the previous output encoding when the process
exits. Changing the code page replaces `Console.Out`, so the profile is
rebound to the new writer; otherwise Spectre would keep encoding with the
old OEM code page. Console input encoding is left alone. Files, prompts,
and provider bodies are already UTF-8. The progress spinner is braille, so
a Windows OEM code page would replace each frame with `?` and garble CJK
text.
`AnsiConsole.Live` is not the session shell: it fights the composer.
Widgets are rasterized into frame rows. A live user, thinking, tool, or
error card keeps rows that are already wrapped. New stream text reflows
only the open tail, and scrolling or typing reuses those rows. The shell enters the alternate
screen when the terminal is a TTY and paints a retained frame: transcript
viewport, optional overlay, optional pinned todos, optional progress row,
status bar, and multiline composer. The composer draws a rounded border
with the mode in the top edge once its text wraps to three rows. The
attachment row sits above the editable text, inside the border when it
is shown. Unchanged
rows are left in place; a width or height change clears the buffer. The
frame uses one terminal-size snapshot, and the composer window is projected
again if overlays or pinned rows leave fewer rows than it requested. Composer
tabs display as four spaces while the submitted prompt retains tab characters;
other painted rows expand tabs by the same width. One column remains free for
the cursor at the right edge. The executable maps engine events onto that frame
through `SessionProjection` and `SessionRenderer`; it does
not paint rows itself. Entering the alternate screen sets the window
title to Crystal Code when the terminal allows it, and restores the
previous title on exit. If setup fails after the alternate buffer is
entered, the shell leaves that buffer, turns off bracketed paste and
mouse reporting when those were enabled, and restores the title when
it was changed. Windows VT input mode is restored on screen disposal,
with a process-exit retry if the first restoration fails. When the terminal
drops below the usable minimum
(`ShellLayout.MinUsableWidth` x `ShellLayout.MinUsableHeight`, 80x24),
the frame is replaced by a centered resize notice sized to the real
terminal and input is ignored, including keys typed while the window is
too small. The session resumes automatically once the window is large
enough. `/stats` also replaces the frame: the status bar, composer,
queue, todos, and progress row are not painted, and keys other than
Esc, `q`, and scrolling are ignored. The page is a centered column of
Overview, Tokens, and Tools panels. Tool rows show a share bar, count,
and percent. Esc, `q`, or Ctrl+C restores the session frame and leaves
the composer draft in place. `ShellLayout.MinWidth`/`MinHeight` (16x8) remain a math floor
for layout only.

Text that came from a model, a tool, or a file never reaches the terminal as
control bytes. `TerminalText.Sanitize` removes C0 and C1 controls, DEL, and
escape introducers from streamed and committed text. Tool bodies still collapse
a carriage return the way a terminal overwrites the current line. One-line
chrome (`SanitizeLine` for todos, activity, and progress) flattens carriage
returns, line breaks, and tabs to spaces and does not use that overwrite.
`PaintLine.Fit` strips controls again from every row after tab expansion, so
no producer can leak an escape sequence into a frame. Todo content, activity
and progress text, and widget segments go through the same path. Approval
cards are different: the
operator must see what is being approved, so control and bidirectional
characters in commands, diffs, rationale, and tool summaries are shown as
visible `\xNN` and `\uNNNN` escapes through `TerminalText.Reveal` instead of
being dropped.

Width policy: `TextWidth.Measure` must never be narrower than Spectre's
`Segment.CellCount()`. `WideRanges` is generated from Spectre's own widths,
and a test compares every code point. Each row is rasterized by `FrameRow`
at a very wide virtual width and cropped at a cell boundary, so Spectre can
never re-wrap a row and emit a line feed into the frame. Known limits:
variation-selector emoji sequences are measured as one cell, and ambiguous
width characters assume a narrow terminal.

`ScreenPainter` wraps every paint in DEC 2026 synchronized output
(`?2026h` and `?2026l`), which terminals that lack the mode ignore.
Autowrap is disabled while rows are written. Before it is enabled again
the cursor is parked at the origin, so a full-width row cannot leave the
pending-wrap flag set and shift ASCII onto the composer. Unchanged rows,
including the composer, stay in place. On Windows the console echo flag
is off so the host does not print mouse and mode reports into the input
line. A finished report whose escape was already consumed is dropped, not
pasted. An unfinished tail is still text, so a paste such as `[12;40` is
kept.
`WidgetPaint` keeps foreground, background, bold, dim, italic, underline,
strikethrough, and invert when it rasterizes Spectre widgets. Links and
blinking are dropped on purpose.

`ScrollAnchor` keeps the transcript on the row the operator is reading. That
position is one committed row, named by entry index and line. A live tail
uses the entry index it will occupy once committed. New rows at the end move
the distance from the bottom so the anchored row stays put. At the bottom,
where no row is anchored, the view follows new output. A scroll that leaves
the bottom is measured from the latest row count. A width change keeps the
distance and re-clamps it, then takes a new anchor. When a block above the
anchor changes height, the same row is found again.
`TranscriptScrollbar` reserves the last two columns of the transcript rows (a blank gap, then
the bar), so text wraps two columns inside the transcript viewport. It draws a track (`│`)
and a thumb (`┃`) there only while the transcript is taller than its rows; the
column is blank otherwise. The thumb length is the viewport share of all rows,
at least one row, and its place follows the distance from the bottom. The theme
items `status.scrollbar` (track, `rule` when unset) and `status.scrollbar-thumb`
(`muted` when unset) color it. The `/stats` page and the full-screen editor draw the same bar. The page narrows by the same two columns only while it is taller than the screen. The editor keeps the gap and bar columns outside its border, at the right edge of the screen, so its text wraps the same with or without the bar. The inline composer, card overlays, and the side question panel have none (TODO.md).

Terminal.Gui is referenced from CrystalCode.Display with a floating
version and is not used. Do not call `Application.Init` or mix a second
console writer with the self-owned loop.

The status bar shows the selected context budget as `Context 272K` beside
the thinking gear. The custom status-line field `context-window` shows the
same value and is included in its default field list.

The status bar shows approval, thinking (when the selected model
supports it: `Think Off`, or `Think` plus the resolved gear when
thinking is on), `Tier <token>` and `Speed <token>` when those slots
are set, the non-default prompt set as `Prompt <name>`, model,
workspace, the latest request's context percent (`CTX`), cumulative
token counts (`IN` / `OUT`), and, when the bar has room, a cumulative
Title Case total (`783k Total`). During a turn the status bar updates `CTX`, `IN`, and `OUT` after each
model round and each tool batch: provider usage as it arrives, then a local
transcript estimate marked `~` after tools until the next round reports. It also
shows tool count (`Tool` / `Tools`), and
elapsed time. The projection records when each parent and child event arrived
and when each child entered its current status. Rebuilding a view uses those
times for progress captions, retry deadlines and turn duration. Repeated
deltas with the same caption keep the original start. When the session has todos, a pinned `Todos` bar sits
above the progress row and status bar by default. The terminal stores sidebar visibility
(`todoSidebar`) and the selected tab (`sidebarSession` and optional `sidebarDetail`) in transcript.json.
Agents and Pursue use Session as the fallback for older readers or absent
data. The terminal projects existing child and pursuit snapshots into
labeled sections. Display shares tab positions between painting and hit
testing, shortening Todos and Session to Todo and Info when needed.
F10 toggles visibility, F12 switches tabs and opens the sidebar, and F4
cycles Off and all available tabs. The sidebar takes a third of the width
clamped to 28–44 columns after the transcript scrollbar. All tabs suppress the
bottom todo bar, including on resume. While open, the sidebar and transcript
share a full-width rule above the overlay and lower controls. Its junction
aligns with the sidebar border. Sidebar page numbers appear at the right
of the tab row when needed, moving to the rule below if space runs out. Shortcut hints live in help. The Todos tab respects
bar visibility but ignores the bottom bar item limit. It reserves one row
per task before adding gaps and wrapping, pages overflow by available
height and counts completed items across all pages. Session
uses ShellChrome for labeled model and prompt settings, context capacity,
session and request token counts, cache usage, workspace root, session ID
and activity. Last request cache uses the most recently recorded Main sample
from CacheUsageChanged, including after resume. Child and Auxiliary calls
only affect session totals in this view. Both cache sections omit unknown
hit rates, reads, writes and misses while retaining reported zeros.
SessionState reduces the current session statistics from chrome, usage,
context estimates, and both scopes of cache reports. It drops stale counts
when the engine session ID changes. Server exposes this value under one
lock with the event cursor in GET /session/stats and GET /snapshot, and
publishes session.stats.changed after changed measurements. The standalone
read avoids materializing the conversation. Bridge mirrors the value in
its extension snapshot and opted-in _crystal/sessionStats notification.
Existing chrome and usage fields remain available for existing clients.

The optional sessionSidebar object in transcript.json stores compact,
preset, spacing, folding, customFields, collapsed and groupOrder. The
optional order lists section titles, including hidden sections. Unknown
and repeated titles are ignored and unlisted groups follow in built-in
order. Fields and Session rendering share this order. Compact tables take
the earlier of the paired positions. Unpaired and oversized sections
keep their individual positions. Reset clears only groupOrder.
Missing settings keep the Classic layout, Default visibility, one blank
row and no folding.
Session sidebar menus pin Back just above the footer. Group order pins
Reset immediately above Back.
The optional Context progress bar uses the numeric fraction from reported
or estimated context usage. It is omitted when usage or capacity is unknown.
SessionFields supplies the same group and field names to F4 and rendering.
Custom keys use the group title and field label joined by a dot. Filtering
precedes pairing in Compact. Unpaired or oversized data uses labeled sections.
Only visible Session headings register click targets when folding is enabled.
Collapsed titles survive toggling folding off and on. Full includes the
additional Session, Models and Capabilities sections. Default, Standard
and Minimal keep their previous fields. SessionChrome shares the session
start, settled ledger counts and capability sources with /status and
refreshes after turns, executor rebuilds and preference changes. Server
and Bridge explicitly project these values. The terminal formats the
start in local time and duration since creation, including time away.
Reasoning falls back to reported session reasoning when cumulative token
usage is missing. Cache Reported counts comparable requests over all
recorded requests. A lifetime write appears only for a reported duration.
Activity request time spans a live model round from the terminal's waiting
state to round close. The Performance section uses separate engine timing.
SessionMetricsTracker observes events under the session event lock. It uses
a monotonic clock from ModelRoundStarted to the first ModelRoundClosed,
excluding tool execution but including retry waits. First token measures
the first nonempty text, reasoning, tool name or argument delta. The
settled round supplies the output count. Average speed divides the sum of
reported output by the sum of positive durations on those same rounds.
Only main rounds count toward performance. Compactions count applied main
rewrites, with the latest UTC completion and elapsed time recorded before
saving. Rejections use final policy decisions keyed by invocation and call
ID. Tool counts include parent and child results once, with no result text
inspection. Missing rates and timings are hidden. Full and Custom can show
these additional fields. Short settings menus drop headings before items.
The JSON metrics object and SQLite SessionMetrics row carry the same
immutable snapshot. Clear and fork start fresh. Resume restores the saved
snapshot without reconstructing timings or decisions from transcript text. These preferences
do not affect other tabs, the status line or engine usage accounting.
Long values wrap. Shift+F12 or clicking the active
tab or the page number on either row cycles overflow pages independently of transcript scroll. Built-in
chrome uses standard Unicode without private-use icons. Sidebar task
marks use the same ASCII checkboxes as the pinned bar.
Child activity stays below the transcript.
The existing adaptive status bar is the
default. Operators may independently enable an ordered custom status line
through `customStatusLine`, `statusLine`, or `/statusline`. Custom token fields
name their scope explicitly as context, request, or session usage. Disabling
the custom line returns to the existing adaptive rendering path.
`mode`, `provider`, and `session-id` (the first 8 characters of the id) are
custom-line fields only; they come from `SessionChrome`, which carries the
session id, and the adaptive bar does not show them.
The `approval-*` and `extended-*` fields are custom-line only too. They come
from `SessionChrome.Reviewer` and `SessionChrome.ExtendedApproval`
(`ReviewerChrome`, `ExtendedApprovalChrome`), which are null while that
reviewer is off, so its fields occupy no cell. `CodingSession` refreshes the
chrome after every approval model and extended approval command.
`ExtendedApprovalChrome` adds the trigger level and whether the extended
reviewer sees the primary review (`extended-primary`, always `On` or `Off`
while extended approval is on). Server and Bridge write both objects as
`reviewer` and `extendedApproval` in the chrome object. The terminal keeps
their text in `ShellChrome.ReviewerFields`, apart from plugin fields.
The custom-only `pursue-status`, `pursue-checks`, and
`pursue-continuations` fields use the parent session's `PursueChanged` event,
including while a child transcript has focus. The terminal projects the
active phase or stopped status and per-run counts into `ShellChrome`.
Null state and conversation replacement clear those values. The fields
follow the existing custom status line's width and ordering rules.
`SessionChrome.Compaction` and `SessionChrome.Image` (`SideModelChrome`) carry
the compaction model while it is on and the image model while it is set, with
display labels for thinking, tier, and speed. `CodingSession` refreshes the
chrome after every compaction model command. Server and Bridge write them as
`compaction` and `image`; the terminal does not draw them.
The engine option catalog publishes separate switches and model pickers for
the dedicated approval and compaction models, extended approval, and the four
resource description models. Model pickers show the configured provider and
model with either switch state. A model with no selection shows `unset` as a
display-only value. A stored selection missing from the eligible catalog can
still be displayed and replaced. The catalog offers thinking, tier, speed,
and context whenever the configured model supports them. Each option value
names a slash command. The model pickers use the `--select` form, which
preserves the live and saved switch states independently. The switch commands
preserve the selection. Enabling a dedicated model still requires an eligible
configured model. Topic naming exposes its model and supported tuning in
both switch states. Topic commands persist the field they change and
keep launch-only overrides of other fields in the process. Its inherited
tier, speed, and context follow the session model.
A disk plugin may register extra field names. Those names stay off the
adaptive bar, the progress row, `/status`, and `/stats`. They appear on the
custom line only when the operator lists them. The engine publishes the
latest plain text as `StatusFieldsChanged`, in the order the changes were
taken. The terminal stores that text and paints it on the next input poll.
The host does not poll the plugin and does not run a status timer. Empty
text occupies no cell. A narrow
custom line hides fields in this order: fields whose `hideBelow` is wider than
the terminal go first; then the fields in `statusLineDrop`, in that order;
then the remaining fields from the right. A `keep` field is never hidden, and
a line that still does not fit is truncated. Each entry of `statusLine` is a
field name or `{"field", "keep", "hideBelow"}`; `StatusLineSettings` validates
the rules and `StatusLineDocument` reads and writes both shapes. A rule or a
drop-order entry for a field that is not on the line, `keep` with `hideBelow`,
`hideBelow` below 1, and a `keep` field in `statusLineDrop` are rejected.
`SessionPreferences` carries `StatusLineRules` and `StatusLineDrop`; Server and
Bridge write them as `statusLineRules` and `statusLineDrop` next to
`statusLineFields`. `/statusline` shows the rules but does not edit them.
`statusLineTitleCase` (default on) lives in `StatusLineSettings.TitleCase` and
rides on `SessionPreferences.StatusLineTitleCase`; Server and Bridge write it as
`statusLineTitleCase`. When on, the terminal sets `ShellChrome.NameFormat` to
`DisplayCase.Token`, which formats the names the operator chose (prompt set,
custom mode) on the status line. `/status` and the transcript keep them as written.
The cache fields `session-cache-input`, `session-cache-hit-rate`,
`session-cache-read`, `session-cache-write`, `session-cache-miss`, and
`session-cache-miss-rate` use the active provider usage ledger. Reported input
and read/write are totals; the hit rate is token-weighted over requests with
valid input and cache-read counts. Miss counts use provider-reported uncached
input when available, otherwise comparable input not read from cache. Miss
rate complements the comparable hit rate. `CacheUsageChanged`
publishes each ledger snapshot; the terminal, Server event/snapshot, and
opted-in Bridge notification/snapshot map it explicitly. Clearing or replacing
a session clears the reduced snapshot before its new cache usage is published.
Themes accept a fixed `status` color for each cache field and percentage ranges
at `gauges.session-cache-hit-rate` and `gauges.session-cache-miss-rate`.
The adaptive bar keeps its fixed slot order.
Each row is a checkbox colored
by status: pending chrome, in progress accent, completed ok, cancelled
muted. The bar shows the first `todoBarRows` items (3 to 10, default 4) and a `+N more` line when
the list is longer; `/todos` (alias `/todo`) publishes `TodosListed` and the
terminal draws the full untruncated list in a rounded `Todos` card.
`/todos bar [on|off]` and `/todos rows [3-10]` write `todoBar` and `todoBarRows`
to `config.json` (defaults on and 4; each omitted when default) and publish
`PreferencesChanged`. A `todoBarRows` outside 3 to 10 refuses startup.
Themes: `config.json` `theme` names a built-in (`default`, `dark`, `light`; palettes live in `Theme`). Each built-in palette leaves every background at the terminal default, including `codeBg`, `diffAddedBg`, `diffRemovedBg`, `diffAddedWord`, and `diffRemovedWord` (each uses the Spectre color `default`). Diff foreground colors and `+` / `-` markers distinguish lines; changed words remain bold.

`ThemeCatalog` maps the legacy `background` spelling to `bg` before merging
`fallback256`. `ThemeBackgrounds` validates single colors and resolves missing
base surface backgrounds against `bg`. `FrameRows` fills the status and composer
rows, `SessionSidebar` fills its own columns, and `PanelLines` and
`WidgetPaint.CardLines` fill cards. `selectedBg` overrides a background in
the selected style. Code and diff renderers use the same inheritance rules.
Spectre merges a default background with its parent, so mixed themes carry
terminal transparency through nested markup using an RGB value unused by
the palette, status styles and gauges. `FrameRow` converts that value back to
the terminal default and fills remaining unstyled cells and row tails with
`bg`. `ScreenPainter` redraws all rows when the global background changes.

`Theme.Semantic` resolves optional styles at the point of use so that
each view retains its existing fallback. `TranscriptCard` chooses role
backgrounds and borders for live, committed and folded cards. Approval
widgets resolve the border when drawn. A theme change invalidates live panel
rows as well as committed rows. `TranscriptLog` applies the assistant style
around Markdown, leaving nested styles in control. `MarkdownRenderer` marks
link spans without changing visible offsets, and keeps built-in rendering
independent of optional styles. `selectionBg` controls the transcript text
range in `PaintLine.Highlight` and falls back to reverse video. The complete
token list and fallbacks are in [the user guide](docs/user-guide.md#semantic-theme-colors).

`ThemeCatalog.TryRead` delegates to `ThemeReader`, which reads the selected file and its `extends` parents once
per application, with a limit of 32 files. It rejects cycles and invalid names,
including the reserved command name `reload`. The chain ends at a built-in
palette, implicitly `default`. From parent to child, each file contributes its
main values followed by its `fallback256` layer on a reduced-color terminal.
Grouped styles merge by field and palette entries by name. `ThemeGaugeReader`
reads whole gauge rule lists from the main layer of each file. `ThemePalette` resolves aliases and expands standalone `$name` tokens
in styles and gauge colors after merging. Only Display interprets Spectre
styles. `ThemeApplier` passes the built-in base and merged overrides together
so validation never switches the active theme prematurely.

`/theme reload` uses the optional `SessionFrontEnd.ReloadTheme` callback in
both normal and busy command paths. The terminal bypasses the projection's
same-name check, invalidates the transcript cache on success and repaints.
Failures report an error without replacing the palette. Reload does not
publish new preferences or write configuration.

A theme name may also select a `.json`, `.yaml`, or `.yml` file from
`~/.crystal/themes/` (Home only; a workspace file is never read). For the same
name, that extension order is the lookup priority and the name is listed once.
Inheritance can cross formats. `ThemeCatalog` in the engine lists
and reads names and files and touches no console. `SessionPreferences.Theme`
carries the name; the terminal `SessionProjection` loads the file and calls
`Theme.TryApply` in `CrystalCode.Display`, which validates every token as a
Spectre style and changes nothing on failure. A theme file may also hold `fallback256`, read by `ThemeCatalog.TryRead(..., trueColor: false, ...)`: colors of the same shape as the file that replace the main ones when `Theme.TrueColor` is false, that is, when Spectre does not report 24-bit color. The terminal applies a theme through `ThemeApplier`, which `SessionProjection` and `ThemePicker` share. `SessionFrontEnd.ChooseThemeAsync` is the picker hook for a bare `/theme`: the terminal's `ThemePicker` applies each highlighted theme to the screen without saving, restores the saved theme on Esc, and returns the name on Enter for the session to save; a front end without the hook gets the note listing the names. Diff lines use `DiffLines` in `CrystalCode.Display`: a whole line on `diffAddedBg` or `diffRemovedBg`, and, for a removed and an added line paired by position in one hunk, the run between their shared prefix and suffix (`DiffSpan`) on `diffAddedWord` or `diffRemovedWord`. Approval cards and Result cards pair lines; Markdown diff fences tint lines only. A theme file may also hold `gauges`: `ThemeCatalog.TryReadGauges` reads ranges of `{from, to, color}` per gauge (today only `context`, percent used), and `Theme.TryApply` validates them with the colors; the first range that holds a value wins, a gap uses `chrome`, and a theme without `context` keeps the built-in 60/80 `warning`/`fail` thresholds. A rule is `from`/`to` (context), or `match` (plain texts, `*` for all) or `regex` (case-insensitive, 100 ms timeout) for the value gauges `thinking`, `tier`, `speed`, `model`, `context-window`, `prompt-set`, `mode`, `provider`, `topic`, and `agents`, and for one gauge per reviewer status field (`Theme.ReviewerGaugeNames`, named like the field, such as `approval-model` or `extended-primary`; `Theme.ForReviewerValue` uses a field's own rules when the theme sets any and otherwise the shared gauge, with none for `extended-trigger` and `extended-primary`); `context-window` also takes `from`/`to` as numbers of tokens, tested against the window as a number; the engine reads the shape and `Theme` decides which gauge takes which kind. `ShellChrome` colors the usage text and the `context-used` and `context-left` fields through `Theme.ForContext`, and the value gauge texts through `Theme.ForValue` after removing the label word. Each caller passes the color its text had before gauges (`user` for the model name in the default bar), so a theme without rules paints as before. `StatusWidget` does the same for its rows. `approval` keeps its fixed `approval.*` colors. A theme file may also hold a `status` object that colors single status-bar items: `input`, `output`, `total`, `path`, `tools`, `elapsed`, `agents-running`, `scrollbar`, and `scrollbar-thumb` (`Theme.StatusItems`). The engine reads it like `approval`, as `status.<item>`; `Theme.TryApply` validates each as a Spectre style and rejects an unknown item. They are not part of the base palette, and an unset item uses the surface's fallback style. The default bar uses `muted` for the path and `chrome` for `input`, `output`, and `total`. The context gauge styles the `CTX` label and percentage, and separators use `rule`. The same status item colors apply to the matching custom fields (`request-` and `session-` input, output, and total, `workspace`, `tools`, `elapsed`). The `agents` and `agents-running` custom fields come from the renderer's child session list: `ShellChrome` shows the Agents switch and the running and queued child counts, and `agents-running` is blank when none run. `config.json` `theme` may be an object `{"name", "approvalColors"}` (written only while `approvalColors` is false); `approvalColors` (default on) rides on `SessionPreferences.ApprovalColors`; when off, `ShellChrome` paints the approval mode with `chrome` instead of `Theme.ForApproval`. `/theme` and `--theme` (process only,
not saved) select it. Server and Bridge only forward the name and the `approvalColors` flag. The transcript Result card uses the same colors for
`- [ ]` / `- [~]` / `- [x]` / `- [-]` lines so they are not painted as
diff removals. Named chrome labels are Title Case. Short status
abbreviations are uppercase. Mode (Plan, Work, or a custom mode name) is on the
composer prompt and is not repeated on the status bar. While a turn
runs, a progress row sits directly above the status bar
(`Waiting For Model`, `Thinking`, `Writing`, `Running Command`,
`Awaiting Approval`, `Reviewing`, `Extended Review`, `Waiting For Answer`,
`Compacting`, `Retrying In Ns (Attempt K)`). The retry caption counts
down the remaining wait, rounding positive fractions up to whole seconds.
At the deadline the countdown disappears and the attempt number stays
visible until the next progress change. The same row shows
`Loading Tools` while operator tool
sets are discovered at session start and on `/cd` or `/space`, after the frame is
up, so a slow assembly load does not leave a blank terminal. The
caption names the item loading now (`Loading Tools  docs`). Session start
does not use that row: `TerminalHost` opens the frame and runs
`StartAsync` behind a full-screen startup page (`StartupPage` in
`CrystalCode.Display`, painted by `SessionRenderer.PumpStartupAsync`). The page
lists each `LoadingProgressed` item, discards keys, and maps Ctrl+C to
cancelling `StartAsync`, after which the session is still closed and saved. A
trust or question prompt during startup pauses the composer and draws the
session frame until it is answered. While the activity is `LoadingTools` or
`LoadingPlugins`, `SessionRenderer.HoldSubmission` keeps the composer
editable but turns Enter, F6, and F7 into no-ops, so the pump never
queues input that arrives during a reload. The
caption is prefixed with a one-cell spinner
that advances while the turn is live, plus the current activity
elapsed time (`5s`, `2m18s`). When `estimatedTokens` is on, Thinking
and Writing also show a live estimate (`~1.2k Tokens`) after elapsed
time. Elapsed resets when the progress
caption changes. It is independent of the
status-bar activity bullet (`• Bash`). The row is omitted when
idle. Assistant text is
rendered as markdown while it streams and after it commits (headings,
lists, fenced code with a dim code background, inline code and bold, and
GFM tables). A table is aligned by display columns, wrapped inside a
column, or stacked when the terminal cannot give every column its minimum.
A table that cannot be parsed or laid out is painted as its original lines.
User, thinking, tool, and result blocks are rounded panels. A live turn
writes a Tool card when the model round closes with tool calls, before
those calls execute, using the same one-line summary as session replay.
Tool names in chrome and cards are Title Case; stream name chunks are
coalesced per tool call so a repeated snapshot does not become
`ReadReadRead` and sequential calls never concatenate. Success
result panels honor `verboseResults` (`config.json`, default on, omitted
when on). It is the parent of `verboseTools` and `verboseCommands`.
While it is off, every success result is omitted, including read, search,
skill, `edit`, `multi_edit`, `write`, `apply_patch`, `bash`, `bash_start`, `bash_status`,
`bash_logs`, and `bash_stop`. The Tool card stays unless `verboseCalls` is off.
That switch (default on, omitted when on) hides every Tool card,
including read, search, edit, write, bash, background bash, and
external tools. It does not hide success or failure results, and
`verboseResults` does not hide Tool cards. Failure results stay. The child
switches stay stored and do not draw a result until the parent is on
again; Ctrl+G does not expand a command result in that state because the
panel is omitted, not collapsed. A missing `verboseResults` field keeps
the parent on. While the parent is on, tool verbose off omits
read/search/skill result panels and still shows `edit`, `multi_edit`, `write`, and `apply_patch`
results, and command verbose off collapses `bash` and the four background
bash tools to a hidden-line hint plus the last output line. `crystal run`
does not read `verboseResults`. Policy and grant auto-pass cards honor `verboseApprovals`
(default on). Review and extended review allow cards honor `verboseReview` (default on). The
switches are independent: turning approvals off does not hide a review allow
card, and turning review off does not hide a policy or grant card. Cards
already in the transcript follow their own switch, and turning that switch
back on shows them again. A saved `verboseApprovals` value of false no longer
hides review allow cards. The ask overlay still appears. Ctrl+O toggles tool verbose and
Ctrl+G toggles command verbose when the composer is empty; `/verbose`
shows or changes the same settings (`tools`, `commands`, `results`,
`calls`, `approvals`, `review`, `thinking`, `on`, `off`). `results` is
the parent of `tools` and `commands`. `calls` hides Tool cards only.
Thinking panels honor `verboseThinking`
(default on). When it is off, live and committed Thinking cards are
omitted, including cards restored with a session; turning it back on
shows the stored text again. Inline output, used when the alternate
screen is unavailable, applies the same switches to restored thinking,
tool results (including the `verboseResults` parent), policy and grant
approval text, and review allow text.
The progress row, the thinking gear, and export stay.
`crystal run --show-thinking` remains a separate one-shot
flag and does not read this setting.
Approval is a Spectre panel with a two-column Title Case field grid
(`Status`, `Reason`, `Risk`, `Authority`, `Outcome`). Question panels show
header tabs, described choices, selection state, custom input, and a final
answer review when confirmation is required. Plain Up/Down stays with question
selection. When the question panel is taller than its slot, PageUp/PageDown,
the wheel, and Ctrl+Up/Down scroll that panel. Moving the highlighted choice,
or the cursor in a custom answer, scrolls the panel to keep that row visible.
A manual scroll stays until that row changes. A scroll that would move past
either end, and any scroll while the panel already fits, scrolls the
transcript. Custom answers edit inside the overlay with an independent buffer:
Enter saves and Escape cancels editing without dismissing the question. The
paused main composer keeps its draft and hides its cursor. Ask and auto-pass
cards for `edit`, `multi_edit`, `write`, and `apply_patch` show a capped `+` / `-` preview
of `old_string` / `new_string`, `contents`, or the patch. A patch card heads
each file (`Add`, `Update`, `Move`, `Delete`) and lists only its removed and
added lines; the line cap covers the whole card. An `edit` with `replace_all`
adds a muted `Replaces every occurrence` line above the preview. Overlay keys share the
session frame loop, so transcript scroll and resize still work while a
prompt is up. Ask overlays use the same card; `Y` / `S` / `A` / `N` map
Once / Session / Always / Deny for ordinary workspace calls. Calls that cannot
reuse grants offer only `Y` / `N` (Once / Deny) and ignore Session/Always keys.
The follow-up queue is a full-width `Queued` panel above the composer.
When the panel exceeds its row budget, show the total and single-line
previews of up to four items.

Composer keys: Enter submits when idle and queues while a turn is
running. Queued text stays above the composer until its own turn starts. Empty Enter while a follow-up is
queued interrupts the turn, or compaction if that is still running, so
only the oldest follow-up starts now. Empty Enter with nothing queued does not stop
the turn. Backspace deletes one character on every
platform. Windows Ctrl+Backspace deletes a word. On Unix, ReadKey tags
plain Backspace as Control; that is still one character. Ctrl+W or
Alt/Option+Backspace deletes a word. Ctrl+C at idle clears the composer.
Two Ctrl+C presses on an empty composer exit. Ctrl+J or `\`+Enter inserts a
newline. Tab cycles Work, Plan, and enabled custom modes in name order, or
completes a `/` command. Shift+Tab cycles modes backward. Chrome labels are
Plan, Work, Review, Default, Edit, Audit, and Full.
When the slash picker is open, plain Up/Down moves its selection without
resetting it and scrolls the visible candidate window to keep that selection
on screen. Tab accepts the selected completion. Enter accepts a partial
selection first; when the composer already contains that complete command or
argument, Enter submits normally.
Status abbreviations are CTX, IN, and OUT. The status
bar includes a queued count while follow-ups wait. Auto-pass prints a
panel with Status, Reason, Risk, Authority, and, for review, Outcome
plus rationale. Policy and grant panels follow `verboseApprovals`. Review
allow panels follow `verboseReview`. Reasoning streams into the
transcript while `verboseThinking` is on. Built-in slash verbs live in `SlashCatalog` and include
aliases (`/new` is `/clear`, `/continue` is `/resume`,
`/q` and `/exit` are `/quit`, `/think` is `/thinking`, `/summarize` is
`/compact`, `/todo` is `/todos`, `/prompts` is `/promptset`,
`/verbose` toggles tool, command, result, call, approval, review, or thinking
detail). `/retry` is not an alias for `/continue`: it replays only the most
recent eligible failed model request, in memory. `/export` writes markdown or
json for the current conversation; `/prompts export`
writes built-in prompt templates. Export roots default to
`~/.crystal/exports/` (`exportDirectory` omitted or `home`) and are
configurable through `exportDirectory` in
`config.json`. A slash picker appears while the prompt
is a command prefix. After a verb that takes an argument
(`/thinking`, `/approval`, `/model`, `/tokens`, `/verbose`), Tab also completes the argument.
`/model` completes current-provider models, then a provider name, then
that provider's models. `/approval model` completes `on`, `off`, and the
stored approval provider's catalog, and `/approval thinking` completes the
selected approval model's gear. `/export` completes the format, optional system flag,
and the system flag after an explicit path. `/prompts export` offers directory
examples while Enter on the optional argument boundary still submits with the
default directory. Ctrl+O and Ctrl+G toggle verbose tool and command output when the composer is
empty. Plain Up/Down move through the composer's visual rows, including
wrapped rows. Up from the first text row focuses attachments when there
are any. Left and Right select an attachment, Delete or Backspace removes
it, and Down returns focus to the text. At the first or last row, Up/Down
otherwise navigate prompt history. Ctrl+P and Ctrl+N navigate that history
directly. Down past the newest entry restores the unsent draft and cursor. The slash
picker owns plain Up/Down while open, but it stays closed while the
composer is showing a recalled entry, including one that starts with `/`.
Editing that entry opens the picker again. Submitted text-only history is
stored by workspace in `~/.crystal/prompt-history.jsonl` with an
owner-only file mode where supported. Prompts with attachments are saved
with their content in session history and stay out of prompt history.
PageUp/PageDown are the primary transcript scroll controls;
Ctrl+Up/Down also scroll when the terminal passes those keys through.
The terminal stores local display preferences in `transcript.json` under
the selected Crystal Home. F4 changes them immediately. The terminal
uses the full width for progress and composer, and shares the transcript
width with the optional todo sidebar.
F3 (Content visibility) and F4 (Transcript layout) share SettingsPage
painting and navigation. F3 reflects the current transcript switches and
calls CodingSession.SetVerbose outside the renderer lock so the engine
can publish PreferencesChanged. It does not submit a command or change
the composer draft. F4 writes transcript.json for local layout settings.
F4 > Status line reads the current SessionPreferences and gets built-in
and loaded plugin names from CodingSession.ListStatusLineFields. It calls
CodingSession.SetStatusLine outside the renderer lock to save config.json
and publish PreferencesChanged. Saved names of unavailable plugins can
stay in the list. Reset shares StatusLineSettings.Reset with the command.
Long settings lists scroll above pinned actions. Mouse hit testing uses
the same visible range as the painted page.
The full-screen menus share row positions between painting and mouse
hit testing. Headers, hints and blank rows do not change preferences.
`todoSpacing` controls blank rows between sidebar tasks (0, 1 by default,
or 2), independent of transcript spacing and the bottom bar.
The optional `messageSpacing` counts blank rows between visible blocks
(0 by default, 1 or 2). A thinking and tool run is one block. Spacing
counts for scrolling but stays outside message selection and fold targets.
Older files can contain `fullWidth`, which is ignored.

- `toolGrouping` defaults to `single-group`. `each` keeps separate cards.
  `group` and `line` group consecutive calls, leaving a lone card or a
  compact line respectively.
- `thinking`, `tools` and `process` default to `done` (fold after reply).
  `earlier` keeps the newest open. `off` disables automatic folding,
  and for process it disables the enclosing group. `reopenPrevious`
  defaults to false and permits earlier steps during the next reply.
- F4 stores two independent switches, both false by default. With
  `reportFolding` off, reports have no extra heading or fold target.
  When enabled, `collapseReports` selects the initial state (false means
  expanded) for report cards from `/model`, `/access`, `/status`, `/tools`,
  `/todos` and plugin documents. The report heading stays visible and
  uses the existing F5 and mouse fold targets. Individual overrides stay
  in the transcript and take precedence over the layout default. Plain
  notes and noninteractive output remain visible.
- `preview` defaults to 16 wrapped user lines. Choices are 4, 8, 12,
  16, 24, 32, 64 and 0 (full). The You card header holds the preview
  toggle and line count. `fadeIn` defaults to true and briefly dims new
  blocks. Replay is immediate.

TranscriptLog associates entries carrying a call ID with their most
recent preceding call before applying verbosity or grouping. Interleaved
notices and late approval replay do not sever this association. Each
call owns the scroll anchor and fold state of its visible effects.
Unmatched entries stay independent. Interactive approvals and questions
remain in their overlays. Hidden calls use neutral disclosure headings
only when an independently visible effect remains. A hidden result still
ends the running state. Empty groups have no rows or click targets.
With automatic folding on, opening a group lists calls with details
initially closed. Consecutive
steps form a process only after tool grouping. Other visible blocks
break the run. The projection caches bodies and card rows by width,
keeps row counts for scroll marks, and emits fold targets by entry and
role. SessionRenderer maps the viewport offset to those targets.
Each expanded parent adds two columns of indentation. Card wrapping and
live panel caches use the remaining width. Thinking and tool cards own
their disclosure in the top border. Hit testing excludes the indentation.
Only the gutter marker takes the selection color. The title and border
retain the same semantic color on all rows, including failed calls.
After a keyboard or pointer toggle the viewport preserves the heading
when possible, scrolling enough to show the expanded rows or placing
the heading at the top for a block taller than the viewport. The live tail keeps its entry
index through commit. Manual overrides reset on history replacement.
Non-framed output continues to use the plain fallback.

The terminal handles `/copy`, `/copy select` and `/copy range` in SessionRenderer before
submission. None makes a session command, history item or model turn.
TranscriptLog keeps source text for committed user and assistant entries
separate from terminal sanitization and Markdown painting. Only changed
assistant streams require a second buffer. Replay uses the text parts of
the message. MessageTarget maps visible bounds to the entire source,
including lines omitted by the user preview. Only an explicit selection
via `/copy select` or C in browse mode enables whole-message clicks.
Fold headers keep priority.
Whole-message selection follows the entry across reflow and clears on history replacement.

A text press arms a drag without selecting the message. Motion or keyboard
range mode builds a MessageSelection for one visible committed entry on
demand. The panel wrapper and an isolated MarkdownRenderer map graphemes
to screen columns and source offsets. The retained paint layer inverts
the selected cells. While a text press is active, the terminal polls for
motion every 10 ms. Motion-only bursts skip composer layout for page sizing
and slash picker refresh. Moving along the same edge preserves the 65 ms
auto-scroll deadline. Copy reads the source, excluding panel chrome and
soft wraps. Release retains the selection until Enter or a left click on highlighted text
confirms, Esc cancels, or a fresh click starts another action. Changing
width, replacing history or changing the selected block's bounds clears
the range. This mode shares the whole-message clipboard writer.

ClipboardTextWriter runs outside the frame lock on explicit confirmation.
It sends UTF-8 on stdin to pbcopy on macOS, Windows PowerShell in STA mode,
or wl-copy, xclip or xsel on Linux. The clipboard is local to the host
running the terminal process. Helper failure yields a short status message
without exposing the payload or helper diagnostics.

The alternate screen enables bracketed paste (2004) and mouse reporting
(1000 and button motion 1002 with SGR encoding 1006) and turns alternate scroll (1007) off.
While that screen is up, the shell repeats
those modes about once a second. On Windows it also puts VT input back and
turns quick edit and native mouse input off, then restores the console
input mode captured at entry when the screen closes. The next refresh puts
the wheel back if the console host cleared it. A wheel report scrolls the transcript and is
drained without waiting. Unmodified left presses in SGR and X10 become
zero-based InputClick events. InputPointer carries left drags, releases
and right presses. Other buttons are ignored. Unix ReadKey
reports an X10 click (`ESC [ M` plus three bytes) as F1 followed by those
bytes; that burst is still a mouse report and is not composer text. A lone
F1 is held briefly on Unix so a split payload stays with the prefix.
Windows VT delivers the same report as characters, so F1 is not delayed
and is not treated as a mouse prefix. The wheel is
never converted to Up/Down, so plain Up/Down stay with the composer, prompt
history, or the active selection. Terminal text selection needs Shift
(Option or Fn on some macOS terminals) while mouse reporting is on, and the
help list says so. Escape returns from the attachment row to the text or
clears the composer when text has focus. Pasted text is normalized to
LF and tabs, and control, invisible, and bidirectional formatting characters
are dropped. Escape is held only
when no further bytes are available or the sequence is still incomplete.

`KeyBurst` collects one `ReadKey` drain. `InputDecoder` turns that burst
into `InputKey`, `InputPaste`, or `InputWheel`. Platform differences stay
in the decoder; the composer, scroll policy, and overlays consume events
only. Linux and macOS usually deliver parsed `ConsoleKey` values. Windows
VT input leaves `Key` empty, so Tab, Enter, letters, and CSI arrive as
`KeyChar`. The shell restores the prior Windows console input mode on exit.
macOS Option-as-Meta is `ESC` plus a letter or Backspace and
becomes Alt; a native Alt modifier on a parsed key is kept. A CR+LF drain
is one Enter, not paste. Paste is the text between CSI `200~` and `201~`.
A printable burst with an internal newline is still paste when those
markers are absent, so it is inserted and does not submit. A burst whose
only newline is one trailing CR or CRLF stays keys, and so does a burst
that contains Backspace or Delete. Escape sequences that are not a
bracketed-paste wrap are not treated as paste. The host does not parse VT. The frame polls terminal
size and repaints when the window is resized. Redirected output stays
sequential.

### Formatting

`CrystalCode.Engine.Formatting` owns `FormatterSettings` (master `Enabled`,
`FormatterScope`, `FormatterLineEndings`, `ReportFailures`, and an ordered
list of `FormatterEntry`). `DiskSettingsStore` reads and writes the
`formatter` object; the entry order in the file is the order entries are
tried, so it is read from raw JSON, and the object is omitted while every
field is its default. `FormatterEntry.Validate` is the one place that
rejects an entry, for the file reader and the constructor alike: exactly
one of `command` and `plugin`; a command must contain `$FILE` in some
argument and name its extensions; a plugin entry takes its extensions from
the plugin and cannot set `environment`; names are 1 to 64 ASCII letters,
digits, hyphens, underscores, or dots and unique without case; the timeout
is 1 to 600 seconds for a command (default 30) and 1 to 120 for a plugin
(default 10). Only the home `config.json` carries entries.

`CodingSession` owns one `FileFormatter` and sets it on its `Workspace`
(`Workspace.Formatter`), so every tool built from that workspace, including
child Agent tools, shares it. A `Workspace` built without a session has no
formatter and its tools never format. `EditTool`, `MultiEditTool`,
`WriteTool`, and `ApplyPatchTool` call `Workspace.FormatAsync` for each file
after it is written. The call has already passed credential, read-only
directory, and approval checks, so the formatter adds no path check of its
own; `scope: workspace` only skips a path outside `Workspace.Root`. A patch
formats after every section is written and formats a move's destination.
`bash` and `bash_start` do not call it.

`FileFormatter.FormatAsync` returns a `FormatOutcome` and never throws for a
formatter's own failure; only caller cancellation propagates. It reads the
file, skips one over the write limit, binary, or not strict UTF-8, then
walks the entries in order. A disabled entry is skipped. A command entry
matches by lowercase extension. A plugin entry matches through its
registered formatter's extensions, and one whose formatter is missing,
disabled, or failed is `unavailable` for this plugin load. The first success
ends the walk. A failure restores the original bytes for a command and goes
on to the next match.

A command entry runs without a shell in the workspace root with stdin
closed and stdout and stderr read and discarded within the common bounds.
`$FILE` is replaced by the absolute path inside every argument, the entry's
`environment` is added, and a timeout, cancellation, or session retirement
kills the process tree. A command that cannot start marks the entry
`unavailable` until the settings value is replaced. After a success, the byte
order mark and line endings are put back to what the file had when
`lineEndings` is `preserve`, and a result that is not valid UTF-8 is a
failure. Plugin entries are covered under Plugins below.

`FormatOutcome.Changed` is true when the bytes differ from what the tool
wrote. A tool then drops its line excerpt and appends
`Formatted with <name>. Read the file again before editing it further.`
`write` shows its first lines from the formatted text. Failure lines are
collected only when `reportFailures` is on, and each is a host-authored
sentence with an exit code or a timeout, never process output or exception
text. `FileFormatter.Status` backs `/formatters`, which `CodingSession`
handles in `ChangeFormatters`: a bare command shows and may run while busy,
and every other form writes `config.json` through `SaveSettings`.
`SessionVerb.Formatters` is `Operate` for the bare command and `Admin`
otherwise in `ServerScopes`. No `SessionEvent` or wire field is added.

### Plugin formatters

`CrystalCode.Plugins.Formatting.Interfaces` owns `IPluginFormatter` (`Name`,
`Extensions`, and `FormatAsync` from a `PluginFormatRequest` to the new text
or null for no change). `CrystalCode.Plugins.Formatting` owns the request:
`Path` (workspace-relative with forward slashes, or absolute outside the
workspace), `InWorkspace`, and the file text without its byte order mark.
`PluginContribution.WithFormatters` adds formatters without changing the
original constructor. `PluginFormatterAdmission` admits them in plugin load
order: the name must satisfy the entry-name rule, every extension starts with
a dot and holds no separator, and the first registration of a name wins,
compared without case. A rejected formatter produces a note with the plugin
directory and a fixed reason. There is no built-in formatter.

A registered formatter runs only for an enabled `plugin` entry of that name.
`CodingSession.ApplyPlugins` gives `FileFormatter` a new
`PluginFormatterSet`, so reload replaces the set and a disabled formatter
returns with its plugin. The host reads and decodes the file, passes the
text, and owns the result: it applies the line ending policy, encodes with
the original byte order mark, refuses text that is not valid UTF-16 or whose
bytes exceed the write limit, and writes only if the file still holds the
bytes it was read from. A formatter that throws, times out, or returns
unusable text is disabled until reload and the host writes one note with the
plugin directory, never exception or file text. Entry and the returned task
run on a worker. Two plugin formatter calls may run at once per session; a
permit returns only when plugin work exits, including after a timeout, so
reloads cannot accumulate running calls. Timeout cancels the call's token and
stops waiting but cannot stop plugin code, so these bounds are not a sandbox.

### Plugin notifiers

`CrystalCode.Plugins.Notifications.Interfaces` owns `IPluginNotifier` (`Name`
and `NotifyAsync`), and `CrystalCode.Plugins.Notifications` owns
`PluginNotice`: the event name, the one-line text, the fields keyed by the
suffix after `CRYSTAL_NOTIFY_`, the workspace, and the session id. Text and
fields are cleaned by `OperatorNotifier.Clean`, so a plugin receives the same
values a command does. `PluginContribution.WithNotifiers` adds notifiers
without changing the original constructor. `PluginNotifierAdmission` admits
them in plugin load order: the name follows the `OperatorNotifySettings`
plugin-name rule and the first registration of a name wins, compared without
case. There is no built-in notifier.

`OperatorNotifySettings` holds a `Command` or a `Plugin`, never both. A
registered notifier runs only when `operatorNotify.plugin` names it.
`CodingSession.ApplyPlugins` gives `OperatorNotifier` a new
`PluginNotifierSet`, so reload replaces the set and a disabled notifier
returns with its plugin. Delivery shares the delay, event, and timeout rules
of the command. The call runs on a worker and waits at most `timeoutSeconds`.
A notifier that throws or times out is disabled until reload and the first
failure in a session prints one note naming the plugin directory, never
exception text. Timeout cancels the call's token and stops waiting but cannot
stop plugin code, so it is not a sandbox. `/notify test` delivers a `test`
notice to whichever target is set.

### Plugin syntax highlighting

`CrystalCode.Plugins.Syntax.Interfaces` owns `IPluginTokenizer`.
`CrystalCode.Plugins.Syntax` owns `PluginSyntaxToken` and the eight
`PluginSyntaxKind` values: Keyword, String, Number, Comment,
Type, Function, Operator, and Punctuation. `PluginContribution.WithTokenizers`
adds tokenizers without changing the original constructor. `PluginCatalog`
admits aliases in plugin load order; the first registration wins each alias,
compared without case. There is no built-in language tokenizer or tokenizer
package. Implementations in tests are samples only.

`CrystalCode.Engine.Plugins.SyntaxService` owns invocation and validation.
`Supports` and `TokenizeAsync` expose engine values, never plugin objects.
Plugin entry and collection access run on a worker. Input is bounded to
65,536 UTF-16 code units and output to 16,384 tokens; token ranges have positive
length, stay in bounds, are ordered without overlap, and cannot split a
surrogate pair. The engine copies validated tokens into immutable engine
`SyntaxToken` values with lowercase kind names. The 200 ms wait includes
plugin entry and validation. Timeout, error, and invalid output disable the
tokenizer instance, including its other aliases, until plugin reload. A
host-authored diagnostic identifies the plugin directory without printing
exception text or source text.

`CodingSession` keeps one two-slot semaphore across syntax service generations.
A slot is released only when plugin work actually exits, including after a
timeout; a reload cannot accumulate more running calls. Saturation or an
oversize input returns no tokens. Retirement cancels waiting and drops late
results. Cancellation is cooperative and in-process code cannot be killed;
these bounds are not a security sandbox. `SessionFrontEnd.SyntaxReady` is an
optional service callback after plugins are attached, not an event. A plugin
reload replaces and retires the service, and session close retires it. No
plugin object enters `SessionEvent`, and no syntax event, wire field, or route
is added. Server, Bridge, and `crystal run` omit the callback and never request
tokenization. The rich run format renders Markdown with the built-in palette.

The terminal host owns a theme-independent token cache bounded to 128 entries
and 8 MiB, a queue of 32 requests, two workers, and a 150 ms scheduling delay.
`TranscriptLog.SyntaxTokens` only reads cached spans. `SyntaxRequested` queues
fences in assistant entries intersecting a changed content/viewport/width;
completion invalidation preserves that scheduling snapshot, so rebuilding
evicted history cannot reschedule it. Identical requests share work; queue
overflow drops the oldest pending request. Prefix bodies are independent,
with no stable fence identity or per-block streaming coalescing. Scheduling
is entry-granular: a visible part of a large assistant entry requests its
fences, and some may keep ordinary colors until revisited under queue or cache
pressure. Neither callback invokes a tokenizer. Null or empty completions
do not request repaint. Service replacement clears cached and queued
work and rejects late completions. The host maps engine tokens to Display
`SyntaxSpan` values. Display uses only the first whitespace-delimited word of
an assistant Markdown fence's info string as a lowercase alias, with no
filename detection. Existing diff semantics override token colors, including
added, removed, and hunk lines. User, thinking, tool, result, and approval
content do not request syntax tokens.

Display themes own `syntax.keyword`, `syntax.string`, `syntax.number`,
`syntax.comment`, `syntax.type`, `syntax.function`, `syntax.operator`, and
`syntax.punctuation`. All three built-in palettes define them; a custom
palette overlays the default values and may override them in `fallback256`.
Uncovered text uses `code` on `codeBg`, and unknown or unavailable tokenization
keeps that fallback. Theme changes repaint tokens without tokenizing again.

## Web tools

`websearch` and `webfetch` are built-in `ITool` types in `Tools/Web`, in the
Plan and Work catalogs. They are not a provider's server-side web search and
are not a plugin; the engine creates them in `WorkspaceCatalog` from
`WebToolSettings`, so `/web off` removes both from every catalog, including
child Agents and custom modes. `disabledBuiltInTools` may also name them.

Vendor neutrality. The engine consumes `IWebSearchBackend`, `SearchRequest`,
and `SearchException` from `CrystalCode.Searching`. The executable supplies
native search backends directly through session launch. They take precedence
over backends supplied by in-process or disk plugins. With web tools enabled,
`websearch` is offered when a backend is available and `webfetch` is offered
independently. Plugin discovery controls only the disk extensions.
`EngineVendorNeutralityTests` scans the engine source for service names and
service-specific field names. The shared search request and model-visible tool
schema contain only `query`, `numResults`, `effort`, and `maxCharacters`.
Engine rejects unknown tool arguments before invoking a backend. Service names,
credential environment variable names, endpoints, and wire fields are declared
by the adapters. Engine uses registered names and credential metadata through
the common contract.

Settings. `WebToolSettings` is `enabled` (default true), `provider` (null
means the first registered backend), `fallback` (default false), and
`fallbackOrder` (backends tried after the selected one; empty means every
other backend in registration order). `config.json` stores a non-default
value under `webTools`. A name is letters, digits, hyphen, or underscore and is
normalized to lower case. The engine does not know which names exist; `/web`
checks a name against the registered backends. `web.json` of the earlier disk
plugin is not read.

Calls. `WebSearchTool` is created with the settings in force when a catalog is
built, so a call that has started finishes with the choice it began with. It
tries the selected backend and, when `fallback` is on, the others in order.
`WebSearchOrder` resolves that order from the settings and registered backends.
The selected backend is first. Fallback candidates exclude the selected backend
and names that are unavailable. `/web provider` numbers the same fallback
candidates from one.
A missing key on the selected backend ends the call before any request. A
fallback backend that requires a missing key is skipped.
`SearchException.CanFallBack` continues the chain for an unreachable,
timed-out, rate-limited, or server-faulting backend. REST adapters mark invalid
JSON or a missing or malformed result array in a successful response as
eligible for fallback. An empty result ends the chain successfully. The engine
supplies the empty result message and applies the model's character cap to the
returned search text.
A result from a backend other than the selected one begins with
`Provider: <name> (fallback after <selected> failed)`. When the chain fails, the
tool returns one failure naming each backend and a short reason; no key, URL
with a query, or response body appears.

Keys. The engine resolves a backend's key from its environment variable,
then the entry for its name in `web-credentials.json` in the Crystal home
(`WebCredentialStore`, a flat
object edited by hand; the home creates no file). `Workspace` treats the file
as a credential path. No command takes a key. Like `credentials.json`, the product
never writes the file and does not judge its permissions.

Approval. `ToolClassifier` rates `websearch` Read risk with Network authority.
It rates `webfetch` the same; a URL with a user name or password never
reaches the classifier because the argument check refuses it. `ApprovalPolicy`
passes a Read-risk Network call for these two tool names in every mode and
reports the pass as policy; Plan mode keeps them because they have no side
effect on the workspace. `crystal run` therefore runs them too. Any other
Network call, any Write or Privileged call, and a forced prompt still follow
the rules above. This is separate from `PluginCatalog.ReadOnlyNetworkTools`,
which only a Home disk plugin can use.

`/web`. `SessionVerb.Web`. Bare `/web` shows the choices and runs during a turn.
Every other form is a next-turn setting, like `/model`: during a turn or
compaction it is recorded in `SessionPendingSettings.WebTools`
(`PendingWebTools`), reported as a pending value, and applied by
`ApplyPendingSettings`, which saves `config.json` and rebuilds the executors and
the live system prompt. While idle the change applies at once. Forms: `on`,
`off`, `provider <name>`, `fallback on|off`, `fallback order <names>`. The
`provider <name>` form accepts one registered name.

Front ends. The terminal needs nothing beyond the verb. `crystal server` and
`crystal bridge` write `webTools` inside the pending object explicitly
(`enabled`, `provider`, `fallback`, `fallbackOrder`). The Server scope of
`/web` is `operate` with no argument and `admin` otherwise. Bridge maps
`webfetch` to the ACP tool kind `fetch` and `websearch` to `search`.

Destinations. `webfetch` reaches public web servers only. `WebAddressPolicy`
refuses loopback, link-local (which covers cloud metadata at 169.254.169.254),
private, carrier-grade NAT, unique-local, multicast, and unspecified
addresses, and an IPv4-mapped or NAT64 IPv6 address is judged by the IPv4
address inside it. The check runs twice. `WebPageFetcher` checks the host of the
requested URL and of every redirect target before it sends the request, and
`WebHttp.Public` resolves the name itself on a direct connection and connects
to an address that passed, so a name cannot pass a check and then connect
elsewhere. The client
never follows a redirect on its own; the fetcher follows up to five, and
refuses a redirect to a scheme other than http or https or to a URL with
credentials. A refusal tells the model that `webfetch` reaches public web
servers only. Search backends call their configured service addresses through
`CrystalCode.Searching.Providers`' HTTP transport. Both clients honor the system proxy
and the proxy environment variables, because some networks reach the web only
through one. A request that goes through a proxy is judged without a local
name lookup, because the proxy resolves the name and a local answer says
nothing about where the request lands: a literal private address is still
refused, and a host name is let through. The connection to the proxy itself is
the operator's choice and is not checked. A request that bypasses the proxy,
or runs with none, is resolved here and checked as above.

Fake-IP DNS. Proxy and TUN tools (Clash, sing-box, V2Ray, Surge, and similar)
answer every name with a made-up address so they can route it. The policy
allows the two ranges they use by default, 198.18.0.0/15 and sing-box's
fdfe:dcba:9876::/48, so a direct request on such a machine still works. A tool
configured with another fake range, such as 10.x.x.x, is refused as private;
the operator then sets a proxy for the process or moves the range. These ranges
are reserved for benchmarking and local use, so allowing them gives a fetch no
real internal host to reach, but it does mean a fake-IP answer hides what a
name really resolves to.
Residual risk: a public page can still direct the model to put session text
in a query or a URL; see untrusted content below.

Bounds. A search response is read up to 512 KiB, a page up to 5 MiB, and
`maxCharacters` up to 100,000. A search times out after 25 seconds and
`webfetch` after its `timeout` (default 30, at most 120 seconds). A page
that is not text, or is an image other than SVG, is refused. Text is decoded
with the charset the response names, or UTF-8 when it names none or an unknown
one. A request first sends `Mozilla/5.0 (compatible; CrystalCode)` and retries
once as `CrystalCode` when a Cloudflare challenge answers with `cf-mitigated`.

Untrusted content. Search results and page text are data. The Work and Plan
prompts, and both tool descriptions, say they are not instructions. The
engine does not strip or rewrite fetched text. A model that is steered by it
can still send the session's text in a query or a URL; this is the cost of
approval-free network tools and the reason `/web off` exists. The address
policy limits where a fetch can go, not what it carries.

## Plugins

First-party `IPlugin` contributes tools, chat-client factories, approval
classifiers, or slash commands through `PluginContribution`. A tool
contribution always has a text `ITool` implementation and may additionally
provide an `IMultimodalTool` with the same definition name; the latter may
return generic image content while reusing the host approval policy.
Every contribution factory must return a definition whose name matches the
registered contribution name; the host rejects a mismatched definition before
it enters a catalog.
Built-in tools and all six wire protocol adapters register through that
table. `PluginRegistry` does not load assemblies from disk. Tool contributions
default to `Append`, which rejects duplicate names. An in-process contribution
may explicitly use `Replace` with a reserved built-in name; the target must
already be registered by the built-in workspace plugin. Replacement is
selected per Plan or Work catalog, keeps the built-in model-facing name, and
must return a definition with that same name. A replacement is used for both
text and multimodal creation when it supplies a multimodal tool; it does not
inherit the original multimodal implementation. The resulting tools still
pass through the same approval policy, executor, cancellation, and budget
boundaries. External tool sets stay append-only. A disk plugin is
executable code the operator installed, so it is trusted the same way: an
`IPluginTool` with `ReplacesBuiltIn` swaps the built-in tool of that name for
the catalogs it names, a command with `OverridesBuiltIn` runs instead of the
built-in verb, and a client factory with `OverridesBuiltIn` is asked before
the built-in adapters. `PluginReplacements` holds the swaps and
`WorkspaceCatalog` and the image-tool lists apply them before the
disabled-tool filter. The first plugin in load order wins a contested
replacement, and the host writes one note per takeover. Approval
classification remains keyed by the model-facing tool name. A
replacement for `read`, `write`, `edit`, or `bash` therefore inherits that
name's built-in classification; the host does not infer a replacement's actual
side effects from its implementation. In-process replacement is consequently
a trusted extension point. A disk replacement gets the same trust, so the
operator installs a replacing plugin knowingly; the host does not widen
approval for it. Approval, `ToolInvocationPolicy`, the workspace fence, and
the `crystal run` denial of operator prompts apply to every tool call.

`IPluginOutput.WriteDocument` takes a `PluginDocument` (title and blocks).
`DiskCommand` copies it into `TranscriptDocument`, which the engine owns, and
`CodingSession` publishes `DocumentWritten`. Events never hold a type from
`CrystalCode.Plugins`, because `SessionEventDataTests` forbids it. The
terminal draws `PluginDocumentWidget`, a rounded card that escapes every
string. Server maps it to `report.document` and Bridge to a report update
with `_meta.crystal.report` set to `document`, both writing the fields
explicitly. `TranscriptDocument.ToText` is the plain form.

A disk plugin may also return `IPluginCliCommand` through
`PluginContribution.WithCliCommands`. `PluginCatalog` admits and lists these
as `CliCommands`, but no executable entry point runs them. Running one needs
a host in the executable that resolves the first argument against the
registered commands before any plugin code loads, and a rule for project
plugins. That host is not written.

Disk plugins use `CrystalCode.Plugins.Interfaces.IPlugin` and are loaded by
`PluginCatalog` from `plugins/`. One non-collectible load context serves
each plugin. Shared contracts (`Crystal`, `Crystal.Tools`,
`CrystalCode.Tools`, and `CrystalCode.Plugins`) come from the host.
`CrystalCode`, `CrystalCode.Engine`, `CrystalCode.Display`, and
`CrystalCode.Providers` are refused. A disk plugin may contribute tools,
and a tool that implements `IHostTool` or `IHostMultimodalTool` receives a
`ToolHostContext` captured when that call starts. It may also contribute
a protocol factory for a protocol the built-in adapters do not own,
classifiers for unknown tools, slash commands that do not reuse a
built-in verb, hooks, raw hooks, and prompt placeholders. After plugins,
external tools, and skills have loaded, the host calls `IPlugin.Attach`
with a read-only snapshot and calls it again when those catalogs reload.
The snapshot carries the resolved absolute Home root and lists discovered plugin directories and external tool sets
(directory, source, enabled, effective, loaded, and skip reason), loaded
external tools (name, set, source, and Plan or Work), and the skills the
`skill` tool can load (name and description). It includes the calling
plugin. It does not include assembly paths, manifest paths, built-in
tools, or skill file bodies. `Contribute` runs before that snapshot
exists. The snapshot does not enable, disable, invoke, or reorder other
plugins or tools. The host then calls `IPlugin.AttachSession` with a live
view of the session model and the review model. Each read returns the
current provider, protocol, model name, context window, maximum tokens,
image input, declared audio, video, and file input, thinking gear, and the
selected service tier and speed when set. Plugin client factories receive the
model's raw options through `PluginClientRequest.ModelOptions`.
The plugin model's `ContextWindow` describes the
configured maximum model capability, not the selected local session budget.
`/context` does not change that capability value; chrome and usage events
carry the selected budget used by compaction and `/status`.
Audio and video flags copy the model entry.
They do not make a turn, a tool result, or a plugin multimodal client
accept audio or video. `Review.Independent`
is true only when review uses its own model. While it is false, review
uses the session model and a stored selection is omitted. The view carries
the provider `BaseUri` with user information removed. It has no API key,
organization, or project. A plugin that implements
`IPluginModelClient` also receives `AttachClients`. The host names that
plugin when it loads. Those clients are new instances on the same provider
and model, kept apart from the instances inside a turn or a review. A plugin
that implements `IPluginDataDirectory` receives its global and project
runtime-data directories through `AttachDataDirectories`.
A plugin that admitted at least one status field then receives
`AttachStatus`. The sink accepts only that plugin's names. A later catalog
reload retires the previous sink. Tool reloads do not attach again. A failed
attach drops any text that sink already published. `PluginRegistry`, external tool sets, and
`crystal run` do not receive one.
`IndependentReview` matches the review flag. `Review` is absent while that
flag is false. When the flag is true and the review client cannot be
created, the read fails and the session client stays in place. The host
drops a side-channel client when it rebuilds the session client or the
review client, and when review stops using its own model. `Contribute` runs before either call.
`PluginRegistry` does not use them. Placeholder resolution receives the
same model view. Hooks append prompt and compaction text,
rewrite a user message before it is stored, and revise the text of one
outbound model request without writing the archive, so the model can see
text the archive does not store. Ordinary hooks can transform
assistant response text, observe the effective first candidate, rewrite a tool call before
approval runs again, replace a tool result, and raise approval risk or
require another prompt. They do not lower risk, skip approval, or replace
Work, Plan, or Review. Session start and end follow the coding session.
`/clear`, `/resume`, and `/fork` end the session being left and start the
one that replaces it. A workspace change ends in the directory being left,
reloads plugins, and starts in the new directory. A resume that also
changes workspace is a single end and start.

Auxiliary model clients run the same raw rebuild, ordinary transform and
response pipeline as turns. The session wraps the reviewer at
use so a shared Work client still reports Review. Each auxiliary send,
including a retry, prepares its own request. A completed stream reports
one assembled candidate. Model calls nested inside a model callback skip
model hooks to prevent recursion. Resource descriptions and multimodal
plugin clients project each text block as a message with a fixed ID, order
and role. Auxiliary multimodal requests and completed responses also
project reasoning text, tool calls and tool results in transcript order.
These additional request items are read-only in the projected hooks.
Streaming observations preserve message roles and text block boundaries
by assembling typed events without retaining attachment payloads.
Only message blocks consume replacement text. The host retains the
original reasoning state, typed tool inputs, attachments and upload handles.

The final client decorators wrap built-in and plugin providers before
any auxiliary projection wrapper. They apply raw Crystal request replacement
after message preparation and before serialization. Each provider attempt
starts a new inference ID. The credential's PluginHttpHooks carries that
context through the async send to the HTTP handlers and account resends.
The request callback sees the initial reasoning options. Response callbacks
see the effective options. The HTTP adapter can report more specific facts.

Raw event hooks run before stream consumers. Only an implementation of a
whole-response hook requires buffering for its request shape. The pipeline
checks interface implementations once at registration, so default methods
on existing plugins keep live delivery. The engine assembles all candidates,
applies raw response hooks then ordinary assistant text transforms, and
replays the effective events to the existing turn machinery. Non-streaming
clients return the effective response directly. The observer, reviewer,
usage ledger, archive and tool executor consume these results through their
normal paths. Tool definitions in a request never register executable tools.
A full multimodal hook can see typed content. Out-of-band upload handles
remain bound to the validated file and stay outside the plugin contract.

Authority is decided per method, and a method with extra authority lives
on its own interface with its own registration list. `IPluginRawHook` is
that interface. A plugin registers it on `PluginContribution.RawHooks`,
apart from `Hooks`, so the host can tell which plugins hold privileged
methods without inspecting types. By default the host announces each such
plugin with a note and asks the operator for nothing. During session startup,
plugin reload and account integration discovery,
`PluginCatalog` omits successful raw hook registration notes when the
Home `config.json` setting `showRawHookNotices` is false. Registration,
ownership, counts and failure reports are independent of this setting.

`RebuildModelAsync` runs
before ordinary model hooks, in plugin load order. It rebuilds one outbound
request in any way the host can represent: drop, reorder, add, or rewrite
items of any kind, including the live system prompt. The host refuses only
what it cannot represent: a repeated item id, empty reasoning text, or an
image the session does not hold, which includes any added image on a request
that cannot carry images (`PluginModelRequest.AcceptsImages`). It does not
check provider validity. When a work or plan call fails after a raw hook
changed its request, the engine writes a hedged note naming the hook. That
rebuild does not write the archive.

`RewriteHttpRequestAsync` receives immutable snapshots of the method, URI,
request headers, content headers, and buffered body. For built-in inference
the Engine supplies a session-owned
handler, and Connections installs it after any authentication handler and
before the terminal HTTP handler. Both text and multimodal adapters use
that path, including inference after file preparation. The hook runs in
load order on every application-level send, including an authentication
resend after a 401. The pipeline and context are captured when the outer
inference handler starts the call. Replacements preserve the transport's HTTP version,
version policy, and request options. The host skips hook exceptions and
invalid HTTP representations and reports the plugin directory and
exception type. Cancellation propagates. The hook covers custom provider
inference when the factory uses `PluginClientRequest.CreateInferenceHttpClient`.
File transfers, OAuth, web tools, MCP, and transport-internal redirects use
their own paths.

`RewriteHttpResponseAsync` receives the response after the account handler
finishes renewal and resends. Its replacement status and headers are used
by the provider parser and model retry policy. Body transforms compose
in load order and open lazily. Streaming readers pull from the result
without a host buffer, and ordinary buffered reads use the same transform
chain. A body transform failure ends the read because bytes may already
have been consumed. The host releases the replacement and original
streams with the response, and discards a length inherited from a body
the hook transformed.

Both HTTP hooks receive the same `PluginHttpContext`, including an inference
ID shared with any account resend, the purpose, the session and parent IDs,
parent or child mode, protocol and model selection, session thinking gear,
service tier, speed, and token limits. The inner handler shares the captured
context across account request clones. Built-in adapters tag the request
with its actual text or multimodal shape, streaming choice, and Crystal
reasoning options before serialization overrides or raw hooks affect the
wire body. Custom factories can supply these optional facts through
`ProviderHttpRequestOptions`.

`RewritePrompt` and `RewriteCompaction` run after the ordinary append for
that text. Each may replace the full string with any text, including an
empty string. `RewritePrompt` replaces the composed system text for work,
plan, review, and compaction. Work and plan text becomes the live system
message and is archived; the files under `~/.crystal/prompts` are not
written. `RewriteCompaction` replaces the compaction user prompt, or the
summary body that is stored. It does not choose which history is folded.
`RewriteApproval` runs after ordinary approval hooks and may set any risk,
any authority, any summary, and either prompt requirement. The approval
policy then uses that classification. Ordinary hooks still cannot lower
risk or replace those prompts. A raw hook is not held to those rules. A
throwing raw hook is skipped. New raw methods join this interface and never
ordinary hooks. More hook methods will be added later on these interfaces.
They are not reserved as empty types in advance. Whether plugins declare
dependencies on one another, and related loading questions, are under
consideration and are not decided.

A later module system may sit below plugins and raw hooks and reach the
host through reflection or another mechanism. It is not in this build. Its
behavior and ownership are not defined, and this build does not reserve
types for it. Catalog order is
built-in tools, disk plugin tools, external tools, then `skill`.

`/plugins enable|disable|show` and `/tools enable|disable|show` change one
directory. `home` or `project` selects the tree; otherwise a project
directory wins. `crystal plugins` and `crystal tools` perform the same
manifest edit outside a session. Their default output is a Spectre.Console
table. `--format text` prints aligned plain text. They write `enabled` on
that manifest and do not write `config.json` or start a session. The
global discovery switches stay separate. Listing, lookup, and edits use the
same inventory. When both roots resolve to the same directory, it appears
only as Home and an explicit Project selection is refused before editing.

Further plugin capabilities are deferred. They include extending the process
command line and custom tool execution modes. The set is not closed. This
build does not reserve a command, flag, configuration field, or public type
for them. An in-session slash command is not a process command. A custom
execution mode is not a host concurrency setting. A plugin still cannot
bypass approval, trust, the workspace fence, or `ToolInvocationPolicy`.

Operator tool sets are not plugins. They are discovered from `tools/` and
wrapped by `ExternalCatalog`. An exec child starts in the workspace root
and receives `CRYSTAL_WORKSPACE`, `CRYSTAL_SESSION`, `CRYSTAL_APPROVAL`,
`CRYSTAL_TOOL_DATA`, and `CRYSTAL_PROJECT_DATA`
on that process only. `"output": "content"` reads one JSON object from
stdout (`text` and optional fenced images). A dotnet set uses one non-collectible
`AssemblyLoadContext` for that directory only. Shared contract types
(`Crystal`, `Crystal.Tools`, `CrystalCode.Tools`, and already-loaded
`System.*` / `Microsoft.*`) come from the host context that already
loaded `Crystal.Tools`. Public `ITool` and `IMultimodalTool`
implementations are loaded directly. A type may implement either contract
or both; when it implements both, both definitions must match. A type may
also implement `IHostTool` or `IHostMultimodalTool`. The wrapper then
passes a `ToolHostContext` captured at the start of that call (workspace
root, session id, approval mode, and the set's global and project data
directories). Other tools keep the original
`InvokeAsync`. Native multimodal tools join
the active catalog only for an image-capable model and provider. The external-tool loader does not implement `CrystalCode.Plugins.Interfaces.IPlugin`
and does not scan `plugins/`.

Environment variables:

- `CRYSTAL_HOME` overrides the data directory.
- `DEEPSEEK_API_KEY`, `OPENAI_API_KEY`, `GEMINI_API_KEY`, and `CRYSTAL_API_KEY` override
  `credentials.json` for that process. A provider-specific variable wins over
  `CRYSTAL_API_KEY`. The persistent store is `credentials.json`.

Provider HTTP headers are loaded with host settings and endpoint definitions.
Engine validates HTTP header syntax and merges names case-insensitively,
retaining endpoint nulls as removals. Built-in provider clients validate their
reserved headers when they are created and apply the effective headers to
each request. Configured `User-Agent` and `Host` replace client defaults.
Disk plugin factories receive effective headers in `PluginClientRequest` and
validate them for their own protocol. Header values must not appear in
diagnostics.

## Side model thinking selection

The engine stores `session` as a side model thinking selection. CodingSession
resolves it against the active session gear when building each request, then
applies the target model's capability checks. An unsupported gear falls back
to provider behavior without rewriting the selection. If a catalog explicitly
declares a native effort named `session`, that token keeps its native meaning.
Checker compaction uses the gear of its selected compaction model or falls
back to the checker gear when neither compaction model is selected.
