# Agent Instructions

These instructions apply to the entire repository.

## Required reading

Read these documents before changing production code:

1. BUSINESS.md defines the product boundary and terminology.
2. ARCHITECTURE.md defines component ownership and runtime semantics.
3. STANDARDS.md defines coding, dependency, and verification rules.
4. TODO.md buckets deferred, priority, and undecided work. It does not change
   product scope. BUSINESS.md remains authoritative.

When a design decision changes, update the relevant document in the same
change. Implementation must never become the only source of truth. A move
between TODO.md buckets is a design decision.

## Product

CrystalCode is a production coding TUI. The terminal, `crystal server`,
`crystal web`, and
`crystal bridge` are the operator surfaces. `crystal server` serves one
session over HTTP to
separate front ends (see [docs/server.md](docs/server.md)); those front ends
are not part of this repository. `crystal bridge` serves one session to an
Agent Client Protocol (ACP) editor over stdio (see
[docs/bridge.md](docs/bridge.md)). `crystal run` is the headless entry for one task. It
is not an operator surface: anything that would ask the operator is
denied. Do not put secrets on its command line, and do not persist its
flags to `config.json`. It is not a Crystal demo and not a replacement
for Crystal.

Crystal is a sibling library at `../Crystal`. Consume it. Do not modify it.

CrystalDebugger at `../CrystalDebugger` is a reference for tool and turn
semantics. Do not copy its Demo UI into this product.

## Non-negotiable invariants

- Do not change files under `../Crystal`.
- Do not add, remove, or update NuGet packages without explicit user approval.
- Runtime text is plain English. No emoji in exceptions, logs, or UI chrome.
- Secrets never appear in source, logs, diagnostics, or commit contents.
- Crystal remains prompt-neutral. Every model-bound string this product sends
  is authored here: system prompts, compaction summaries, rejection text, and
  tool exception mapping. Operators may replace Work, Plan, Review, the Review
  user turn, extended approval system and user text, topic naming, compaction,
  and image, audio, video, and document description via
  `~/.crystal/prompts`, a selected prompt set, and `<workspace>/.crystal/prompts`.
  The file stems are `work`, `plan`, `review`, `review.user`,
  `review.extended`, `review.extended.user`, `topic`, `pursue.system`,
  `pursue.user`, `pursue.continue`, `compaction.system`, `compaction.user`,
  `image.system`, `image.user`, `audio.system`, `audio.user`, `video.system`,
  `video.user`, `document.system`, and `document.user`.
  The image, audio, video, and document stems also accept prompt attachments.
  Built-in child Agents add `agents/general`, `agents/work`, and `agents/plan`
  under those same prompt, prompt-set, and prompt-attachment directories.
  `AGENTS.md` and
  `CLAUDE.md` are OpenCode-compatible instructions that append; they do
  not replace those prompts. Do not invent prompt file names beyond that list.
  A custom mode's `modes/<name>/prompt.md` is that mode's own body, not a
  named prompt overlay, and prompt sets, overrides, and attachments never edit it.
- Provider adapters implement only Crystal chat contracts. They do not own
  tools, prompts, UI, or `~/.crystal` layout.
- `CrystalCode.Engine` is front-end neutral. It must not reference
  Spectre.Console, Terminal.Gui, `CrystalCode.Display`, or the executable,
  and it must not touch the console. Everything a front end needs arrives as
  a `SessionEvent` or flows through `SessionFrontEnd`. Terminal behavior
  belongs in `CrystalCode`; frame and composer behavior in
  `CrystalCode.Display`. Do not fork engine logic into a front end.
  If a later desktop front end uses Avalonia, write its UI in C# markup.
  Do not add XAML or AXAML files. Launch logic lives in
  `CrystalCode.Engine.Launch`; a front end maps its own command line onto
  `SessionLaunchOptions` and does not copy override, trust, or resume code.
- `CrystalCode.Server` is a front end like the terminal. It holds no product
  logic and contains no HTML, script, or style: `crystal web` serves only
  files the operator puts in `~/.crystal/web`, fixes the API under `/api`,
  and exposes the public `/config` route; no option may move that prefix.
  It does not reference `CrystalCode.Display`, Spectre.Console,
  Terminal.Gui, the executable, or `System.Console`, and writes every wire
  field explicitly; it never serializes an engine record by reflection. Its
  protocol carries no version identifier. One process hosts one active
  session. A new `CodingSession` member, `SessionEvent`, Crystal stream
  event, or `SessionVerb` must be mapped in the server; the parity tests in
  `CrystalCode.Server.Tests` fail until it is.
- `CrystalCode.Bridge` is the ACP front end. It references
  `CrystalCode.Engine` only and no package, holds no product logic, and
  writes every wire field explicitly. Stdout belongs to the protocol: the
  executable hands Bridge the raw stream and points `Console.Out` at stderr
  first. One process hosts one active session. Its own fields go under
  `_meta.crystal`, never at the root of an ACP type, and it never sends
  `-32000`. A new `CodingSession` member, `SessionEvent`, or Crystal stream
  event must be mapped or listed with a reason in Bridge; the parity tests in
  `CrystalCode.Bridge.Tests` fail until it is. A non-schema update,
  notification, or session id goes only to a client that opted in under
  `clientCapabilities._meta.crystal`.
- Public data values are immutable. One type per file. File-scoped namespaces.
- No top-level statements. Explicit `Program.Main`.

## Change rules

- Ask before adding a project, a public architectural boundary, or a new
  provider family. `CrystalCode.Server` and `CrystalCode.Server.Tests` are
  projects with the ownership in ARCHITECTURE.md, and so are
  `CrystalCode.Bridge` and `CrystalCode.Bridge.Tests`. Microsoft-published
  ASP.NET Core packages are approved for `CrystalCode.Server`.
  `CrystalCode.Platform` is deferred; do not add that
  project. Extra first-party tools and protocols go through
  `IPlugin` / `PluginRegistry`. Operator plugins load from `plugins/`
  through `CrystalCode.Plugins` (`PluginCatalog`), one load context per
  plugin. Do not load `CrystalCode.Engine` into that context. Operator
  tools go through tool sets under `~/.crystal/tools` and
  `<workspace>/.crystal/tools` (`ExternalCatalog`). Dotnet tool sets load
  class libraries from the set directory only.
- Keep assembly ownership consistent with ARCHITECTURE.md.
- Write, edit, read, list, tree, glob, grep, and search of paths outside the workspace
  includes session-authorized directories. Outside Full mode, explicit read-only
  writes are rejected before grants or review, and unlisted outside paths require
  approval (the Review model in Review or Audit, otherwise the operator).
  Full auto-passes all tool calls and bypasses directory access restrictions,
  including outside paths and session read-only directories. Credential paths
  remain prohibited. When Skills is enabled, any path inside a Skills search
  directory (`skill` / `skills` trees) auto-passes. These rules are not a shell
  or extension sandbox.
- Approval decisions go through `Crystal.Tools.ToolInvocationPolicy`. Do not
  invoke side-effect tools by bypassing the executor.
- Context compaction is owned here. Crystal will not truncate or summarize.
- Do not perform repository history operations unless explicitly requested.

## Verification

While developing, run the narrowest relevant build. Before handoff:

```bash
dotnet build CrystalCode.sln
dotnet test CrystalCode.sln
```
