# Engineering Standards

## General rules

- Prefer a small explicit surface over convenience APIs with hidden behavior.
- Keep BUSINESS.md, ARCHITECTURE.md, and this file synchronized with material
  behavior changes.
- Runtime and exception text is plain English and contains no emoji.
- Model-visible tool text uses explicit LF separators
  (`ToolOutputText.LineSeparator`, `ToolOutputText.AppendLine`), never
  `Environment.NewLine` or `StringBuilder.AppendLine`. Tool text reaches
  providers and session files, so it stays identical on every platform.
- Keep workspace content scans cancellable during traversal and line reads.
  A shortened `search` page keeps complete file entries and includes the
  continuation offset within the output budget.
- Crystal-authored diagnostics rules still apply to host logs: no credentials,
  no raw API keys, no secret file contents.
- Report HTTP raw hook failures by plugin directory, stage, and exception
  type. Keep exception messages and request and response data out of hook
  diagnostics. Preserve lazy response body reads and dispose the transport
  body and all applied wrappers when the response closes.
- Comments explain constraints and intent rather than syntax.
- Do not leave commented-out production code.
- Do not modify dependencies without explicit user authorization.
- Preserve model `options` as a JSON object in Engine. Provider adapters
  and plugin client factories interpret its keys and validate their values.
- YAML is read-only input in the Home `providers/` and `themes/` directories.
  Use the same validation as for JSON, and report YAML syntax failures with
  their position but without quoting source content.
- Keep the search contract in `CrystalCode.Searching` independent of Engine,
  the plugin SDK, and first-party adapters. Engine owns web search settings and
  dispatch. Search adapters own endpoint defaults, credential variable names,
  authentication headers, and wire fields. The executable composes the
  built-in order and supplies it through session launch. The `websearch` tool
  accepts only its shared arguments. Provider reports and execution share the
  Engine's fallback order. REST adapters validate the required result array
  before mapping its items.

## Breaking changes

- When a feature change may break existing behavior, prefer the direct
  breaking change over adding compatibility layers or retaining legacy
  behavior. This keeps technical debt low and the project maintainable as it
  evolves.
  Notify affected users of what changed, who is affected, and any upgrade
  steps. Notification is sufficient for the compatibility decision.
- Keep CrystalCode database filenames and schema identifiers, including table
  and column names, free of version markers such as `_v1` or `_v2`. Keep
  CrystalCode HTTP service routes, protocol headers, and fields free of API
  version markers such as `/v1` or `/v2`.

## Source organization

- File-scoped namespaces.
- Exactly one top-level type per file. File name equals type name.
- Folder path under the project root equals the namespace after the project
  name.
- Put top-level interfaces in an `Interfaces` folder within the feature
  that owns the contract.
- Using directives: System, then third-party, then Crystal, then
  CrystalCode, with a blank line between groups that are present.
- No top-level statements.
- Solution Explorer layout follows Visual Studio / Rider: `.sln` at the
  repository root, project folders beside it, tests as
  `{Project}.Tests` siblings (`CrystalCode.Tests`,
  `CrystalCode.Engine.Tests`, `CrystalCode.Display.Tests`,
  `CrystalCode.Providers.Tests`, `CrystalCode.Connections.Tests`,
  `CrystalCode.Authentication.Tests`, `CrystalCode.Searching.Providers.Tests`).
  No `src/` or root `tests/` tree.
- Engine code never calls `Console`, never draws, and never reads keys.
  Report through a `SessionEvent` or a `SessionFrontEnd` contract. New
  events are sealed immutable records, one per file under
  `CrystalCode.Engine/Events`, and carry engine values rather than display
  captions.
- Do not widen `InternalsVisibleTo` to give a front end engine internals.
  Make the member public when a second front end could need it, otherwise
  keep it out of the front end.
- Session persistence uses `CrystalCode.Storage` for SQLite and Engine for
  JSON. Storage must not reference Crystal or Engine. SQLite table and column
  names are PascalCase; represent persisted session data with typed columns
  and related tables, never serialized JSON blobs. Keep indexes aligned with
  list, latest-session, and statistics queries, and exercise schema behavior
  against an actual SQLite database. Close the database creation descriptor
  before SQLite can open the file in the same process to preserve its POSIX locks.
  Session conversion reads the SQLite source without schema preparation.
  Check the source identity before deciding how to write the destination.
  Use the session locks and an atomic no-overwrite commit by default, and
  report invalid attachment data before committing the session.
- Keep the remote file reference cache separate from session data. Cache
  handles are opaque and bounded. Credentials, signed URLs, and resumable
  upload URLs must not enter the cache. EF Core models its current schema,
  which can be rebuilt without a compatibility version or migrations. Verify
  lease ownership and conditional invalidation against an actual SQLite database.
- Prepare attachments from authorized, bounded content. Reuse verified
  stored media and snapshot mutable sources. Use the same bytes for
  validation, digesting, upload, and replay. Check the client-declared
  limit before snapshotting a large description input. Validate plain text
  to EOF without allocating the full file. Finish preparation before
  sending, and recheck known remote expiration just before the send. Prune
  expired cache rows when the cache opens, and remove stale snapshot files
  left by a crashed process. Report a confirmed missing or expired remote attachment by its
  request slot and invalidate the observed cache entry even after streaming
  has begun. Replay once only before any response event is exposed. Treat
  caller cancellation as cancellation when preparation also fails. Keep
  preparation failures separate from ordinary provider errors.
- Only send Gemini Files API traffic to the official service. Keep API keys
  and chat header overrides off the resumable upload URL. Disable redirects
  for this transport and report upload errors without remote response bodies.
  Give starting, sending, and processing each their own deadline, and size the
  byte transfer by file length. Retry transient metadata reads, including the
  missing-file confirmation, within the deadline of their phase. Treat 403
  `PERMISSION_DENIED` like 404 only after the metadata lookup confirms the
  file is gone. Track request-only remote files as soon as their names
  are known and delete them on success, failure, or cancellation, including
  preparation failures before inference. Cleanup must preserve the real result. Use
  HTTP status and allowlisted structured error codes for upload failure text.
  Check the encoded Gemini request budget before choosing inline delivery
  for session or description media. Validate large media limits before staging.
- Restrict Anthropic and OpenAI Files API uploads to their official API-key
  endpoints. Disable redirects, bound response metadata, and give each
  request-owned file an expiry. Preserve the inference request's OpenAI
  project and organization scope and omit other chat header overrides.
- Events carry plain data that a front end may serialize. Do not put
  settings, provider definitions, live catalogs, or plugin objects on an
  event; `SessionEventDataTests` enforces this.
- Front ends prepare sessions through `CrystalCode.Engine.Launch` and do not
  copy override, trust, or resume logic.
- Structured setting requests call Engine setting operations; they do not submit
  or parse slash commands. Slash handlers share the setting operations. A model
  picker represents a configured selection independently of any enable switch.
- Structured requests and direct or queued text input follow the same busy rules
  for built-in settings.
  A next-turn setting is validated when submitted and changes active state
  and disk only when the Engine applies the pending value.
- Built-in session prompts use date-granularity clock text. The live
  system message is reused across ordinary turns and composed again on
  prompt input changes.
- Bind detailed prompt fields from the original context values. Use the same
  per-template binding for the resolved body and its attachments. Preserve
  combined placeholder output for existing templates. Primary review fields
  follow the same verdict disclosure rule as the combined review block.
- Bridge slash input uses the shared engine command path. Refuse commands
  whose output or picker the client cannot display before model execution,
  and keep available-command descriptions consistent with client capabilities.
  Without notices, prompt-origin command notes remain visible as agent text;
  background notes and retries still require notices. The client displays its
  submitted slash command; live updates do not duplicate expanded quick text,
  while replay preserves the actual expanded user message.
- Bridge uses ACP capability markers to choose the child session route and
  checklist format. Credential status reports provider labels and readiness.
- Bridge queue retract finishes the original prompt by submission origin.
  A returned image marker regains one-time attachment authorization.
  Server queue retract uses the same request-id ledger as input.

## C# conventions

- PascalCase for types and public members, camelCase for locals and
  parameters, `_camelCase` for private fields.
- Prefix interfaces with `I`.
- Use C# keywords (`string`, `int`) instead of CLR type names.
- Braces on every control-flow block.
- Every `switch` has an explicit fallback.
- Immutable records for value data. Classes for stateful behavior.
- Collection expressions when they improve clarity.
- `nameof` for parameter and code-element references.
- Avoid magic numbers, double negatives, nested loops, and clever compression.
- Nullable reference types stay enabled.
- Declare variables near first use, one variable per declaration.
- Group long constructor parameter lists by responsibility. Use named arguments
  in mapping code, especially for adjacent values of the same type.

## Async

- External or I/O operations are asynchronous.
- Async methods end in `Async`.
- `CancellationToken` is the last parameter and is propagated.
- Streams return `IAsyncEnumerable<T>`.
- Never call `Result`, `Wait`, or `GetAwaiter().GetResult()`.
- Library-style code in Providers uses `ConfigureAwait(false)`.
- Application code in the executable host and in CrystalCode.Engine does not
  need `ConfigureAwait`. A front end awaits engine calls and never blocks on
  them.
- Do not create unobserved background work.

## Safety

- Outside Full mode, write, edit, read, multi_read, list, tree, glob, grep, and search of paths outside the
  workspace require approval unless session directory access covers the action.
  Classify each path in a batch read before I/O and apply the strictest result.
  Session `read` permits file reads; `write` includes reads and retains normal
  action approval. Explicit read-only writes are rejected before grants, raw
  approval advice, or review and checked again by the built-in write/edit path
  resolver. Rules are saved with the session, not `config.json` or
  `permissions.json`. Resume restores those saved rules and does not reapply
  defaults. A new session, clear, fork, and a successful workspace change seed
  `~/.crystal/access.json` for that canonical workspace root unless
  `--allow-read` or `--allow-write` was passed; those flags replace the defaults
  for that process and are not written back. A refused or no-op workspace
  change keeps the current rules.
  Canonical directory boundaries and most-specific matching include the implicit
  writable workspace. Persist the lexical absolute entry path when it differs
  from the canonical target, for revocation after symlink deletion or retargeting;
  never use that alias for authorization or re-resolve it on resume. Validate saved
  access before returning a resumable document or allocating a session. Invalid
  access must produce a visible error, not crash interactive startup or replace
  the current session. Search descriptions and path schemas must agree that roots
  may be workspace-relative or absolute and only the requested root is searched.
  Unlisted outside paths retain approval: in Review or Audit
  the reviewing model judges them; otherwise the operator is asked. Edit, Review,
  and Audit do not auto-pass unlisted outside writes or edits. Full auto-passes
  all calls regardless of risk, authority, or forced-prompt flags and bypasses
  session read-only rules and execution path fences. Credential paths remain
  prohibited. Tool catalogs, validation, OS permissions, cancellation, and budgets
  still apply. These rules do not
  sandbox shell, background shell, plugins, or external processes.
  External dotnet tools may supply a
  side-effect-free pre-classifier when their actual write paths are embedded
  in arguments; it must fail closed, it can only raise risk or authority for
  the call, and it never replaces the Write + Workspace floor, the declared
  path checks, or the source trust policy. Its asynchronous entry receives
  cancellation and a separate two-second budget. Timeout/cancellation disables
  the classifier until reload; late tasks stay observed. Invalid fields,
  exceptions, and timeouts fail the proposal closed on both classification
  axes. Final summaries are host-authored. Reusable grants only apply to
  Workspace Read/Write without a forced prompt; forced prompts also prevent
  reviewer Allow from executing without the operator. Path checks follow
  symbolic links to their final target. A link that leaves the workspace is outside
  the workspace.
- `multi_edit` with `continue_on_error` still classifies the full requested
  path set. Access denials and invalid batches reject the whole call.
- When Skills is enabled, any path
  inside a Skills search directory (`skill` / `skills` trees)
  auto-passes as a workspace read. Credential paths stay Forbidden,
  including workspace-relative `.ssh`, `.gnupg`, and
  `.crystal/credentials.json`. Classification and execution both reject
  them, and workspace-wide search skips those files.
- Shell classification treats `sudo`, destructive filesystem commands,
  pipe-to-shell downloads, force-push, and credential-path writes as
  Forbidden or Privileged. Outside Full mode, Forbidden never fully auto-passes. Review
  and Audit may deny those calls or escalate them to the
  operator.
- `crystal run` has no operator. Review and Audit still ask the reviewing
  model. Any call that would ask the operator is denied with the existing
  rejection text. The `question` tool is dismissed. Credential paths stay
  Forbidden. Flags on that command are not written to `config.json`. Do not
  put secrets on the command line.
- Credential files are written with owner-only access where the OS allows it.
- New provider catalog files are created with owner-only access because
  provider definitions may contain credential references or inline keys.
- Do not log request bodies that may contain secrets.
- Do not put attachment bytes, data URIs, or remote image URIs in composer
  text, transcript rendering, logs, diagnostics, or exception messages. Use
  stable numbered markers such as `[Image #N]` and `[Audio #N]`.
- Keep attachment references separate from editable text. Preserve their
  order and positions when submitting, recalling, or replaying a message.
  A typed attachment label is ordinary text. Render attachment labels from
  references and decode legacy marker syntax only where older data requires it.
- Prompt history persists text-only entries under `~/.crystal` with owner-only
  permissions where supported. Do not persist attachment markers without their
  session attachment identity.
- Validate local attachment content by signature, enforce the host size limit, and
  preserve exact bytes and MIME type. Do not decode, transform, fetch, or
  execute media implicitly.
- Validate size and MIME type again before copying session attachments to the
  owner-only media store. Persist and verify a content hash; write the media
  file before its session reference. Missing or damaged media must not make
  the remaining session unreadable.
- Keep text and image-capable turn budgets on the same configured limits.
  Parent and child calls reserve one shared budget atomically; retries do not
  acquire another logical model-call reservation. Only adjacent child task
  groups overlap. Preserve ordinary-tool barriers and result order. Child
  execution must use approved executors, with a filtered catalog beneath hooks.
  Child ledger updates and parent snapshots must be serialized, and restore
  must never sum saved child usage into an already-inclusive parent total.
  Context estimates must not be persisted as provider token usage.
  Use the same reasoning sum for live and saved usage. Preserve reported
  counts across requests that omit reasoning details and keep reasoning
  unknown when every count is absent.
  Track reported reasoning for `/stats` independently of cumulative usage
  completeness. Forks start a new reasoning total for statistics.
  A null limit is unlimited; omitted budget fields retain the finite defaults.
- Built-in bash uses the same rule for `bashTimeoutSeconds`: omit it to keep
  600 seconds; `null` or `"unlimited"` removes the per-command timer.
- Background Bash uses the independent `backgroundBashTimeoutSeconds` timer:
  omit it to keep 10800 seconds (3 hours); `null` or `"unlimited"` removes that timer.
- Background Bash tasks are session-local and must remain observable through
  their status or bounded logs. They are not persisted, and session shutdown
  stops their process trees. A model must not create an unobserved background
  task.
- Extension runtime data lives under `data/{plugins,tools}/<directory>/` in
  the home and project `.crystal` trees. The host creates it when the
  extension first receives it and it is separate from the install tree. It is
  not a secret store: do not persist credentials there, and the project
  directory is workspace content.

## Dependencies

Authorized packages today:

- Spectre.Console in CrystalCode.Display (session rasterization) and
  CrystalCode (host cards that still build Spectre widgets). Never in
  CrystalCode.Engine.
- Spectre.Console.Cli in CrystalCode.
- Terminal.Gui in CrystalCode.Display only, with a floating version
  (`*`). It is parked for supply-chain review. Production and test code
  must not import `Terminal.Gui` types. Do not add a dummy `using` to
  silence unused-package warnings; document a restore suppression if
  NU1510 is raised.
- Newtonsoft.Json, Newtonsoft.Json.Bson, and System.Text.Json in
  CrystalCode.Engine and CrystalCode.Providers, where the Crystal sibling
  already requires them for project-reference consistency.
- ModelContextProtocol.Core in CrystalCode.Engine only, pinned to 2.4.1, as
  the MCP client. Its transitive Microsoft.Extensions.AI.Abstractions and
  Microsoft.Extensions.Logging.Abstractions packages come with it. The
  Engine code that uses it stays in `CrystalCode.Engine/Mcp`; no front end or
  contract assembly references it.
- xUnit and Microsoft.NET.Test.Sdk in CrystalCode.Tests,
  CrystalCode.Engine.Tests, CrystalCode.Display.Tests, and
  CrystalCode.Providers.Tests, CrystalCode.Server.Tests, and
  CrystalCode.Bridge.Tests, at the same versions in every test project.
- The `Microsoft.AspNetCore.App` shared framework (`FrameworkReference`) in
  CrystalCode.Server only, and Microsoft-published ASP.NET Core packages that
  server needs. The operator approved Microsoft packages for this project.
  Never in CrystalCode.Engine or CrystalCode.Display.
- No package in CrystalCode.Bridge. JSON-RPC and the ACP wire use
  `System.Text.Json` from the shared framework; no ACP SDK or JSON-RPC
  library is referenced.

Do not add another package without asking.

## Verification

Build CrystalCode with the .NET 11 SDK. Its projects target `net11.0`.

```bash
dotnet build CrystalCode.sln
dotnet test CrystalCode.sln
```

Tests run on Windows, macOS, and Linux (the release workflow runs the
suite on each), so they stay portable. Do not hardcode a single-platform
path such as `/tmp` or a Windows drive root in a test that touches the
real filesystem; derive it from `Path.GetTempPath()`, `Path.Combine`, or an
existing temporary-directory helper. A test that only compares path strings
and never reads or writes the disk is not constrained.

On the Intel macOS runner, both CI workflows run one test project at a time
and allow up to two xUnit test collections per project to run concurrently.
This limits contention that can cause ACP and loopback HTTP requests to hit
their fixture deadlines. To use the same Release settings locally, run:

```bash
dotnet test CrystalCode.sln --configuration Release --no-restore -maxcpucount:1 -- xUnit.MaxParallelThreads=2
```

CLI completion tests exercise shared candidate lookup, Bash cursor and
replacement handling, and the word input used by zsh. Verify shell adapter
changes with Tab in the shell itself, including space-containing paths,
`--option=value`, and completion with text after the cursor.

Do not claim coverage a test project does not actually exercise. Session,
approval, compaction, storage, tool, launch, and session runner behavior is
tested in CrystalCode.Engine.Tests, including a headless session driven by a scripted
model through `ISessionObserver`, exact-request retry after model-stream failure,
and refusal when there is no eligible failed request. Terminal projection, renderer, and prompt
surfaces are tested in CrystalCode.Tests. `crystal run` is tested there
with a scripted model for a completed reply, a review allow that executes
a tool, an operator prompt that is denied with a non-zero exit, and a
failed request. The headless suites exercise plain output and JSON Lines
rounds, approvals, child invocation identity, saved-session failures, and
early exits and signals in the executable. Rich output tests cover Markdown
across streamed deltas, literal tool output, the card toggle, narrow widths, and ANSI
color selection. The multimodal turn tests
verify round events around image tool calls. `crystal server` is tested in CrystalCode.Server.Tests
against a real Kestrel listener on a loopback port chosen by the OS and a
scripted model: turns, events, reconnect, targeted replies, every interaction
kind, recall, quick prompts, images, export, resume, shutdown, scopes,
tickets, Host and Origin checks, the read-only queries, the parity guards,
and the secret-leak test. Web mode (`crystal web`) is tested there too:
`/config`, files with their headers, the SPA fallback on and off, files that
cannot shadow `/api` or `/config`, path traversal sent byte for byte over a
raw socket, hidden files, the page's own origin, and a missing web directory.
`crystal bridge` is tested in CrystalCode.Bridge.Tests over in-process pipes
with a scripted model: initialize, new, load with replay, resume without
replay, load into another `cwd`, list paging, prompts with every content
block and file image links, streaming, cancel during streaming, a follow-up,
and a pending permission, `$/cancel_request`, close, `/clear` keeping the ACP
id, `/cd`, `/quit`, permission answers, diffs, plans, config options and
modes with next-turn settings and refusal while busy, available commands, usage, session info,
reports, prompt-origin notes without notices, capability-based command
refusals and completions, quick slash sends with queueing and expanded replay,
the question, trust, and resume forms with and without form support,
editor MCP servers without leaking their values, additional roots,
error codes, launch and trust refusals, stdin closing, protocol-only stdout,
compaction with and without `session.compaction`, fork, children and child
approvals with and without the subagents opt-in, the `_crystal/*` methods,
no `_crystal/*` notification without the opt-in,
the parity guards, the secret-leak test, and the dependency guard.
`ToolFileChanges`, session MCP servers, additional roots,
`TryAttachImageFile`, the option catalog, `HelpText` and `StatsText`, the
compaction events, and the fork launch are tested in
CrystalCode.Engine.Tests.
Token resolution, `crystal server --help`, `crystal bridge --help`, and
Bridge console rebinding are tested in CrystalCode.Tests. Frame,
composer, and paint behavior is tested in CrystalCode.Display.Tests.
Model adapters are tested in CrystalCode.Providers.Tests. Search adapter tests
mirror the provider and protocol folders in CrystalCode.Searching.Providers.Tests.
The built-in model factories and
the starter catalog are tested in CrystalCode.Connections.Tests, and the
ChatGPT integration (sign-in against a fake authorization server, token
renewal, the 401 retry, cross-process refresh, and token-leak checks) in
CrystalCode.Authentication.Tests. Test projects register the contribution they
need through a module initializer, as the executable does in `Main`.
`EngineAssemblyTests` and `DisplayAssemblyTests`
guard the dependency direction and must not be weakened to make a change pass.
