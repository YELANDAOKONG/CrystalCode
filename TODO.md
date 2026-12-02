# Deferred work

> We plan to refactor the entire terminal user interface (TUI) to support more advanced features.
>
> The current TUI no longer seems to meet our needs. For now, the CrystalCode web front end appears to offer the best experience. We plan to add advanced features such as mouse support as part of the TUI refactor.

> **CrystalCode stays a general tool. It is not bound to one vendor or one protocol. We are still weighing that against the protocols already common in the ecosystem.

This file only assigns a bucket. [BUSINESS.md](BUSINESS.md) owns what each item
means and what must not happen. An entry here is not permission to implement
it, and it does not reserve a public type, command, configuration field, or
project.

Nothing is scheduled. A bucket records priority only. Moving an item still
does not authorize implementation until `BUSINESS.md` defines its behavior
and ownership.

Pending evaluation is not a priority. Whether to do those items is not
decided. Do not fold one into a deferred, high-priority, or
medium-priority item.

Issues are separate from the buckets. An issue is a defect in current behavior
that is tracked here until it is fixed. It is not a scope change and has no
priority. A fix is not decided by being listed. Remove the entry in the change
that fixes it.

Plugin-provided syntax highlighting is available for assistant Markdown
fences through plugin-owned language aliases and bounded tokenizer calls.
The product ships no language tokenizer; test samples exercise the contract.
Terminal scheduling follows changed visible assistant entries with bounded
pending work; cache completion repaints never schedule misses. There is no
stable fence identity or per-block streaming coalescing, so queue pressure
can leave fences in ordinary code colors until revisited.
See [BUSINESS.md](BUSINESS.md#plugin-syntax-highlighting) for the current
capability and [docs/plugins.md](docs/plugins.md#syntax-tokenizers) for its
contract. Server, Bridge, and `crystal run` retain original text without
tokenization.

## Issues

- In some cases with some providers, streamed thinking text segments appear
  concatenated without a separating space or newline. For example, adjacent
  Markdown bold segments can render as `**A****B**`, and words in the Thinking
  transcript run together. The terminal and Responses adapter currently append
  and forward text deltas as received, so the source is not established: capture
  a redacted raw provider stream and compare it with parsed events before
  deciding whether the provider, protocol adapter, or display path is at fault.
  Do not insert separators speculatively because the intended boundary may be
  paragraph, sentence, or word continuation.

- `ThemePickerTests.Render_ListsNamesMarksTheSelectionAndCurrentAndShowsASample`
  is skipped. On the GitHub Actions runners (Linux, macOS, and Windows) it
  fails at the assertion for `-let count = 1;`: the rendered theme picker has
  the theme names and the `Heading` sample row but not the diff rows. It
  passes locally in Debug and Release, with `CI=true`, with other `LANG`,
  `TERM`, and invariant-globalization settings, with the console height from
  1 to 40 rows, and with the built-in `default` and `light` palettes. The
  cause is not known. A debug `Console.WriteLine` of the rendered text was
  tried on CI and its output did not appear in the log, so standard output
  may be captured by the test host there; the next try should write the text
  into the assertion message instead. `ThemePicker.Render` reads
  `ScreenSize.Height` to size the theme list, which is the only console state
  it touches. Re-enable the test in the change that finds the cause. The
  picker itself has not been seen to misbehave in the terminal.

## Deferred

These are part of the product direction and are not in the current build.
The constraints are in `BUSINESS.md` under Deferred product work.

- An operating-system sandbox.
- Provider protocols other than DeepSeek and OpenAI-compatible Chat
  Completions, OpenAI Responses, Anthropic Messages, Gemini GenerateContent,
  and Ollama Chat.
- Audio and video input, and audio or video model output. A stored
  `audioInput` or `videoInput` declaration is not that path. The Gemini
  adapter already writes audio, video, and file parts, and the Responses and
  Anthropic adapters write file and document parts; the engine produces video
  only for `describe_video` and never sends audio, video, or files to the
  session model. Image model
  output is under High priority (Image generation).
- Provider features the adapters do not use yet: Gemini continuation tokens
  for output past the per-request cap, and the Files API; Anthropic
  `between_tools` thinking, `display: updates`, and the `fast-mode` beta
  header (an operator can send that header through `httpHeaders`); Anthropic
  `anthropic-version` stays at `2023-06-01`, which the API still accepts.
- Audio description. `audioModel` (the audio resource description model) can
  already be configured through `config.json`, `/describe`, launch flags, and
  session options, and is validated against `audioInput`. Its description
  templates support overrides, prompt attachments, and export. The description
  tool and model calls depend on the audio input item above. Video description
  (`describe_video`) is connected; see BUSINESS.md.
- Video description beyond Gemini and 20 MiB. Larger clips need the Gemini Files
  API or frame sampling, and other adapters need their own video encoders.
- Document description. `documentModel` can be configured through
  `config.json`, `/describe`, launch flags, and session options. It is
  validated against `fileInput`. Its description templates support overrides,
  prompt attachments, and export. Document input and the description tool
  remain deferred.
- Editing provider definitions in the TUI.
- Workspace-level configuration at `<workspace>/.crystal/config.json`. Field
  scope, precedence, write policy, and trust semantics are not defined. A
  repository-controlled file must not weaken approval or trust.
- A module system below plugins and raw hooks, once its behavior and
  ownership are defined.
- More plugin capabilities beyond the current contribution surface.
  An example is custom tool execution modes. The set is not closed.
  Running plugin process commands (`crystal <name>`) is deferred: the
  contract and registration exist, but the executable has no runner, and it
  must not load plugins for arbitrary first arguments or run project plugins
  for an untrusted workspace. Do not
  reserve a flag, configuration field, or public type. A plugin process
  command, an in-session slash command, `crystal plugins`, and
  `crystal tools` are not this path. A custom
  execution mode is not the deferred host setting for serial or concurrent
  ordinary tool batches. Pending hook methods and plugin dependencies stay
  undecided.
- A unified LSP plugin contract. CrystalCode does not provide built-in language
  service capabilities; external plugins must provide them. The contribution
  shape and host integration are not defined. Do not reserve a public type,
  command, configuration field, or package for it.
- Plugin full-screen pages, like the `/stats` page. `IPluginOutput` would
  gain a `ShowPage(PluginDocument)` beside `WriteDocument`, using the same
  document model, with the terminal's existing full-page overlay (scroll,
  Escape or `q` to close). Open points: the overlay path is named
  `ShowStatsPage` and must be renamed; a replayed page must not reopen, as
  with `StatsReported`; Server and Bridge need an event or a flag on
  `DocumentWritten` to tell a page from a transcript card; and a page needs a
  rule for what happens when the turn ends or another command opens a page.
- Plugin interactive overlays, where the plugin handles keys and redraws, such
  as a picker. This needs an engine-neutral input and layout contract so a
  plugin never touches the renderer, and an answer for Server and Bridge,
  which have no keyboard. It conflicts the most with the engine boundary, so
  it is undecided, not planned.
- A native .NET desktop front end, not a web page. It would reference
  `CrystalCode.Engine` like the terminal, `crystal server`, and `crystal
  bridge` do, and supply its own surface. The UI toolkit, which platforms it
  targets, how it is launched and packaged, and whether it ships from this
  repository are not defined. If it uses Avalonia, the UI is written in C#
  markup with no XAML or AXAML files. A web front end is not this item; those
  drive `crystal server` and live outside this repository. Do not add a
  project, package, or public architectural boundary for it.
- Switchable thinking-chain compression. After a thinking pass, a model
  summarizes that thinking. It is not context compaction, microcompaction,
  `verboseThinking`, or `thinkingDisplay`.
- Configurable serial or concurrent execution of ordinary tool-call batches.
  Ordinary Work and Plan tools remain serial. Adjacent child `task` groups
  use their own bounded concurrency.
- Several concurrent tasks in one terminal process.
- Several active sessions in one `crystal server` process. Plugin and
  external tool load contexts are not collectible, so this needs that
  question answered first.
- Message queue priority. When the operator presses Enter during a running
  turn, the message joins the follow-up queue. Whether it should be sent at
  the next turn boundary or after the current tool batch (the next tool
  call), and whether that choice should be operator configuration, is not
  decided. Deferred until the queue semantics are settled; see the several
  queued follow-ups item under Pending evaluation.

## High priority

These are part of the product direction and are not in the current build.
The constraints are in `BUSINESS.md` under Deferred product work. Current
behavior stands until a specific change defines otherwise.

- Refactor the TUI.
- Let operators select a message in the TUI and copy it to the clipboard.
- Foldable TUI process transcript: let operators collapse or expand a model
  turn's thinking and tool activity while retaining a compact activity summary
  and keeping user messages and final assistant responses visible. This is
  display-only and must not change saved or model-bound conversation content.
  Grouping across interleaved thinking and tool calls, default state, keyboard
  selection, and mouse hit testing need definition. Preserve scroll anchoring,
  live updates, and terminal text selection.
- Compaction diagnostics and precomputation. Expose safe accounting details
  that distinguish provider usage from local estimates and explain the
  effective ceiling, without exposing prompts, transcript text, or secrets.
  Evaluate preparing summaries before compaction is required; define
  cancellation, freshness, and invalidation behavior before implementation.
  Do not reserve a public event, configuration field, or command in advance.
- Publishing a NuGet package. Package id, which assemblies ship, and whether
  a library is also published are not defined. Do not reserve a package id or
  add a project. This item is not permission to add or update a package
  reference. Current release artifacts and install scripts remain the install
  path.
- MCP gaps. MCP tools, resources, prompts, elicitation, and roots are in this
  build, and so are servers a front end passes in for one session. Not in it:
  sampling, OAuth for remote servers, audio results (they are named, not sent),
  and URL-mode elicitation. MCP tool image results are forwarded on image-capable
  turns through the existing media boundary. Do not bypass the plugin, approval,
  and media boundaries.
- Provider sign-in beyond the first integration. The ChatGPT account
  integration is in this build (see ARCHITECTURE.md, Provider authentication).
  Not in it: a Grok account integration (its login flow is not confirmed).
  The product ships no ChatGPT provider entry; an
  operator declares it and its models. Also not in it: ACP-native `authMethods`
  and `authenticate` for Bridge. Advertising them would reverse the decision in
  docs/bridge.md that Bridge sends no `authMethods` and never `-32000`, and ACP
  has no way to hand a client the sign-in link, so Bridge signs in with
  `/login` and a form instead. Do not reserve a wire field, ACP
  method, or plugin contract for them. See MCP gaps for remote MCP server OAuth.
- Request-shape switches for protocols other than `responses`. A model of a
  `responses` provider may carry a `responses` object (`systemAsInstructions`,
  `systemAsDeveloper`, `includeEncryptedReasoning`, `omitMaxOutputTokens`) so one
  codec fits endpoints that differ from the public API, such as an account
  endpoint. This does not mean other protocols have no request-shape settings:
  OpenAI-compatible providers already have provider-level switches such as
  `tokenLimit`, `requireAssistantContent`, and `replayReasoningContent`, and
  an endpoint or a model can send extra request fields through `body`. Those are targeted
  exceptions, not a general request-shape configuration model. No additional
  concrete endpoint requirement has been established yet. If one arises,
  determine whether it applies to the endpoint or only particular models before
  deciding its configuration scope. Do not reserve a field or a model object
  ahead of a real need.
- Image generation. Letting the session produce images, whether through a
  tool or as native model output. Which path comes first, which providers and
  protocols, how a model declares it, how a generated image is stored,
  replayed, resumed, forked, and exported, and how approval and cost are
  handled are not defined. Generated images must keep the existing image
  boundary: signature check, size limit, owner-only media store, and
  `[Image #N]` markers, with no bytes in logs or composer text. Do not reserve
  a configuration field, command, public type, event, wire field, or tool-set
  format. It does not authorize changes under `../Crystal`, and approval,
  trust, the workspace fence, and `ToolInvocationPolicy` stay as they are.
- A built-in web search tool. A host-executed tool that lets the model search
  the web and read the results. The search backend, whether a separate page
  fetch tool exists, how approval and network access are classified, result
  size bounds, and failure behavior are not defined. It is not a provider's
  server-side web search, not an MCP server, and not a plugin or tool set.
  Results are untrusted data, not instructions. Do not reserve a
  configuration field, command, public type, or backend name, and do not
  store a search key in source, logs, or on a command line. Approval, trust,
  the workspace fence, and `ToolInvocationPolicy` stay as they are.
- Feedback and speed for slow session commands. `/resume`, `/sessions`,
  `/stats`, and `/stats all` can take a noticeable moment before anything
  shows, and nothing on screen says the command was accepted. The wait grows
  with the number of saved sessions, and the all-workspaces forms scan the
  most. Workspace path resolution is now reused per scan, and statistics
  aggregate as documents are read. A large session store still requires
  parsing session files on the calling path before the first draw. What is
  wanted is an immediate sign that the command is running, such as a progress
  row caption like the existing `Loading Tools`, and then a shorter wait.
  Whether the second part is a cache, an index, reading only the fields a
  command needs, or doing the work off the calling thread is not decided.
  Server and Bridge need to be considered with the terminal, since they run
  the same commands. Do not reserve a configuration field, command, or
  public type.
- Pursue checkpoint write volume. Each completed check serializes and
  atomically replaces the full session JSON. Measure representative long
  sessions before changing that storage path. Preserve recovery of every
  completed check and its exact evidence.
- Native text-input questions: support a free-form question input directly,
  without making the operator select “Type your own answer” first. The question
  shape, multiline and empty-answer behavior, and how Terminal, Server, and
  Bridge carry the input are not defined. Preserve existing choice and
  custom-answer questions. Do not reserve public types or wire fields before
  defining the behavior and ownership.
- Refactor data storage using SQLite and EF Core.

## Medium priority

- Live Bash output in the terminal: stream foreground `bash` output as it
  arrives and provide an operator-facing way to inspect output from
  `bash_start` background tasks while they run. Preserve the existing bounded
  logs, foreground command/tool result semantics, terminal safety, and
  session-local task lifecycle. The interaction for viewing background output
  and how live foreground output coexists with transcript cards are not yet
  defined; inspect the TUI and event ownership before implementation.
- More detailed Status Line information for other front ends, with
  corresponding front-end support. The cache fields `session-cache-input`,
  `session-cache-hit-rate`, `session-cache-read`, `session-cache-write`,
  `session-cache-miss`, and `session-cache-miss-rate` are implemented for the terminal; whether other front
  ends add their own visual status lines remains open.

These are part of the product direction and are not in the current build.
The constraints are in `BUSINESS.md` under Deferred product work. Current
behavior stands until a specific change defines otherwise.

- Automatically fetching model-list information from a provider. `/model`
  still selects only models listed in the configured catalog.
- A full code review of the whole codebase. It examines existing code; it
  does not change product scope, reserve a public type, command, or
  configuration field, or authorize new behavior. Scope, depth, and how
  findings are tracked are not defined. Findings stay inside the boundaries
  in `BUSINESS.md` and `ARCHITECTURE.md`. It is not the Review or Audit
  approval mode, and it does not change those modes.
- Child Agent configuration. Current `/agents` settings, the `agents` object
  in `config.json`, process `--agents`, `--agents-concurrency`, and
  `--agents-model-calls`, `--agents-tool-calls`, `--agents-duration`, and custom
  `agent.json` manifests stand, as does `agents.limits` (per-run child
  model-call, tool-call, and duration bounds). Which other settings change,
  and at which scope, are not defined. Do not reserve a new configuration field or command. This
  is not a new Agent, not a mode, and not separate working copies or a direct
  operator conversation with a child.
- Custom-format tools beyond the one built-in case. A model that declares
  `textTools` is offered `apply_patch` as a free-form custom tool, so it
  writes the patch directly instead of wrapping it in JSON (see Data). That
  is the only tool and the only protocol, the Responses protocol, that does
  this. Other free-form tools, other protocols, tools that take more than one
  string, and operator or plugin tools that take free-form text are not
  defined. Do not reserve a command, public type, or tool-set format for
  them. This item does not authorize changes under `../Crystal`. Provider
  adapters still implement only Crystal chat contracts and do not own tools.
- Built-in tool optimization. Improving how the built-in tools behave and
  perform. Which tools and which improvements are not defined. It is not a
  new tool, not operator configuration of tool limits (that question is under
  Pending evaluation), and not a change to approval, trust, or the workspace
  fence. Do not reserve a configuration field, command, or public type.
- Bridge model choices in editors that flatten groups. Model names from
  different providers can look identical in an editor that ignores ACP
  select groups. Whether and how the label names the provider is not
  defined. It is a Bridge wire change only. Do not reserve a configuration
  field or public type.

- Scrollbar beyond the transcript. The main transcript view and the
  full-screen editor have one. The inline composer, approval and other card
  overlays, and the side question (`/btw`) panel do not, because a card owns
  its rounded frame and a bar would have to share that frame, which changes
  card layout. The child Agent preview and a redesign of the slash and quick
  prompt pickers are separate work. Do not reserve a configuration field or
  public type.
- Collapsible repeated tool calls. Consecutive repeated Tool cards in the
  transcript can fold, behind a setting whose default keeps the current
  expanded cards. What counts as a repeat is not defined. Do not reserve a
  configuration field.

## Low priority

These are part of the product direction and are not in the current build.
The constraints are in `BUSINESS.md` under Deferred product work. Current
behavior stands until a specific change defines otherwise.

- .NET CLI tool support. Shipping the executable as a `dotnet tool` so that
  `dotnet tool install` places it on `PATH` with an installed command name.
  Package id, target frameworks, and which assemblies ship are not defined.
  Do not reserve a package id, project, command, or package reference. The
  installed tool stays this executable, not a second assembly, and
  `crystal run` keeps its current entry semantics.
- Other packaging support beyond the self-contained archives and install
  scripts. Channels are not selected, and package names, ownership, signing,
  update behavior, and platform coverage are not defined. Do not reserve a
  package name, tap, formula, image, or repository.

  Known input to that work: the release archives have different layouts.
  `.github/workflows/release.yml` zips the `publish` directory itself on
  macOS and Linux (entries are `publish/CrystalCode`), while on Windows
  `Compress-Archive -Path .\publish\*` puts files at the archive root. The
  install scripts tolerate both because they search for the binary
  recursively. A package manager manifest that names a fixed path inside the
  archive would not. Whether to unify the layout is not decided.

## Pending evaluation

These are under consideration or not decided. They are not a priority and
are not part of parent/child Agents. Current behavior stands. Do not change
it speculatively, and do not reserve types or configuration for it.

- Model and provider favorites. Whether and how operators can mark models or
  providers as favorites, where those choices appear, and how they are stored
  are not defined.
- Whether Plan may include bash. Not decided. Built-in Plan has no edit,
  write, or bash.
- Whether built-in tool limits become operator configuration. Not decided.
  Result size caps, read, grep, glob, search, list, and tree limits,
  background task counts and log bounds, the image size limit, and the todo
  caps are host-owned constants. Timeouts and turn budgets are already
  configurable and are not part of this question. A later decision must
  define which limits may vary, at which scope, and how a larger limit
  interacts with context compaction.
- Per-model and call-purpose usage statistics. The existing `/stats` session
  totals and historical cache report aggregate across both. Further usage
  breakdowns are undecided. See [BUSINESS.md](BUSINESS.md#pending-evaluation).
- Deferred questions. Not decided. A way for the model to ask a low-stakes
  question without stopping, continue on a stated default, and have the
  operator answer later. It would be a separate path beside the built-in
  `question` tool, which stays blocking and is not replaced. Whether it
  exists, the tool, how and when an answer reaches the model, what happens to
  unanswered questions when a turn ends, whether Plan gets it, and how Server,
  Bridge, child Agents, and `crystal run` treat it are not defined. Do not
  reserve a tool name, command, public type, event, or wire field.
- Date and time status line fields (`date`, `time`, `datetime`). Not decided.
  The status line repaints on events and on the progress spinner, not on a
  timer, so a clock would stall while the session is idle. A later decision
  must define the repaint mechanism and its cost, whether the user can set
  the format string and the time zone (and where that setting lives), and how
  a theme gauge colors them. It is a display-only concern: the value would
  come from the system clock in the front end, not from `SessionChrome`.
  Nothing is added to `StatusLineSettings.AvailableFields` for it yet. Do not
  reserve a field name, configuration field, or gauge name.
- A `/debug` option. Not decided, including whether it exists and what it
  covers. Do not reserve a command, configuration field, or public type for it.
- Retaining complete raw provider error responses for diagnostics. Decide
  whether raw HTTP error bodies and raw stream error events should be retained,
  where and for how long they may exist, and how diagnostics can access them.
  They may contain credentials, personal data, or unbounded content, so define
  redaction, size limits, persistence, and exposure rules before implementation.
  The existing bounded, redacted failure details remain the operator-facing
  behavior; retaining raw text must not make it visible or persist it by
  default. Stream failures may provide only the original error event, not a
  complete response body. Do not reserve an event, wire field, or public type.
- More hook methods, added later on the existing hook interfaces. They are
  not reserved as empty types.
- Whether plugins declare dependencies on one another, and related loading
  questions. Not decided, and not part of the deferred list until a decision
  is made.
- A `crystal server-manager` API host and session manager that owns and
  supervises its own child `crystal` processes. The process model, session
  lifecycle, discovery and authentication, child-process isolation and
  shutdown, restart behavior, resource limits, persistence, and API contract
  are not defined. It must not be treated as permission to add a command,
  project, public type, wire field, or server behavior until those boundaries
  are decided.
  - Naming proposal: **Crystal Host**, with `crystal host` as the proposed
    command name. Prefer it over `server-manager`: this would be a runtime
    host for multiple sessions and their child processes, not a tool for
    administering existing servers. `host` does not require a background
    daemon deployment model.
- Several queued follow-ups as separate user messages. Not decided. The
  follow-up queue keeps each submission as its own item, and the Queued
  panel lists them separately. Sending the queue joins every waiting item
  with a blank line into one string and starts one turn with that string as
  one user message. That send happens when a turn ends, when a queued item
  interrupts after the current tool batch, or on an empty Enter while items
  are waiting. `MessageQueue.Drain` performs the join. A session already
  stores one user message per turn. Whether each queued item should instead
  be its own user message, and therefore its own turn, in queue order, is
  not decided. Also open: what an empty Enter sends when more than one item
  is waiting, how Ctrl+C taking the newest item back into the composer
  behaves if items are sent one at a time, how attached images and
  non-interrupting quick prompts travel with an item, and how the terminal,
  Server, Bridge, and `crystal run` present the queue. Current behavior
  stands. Do not reserve a command, configuration field, public type, event,
  or wire field.
- Whether Crystal's Decisions API (`IDecisionClient`) joins Review, and whether
  Review grows beyond approving or rejecting a call. Not decided.
- An embeddings feature built on Crystal's Embeddings API. Not decided.
