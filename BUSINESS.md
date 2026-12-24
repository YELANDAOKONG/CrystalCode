# Product Definition

## Mission

CrystalCode is a local coding agent for real repositories. A developer runs
it in a workspace, talks to a model, and lets the agent inspect and change
code under explicit modes (Plan, Work, and operator-defined custom modes) and
a risk-aware approval policy.

It is a product, not a library demo. Crystal supplies protocol types and tool
dispatch. This repository supplies the coding experience: prompts, tools,
approval, compaction, persistence, providers, and the terminal UI.

## Intended users

Developers who want a Claude Code / Codex-class coding loop on .NET, backed by
the Crystal library they already own.

## Current product

The current product is a terminal application with an HTTP server for other
front ends. `crystal` opens the terminal. `crystal server` serves the same
session capabilities over HTTP (see below). `crystal web` is `crystal server`
plus the operator's own web front end from `~/.crystal/web`. `crystal bridge` serves one
session to an Agent Client Protocol (ACP) editor over stdio. Those three are
the operator surfaces. `crystal space` opens that
terminal in the operator space at `~/.crystal/space`. `crystal` and
`crystal space` accept the same session overrides as `crystal run`, except
the task text, `--format`, `--show-thinking`, `--space`, and
`--workspace-trust`. Those overrides shape that process only and are not
written to `config.json` or `prompt.json`. A later preference command still
writes `--provider` and `--model` when they were passed. `crystal run` is a
headless entry for one task and has no operator. `crystal version` prints
the build identity in two plain-text sections and exits. The engine behind the terminal and `crystal run` is a
separate library with no terminal code. The product can:

- complete `crystal` commands and options in Bash and zsh. See the
  [shell setup instructions](README.md#shell-completion). Both shells
  complete command and option names, declared finite choices, filesystem paths, and local
  configured values such as providers and models, modes, prompt sets and
  attachments, themes, saved session IDs, and extension names. Completion reads
  local configuration and inventories through the hidden `__complete` entry point.
  Saved session IDs come from the selected storage backend or both backends when
  cross-backend search is enabled;
- stream a model turn with tool calls, and queue follow-ups while it runs.
  The terminal queue shows a one-line text summary with a separate attachment
  row in the composer's per-kind colors. Attachment-only messages use one row.
  Extra attachments collapse to `+N`. When height is constrained, each message
  uses one line with colored attachment counts, reserving room for those counts
  before truncating text. Retracting restores the original text and attachments;
- configure per-turn model-call, tool-call, and wall-clock budgets, including
  unlimited budgets;
- inspect running foreground Bash above the terminal composer. F4 controls
  Off, Compact (default), and Expanded, line count and refresh interval.
  F2 expands, cycles foreground calls and folds the preview. The panel disappears
  on completion. Result visibility and folding remain independent.
- press Ctrl+B to manage running and completed background Bash tasks.
  F10 or B toggles the task list independently of the main sidebar.
  Select with Up/Down even when the list is hidden. Scroll with PgUp/PgDn
  or the wheel. Home shows the command and earliest retained output. End
  jumps to the latest output. T and L are unlisted equivalents. Only Space
  toggles live following. When enabled, new output returns the view to the
  bottom. A moving bar shows task activity. The output
  card's scrollbar shows the position in the displayed log. C copies
  the retained log. S then Y confirms stopping the selected running task.
  Escape returns to the composer. Server and Bridge clients can query both
  foreground and background output tails.
- configure the built-in bash per-command timeout, including unlimited;
- start session-local background shell tasks in Work, inspect their status and
  bounded logs, and stop them with child-process cleanup;
- run foreground and background shell commands detached from the operator's
  terminal, with output captured by the tool and no interactive terminal input;
- retry a failed model round on rate limits, server errors, timeouts,
  network faults, and incomplete streams, waiting with backoff, a
  countdown on the progress row, and a transcript note;
- manually replay the exact last model request after its stream fails, without
  resending the user message or repeating earlier completed tool calls. The
  retry is available only in the live session and only while that request
  remains the latest failed turn;
- report failed model requests with both a human-readable summary and
  structured HTTP status, provider error code, and bounded provider message
  on every operator surface, including replayed session history;
- show `/model` as a catalog card grouped by provider with the current model marked;
- switch the configured provider and model from `/model` without restarting;
- declare per-model context budgets in `providers.json` with `contextWindows`,
  switch them through `/context`, remember each model's choice, and show the
  selected budget in the default or custom status bar. The selected budget
  drives local compaction and context accounting; it does not change provider
  pricing or enable provider-specific long-context features;
- declare thinking capabilities in `providers.json`, switch the active model's
  gear through `/thinking`, remember each model's choice, and restore it when
  `/model` returns to that model;
- declare per-model service tiers and speeds in `providers.json`, switch them
  through `/tier` and `/speed`, remember each model's choice, and show the
  selected values in the default or custom status bar;
- switch Plan (built-in reads and wait; no edit, multi_edit, write, apply_patch, or bash) and Work
  (edit, multi_edit, write, multi-file patches, shell, session-local background shell
  tasks, and wait); operator tool sets may add extra catalog entries to either;
  `wait` accepts a non-negative duration and a boolean millisecond flag, allows
  at most 600 seconds per call, and responds to cancellation. It does not confirm
  that a background task has completed;
- let a `multi_edit` call opt into continuing after individual file errors
  with `continue_on_error`. The option defaults to false. The model receives
  the failed paths, their error messages, and the completed edits;
- define custom modes as directories `modes/<name>/` under `~/.crystal` and
  `<workspace>/.crystal`, each with `mode.json` and `prompt.md`. A custom mode
  names the built-in tools it exposes, carries its own system prompt, and is
  listed after Plan and Work. `enabled` defaults to false; a workspace entry
  replaces the entire Home entry of the same name, including when it is
  disabled or invalid. Plan, Work, and `default` are reserved names. A mode
  does not change approval: every call still goes through the selected
  approval mode and the host classification floor, so listing `bash` in a
  mode does not make shell calls pass. Tab cycles from Work to Plan, then
  through enabled custom modes in name order and back to Work. Shift+Tab
  cycles backward. `/mode` lists modes, `/mode <name>`
  switches, and `--mode <name>` on `crystal`, `crystal space`, and `crystal run`
  starts in one for that process only. The current mode is saved with the
  session. A resumed or forked session whose custom mode is missing or
  disabled falls back to Work with a note. A custom mode is not a child Agent,
  prompt set, or prompt attachment, and it is not an approval mode;
- persistently disable named built-in tools independently for Plan and Work
  through `config.json` `disabledBuiltInTools` and `/tools builtin`. The legacy
  array form applies to both modes. `--disable-tool` remains a process-only
  overlay on `crystal`, `crystal space`, and `crystal run`; an unqualified name
  applies to both modes, while `plan:<name>` and `work:<name>` target one mode.
  `/tools builtin session` disables names for the current session only: they
  are saved in that session file, restored by resume, and not copied by fork
  or kept by `/clear`. Unknown names refuse to start or change. The active
  mode exposes its merged disabled list (Home, process, and session) through
  `{{disabled_tools}}`, and the name stays reserved;
- approve side effects manually, by a reviewing model, or by Full pass-through.
  In the terminal, over HTTP, and through an opted-in ACP client, an operator
  can reject with an optional reason, including when a reviewing model turns
  the decision over to the operator.
  The reviewing model can have its own provider, model, thinking gear,
  service tier, and speed. In Review and Audit, an optional extended approval
  model gives a call the primary reviewer allowed a final safety check. It
  defaults to allow and blocks or escalates only for a concrete problem. It
  runs on every review allow by default, or only when the primary risk level
  reaches a configured `medium` or `high`. It may see the primary verdict or
  judge on its own, and it can allow, deny, or send the call to the operator.
  Extended approval is not an approval mode and is not the product review in
  `TODO.md`.
  Full auto-passes all tool calls, including workspace-external paths, session
  read-only directories, elevated or forbidden classifications, and forced
  prompts. Credential paths remain prohibited. Tool catalogs, argument
  validation, OS permissions, cancellation, and configured budgets still apply;
- ask one or more operator questions in one request, with described choices,
  single or multiple selection, optional custom answers, and confirmation;
- select a color theme for the terminal. `config.json` `theme` is a built-in
  (`default`, `dark`, or `light`) or the name of a `.json`, `.yaml`, or `.yml`
  file in `~/.crystal/themes/`, which maps color names
  to Spectre styles. A file may use `extends` to inherit a built-in or another
  Home theme and `palette` to define reusable `$name` colors. The base defaults
  to `default`. The name `reload` is reserved regardless of case. In the terminal,
  `/theme reload` rereads the active theme and its parents without saving settings.
  A failed reload leaves the last working colors in place. Every built-in theme sets
  no background colors, including code blocks, diff lines, and changed words.
  Diff additions and removals use foreground colors and `+` / `-` markers;
  changed words are bold. Custom themes may set `bg` (alias `background`) for
  the whole frame and `cardBg`, `statusBg`, `composerBg`, `sidebarBg` and
  `selectedBg` for individual areas. Themes may independently color message
  backgrounds and borders, assistant prose, Markdown links, quotes and inline
  code, composer prompts, sidebar headings, focus, disabled options and copied
  text selections. Omitted role colors keep the existing styles. Card roles
  inherit `cardBg`, inline code keeps the enclosing background, and omitted
  surface, fenced code and diff colors inherit `bg`. An explicit `default` shows the terminal
  background even inside a colored area. `/theme` lists and
  selects it and writes `config.json`; `--theme <name>` on `crystal`,
  `crystal space`, and `crystal run` affects that process only. Themes are
  Home-only so a repository cannot change the interface. `crystal run --format rich`
  uses built-in styles independent of the interactive theme;
- run an operator-authored command, or a named plugin notifier, when the
  session waits for the operator, such as a desktop notification or a
  webhook. `operatorNotify` in `config.json` holds the `command` or the
  `plugin` name, never both, an `enabled` switch, the events
  (`approval`, `question`, and `turn`), a delay, and a timeout. There is no
  built-in command or notifier and it is off until a command or plugin is
  set. A plugin that registers a notifier does nothing until
  `operatorNotify.plugin` names it. An approval notifies
  only when the operator is asked, after any review; auto-pass and grants do
  not. `turn` notifies when a turn ends without a queued follow-up, and not
  after an interrupt. The command never blocks the prompt. `/notify` shows
  the setting, `/notify on|off` writes `config.json`, and `/notify test`
  runs the command once. `crystal run` never runs it;
- format a file after a built-in file tool writes it, with formatters the
  operator configures. `formatter` in `config.json` holds the master
  `enabled` switch (off by default), `scope` (`all`, the default, or
  `workspace`), `lineEndings` (`preserve`, the default, or `formatter`),
  `reportFailures` (default `false`), and `entries`. An entry is either an
  external `command` with the file extensions it handles, or a `plugin`
  formatter by name, never both. A plugin that registers a formatter does
  nothing until an entry names it. There are no built-in formatters, and
  only the home `config.json` defines entries, so a repository cannot make
  the session run a command. `edit`, `multi_edit`, `write`, and
  `apply_patch` format each file they wrote, after the whole call has
  written; `bash` does not. The first enabled entry that matches the
  extension and succeeds formats the file, and a failing entry leaves the
  file as the tool wrote it and passes to the next match. A file that is
  binary or not valid UTF-8 is skipped. When a formatter changed a file, the
  tool result replaces its line excerpt with a note to read the file again,
  because the lines moved; an unchanged file keeps the excerpt. A failed
  formatter never fails the tool, and its one-line cause appears in the
  result only when `reportFailures` is on. Approval and previews show the
  change as the tool wrote it, before formatting. `/formatters` shows the
  setting and entries, and `/formatters on|off`, `enable|disable <name>`,
  `scope`, `endings`, and `failures` write `config.json`. Entries themselves
  are edited in `config.json`. `crystal run` formats like any session;
- compact the context sent to the model when usage approaches the model
  window, or when the operator runs `/compact`. Manual compaction summarizes
  earlier turns without waiting for that threshold, prints the summary unless
  `showCompactionSummary` is off, and keeps the full conversation for resume,
  fork, and export. Automatic compaction prints `Compacted context` and, when
  `showAutomaticCompactionSummary` is on, the same summary. That switch
  defaults off and is omitted from `config.json` until enabled. `/compact summary`
  and `/compact auto` (`automatic` is the same) toggle those two switches or
  set `on` / `off`, and write `config.json`. They do not summarize.
  Optional microcompaction, off unless `microCompaction` is set, clears old
  successful tool results before each model call. `/compact micro` toggles it
  or sets `on` / `off` and writes `config.json`. It does not summarize.
  A side question may prune its own copy without changing the main
  conversation's context accounting.
  Resource trimming, on by default, bounds the resources a model request
  carries so a session that holds many tool-returned resources
  does not exceed the provider's request size. A provider definition may set
  its own `resourceTrim` limits, because request size limits differ by
  endpoint. It only changes what is sent: the transcript, the
  saved session, resume, fork, and export keep every attachment, and the model
  sees an omitted attachment as its marker text. `resourceTrim` in
  `config.json` sets the limits, and `/trim` leaves older resources out on
  demand. Attachments the operator supplied are kept unless
  `includeUserResources` is set;
- ask before the first interactive session in a directory, when workspace
  trust is on (the default). Trust is the git root when the workspace is
  inside a repository, and the workspace itself otherwise. A yes is
  remembered under `~/.crystal/trusted.json`. A no exits without recording
  a denial. `/cd` into an untrusted root asks again and stays put on no.
  `/trust` shows the switch, turns it on or off, or forgets the current
  root. Turning the switch off skips later prompts and keeps the ledger.
  The operator space at `~/.crystal/space` is trusted without a prompt and
  without a ledger entry. Trust stops at that directory and does not climb
  to a parent git repository. `/trust forget` leaves it trusted. A
  subdirectory follows the ordinary rule unless `space` itself is the git
  root. `crystal space` creates the directory when it is missing.
  `/space` switches the open session there and creates it the same way.
  `/cd` with a path and `/space` are refused while a turn is running.
  `/cd` with no path still prints the current workspace.
  `crystal run --space` runs one task there and creates it the same way.
  That flag cannot be combined with `--workspace`;
- serve one session over HTTP with `crystal server`, so that separate front
  ends, such as a web page or a desktop program, can drive it. An operator or
  a wrapper program starts it in a workspace with the same session launch
  options as `crystal`, plus `--workspace`, `--space`, and `--resume`. The
  front ends are not part of this repository. Commands are REST-style
  requests and events arrive as server-sent events. One process hosts one
  active session. Read-only clients can fetch current session statistics
  without a transcript and follow updates over the event stream. Chrome
  keeps its existing fields. `/clear`, `/resume`, `/fork`, `/cd`, and `/space` behave as
  in the terminal. Every engine capability is reachable: every slash command,
  Plan, Work, and custom modes, quick prompts, side questions, recall,
  retract of the newest queued follow-up with safe HTTP retries, interrupts,
  image upload and download, child inspection, export, and every event,
  including approval and extended approval. What a slash command
  lists as text (saved sessions, models, options, Agents, skills, MCP
  servers, plugins, and background tasks) is also readable as structured
  data, with no secret in it. Structured settings offer separate switches and
  model pickers for the dedicated approval and compaction models, extended
  approval, the default Agent model, and each resource description model. A stored model and its
  supported tuning remain configurable while its switch is off, including
  for topic naming. Mode,
  approval level, work and reviewer thinking, tier, speed, context, model,
  extended review trigger, and inclusion of the primary review apply on the
  next turn when chosen during a turn or compaction. Approval, the question
  tool, trust, and session and child choices reach clients as interactions;
  approval, trust, the workspace fence, and `ToolInvocationPolicy` are
  unchanged. Clients refresh from a snapshot and reconnect by event sequence
  number. A bearer token is required by default on every listener and never
  appears on the command line; `--auth none` turns it off with a warning.
  `crystal web` is the exception: it starts without authentication, with the
  same warning, because its page is normally on the operator's own machine.
  `server.auth` and `web.auth` in `config.json` set either default, and
  `--auth` overrides it for one process.
  Tokens carry `observe`, `operate`, or `admin` scopes. A LAN listener without
  TLS is allowed with a warning. Host and Origin checks always apply. The
  protocol carries no version identifier, and its flags are not written to
  `config.json`. See [docs/server.md](docs/server.md);
- serve that same session together with a web front end using `crystal web`.
  The product contains no HTML, script, or style of its own: the operator
  puts the front end files in `web/` in the Crystal home, and `crystal web`
  serves them. It is `crystal server` with the API fixed under `/api` and
  nothing in the command line, `config.json`, or a plugin able to move it.
  `GET /config` at the root, public and never under `/api`, tells the page the
  facts it needs before it has a token: `product`, `apiBase`, and
  `authentication`. Files and `/config` need no token; only `/api` does. The
  page's own origin is allowed without an `--allow-origin` entry, and no other
  origin is unless listed. A request can never read a file outside `web/`,
  and dot-prefixed, hidden, and system files are never served. A path with no
  file and no extension answers with `index.html` so a front end router can
  work, and `web.spaFallback` or `--spa-fallback off` turns that off. Every
  `crystal server` option except `--api-base` works the same here. See
  [docs/server.md](docs/server.md);
- drive one session from an ACP editor, such as Zed, with `crystal bridge`.
  The editor starts it as a subprocess and speaks ACP v1 on stdin and stdout;
  stdout carries protocol lines only. It accepts the same session launch
  options as `crystal`, plus `--workspace` and `--space` as the fallback when
  a session request has no `cwd`. The editor can start, load (with the
  conversation replayed), resume, list, rename, and close sessions, and
  `/clear` keeps the session id it knows. Prompts accept text, images,
  embedded resources, and resource links, including local image files; a
  block the session cannot use becomes a one-line mention instead of an
  error. Replies and reasoning stream as chunks, tool calls arrive with
  titles, kinds, locations, and diffs, permission requests go to the editor,
  todos become the plan using the format the editor advertises. Usage, slash
  commands, and `/help`, `/status`, `/stats`, `/tools`, and `/todos` reports
  reach it. Mode, model, thinking,
  context, tier, speed, approval, the approval models, prompt set, Agents,
  the default Agent model, microcompaction, and estimated tokens are editor
  config options that use the same settings behavior as the terminal. The
  editor's MCP servers join the session and are never saved, its additional directories become the
  session's outside write roots, and the `question` tool, MCP elicitation,
  workspace trust, and `/resume` and `/child` choices are editor forms when
  it supports them. Slash commands use the engine path. Without notices,
  command notes from prompts appear as agent text; background notes and
  retries still require notices. Side questions and full child inspection
  require Crystal extension notifications; parent `task` progress remains
  available without them. Without forms, resume and child pickers are
  refused with instructions to use explicit ids; child inspection still
  requires extensions. `/edit` and `/editor` are terminal-only and refused.
  Approval, trust, the workspace fence, and
  `ToolInvocationPolicy` are unchanged; without forms an untrusted directory
  is refused with instructions, not trusted silently. Bridge never calls the
  editor's file system or terminal. Child Agents appear as progress on the
  parent `task` call, or as subagent sessions for an editor that advertises
  the standard ACP capability. Approvals follow the same session routing.
  Editors can query local credential readiness and receive status updates.
  Account sign-in uses the existing login flow.
  Compaction appears as ACP compaction updates for an editor that supports
  them. A saved session can be forked into a new one without changing the
  source. Every other session capability (snapshot, recall, the queue,
  including release and retract of the newest follow-up, modes,
  verbose output, images, quick prompts, side questions, children, export,
  compaction, and structured reports) is a `_crystal/*` request, and live
  state that ACP has no update for is a `_crystal/*` notification sent only
  to an editor that opts in. Retracting a follow-up ends its original ACP
  prompt as cancelled and returns an editable draft that can be resent with
  its attachments. See [docs/bridge.md](docs/bridge.md);
- run one task without a terminal through `crystal run`, then exit.
  Flags on that command override provider, model, workspace, home,
  approval, the approval model and its thinking gear, service tier, and speed,
  extended approval and its model, gear, tier, speed, trigger, and
  primary-review switch, Plan, Work, or a custom
  mode, thinking, the selected model's context budget, service tier, speed,
  prompt set, prompt attachments,
  named prompt attachments, skills, external tools, rule files, and turn quotas for that process only.
  They are not written to `config.json` or `prompt.json`. Stdout is a
  readable plain-text trace by default, including model rounds, approval
  decisions, and a final run result. `--format rich` renders assistant Markdown
  and uses cards for tool results, approval activity, errors, unavailable
  operator input, and the final run result. Tool bodies remain literal text.
  `--cards on|off` controls cards for the current rich run and defaults to on.
  Color is enabled only when stdout is a terminal and `NO_COLOR` is unset.
  `--format json` writes JSON Lines with the same run facts in a
  machine-readable format. Review and Audit still use the
  reviewing model. That model can be a separate provider and model, and the
  choice can be turned off.
  Anything that would ask the operator is denied. Directory trust for that
  command is its own switch, `--workspace-trust on|off`. Omitting it checks
  trust even when the interactive switch is off. `off` skips the check for
  that process and does not record the directory;
- read source and search code in Plan and Work. `read` reads one file range;
  `multi_read` returns several numbered ranges or per-range errors in one
  bounded result. `grep` accepts one expression and streams matching lines
  with optional neighboring context. `search` ranks matching files and bounds
  each page by output size, returning the offset of the first omitted file
  when there are more results. File tools use the existing directory access and
  approval policy;
- manage multiple accessible directories per session through `/access` and
  repeatable `--allow-read` / `--allow-write` launch options. `read` permits
  built-in file reads and searches; `write` includes reads and lets file changes
  follow the selected approval mode. Outside Full mode, explicit read-only writes are rejected
  before grants or review. Rules use canonical absolute paths, with the most
  specific directory winning over parents and the implicit writable workspace.
  They are session metadata, not reusable approval grants. Resume restores the
  saved rules and does not reapply defaults. A new session, `/clear`, `/fork`,
  and a successful workspace change start from that workspace's defaults in
  `~/.crystal/access.json`, keyed by the canonical workspace root, unless this
  process passed `--allow-read` or `--allow-write`. Those flags are the complete
  seed for that process, replace the defaults, and are not written back. A
  refused or no-op workspace change keeps the current rules. The file lives
  under Home so a project cannot grant itself extra directories. It is not
  `config.json` and not `<workspace>/.crystal`.
  `/access` lists the current session rules. `/access add <path> read|write`
  adds or updates a session rule; `/access remove <path>` removes one using its
  recorded entry path even after a symlink is deleted or retargeted.
  `/access default` lists this workspace's defaults. `/access default add` and
  `/access default remove` change that file and the current session only.
  Invalid paths report path errors. A missing or credential default is skipped
  at seed time with a visible error and left in the file. A corrupt file or
  conflicting modes seeds nothing. Invalid saved access blocks resume with a
  visible error; in-session resume keeps the current session intact. Rule
  changes are refused during turns or compaction. Shell and extension processes
  are not sandboxed
  by these rules, and no additional catalogs or instructions are discovered.
  The same list is the host placeholder `{{directories}}`. It is empty when
  the session has no added rules. Built-in prompts do not include that slot
  and still append the list to workspace instructions when rules exist;
- persist configuration, permissions, and sessions under `~/.crystal`;
- recall submitted prompts from the composer with Up/Down and retain up to 200
  recent text-only entries across runs for the same workspace;
- return a just-submitted message to an empty composer with Ctrl+C while that
  turn has not shown model text, reasoning, a tool call, or a retry, and the
  follow-up queue is empty. A note, an error, or a slash command that runs
  during the turn, such as `/status` or `/help`, also ends that window. The
  message leaves the transcript and the turn stops as interrupted. Text typed
  before the turn finishes is kept after the returned message. The next Ctrl+C
  still clears the composer, and the press after that on an empty composer
  exits. While a follow-up is queued and the composer is empty, Ctrl+C first
  takes the newest queued message back into the composer and does not cancel;
  once the queue is empty it cancels as above. After the window ends, Ctrl+C
  only cancels and the message stays. A message with an unavailable attachment is excluded from recall. `crystal run` does not return a message this way;
- copy the most recent completed assistant message with `/copy` in the
  terminal. Use `/copy select` or press C while browsing with F5 to choose
  a user or assistant message. Up and Down move between messages. Home
  and End jump to the first and last. Enter copies, Esc cancels. Only
  in message selection mode can a click select another message or
  copy the selected message. Ordinary clicks on text leave the draft
  and clipboard untouched.
  Copy includes the complete original Markdown text, even for a folded
  preview. It excludes attachment labels, reasoning, tool events and
  display formatting.
- drag within a completed user or assistant message to select a Markdown
  range. Release retains the highlight. Enter or a click on the highlight copies, Esc
  cancels. Dragging at the top or bottom scrolls within the message.
  Use `/copy range` without a mouse. Up and Down move between messages at the first and last selectable lines unless extending a selection. Page Up and Page Down jump directly between messages,
  arrows and Home/End move, Shift extends, and Space toggles extension
  for terminals without modified arrows. Ctrl+A selects the visible
  message content. Open folded previews first to include hidden lines.
  Shift-drag still selects rendered terminal cells;
- browse transcript cards with F5. Up and Down select, Left and Right close
  and open, Enter or Space toggles, and Esc returns to the unchanged draft.
  Click a collapsed card or an expanded heading to toggle it. Left clicks
  can also position the composer cursor, complete a slash option or seek
  on the transcript scrollbar. Terminal text selection keeps its host modifier;
- open Content visibility with F3. Up and Down select a setting. Left
  disables it, Right enables it, and Space, Enter or a click toggles it.
  F3 or Esc closes the page. Changes persist through the same seven
  preferences as `/verbose`. Bare `/verbose` stays a text report.
- change terminal layout with F4. Use Up and Down to choose, Left and Right
  to change, or click a row to cycle. Esc closes the settings card. By
  default, command report cards have no fold controls. Enable Report folding
  to toggle them with F5 or a heading click. Report initial state separately
  selects expanded (default) or collapsed when folding is enabled.
  F4 Child notes applies to all child sessions. Collapsed (default) and
  Expanded show a counted Notes heading that can be toggled. Hidden removes
  the heading and its contents from view, including saved errors and retries.
  By default, even one tool forms a group. During a reply the newest steps
  stay open. Thinking, tool groups and processes fold after the reply.
  A process groups at least two adjacent thinking or tool steps after
  grouping calls. Each call folds its completed approvals, review decisions,
  output and errors together. Verbose switches control which parts may
  appear when expanded. When the call itself is hidden, its remaining
  details can still be folded without showing the call arguments. An
  entirely hidden step has no heading and does not affect the counts.
  An expanded call distinguishes a hidden result, empty output and
  missing result history. F3, F4 and F5 are listed in help only.
  Pending decisions stay visible. F10 toggles the optional right sidebar.
  F12 cycles Todos, Session, Agents and Pursue. Agents appears while the
  session has children and lists their tasks, status and call counts. Pursue
  appears while an objective is recorded and shows status, run counts,
  the objective, stop reason and next step. Finished records remain visible.
  An unavailable selection falls back to Session. Click a tab to select it. Shift+F12
  or clicking the active tab or page number cycles through additional pages. The tab
  row or the rule below it shows the page number and count when needed. Todos use the full
  sidebar height. `/todos rows` limits only the bottom bar.
  Session shows model settings, context, token usage, cache for the last main request and the session, workspace,
  session identity and activity as available. Standard Unicode terminal
  fonts are sufficient. The TUI requires no Nerd Font or icon font.
  F4 cycles Off (default) and the available tabs. The terminal remembers the
  last tab and visibility. While the sidebar is open, pinned todos appear
  only on the Todos tab, including after resume.
  The composer and status line keep the full terminal width.
  F4 groups settings by tools and folding, messages, sidebar and status line,
  session picker, and live Bash. F4 > Status line controls the custom line, title case,
  field selection and field order. Reset has the same effect as
  `/statusline reset`. Both preserve the custom line and title case switches.
  Bare `/statusline` stays a text report. The field picker groups the choices;
  the operator still controls their display order. Optional fields include the
  effective token estimator and its fallback, live stream estimate, room before
  the automatic compaction limit, shared turn call budgets, active background
  Bash count, todo completion, and the most recent main request's first output
  latency and output rate. They do not change the default line.
  F4 > Session sidebar defaults to Classic, Default, one blank line between
  sections and folding off. Default shows the original Session fields.
  Context offers an optional usage bar, hidden by default. Compact places last-request and session token
  and cache counts side by side when they fit. Full shows every available
  field. Full and Custom offer the currently effective token estimator, the
  automatic compaction threshold and headroom, remaining context, reasoning tokens, cache
  input and miss rate, five-minute and one-hour writes, session request
  count and cache rate coverage. Session lists start time, wall duration,
  turns and model and tool calls. Models lists configured approval, extended
  approval, compaction and resource models. Capabilities lists Skills,
  plugins, MCP, external tools, Work and Plan tools, Agents and rule switches.
  Activity includes current tools, progress, time in the current model
  round, streaming token estimate when enabled, todo progress, completed
  agents and Pursue status and counters. Performance shows the last main
  request's first output latency, duration and output tokens per second,
  the session's average output rate and scheduled main request retries.
  Tool outcomes lists successes, failures, rejections and the success
  percentage of all returned results, including child tools. Context adds
  the count of applied main compactions, most recent local completion time
  and its duration. These metrics resume with the session. Older sessions
  start tracking on upgrade, and a new fork starts fresh.
  Standard keeps model, mode,
  approval, thinking, context and basic usage.
  Minimal keeps model, mode, context, last request tokens and the last cache
  hit rate. Editing groups or individual fields selects Custom. Switching
  presets preserves the custom selection. Group order applies across presets
  and layouts. Left moves a group up and Right moves it down. Enter or
  click picks a group, then Enter or click chooses its new position.
  Reset restores only the original group order. Session spacing accepts zero, one
  or two blank lines. When folding is enabled, click a heading to toggle it.
  Todo spacing adds zero, one (default), or two blank lines between sidebar
  tasks. Short windows reduce spacing before paging tasks.
  Message spacing adds zero (default), one or two blank lines between
  visible blocks. Consecutive thinking and tool steps stay together.
  Long messages have a preview toggle in the user card header.
  Messages remain separate. Failure summaries survive
  folding. Manual choices last for the displayed transcript. Fold state
  never changes history, model context or another front end;
- edit a long prompt in a full-screen editor with F8 or `/edit` in the
  terminal. The edit returns to the composer and is never sent automatically;
- open quick prompts with F6 or `/quick` (alias `/shortcuts`) from user-level `~/.crystal/shortcuts/` (or the
  selected Home). Each open reloads direct UTF-8 `.md` files; the filename is
  the name and the full body is the prompt. Search matches names and bodies,
  arrows select, PgUp/PgDn or wheel scroll the preview, Tab switches Fill/Send,
  the page fills the screen with the list beside the preview when it is wide,
  Enter applies, and Esc cancels. Every open defaults to Fill. Fill inserts at
  the cursor without replacing the draft; Send sends only the template and
  preserves the draft and its images. Busy sends wait in the follow-up queue
  without interrupting the current turn. Modal prompts do not open the picker.
  Only Send enters prompt history. Templates are ordinary user text: no shell,
  variable expansion, skill loading, or session-setting changes. Empty files,
  invalid UTF-8, slash-command bodies, unsupported controls, symbolic links,
  unreadable files, and files larger than 64 KiB are disabled with reasons.
  Up to 256 files are shown. A missing directory shows its path and creates
  no examples. The engine's `/quick` or `/quick list` lists names and disabled
  reasons as a document report; `/quick send <name>` sends the template through
  the same Send path, preserving its exact text. The entire remainder after
  `send` is the name, including spaces. `/shortcuts` aliases every form; bare
  `/quick` in the terminal still opens the picker. There is no project
  override, in-TUI file editor, or run flag;
- select a reusable Home prompt set without changing the higher-priority direct
  prompt overrides in Home or the workspace; a set may replace Work, Plan,
  Review, the Review user turn, extended approval system and user text, topic
  naming, Pursue, compaction, built-in child Agents, and image, audio, video,
  and document description;
- enable an ordered list of prompt attachments that append to any named
  prompt template, including both approval stages, topic naming, Pursue,
  compaction, built-in child Agents, and resource descriptions. Directories
  are discovered in Home and in the current workspace. A valid workspace
  copy wins over Home, even if disabled, and unqualified edits target the
  same copy the session reads. Repeating `--prompt-attachment <name>` appends
  those names for the process after
  the enabled set, even when a manifest says `enabled` false, and does not
  write `prompt.json`. `/promptattach` shows the effective order, source, and
  state of the winning copies. Successful edits show the updated list with an
  acknowledgement. The terminal displays a card, Server sends a structured
  report, and Bridge provides text and an opt-in structured report. Startup
  confirmations for a selected non-default prompt set and active attachments
  are on by default; `showPromptStartupNotices: false` in Home `config.json`
  hides those confirmations without hiding prompt-resolution diagnostics;
- reload prompt sets, attachments, and direct overrides in the current session
  with `/promptset --reload` or `/promptattach reload`. Both commands apply
  disk edits to subsequent requests without rewriting settings or past turns;
- list saved sessions for the current workspace or every workspace; resume the
  current workspace, a named directory, or every workspace, entering that
  directory when the choice names one; and fork into a new independent session.
  The terminal resume picker is full-screen both at launch and inside a
  session. It supports typing to filter, keyboard selection, and mouse wheel
  scrolling. It opens on Interactive. Tab cycles through Interactive,
  Automation, Archived, and All without clearing the search. Right opens Move, Tab
  selects a category or resets to the source default, Enter confirms, and
  Esc cancels. A move persists even if the operator leaves without resuming.
  Sessions created by `crystal run` default to Automation. Other sessions,
  including older sessions without a recorded source, default to Interactive.
  Operators can override these defaults by creation source with
  `sessionCategories` in `config.json`. Changes apply to existing and new
  sessions when settings load. A manual category takes precedence until
  reset to Default. Archived sessions remain resumable.
  Moving an archived session to Default restores its source-based category.
  F4 > Session picker > Resume density selects Compact (two lines),
  Comfortable (two lines and a blank gap, the default) or Spacious (a
  separate workspace line and a blank gap). Local update dates group
  sessions under Today, Yesterday, Earlier this week and Older. The picker
  displays the first eight ID characters and searches the full ID.
  The metadata line highlights `[Current]` for the active session and
  `[Locked]` for a session in use elsewhere. Locked sessions remain
  visible and searchable. Resume and move are unavailable while locked.
  Direct resume by id and `/sessions` include all categories. Server, Web,
  and Bridge expose category filters, creation source, effective and default
  categories, and current and open status. An HTTP administrator or the
  connected ACP editor can move a saved session or reset its category.
  Bridge lists every category by default. Operators can use
  `bridge.sessionListCategory` to limit the editor's history when the client
  omits its own category filter. This leaves the resume form and direct
  resume by id unchanged. A session held by another process cannot be moved
  or resumed;
- discover OpenCode-compatible agent skills and load them through the
  `skill` tool when Skills is enabled;
- discover operator tool sets under `~/.crystal/tools` and
  `<workspace>/.crystal/tools` and register them as extra catalog tools
  when External Tools is enabled;
- connect to MCP servers defined in `~/.crystal/mcp.json`, single-server
  definitions under `~/.crystal/mcp/<name>/server.json`, and their workspace
  equivalents when MCP is enabled. A Project server replaces a Home server of
  the same name as a whole. A server may be switched off with `enabled` and
  stays listed. Server tools are registered with `mcp__<server>__<tool>`
  names and need approval on every call; a server's own read-only claim lowers
  a call only where the operator chose `author` for that source. Resources use
  two host tools: `list_mcp_resources` and `read_mcp_resource`. Prompts become
  slash commands `/mcp__<server>__<prompt>` that submit the prompt text as a
  user message. Server elicitation requests go through the existing operator
  question panel and are cancelled in `crystal run`. The client declares the
  roots capability and answers with the current workspace root. Roots are
  deprecated in the newest protocol revision, so this is for servers that
  still ask. A changed tool list is applied after the turn, never during one.
  Sampling and OAuth are deferred. Session-level servers supplied by a front
  end are deferred until that front end exists.
  Connections start during session startup and the session waits for them:
  a 30-second limit applies to the connection and to listing tools, tool
  calls default to 120 seconds, and a server definition may set
  `"unlimited"`. A hung server therefore delays startup by at most that
  limit. Failed connections or tools write notes without ending the session.
  Servers reconnect on `/cd`, `/space`, and `/mcp reload`, stay connected
  through `/clear`, and stop when the session closes. `/mcp` and
  `crystal mcp` list, show, enable, and disable servers, and `/mcp` also sets
  the MCP switch and the per-source approval choice. They never print a
  server's command, arguments, environment, headers, or URL;
- load operator tool sets and plugins without freezing the operator surface.
  Loading runs off the front end's thread and the engine names each tool
  set, plugin, and MCP server as it starts loading. In the terminal, session
  start shows a separate startup page before the session frame: it lists
  what is loading and accepts only Ctrl+C, which cancels startup and exits.
  Keys typed there are discarded. In a live session (`/tools`, `/plugins`,
  `/cd`, `/space`, resume into another workspace) the frame keeps drawing,
  the progress row names the item, and the composer stays editable, but
  Enter, F6, and F7 do nothing until loading ends, so nothing typed
  becomes a queued turn or an error and the draft stays. Ctrl+C cancels a
  plain `/tools reload` or `/plugins reload` between items and keeps the
  previous catalog; other reloads run to the end because their settings
  or workspace have already changed;
- load operator plugins from `~/.crystal/plugins` and
  `<workspace>/.crystal/plugins` when Plugins is enabled, including
  tools, protocol clients, classifiers, slash commands (with optional
  argument completion trees), hooks, raw
  hooks, prompt placeholders, and process commands (admitted by the engine; no entry point runs them yet). After catalogs load, a plugin can read
  the resolved Home root and the discovered plugins, external tool sets, loaded external tools, and
  the skills currently available to the skill tool. A loaded plugin may
  also register custom status-line fields. They stay off the adaptive
  bar until the operator names them in `statusLine` or `/statusline`.
  On the custom status line the operator may mark a field `keep` (never
  hidden) or `hideBelow` a terminal width, and may list fields in
  `statusLineDrop` to hide first, all in `config.json`. Names the operator
  chose, such as the prompt set, show in title case unless
  `statusLineTitleCase` is `false`.
  A plugin can read the
  live session model and whether review is using its own model. A plugin
  that asks for model clients can call the session model and, while that
  switch is on, the review model, on clients kept apart from the turn.
  Hooks may revise a user message before it is stored and may
  revise the text of the outbound model request without changing the saved
  archive. Request and response hooks include primary and extended Review,
  topic naming, resource descriptions, Pursue checks and summaries, and
  plugin client calls. Multimodal auxiliary hooks see available reasoning
  text, tool calls and tool results alongside message text. Rewriting review evidence can affect the verdict.
  Ordinary hooks can also replace assistant text before the host uses
  it. A response rewrite can change a review verdict, summary, or stored
  answer. A raw hook can replace the entire text or multimodal request,
  stream events, candidates, reasoning, tool calls, finish reasons and
  reported usage. Generated tool calls still pass through the executor
  and approval policy. Whole-response edits delay display until completion.
  A raw hook is a privileged extension point. It may rebuild one
  outbound request, replace composed prompt and compaction text with any
  string, and replace an approval classification with any risk, authority,
  summary, and prompt requirement. An enabled plugin may also rewrite the
  outbound model inference HTTP method, URI, headers, and body after
  authentication. The plugin's replacement can forward credentials to
  a new address. A raw hook may also transform the effective response status,
  headers, and streaming body before the model adapter reads it. Request and
  response hooks receive shared context about the inference call, including
  its purpose, session and parent session, model settings, and reasoning
  options when supplied by the adapter. This applies on every operator surface
  and in `crystal run`. Installing and enabling the
  plugin authorizes its code to run without an additional prompt. The
  session names each plugin that registers a raw hook by default. Setting
  `showRawHookNotices` to `false` in `config.json` hides these registration
  notes while keeping raw hooks and failure diagnostics active. Ordinary hooks stay
  append-only for those prompts and
  cannot lower approval risk. One plugin or one external tool set can be
  enabled or disabled by directory name from the session or from
  `crystal plugins` and `crystal tools`. Those commands write that
  manifest's `enabled` field and do not write `config.json`. Their default
  output is a Spectre.Console table; `--format text` prints aligned plain
  text;
- honor an author-declared `approval: always` in a tool set for ordinary
  workspace-bounded calls, with the operator choosing per source whether
  declarations take effect through `externalToolApproval` in
  `config.json` (Home and Project each `author` or `host`; defaults are
  Home `author`, Project `host`); external dotnet tools may provide a
  side-effect-free pre-classifier when their write paths are embedded in
  structured arguments, and that classifier can only tighten classification,
  never replace the floor or the source policy. Classification is cancellable
  and has a separate two-second budget. Reusable grants cover ordinary
  workspace Read/Write only; a raised classification is reviewed again.
  A forced prompt always requires the operator, even after a review allow;
- let a Home plugin declare that one of its tools needs no approval for
  Read-only Network calls, so a search or fetch plugin does not prompt on
  every call. A project plugin cannot make that declaration, and the call
  stays classified as Network;
- use DeepSeek and OpenAI-compatible Chat Completions, OpenAI Responses,
  Anthropic Messages, native Gemini GenerateContent, and native Ollama Chat
  adapters, including user-added gateways;
- send system prompts as developer messages by default for official OpenAI
  Responses models so the provider can cache stable instructions. Models can
  override the format, and compatible gateways can opt in;
- keep official ChatGPT Responses requests on the same session route and
  reuse a server-provided route within each turn by default. Official OpenAI
  API-key and ChatGPT models use automatic cache routing on GPT-5.6 and
  later and a stable prompt cache key otherwise. Operators can override
  routing and request tracing per model;
- reuse the live system prompt across ordinary turns. Its default clock
  block shows the local date. Templates can use `{{datetime}}` for the date
  and time or `{{time}}` for the time of day;
- let operators compose prompt templates from individual workspace rules,
  directory rules, skill guidance, available skills, primary review fields,
  and resource question fields. Existing combined slots keep their wording;
- show provider request attempts and reported cache tokens for built-in providers and
  participating plugin providers in the detailed status report, with
  coverage for each reported metric;
- include reported reasoning tokens in live and saved session usage, including
  requests from child agents. `/stats` sums the reported counts even when a
  session's input and output totals are unknown, and shows how many sessions
  supplied a count. A new fork contributes the counts reported by its own
  requests;
- keep structured, dated measurements of provider requests, logical rounds,
  scheduled retries, turns, tool results, child runs and main compactions with
  each session. Group measured usage by UTC day, workspace, provider, model,
  scope and purpose without saving prompt, response, tool or error content in
  the statistics. A date window uses operation starts rather than assigning
  a multi-day session's total to its last update. Server and Bridge clients
  can read paged activity groups and report totals for the active session,
  current workspace or all workspaces without submitting a command;
- show saved cache reads, writes, optional write lifetimes, and a
  token-weighted cache read rate in `/stats`. The rate uses the requests
  that report both a valid input total and a cache read count. A date
  window limits cache statistics by request start time;
- let operators add the live session's cache hit rate, reported cache input,
  read and write tokens, uncached input, and the cache miss rate to the
  terminal's custom status line. The most recent reported main request offers
  the same breakdown independently of session totals. A separate field shows
  reuse of remote attachment references; it never includes inline attachments
  or counts toward prompt cache usage. Missing metrics occupy no cell. The
  theme can set a color for every new field and match cache percentages,
  estimator names and compaction headroom with gauge rules;
- sign in to a provider with an account instead of an API key. A provider
  definition with `type` `authentication` names an authentication integration
  and lists its own models. `crystal login <provider>` and `/login` run the
  integration's flow in the terminal, and `crystal logout <provider>` and
  `/logout` remove it. Tokens live in `~/.crystal/authentication-credentials.json`
  with owner-only access. Models are never fetched from a service; the
  provider definition declares them. `crystal server`, `crystal bridge`, and
  `crystal run` use a saved login and never start one;
- group one gateway's protocol endpoints under a single provider name and route
  each uniquely named model through its configured protocol;
- attach PNG, JPEG, GIF, or WebP images from the workspace, paste clipboard
  images on supported terminals, copy submitted images into Home as validated
  binary files, persist references with sessions, export available images inline
  in JSON, and
  carry generic plugin-returned images into the next model round when a model
  explicitly declares image-input support;
- record `audioInput`, `videoInput`, and `fileInput` on a model entry. The
  host stores these declarations in `providers.json` and publishes them to
  plugins. Plan and Work offer `view_image`, `view_audio`, `view_video`, and
  `view_document` when the active model declares the corresponding input and
  its adapter supports inline input for that modality and tool calls;
- configure HTTP request headers globally in `config.json` and per provider
  endpoint in the provider catalog. Endpoint headers override global names
  without regard to case; `null` removes a global header for that endpoint.
  Operators can override `User-Agent` and `Host`. Built-in adapters reserve
  their own protocol headers, and disk provider plugins receive the effective
  headers for their requests;
- configure provider-specific parameters per model through `options` in
  `providers.json`. The selected adapter interprets and validates the object;
- Session topic. A session can have a short topic that names what it is
  about. Topic naming is off by default. `topicModel` in `config.json`,
  `/topic`, launch flags, and session options configure it: `enabled`, and an
  optional `provider` and `model`. Without them the session model names the
  topic with that model's current tier, speed, and context choice. With its own
  model, topic naming is configured on its own like the other side models: its
  own thinking gear, service tier, speed, and context budget, an unset tier or
  speed not sent, an unset context the model's first declared budget. The
  thinking gear is always `topicModel.thinkingEffort`. While naming is on, the
  host asks that model once, in the background after the first completed turn
  this process sees for an unnamed session, with the `topic.md` system prompt
  and the conversation cut to 8000 characters. It never blocks a turn, sends no
  tools, and costs one small request. It keeps the topic model's own output
  limit, because reasoning tokens count against it. The progress row shows
  `Naming Topic` while it runs. A failure prints a note that says why (a reply
  cut at the output limit before any text, a tool call, an empty reply, or a
  request that timed out)
  and is not retried on its own; an answer of `New conversation`, which the
  prompt gives when the intent is unclear (a greeting, for example), leaves
  the session unnamed and the next completed turn asks again. `/topic <text>` or `/topic set <text>` names the session by hand;
  `/title <text>` is a separate command for `/topic set <text>`, with no topic
  subcommand completions: words such as `clear` and `on` are literal title
  text. Missing or invalid text gives a usage error. `/title` is refused
  during a turn or compaction and never sends a model request. Like setting a
  topic, it requires Server admin scope. That operator topic is never replaced
  automatically. `/topic clear` removes
  it and stops automatic naming until `/clear` or a fork. A resumed session without a topic is named after its next completed turn unless `topicModel.nameOnResume` is `false`. `/topic regenerate` always asks the model again. The topic is saved in the
  session file (`topic`, `topicSource`). A session without one, including every
  session saved before this, lists by its first user message. `/clear` and a
  fork start without a topic. The topic is shown in `/sessions`, the resume
  picker, Server session lists, Bridge `session/list` and `session_info_update`
  titles, chrome, and the optional `topic` custom status-line field. An ACP
  editor can set the title of an idle active session once it has a
  conversation, or a saved session that no process holds open. Approval,
  trust, and `ToolInvocationPolicy` stay as they are;
- configure an audio, a video, and a document description model (`audioModel`,
  `videoModel`, `documentModel`) alongside the image model. Audio, video, and
  document description templates can be replaced, extended, and exported.
  Each is invoked by its own tool: `describe_audio`, `describe_video`, and
  `describe_document`;
- show images, audio, video, and documents on a separate row at the top of
  the terminal composer. Keep editable text below that row and send each
  attachment at its insertion position in the message. Up from the first
  text row focuses the attachments. Left and Right select, Delete removes
  the selected item, and Down returns to the text. The full-screen editor,
  recall, and queue retraction preserve the same attachment references;
- register built-in tools and providers through an in-process plugin table.
  In-process plugin contributions may explicitly replace a reserved built-in
  tool for Plan, Work, or both while keeping the model-facing name. The host
  still owns approval, execution, cancellation, and budget boundaries.
  Approval classification is selected by that model-facing name, so a
  replacement is trusted not to perform effects beyond the replaced built-in's
  classification. External tool sets stay append-only: they cannot replace a
  built-in tool or adjust its model-facing description or input schema, and no
  such capability is planned. A disk plugin is executable code the operator
  installed, so it may also replace a built-in tool, take over a built-in
  slash verb, and take over a built-in protocol. Each takeover is noted in
  the session. Approval, trust, the workspace fence, and
  `ToolInvocationPolicy` still apply to its tool calls;

## Plugin syntax highlighting

Plugins may provide tokenizers for assistant Markdown fences in the terminal.
The first word of the fence info string selects a plugin-owned language alias,
compared without case. There is no filename detection. User messages,
thinking, tool output, inline code, and approval previews do not use tokenizers.
Existing diff rendering takes precedence over token colors. No language
tokenizer ships with the product; tokenizer implementations in this repository
are test samples only. This version adds no project or package.

The eight token kinds are Keyword, String, Number, Comment, Type, Function,
Operator, and Punctuation. Themes color them through `syntax.*` names in
`default`, `dark`, `light`, and custom palettes, including `fallback256`.
Unmatched or unavailable fences retain `code` on `codeBg`.

The engine runs plugin entry and result validation off the calling thread,
accepts at most 65,536 UTF-16 code units and 16,384 tokens per request, and
waits at most 200 ms. Ranges must be in bounds, positive in length, ordered,
non-overlapping, and must not split a surrogate pair. A timeout, exception,
or invalid result disables that tokenizer until plugin reload. Two actual
invocations may run at once per session, shared across catalog generations.
A timeout stops waiting; it cannot kill plugin code or free its running slot.
Diagnostics contain host-authored reasons rather than plugin exception text
or code text. These bounds are not a security sandbox.

The terminal keeps a theme-independent cache bounded to 128 entries and
8 MiB, a queue of 32 requests, two workers, and a 150 ms scheduling delay.
Changed content, viewport, or width schedules assistant entries intersecting
the viewport; completion repaints only read the cache. Identical requests
share work, and a full queue drops its oldest pending request. Prefix-related
bodies remain independent because fences have no stable identity. Large
entries or busy streams may retain ordinary code colors until revisited.
Replacing the service clears the cache and drops late
results. Server, Bridge, and `crystal run` do not request tokenization.
Server, Bridge, and the default and JSON run formats keep original assistant
Markdown. No syntax wire fields or routes are added. See
[docs/plugins.md](docs/plugins.md#syntax-tokenizers).

## Pursue

`/pursue start <objective>` gives the session an objective and works toward it
without the operator re-prompting. The session model works as usual. When it
stops, a separate checker model judges from numbered conversation entries
whether the objective is met: done, continue, blocked, or wait for a named
background task. Continue sends the working model on again with an automatic
continuation message; it grants no new permission, and tool approval, access
rules, and the approval mode are unchanged. The checker has no tools.

- Nothing starts on its own; no setting turns pursuit on.
- One `start` or `resume` is one logical turn: one `TurnStarted` and one
  `TurnFinished`, with the counts of every segment. Checker calls are recorded
  on the ledger but are not in that result.
- The objective is paused, blocked, or complete when no run is active. A run
  never survives a restart: a saved active objective comes back paused.
  `/clear`, a fork, and a new session drop it. New input while a run works
  pauses it after the current segment and the input runs as the next turn.
  New input while waiting for a background task ends the wait and pauses
  the run so the queued input can run next.
- After a named background task finishes, the working model receives its
  status and exit code when available in an automatic continuation. That
  continuation counts toward the usual limit. The checker cannot wait again
  solely on tasks whose results have already been delivered in the run.
- `/pursue pause`, `resume`, `clear`, and `status` control it. `model`,
  `thinking`, `tier`, `speed`, and `context` configure the checker like the
  topic model (no model means the session model). `limit` sets
  `pursueLimits`: continuations, stalls, model-calls, tool-calls, duration,
  and wait. Limits count per run, so a resume starts a new allowance. The
  defaults are wide.
- Status and configuration acknowledgements are key/value reports with one
  parameter per row, grouped counts, and exact readable durations. Checker
  and pursue compaction model choices are session options for Server and the
  Bridge custom configuration bar. The bar keeps its existing default list;
  `all` includes these choices. Tuning appears only when supported, and tier,
  speed, and context follow the session when the checker uses its model.
  Read-only configuration queries work without an objective. Dedicated
  single-limit edits accept integers or null for unlimited (except stalls),
  persist through the command path, and are refused while busy. HTTP writes
  require admin scope; configuration reads require observe scope.
- When the checker's view of the conversation does not fit, older entries are
  summarized by the pursue compaction model (`/pursue compaction`), else the
  session compaction model, else the checker's own model. A run reuses the
  compacted view while the underlying conversation prefix is unchanged. If
  summarization fails, older entries are dropped. The summary is not citable.
- The checker prompts are `pursue.system` (overridable and appendable by prompt
  attachments), `pursue.user`, and `pursue.continue`. The verdict JSON format is
  host-owned (`{{verdict_format}}`); a reply off the contract pauses the run.
- Server and Bridge carry `/pursue` through the shared command path,
  `PursueChanged`, `PursueChecked`, and the snapshot `pursue` field.
  `crystal run --pursue` treats the task as the objective.
- The terminal's custom status line offers `pursue-status`, `pursue-checks`,
  and `pursue-continuations`. The status shows the active phase (Working,
  Checking, or Waiting) or the stopped state (Paused, Blocked, or Complete).
  The counts describe the current or most recent run of the objective,
  including zero. With no objective, these fields occupy no cells.
  Reopening a session restores the last run's counts and next step.
- Each objective retains checker attempts across resume and process restarts,
  including failed, invalid, interrupted, and timed-out attempts. Objective,
  run, and check ids distinguish resumes whose local check indexes repeat.
  Each citation retains the exact numbered entry text and kind the checker
  saw, including truncation, rather than a position in the parent archive.
  Later compaction cannot change that evidence. A new start or pursue clear
  replaces the history; session clear and fork drop it with the objective.
  HTTP and ACP snapshots carry the latest check and total count; read-only
  queries provide paged history and check details. Old session files have
  no historical checks to recover.
- The terminal's F9 or `/pursue view` opens the live pursue inspector, also
  during work or child inspection. It shows the objective, phase, run counts,
  checker attempts, reasons, next steps, wait task ids, usage, and retained
  evidence. Wide terminals put the newest-first check list beside details;
  narrower terminals stack them. Up/Down selects a check without changing the
  selection when new checks arrive; L follows the latest again. PgUp/PgDn,
  Home/End, and the wheel read the full details. Separate themed scrollbars
  show list and detail position. The progress spinner and elapsed caption
  remain visible; continuation and stall bars show budget use, not objective
  completion. All colors follow the built-in or custom theme, including a
  theme change while the page is open. P requests pause, and R resumes a
  paused or blocked objective through the same commands and refusal rules.
  Esc, Q, F9, or Ctrl+C returns to the previous view, preserving the composer
  draft and images, transcript scroll, and live stream. Approval and question
  modals take precedence and return to the inspector afterward. Clear and
  history replacement close it; ordinary turn completion leaves it open.
  `/pursue view` is a terminal entry; Server and Bridge use pursue queries.

## Child Agents

Child Agents are delegated conversations inside a parent session. They are
available in Plan and Work when `agents.enabled` is true; the default is false.
The model uses one `task` tool with an Agent name, short label, task prompt,
and optional child session id. A call without an id creates a new child even
when its Agent name matches another child. A call with an id continues only
that parent's child, with the same Agent. It cannot select a model or gear.

Built-ins are `general`, strictly read-only `explore`, and Work-only `work`.
Children cannot ask operator questions, delegate, or use background shell
tools. They inherit the parent's approval and directory boundaries. Custom
tool lists can only narrow the parent catalog. Children share the workspace;
parallel writers must be given non-overlapping work. Separate working copies,
background Agent completion notifications, and direct operator conversations
with a child are not implemented.

Children start with their own role prompt, applicable workspace instructions,
and the delegated task, without parent history or pasted images. Their model,
thinking, context window, service tier, and speed are resolved at creation
and retained when continued. The system prompt's clock is a snapshot from
the child's first run, reused on continuation. Without a configured model
they inherit the parent's current choices. Explicit models must exist and have credentials;
an unavailable Agent is omitted with an English diagnostic. Per-model options
without an explicit model are ignored. Invalid gears or slots are diagnosed
and fall back without disabling the Agent.

A child run has no model-call, tool-call, or duration limit of its own by
default, for any Agent. It draws on the parent's shared execution budget, so a
long-running child stops only when that budget is spent. `agents.limits` in
`config.json` may set `maximumModelCalls`, `maximumToolCalls`, and
`maximumDurationSeconds` for each child run. A null or omitted field is
unlimited. A child that reaches its own limit stops and reports it in the
`task` result; the parent turn continues.

`agents.maxConcurrent` defaults to 4 and accepts 1 through 8. It limits active
child invocations, including multiple instances of the same Agent. Adjacent
`task` calls may overlap; other tools are serial execution barriers. Parent
cancellation stops running and queued children. Approval interactions are
queued and identify the source child. Approval notifications update only their
originating conversation; opening an approval modal does not commit another
conversation's stream or change its progress. Headless calls requiring an
operator are denied by the same parent policy.

`/agents` lists definitions and settings. While idle it accepts `on`, `off`,
`concurrency <1-8>`, `limit <model-calls|tool-calls|duration> [value]`,
`model <name> [provider model]`, and
`thinking|context|tier|speed <name> [value]`. Omitting the value clears that
choice. Model-specific completions use the Agent's model. Built-in settings
are saved to `config.json`; custom settings go to the corresponding manifest.
`--agents on|off`, `--agents-concurrency <n>`, `--agents-model-calls <n>`,
`--agents-tool-calls <n>`, and `--agents-duration <seconds>` affect only the
process. `limit <model-calls|tool-calls|duration> [value]` is the idle
`/agents` form of `agents.limits`; omitting the value clears that field.

`agents.defaultModelEnabled` in Home `config.json` defaults to false. When
off, a new child without its own model inherits the full active parent
selection. When on, it uses `agents.defaultModel` (`provider`, `model`,
`thinking`, `context`, `tier`, and `speed`) as a complete selection with its
own tuning. An explicit Agent model takes precedence; tuning on an Agent
without its own model does not override the inherited selection. Turning
the switch off retains the saved selection. Continuing a child uses its
saved model snapshot. The default does not change the compaction model.
`/agents default-model` shows the saved selection and switch state. While
idle, `model <provider> <model>` selects a model without changing the switch;
choosing a different model clears the old tuning. `on` requires a usable
selection, and `off` restores inheritance. `thinking`, `context`, `tier`, and
`speed` set the selected model's tuning even while the switch is off. Omitting
the tuning value clears that choice. These commands write Home `config.json`.

Custom definitions live in `~/.crystal/agents/<name>/` and
`<workspace>/.crystal/agents/<name>/`, containing `agent.json` and `prompt.md`.
`description` is required; `enabled` defaults false. A workspace entry replaces
the entire Home entry, including when disabled or invalid. Built-in names are
reserved. Built-in `general`, `work`, and `plan` prompts are separate from the
parent Work and Plan prompts. Their files are `agents/general`, `agents/work`,
and `agents/plan` under `prompts/`, a selected prompt set, and prompt
attachments. `general` uses `agents/general`, and `agents/plan` when the parent turn is
Plan. `work` uses `agents/work`; it is not offered during a parent Plan turn.
`explore` always uses `agents/plan`. The same precedence applies: built-in text, the selected prompt
set, Home `prompts/agents/`, then the project `prompts/agents/`. Attachments
append only the matching `agents/` file. Custom Agent prompts are not affected
by those overlays, sets, or attachments. They keep `prompt.md`, then the
built-in child safety rules and bound placeholders.

`/child` opens a filterable child picker, `/child <unique-id-prefix>` inspects
one child, and `/child parent` returns. The picker refreshes status and usage
while open and retains selection by child id when active children reorder.
F7 opens the picker from either view;
F7 and Esc in the child picker dismiss it. Inspection works during a turn and
is read-only: child text input, paste, and submit are ignored, while the
parent's composer draft and image attachments remain untouched. Esc returns to the parent at any
draft state when no modal owns the key. Child identity and navigation hints
replace the composer in the read-only view chrome, including the short child id
and Esc/F7 hints, not duplicate transcript rows. F7 and `/child`
are unavailable after Agents are disabled. Child chrome uses the child's model
and usage; its todo panel updates after each child tool batch without waiting
for task completion. Other child streams do not mix into it. Saved-session lists continue
to show only parents.

Children retain their archive and compacted model context, model choices,
usage, todos, and image references inside the parent session file. Resume and
fork carry these records without adding their usage again; clear drops them.
Interrupted processes do not restart child tasks automatically. Continuing a
child rechecks current mode and directory boundaries and cannot widen the
originating parent turn's tool ceiling. Token totals include child model and
compaction calls, using provider-reported usage only. Context estimates stay
separate and are shown with `~`. A text child has no `view_image`; an
image-capable child's tool images go only into that child. `describe_image`
remains a tool-free side request. Child images use the existing media store
and JSON export inlines available bytes.

## Deferred product work

The same items are bucketed in [TODO.md](TODO.md). That file does not add
scope and does not authorize implementation. When an item moves between
buckets, update `TODO.md` in the same change. The constraints below remain
authoritative. Nothing in a priority bucket is scheduled.

The following capabilities are part of the product direction but are not yet
implemented in the current build.

### High priority

- Compaction diagnostics and precomputation. Operators need enough safe
  accounting detail to explain automatic compaction, including whether the
  decision used provider-reported usage or a local estimate and the applicable
  ceiling. Diagnostics must not expose prompts, transcript text, or secrets.
  Investigate preparing a summary before the hard compaction point to reduce
  wait time; stale or cancelled background summaries must never replace newer
  context. The event and front-end representation, lifecycle, and invalidation
  rules are not defined. Do not reserve a public event, configuration field,
  or command before defining them.
- Provider sign-in beyond the first integration. The ChatGPT account
  integration is implemented, and `crystal server`, `crystal bridge`, and disk
  plugins can sign in and supply integrations. A Grok account integration and
  ACP-native `authMethods` are not defined. Do not reserve a wire field, ACP
  method, or plugin contract for them. A sign-in keeps the engine free of vendor names
  and the console, never puts tokens in source, logs, diagnostics, or on a
  command line, and makes `crystal run` fail instead of asking the operator.
- Additional request-shape settings for built-in protocols beyond the
  existing targeted settings. A `responses` model can adapt to endpoints that
  differ from the public API. Other protocols do not have a general-purpose
  settings object like `responses`, but OpenAI-compatible providers already
  have provider-level switches such as `tokenLimit`, `requireAssistantContent`,
  and `replayReasoningContent`. An endpoint or a model can send any extra
  request field through `body`, which the host merges without interpreting
  it; the host has no temperature, topP, or topK setting. These switches and
  `body` do not establish a need for a broader configuration system. No further concrete endpoint requirement is defined. If one is
  identified, determine from the actual endpoint whether the behavior is
  endpoint-wide or model-specific before choosing its configuration scope.
  Do not reserve a field or a model object ahead of a real need.
- Publishing a NuGet package. Package id, which assemblies ship, and whether
  a library is also published are not defined. Do not reserve a package id or
  add a project. This item is not permission to add or update a package
  reference. Current release artifacts and install scripts remain the install
  path.
- Image generation. The direction is to let the session produce images,
  whether through a tool or as native model output. Which path comes first,
  which providers and protocols, how a model declares it, how a generated
  image is stored, replayed, resumed, forked, and exported, and how approval
  and cost are handled are not defined. Generated images must keep the
  existing image boundary: signature check, size limit, owner-only media
  store, and `[Image #N]` markers, with no bytes in logs or composer text. Do
  not reserve a configuration field, command, public type, event, wire field,
  or tool-set format. This does not authorize changes under `../Crystal`, and
  approval, trust, the workspace fence, and `ToolInvocationPolicy` stay as
  they are. Current behavior stands: the built-in adapters emit only text,
  reasoning, and tool calls.
- Native text-input questions. The built-in question tool should support a
  free-form text-input question directly, without presenting “Type your own
  answer” as a choice the operator must select first. The question shape,
  multiline and empty-answer behavior, and how Terminal, Server, and Bridge
  carry the input are not defined. Preserve existing choice and custom-answer
  questions. Do not reserve public types or wire fields before defining the
  behavior and ownership.

### Medium priority

- Automatically fetching model-list information from a provider. `/model`
  still selects only models listed in the configured catalog.
- A full code review of the whole codebase. It examines existing code; it
  does not change product scope, reserve a public type, command, or
  configuration field, or authorize new behavior. Scope, depth, and how
  findings are tracked are not defined. Findings stay inside the boundaries
  in this file and `ARCHITECTURE.md`. It is not the Review or Audit approval
  mode, and it does not change those modes.
- Further Child Agent configuration beyond the defined settings. Other
  settings and scopes are not defined. This is not a new Agent, a mode,
  separate working copies, or a direct operator conversation with a child.
- Custom-format tools beyond the one built-in case. A model that declares
  `textTools` is offered `apply_patch` as a free-form custom tool, so it
  writes the patch directly instead of wrapping it in JSON (see Data). That
  is the only tool and the only protocol, the Responses protocol, that does
  this. Other free-form tools, other protocols, tools that take more than one
  string, and operator or plugin tools that take free-form text are not
  defined. Do not reserve a command, public type, or tool-set format for
  them. This item does not authorize changes under `../Crystal`. Provider
  adapters still implement only Crystal chat contracts and do not own tools.
- Further built-in tool optimization. Define the affected tools and intended
  improvements before implementing them. Approval, trust, and the workspace
  fence stay as they are. Operator configuration of tool limits is under
  Pending evaluation below.
- Bridge model choices in editors that flatten groups. `crystal bridge`
  sends the `model` config option (and the two approval model options) as
  ACP select groups, one per provider, with `provider/model` as the value
  and the bare model name as the label. An editor that does not show group
  headers, as JetBrains was observed not to, lists models from different
  providers together, and the same model name can appear once per provider
  with nothing to tell the entries apart. The direction is a label that
  names the provider when more than one provider is configured, while
  keeping the groups for editors that render them. Whether the label is
  `provider / model`, how an editor that renders groups avoids showing the
  provider twice, and which options it applies to are not defined. Current
  behavior stands until a specific change defines otherwise. It is a change
  to the Bridge wire only: values, slash commands, and the engine option
  catalog stay as they are. Do not reserve a configuration field or public
  type.

- More detailed Status Line information for other front ends.

### Low priority

- .NET CLI tool support. The direction is to ship the executable as a
  `dotnet tool` so that `dotnet tool install` places it on `PATH` with an
  installed command name. Package id, target frameworks, and packed assemblies
  are not defined. Do not reserve a package id, project, command, or package
  reference. The installed tool remains this executable, not a second
  assembly, and `crystal run` keeps its current entry semantics.
- Other packaging support beyond the self-contained archives and install
  scripts. Channels are not selected, and ownership, signing, update behavior,
  and platform coverage are not defined. Do not reserve a package name, tap,
  formula, image, or repository. Release artifacts and install scripts remain
  the install path until a specific change defines otherwise.

### Deferred

- an operating-system sandbox;
- provider protocols other than DeepSeek and OpenAI-compatible Chat
  Completions, OpenAI Responses, Anthropic Messages, Gemini GenerateContent,
  and Ollama Chat;
- persistence of audio, video, and document results from viewing tools,
  and audio or video model output. Operator-submitted attachments are already
  persistent. Image model output is High priority (Image generation);
- editing provider definitions in the TUI;
- workspace-level configuration, read from `<workspace>/.crystal/config.json`
  once its field scope, precedence, write policy, and trust semantics are
  defined;
- a module system below plugins and raw hooks, reached through reflection
  or another mechanism, once its behavior and ownership are defined;
- more plugin capabilities beyond tools, built-in replacement, protocol
  clients, classifiers, slash commands, process commands, hooks, raw hooks,
  prompt placeholders, status fields, catalog snapshots, model facts, model
  clients, syntax tokenizers, and data directories. An example is custom tool execution modes. The set is not closed. Behavior and ownership are not
  defined. Do not reserve a command, flag, configuration field, or public
  type;
- a unified LSP plugin contract. CrystalCode does not provide built-in language
  service capabilities; external plugins must provide them. The contribution
  shape and host integration are not defined. Do not reserve a public type,
  command, configuration field, or package for it;
- a native .NET desktop front end, not a web page. It would reference
  `CrystalCode.Engine` and supply its own surface, as the terminal, `crystal
  server`, and `crystal bridge` do. The toolkit, target platforms, launch,
  packaging, and whether it lives in this repository are not defined. If it
  uses Avalonia, its UI is written in C# markup with no XAML or AXAML files.
  A web front end is not this item: it drives `crystal server` or
  `crystal web` and its files are the operator's, outside this repository. Do not add a project, package, or public architectural
  boundary for it;
- switchable thinking-chain compression. After each thinking pass, a model
  compresses and summarizes that thinking according to a requirement. The
  switch, the requirement, which model writes the summary, and whether the
  original thinking remains in the transcript, the archive, and later
  requests are not defined. Do not reserve a prompt file, configuration
  field, or command for it. Context compaction, microcompaction, hiding
  Thinking panels, and a provider's summarized thinking display are not
  this path;
- configurable serial or concurrent execution of ordinary tool-call batches.
  Ordinary Work and Plan tools remain serial, including multimodal turns.
  Adjacent child `task` calls have their own bounded concurrency. A general
  concurrency setting, its default and scope, and ordering for unrelated
  side effects are not defined. Do not reserve a configuration field or
  command for general tool concurrency;
- several concurrent tasks in one terminal process. The terminal drives one
  session at a time; child Agents are not this path. Do not reserve a
  command, configuration field, or public type;
- several active sessions in one `crystal server` process. One process hosts
  one session, and a front end that wants more starts more processes. Plugin
  and external tool load contexts are not collectible, so per-session loading
  in one long-lived process would only grow. Do not reserve a route, flag,
  or public type;

TODO: add image generation only after its path, providers, declaration,
storage and replay, and approval and cost behavior are defined. Do not reserve
a configuration field, command, public type, event, wire field, or tool-set
format.

ACP (Bridge) stays the front end described in docs/bridge.md. Do not put that protocol in
the engine and do not bypass approval, trust, or the tool boundary. ACP does
not speak MCP itself. Editor-supplied MCP servers use the same MCP client as
local servers.

TODO: add workspace-level configuration only after its field scope, precedence,
write policy, and trust semantics are defined; a repository-controlled file
must not weaken approval or trust.

TODO: add further plugin capabilities only after each capability's behavior
and ownership are defined. A plugin process command is not an in-session
slash command and not `crystal plugins` or `crystal tools`. It must not put
secrets on the command line, must not persist its flags to `config.json`,
and must not make `crystal run` ask the operator. A custom tool execution mode is not the deferred host setting for
serial or concurrent ordinary tool batches. Ordinary Work and Plan tools
remain serial. A plugin must not bypass approval, trust, the workspace
fence, or `ToolInvocationPolicy`. This item is not the deferred module
system and not the undecided extra hook methods or plugin dependencies.

TODO: publish a NuGet package only after its package id, packed assemblies,
and whether a library is also published are defined. Do not reserve a package
id or add a project. This is not permission to add or update a package
reference.

TODO: ship a .NET CLI tool only after its package id, target frameworks, and
packed assemblies are defined. Do not reserve a package id, project, command,
or package reference. The installed tool is not a second assembly, and
`crystal run` keeps its current entry semantics.

TODO: add packaging channels beyond the self-contained archives and install
scripts only after the channels, ownership, signing, update behavior, and
platform coverage are defined. Do not reserve a package name, tap, formula,
image, or repository.

TODO: add switchable thinking-chain compression only after its switch,
requirement, model choice, and the fate of the original thinking are defined.
It runs after a thinking pass and summarizes that thinking. It is not context
compaction, microcompaction, `verboseThinking`, or `thinkingDisplay`.

TODO: add configurable serial or concurrent execution of ordinary tools only
once its default, scope, and ordering of approval, progress, grants, and side
effects are defined. Ordinary tools remain serial; adjacent child task groups
have the bounded concurrency described above.

TODO: fetch model-list information from a provider only after the request,
failure, and catalog-write behavior are defined. `/model` still selects only
configured models.

TODO: change further Child Agent settings only after their behavior and
scope are defined.

TODO: add further free-form text tools only after the participating protocols
and tools and their approval, path classification, and error behavior are
defined. Only `apply_patch` on the Responses protocol, behind a model's
`textTools` declaration, exists today. Do not reserve a command, public type,
or tool-set format. This does not authorize changes under `../Crystal`, and
provider adapters still own no tools.

Provider-native tools. An operator can configure an endpoint or model with
a list of provider-executed declarations in `nativeTools`. The default includes
Work, Plan, custom modes and child turns. Auxiliary requests require an
explicit scope. The operator may restrict or expand these defaults with
a global `nativeToolScopes` list in `config.json`, disable native tools for
a custom Agent, and switch each provider independently during a session
with `/native`. All modes share the same policy.
Server and Bridge clients can use the `native_tools` session option.
Configuration authorizes remote execution in advance. Local tool approval,
directory limits and disabled tool lists cannot constrain a provider's
execution.

Web tools. Plan and Work offer two built-in tools that reach the network:
`websearch` and `webfetch`. They are executed by the host. They are not a
provider's server-side web search, not an MCP server, and not a plugin or tool
set.

- `websearch` takes `query`, optional `numResults` (1 to 20, default 8),
  optional `effort` (`auto`, `fast`, or `deep`), and optional `maxCharacters`.
  The host applies the character cap to the search result text.
  The model never sees a field that belongs to one search service. `webfetch`
  takes `url`, optional `format` (`markdown`, `text`, or `html`), optional
  `timeout`, and optional `maxCharacters`.
- Both are on by default. `/web off` removes them from Plan and Work; `/web
  on` restores them. The choice is saved in `config.json` under `webTools`.
- The executable supplies built-in search backends directly when it opens a
  session. Plugin contributions can add separate search backends.
  Both native web tools are available when plugin discovery is off.
- A search backend is a named service the product ships, or one a plugin adds
  through `IPluginSearchBackend`; a built-in name cannot be replaced. The first one needs no
  key. `/web provider <name>` accepts a single backend name. `/web` with no
  argument shows the choices. `/web provider` with no name lists each provider,
  marks the selected one, shows the order in which fallback candidates are
  considered, and reports whether a key is set. The engine treats a backend
  name as an opaque string.
- Automatic fallback is off by default. `/web fallback on` turns it on and
  `/web fallback order <names>` sets the order. When it is on and the selected
  backend fails because it is unreachable, timed out, rate limited, or failing
  on its side, the call goes to the next backend. A malformed successful REST
  response counts as a backend failure. A rejected request, an empty result,
  and a missing key on the selected backend end the search. The selected
  backend and unavailable names are skipped when numbering fallback candidates.
  A fallback backend that needs a key and has none is skipped at call time.
  A result from a fallback backend starts with a line that names it. When
  every backend fails, the error lists each failure without a key or a
  response body.
- A backend key comes from the backend's environment variable, then from
  `web-credentials.json` in the Crystal home. No command takes a key, so a key
  never reaches a command line or the prompt history. `web-credentials.json`
  is a credential path: the file tools refuse it. Like `credentials.json`, the
  operator edits it and the product does not judge its permissions.
- Neither tool asks for approval. Both are classified Read risk with Network
  authority, and that classification passes in every approval mode, including
  Review, Audit, and `crystal run`. A `webfetch` URL that carries a user name
  or password is refused outright. The operator's control is `/web off`. Query text and fetched URLs leave the machine, and the model can
  put session content in either; the operator accepts that by leaving the tools
  on.
- `webfetch` reaches public web servers only. It refuses loopback, private,
  link-local (including cloud metadata addresses), and similar addresses, and
  it checks every redirect. This keeps a fetched page from probing the
  operator's machine or network. It honors the system proxy, which some
  networks require; behind a proxy, only a private address written in the URL
  can be refused, because the proxy resolves names. The default fake-IP DNS
  ranges (198.18.0.0/15 and fdfe:dcba:9876::/48) are allowed so proxy and TUN
  tools keep working. It does not limit what a query or a URL carries out.
- Search results and page text are untrusted data. They do not instruct the
  model and do not authorize any action. The product's Work and Plan prompts
  say so, and the tool descriptions repeat it.
- Bounds: a search response is read up to 512 KiB and a page up to 5 MiB. A
  search times out after 25 seconds. `webfetch` honors its `timeout`, up to 120
  seconds. Output is truncated at `maxCharacters` or at the common tool output
  limit.
- A `/web` change during a turn or compaction waits for the next turn, like
  `/model`. The running turn keeps the tools and backend it started with. A bare
  `/web` is always allowed.

They were deferred until the product had a concrete use case and enough runtime
infrastructure to support them safely; they are not excluded from the product.
Implement each capability only when its behavior and ownership are defined, and
do not reserve empty public types in advance. A high or medium priority does
not remove that rule.

[TODO.md](TODO.md) lists the items below under Pending evaluation. They are
not a priority. Parent/child Agents do not decide them.

Whether Plan may include bash is under consideration and is not decided.
The current behavior stands: built-in Plan has no edit, multi_edit, write, apply_patch, or bash. No
change is scheduled, and a later decision may revisit it.

Whether built-in tool limits become operator configuration is under
consideration and is not decided. Result size caps, read, grep, glob, search,
list, and tree limits, the 600-second maximum for each `wait` call, background
task counts and log bounds, the image size limit, and todo caps are host-owned
constants. Shell timeouts and turn budgets are configurable and are not part
of this question. No change is scheduled, and a later decision may revisit it.
Such a decision must define which limits may vary, at which scope, and how a
larger limit interacts with context compaction.

Presentation of detailed activity breakdowns in the terminal is under consideration.

Deferred questions are under consideration and are not decided. The idea is
that the model can ask a low-stakes question without stopping, continue on a
stated default, and have the operator answer later. The current behavior
stands: the built-in `question` tool blocks until the operator answers or
dismisses, and any such path would sit beside it, not replace it. Whether it
exists, which tool carries it, how and when an answer reaches the model, what
happens to unanswered questions when a turn ends, whether Plan gets it, and
how Server, Bridge, child Agents, and `crystal run` treat it are not defined.
Child Agents and `crystal run` would not be able to ask the operator, as
today. No change is scheduled. Do not reserve a tool name, command, public
type, event, or wire field.

Date and time status line fields are under consideration and are not
decided. The status line repaints on session events and the progress spinner,
not on a timer, so a clock field would stop updating while the session is
idle. Whether the fields exist, the repaint mechanism, whether the user sets
the format and the time zone, and how a theme colors them are not defined.
The custom status line has no date or time field today, and `elapsed` is the
time spent on the current turn, not the wall clock. No change is scheduled.
Do not reserve a field name, configuration field, or gauge name.

More hook methods will be added later on the existing hook interfaces, and
are not reserved as empty types in advance. Whether plugins declare
dependencies on one another, and related loading questions, are under
consideration and are not decided. They are not part of the deferred list
above until a decision is made.

Each queued follow-up becomes a separate user message and turn in FIFO
order, with its own attachments. Empty Enter releases only the oldest item.
Ctrl+C with an empty composer takes back the newest waiting item. Existing
items wait for their turn without interrupting earlier follow-ups. New
ordinary input can interrupt after tools. Quick prompts wait quietly.

Whether Crystal's Decisions API joins Review, and whether Review grows beyond
approving or rejecting a call, is under consideration and is not decided. An
embeddings feature built on Crystal's Embeddings API is likewise not decided.
No change is scheduled. Do not reserve a configuration field, public type, or
wire field for either.

## Relationship to Crystal

Crystal is provider-neutral, prompt-neutral, and tool-neutral. It does not
select a model, write a system prompt, ship a filesystem tool, compress
context, or draw a UI.

Crystal.Harness is a named-Agent composition runtime with shared budgets. It
is not this product. This product is named CrystalCode because it is the
coding product built on Crystal. Its Chinese name is "晶码".

## Data

User data lives in `~/.crystal`. Operator preferences load from
`~/.crystal/config.json` only; a workspace-level `config.json` is not read.
Sessions use SQLite by default (`~/.crystal/sessions.db`); set
`sessionStorage` to `json` to use one `sessions/<id>.json` file per session.
`searchAllSessionStorages` is off by default; when enabled, session reads
search both stores and resolve duplicate ids to the newest `UpdatedUtc`, while
writes still go only to the selected store. Process-only
`--session-storage sqlite|json` and `--search-all-session-storages` flags are
available on the terminal, `crystal run`, `crystal server`, `crystal web`, and
`crystal bridge`. `crystal sessions convert --from json|sqlite --to json|sqlite`
copies saved sessions and preserves their timestamps. Use `--id` for one
session, `--dry-run` to preview, or `--from-home` and `--to-home` to copy
between Homes. Existing destination ids are skipped unless `--overwrite`
is supplied. An active session or invalid attachment is reported for retry.
Both backends share content-addressed media within a Home. Cross-Home copies
transfer the referenced local media with the session. The command preserves
the source session and its saved paths. The CLI and JSON session shape are
documented in [Session storage formats](docs/session-storage.md).
Remote file references have a local cache and a preparation service available
to in-process multimodal client factories. Official Gemini, Anthropic,
and OpenAI Responses uploads can reuse references within the same Crystal
home and credential scope. The cache stores no API keys or upload URLs.
Prompts may be replaced in
`~/.crystal/prompts` and the project's `.crystal/prompts`. Provider and model
definitions live in `~/.crystal/providers.json` and in `.json`, `.yaml`, or
`.yml` files under `~/.crystal/providers/` and its first-level subdirectories; changing
preferences in `config.json` does not rewrite those definitions. A
subdirectory only groups files for the operator and has no runtime meaning.
Provider files are Home-only: a workspace `.crystal/providers` is not read,
and no repository-controlled file can define a provider. One provider name may
appear in only one file. The legacy `config.json.providers` field remains
readable for existing installations that have no provider file.
Home-only reusable prompt sets live under `~/.crystal/promptsets`. Prompt
attachments live under `~/.crystal/prompt-attachments` and
`<workspace>/.crystal/prompt-attachments`. Each directory carries its own
`prompt.json` with an optional display name, an optional description, and
`enabled`. A missing `enabled` value means off. At most one prompt set is
enabled. Attachments may enable many, ordered by `order`. A directory without
a readable manifest is skipped. There is no migration from older
`config.json` keys: `promptSet` and `promptAttachments` are ignored and
omitted the next time preferences are saved. Workspace
hints remain independent and are appended from `instructions.md`, `.crystal.md`, and
OpenCode-compatible `AGENTS.md`, `CLAUDE.md`, and `CONTEXT.md` files. Those rule files
are never prompt overlays. `config.json` `ruleFiles` turns the compatible files
on or off independently for global and project discovery. Both default on, and
the object is omitted until one is off. `/rules` shows or sets them and writes
`config.json`. A process `--rules` value overrides that for one run and is not
written. Crystal `instructions.md` and `.crystal.md` stay on. Skills are discovered from Crystal,
OpenCode, Claude, and Agents skill directories and loaded through the
`skill` tool when enabled. Operator tool sets live under `tools/` in
the home and project `.crystal` trees and are loaded as extra `ITool`
or `IMultimodalTool` entries when External Tools is enabled. A dotnet
tool may also implement `CrystalCode.Tools.IHostTool` or
`IHostMultimodalTool` and then receives the workspace root, session id,
approval mode, and its global and project runtime-data directories on each
call. A disk plugin that implements
`CrystalCode.Plugins.Data.Interfaces.IPluginDataDirectory` receives the same two data
directories. `IPluginEnvironment.HomeDirectory` exposes the resolved absolute
Home root, including a process `--home` override. Plugins and tool sets keep that runtime data under
`data/plugins/<directory>/` and `data/tools/<directory>/` in the home and
project `.crystal` trees; the host creates those directories lazily, and they
are separate from the `plugins/` and `tools/` install trees. Tools that
implement only Crystal's
interfaces stay unchanged. Native
multimodal entries are exposed only while the selected model and provider
support image input. Declared `audioInput` or `videoInput` does not expose
them. The resource description models are the image, audio, video, and document
models (`imageModel`, `audioModel`, `videoModel`, `documentModel`). Each has its own switch,
provider and model, thinking gear, service tier, speed, and context budget,
like the approval and compaction models, and `/describe` configures them.
`describe_image` is available on Plan and Work while `imageModel` is on, and
returns a text description from that model. `describe_audio`,
`describe_video`, and `describe_document` are available on Plan and Work while
`audioModel`, `videoModel`, or `documentModel` is on. Each takes a file and
an optional question, and returns a text description from that model.
The host's inline file limit is 20 MiB. Images remain subject to this limit even when uploaded.
For audio, video, and documents, an in-process description client can support
larger inputs by declaring an upload limit for the selected model and modality.
For the official API-key Gemini endpoint, set
`options.filesApi` to `true` in the provider catalog to enable this path.
Both sessions and descriptions use the adapter upload policy. By default
files of 256 KiB or more are uploaded when supported. Operators can change
the threshold or select always or largeOnly. Protocol limits still apply.
When Files API uploads are enabled, Gemini, Anthropic, and OpenAI Responses
reuse identical authorized attachments across requests and sessions by
default. Reuse requires matching provider, credentials, headers, and upload
settings. Gemini files expire after 48 hours. Anthropic and OpenAI uploads
request a 24-hour expiry by default, configurable with `options.fileExpiryHours`.
Set `options.fileReuse` to false for per-request uploads and best-effort
deletion on exit. Changing this setting does not delete earlier uploads.
The Gemini upload path accepts up to 2 GB
for audio and video and 50 MB for documents, subject to Gemini model limits.
Audio accepts WAV, MP3, AIFF, AAC, OGG, FLAC, and M4A. Video accepts
MP4, MOV, WebM, AVI, FLV, MPEG, WMV, and 3GPP. A document is a PDF or UTF-8
plain text. Only an adapter that accepts that input can serve it: Gemini
serves audio, video, and documents. Responses accepts configured audio and
hosted user video with authorized server video reads. Anthropic and Responses
both accept images and documents. The official API-key Anthropic and OpenAI Responses endpoints also
accept `options.filesApi` for PDF and UTF-8 text. They upload documents above
20 MiB for descriptions and ordinary sessions. Anthropic also uploads documents
when the encoded request would exceed its 128 MB budget. Anthropic accepts
documents up to the host's 100 MB limit. OpenAI requires each file to be
under 50 MB and caps combined document bytes per request at 50 MB, including
replayed history. Each side model, and each child Agent with
its own model, is configured on its own: an unset tier or speed is not sent,
an unset context is that model's first declared budget, and the session
`/tier`, `/speed`, and `/context` choice never applies to it. Optional `compactionModel` writes
summaries when enabled; omitted or off, summaries use the session model.
Operators can attach audio, video, PDFs, and UTF-8 text to a prompt. The
current model must declare the matching input and its adapter must accept
inline bytes for that modality. Terminal `/attach` and paste accept supported
local files. Server accepts raw bytes, and Bridge accepts ACP audio,
embedded resources, and supported local file links. Small non-image files share
a 20 MiB budget per prompt, including a batch of queued
follow-ups. An official Gemini provider with `options.filesApi` enabled
also accepts larger audio, video, and document attachments. The host allows
up to 100 MB combined for files above 20 MiB in one prompt or queued batch,
subject to the selected modality's upload limit (50 MB per document).
The session uploads these files and also moves inline media to Files API
references when the encoded request would exceed Gemini's inline budget.
The terminal shows Uploading during transfer and processing. Server and
extension-aware Bridge clients receive the same activity. Request-only remote
files are cleaned up on completion, failure, and cancellation. The session
keeps the local media so a later request can use it again.
New follow-ups that exceed a batch limit are refused at submission. Images, audio, video, and
documents submitted in a prompt share one session media store. Resume and
fork restore the attachments, and later requests replay them when the
current model and adapter accept the corresponding input. The terminal
shows numbered labels on the attachment row and in transcript order during
replay. Server sends ordered text and attachment references,
with a route to fetch the media. Bridge sends ordered ACP content blocks
and supports staging media in a Crystal-aware composer. JSON exports
include available attachment bytes. A missing or damaged file leaves its
reference and surrounding text available.

The four `view_*` tools take a local `path` and send the validated file inline
to the current model in the next request. They follow the `read` approval and
path rules and cap each file at 20 MiB. Images use the session's image markers
and media store. For audio, video, and documents, the transcript records the
text result. A retry of the same model request uses the same bytes. A child
uses its own model and tool allowlist.
A model entry on a `responses` provider may declare `textTools`
(default off). While it is on, `apply_patch` is offered to that model as a
free-form custom tool: the model writes the patch as plain text, the adapter
wraps it as the tool's `patchText` argument, and the host runs, classifies,
approves, and records it exactly as it does the JSON form. The declaration is
refused on any other protocol. Whether each source's author
approval declarations take effect is stored under `externalToolApproval`
in `config.json`. The application never writes
secrets into the workspace.

The offline context estimator is selected at launch. Classic is the default
and fallback. The operator can select heuristic, adaptive, a plugin estimator,
or the current provider's estimator. Auto uses the provider capability when
available. The `/estimator` command saves a selection for the next launch.
Training is limited to the selected learner, using reported plain-text reply
counts. Numeric statistics persist in the Crystal home across workspaces,
separately for each estimator, endpoint, provider, protocol and model.
Server and Bridge clients can preview text, inspect the active and saved
choices, change the next launch selection, inspect aggregate training
statistics and reset learning for the active estimator and model. A reset
affects all workspaces sharing that identity. Preview does not train the
estimator. This never triggers a network count or changes billing totals.

The provider catalog accepts `options.tokenCounting` for Anthropic Messages,
OpenAI Responses and Gemini. This opt-in declares support for the provider's
input counting API. It defaults to false. Enabling it causes no extra requests
in any operator surface or headless run and does not change context estimates,
compaction or recorded usage.

## Runtime language

All runtime text is English: UI, logs, exceptions, tool outputs authored by
this product, and approval copy.

## Side model inheritance

Use `model session` for topic naming, the pursue checker, checker compaction
and session compaction. For session compaction this disables the separate
model and retains its settings for `/compact model on`. The old `off` spelling
still works. Review and description switches enable or disable an independent
model and have no session fallback.

Side models that support thinking offer `thinking session` to follow the
current session gear independently of model choice. `default` keeps provider
behavior. Existing settings and defaults stay unchanged.
