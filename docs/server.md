# crystal server

`crystal server` is a second operator surface beside the terminal. An operator,
or a wrapper program such as a desktop application, starts it in a workspace.
Separate front ends, for example a web page or a desktop program, then connect
to it over HTTP and drive the session. Those front ends are not part of this
repository. `crystal web` is the same server with the operator's own web front
end served next to it; see [Web mode](#web-mode).

The server is in this build. It uses these engine pieces, which any other
front end can use too:

- `CrystalCode.Engine.Launch` (`SessionLauncher`, `SessionLaunchOptions`,
  `SessionLaunchOverrides`, `SessionLaunchAccess`): the launch path the
  terminal and `crystal run` also use.
- `SessionRunner`: the serialized input loop. `crystal run` uses it too.
- `SessionState`: the front-end-neutral reducer that produces
  `SessionSnapshot`. `ChildSessionFold` is shared with the terminal's child
  projection.
- `CodingSession.BeginOrigin` and `SessionEvent.Origin`: events a client's
  request produced carry that client's id. Draft attachments and recalled
  messages belong to the origin that made them.
- Plain-data report events: `ToolsListed` carries a `ToolCatalogReport` and
  `HelpRequested` carries `SlashCompletion` values.
- `CodingSession.TryAttachImage`, `TryGetImage`, `TryExport`, and the
  structured `SessionClosure` from `CloseAsync`.

## Shape

- One process hosts one active `CodingSession`. `/clear`, `/resume`, `/fork`,
  `/cd`, and `/space` replace or move that session inside the process, exactly
  as in the terminal. A front end that wants several sessions starts several
  processes.
- The server is a front end that implements `SessionFrontEnd`. It holds no
  product logic. Approval, trust, the workspace fence, and
  `ToolInvocationPolicy` stay where they are. The server only carries their
  questions to a connected client.
- Every engine capability is reachable: every slash command, every
  `CodingSession` operation a front end calls, every `SessionFrontEnd`
  contract, and every `SessionEvent`. What a slash command lists as text
  (sessions, models, options, Agents, skills, MCP servers, plugins, and
  background tasks) is also a structured `GET` route.
- The protocol carries no version identifier in routes, headers, or fields.
  It is not a public web API. It follows the build: a wrapper knows which
  executable it started, and `GET /info` reports the build identity.
- Front ends probe `GET /info` instead of a version. These fields keep their
  names: `product`, `build`, `state`, `startedUtc`, `scope`, `authentication`,
  `operations`, `sessionCategories`, `eventTypes`, `interactionKinds`, and `slashCommands`. New
  fields and list entries may change as the protocol follows the build.
  A test fixes the discovery fields.
- `startedUtc` in `GET /health` and `GET /info` is when this server process
  started. It does not change while the process runs, including across
  `/clear` and `/resume`, so a client that sees a different value has reached
  a new process and should load `GET /snapshot` again instead of continuing
  from its last event sequence. It is not the session's creation time, which
  `/status` reports.

## Projects

| Project | Owns |
| :--- | :--- |
| `CrystalCode.Server` | ASP.NET Core Minimal API endpoints and server-sent events on Kestrel (`Endpoints`), authentication, scopes, and Host and Origin checks (`Security`), the wire mapping (`Wire`), the event log (`Events`), the interaction broker (`Interactions`), and the host that wires `SessionRunner` to HTTP (`Hosting`). References `CrystalCode.Engine` and the `Microsoft.AspNetCore.App` shared framework. It does not reference `CrystalCode.Display`, Spectre.Console, Terminal.Gui, the executable, or `System.Console`. |
| `CrystalCode.Server.Tests` | Tests against a real Kestrel listener on a loopback port chosen by the OS, driven by a scripted model. |
| `CrystalCode` | `Commands/ServerCommand`, `ServerSettings`, `ServerTokenSource`, and `ShutdownSignals` parse the command line, resolve the token, map signals, and hand off to `CrystalCode.Server`. |

The server owns the wire shape. `WireWriter` and `WireEvents` write every
field explicitly with `Utf8JsonWriter`. Engine records, Crystal chat types,
and plugin interfaces are never serialized by reflection, so settings,
provider definitions, opaque reasoning state, and attachment bytes cannot reach a
client by accident.

## Command line

```text
crystal server [session launch options] [-w|--workspace <PATH>] [-r|--resume [TARGET]]
               [--listen <HOST:PORT>] [--socket <PATH>] [--api-base <PATH>]
               [--tls-cert <PATH> --tls-key <PATH>]
               [--auth token|none] [--token-file <PATH>] [--token-stdin]
               [--allow-host <HOST>]... [--allow-origin <ORIGIN>]...
               [--expose-header <NAME>]... [--allow-private-network]
               [--exit-on-stdin-close]
```

- Session launch options are the same set `crystal` accepts. Like every
  launch flag they shape this process only and are not written to
  `config.json` or `prompt.json`.
- `--listen` defaults to `127.0.0.1:0`. Port `0` picks a free port. The host
  is an IP address or `localhost`; `0.0.0.0` and `[::]` listen on every
  interface.
- `--socket` listens on a Unix domain socket with mode `0600` instead of TCP.
  It cannot be combined with TLS.
- `--api-base <PATH>` (or `server.apiBase`) serves every route under a path
  prefix, so `GET /health` becomes `GET <PATH>/health`. The value is `/` or an
  absolute path such as `/api`; a trailing slash is dropped, and a query,
  fragment, empty segment, `.` or `..` segment, or any of `{ } % * \` is
  rejected. It defaults to `/`. The command-line value replaces the config
  value. Paths outside the prefix return 404, so the root stays free for
  other content. The prefix is not part of `url`; the `listening` line, the
  discovery file, and the startup summary add `apiBase` when it is set. All
  routes in this document are written relative to it.
- `--space` uses the operator space, as on `crystal run`, and cannot be
  combined with `--workspace`.
- `--exit-on-stdin-close` ends the server when the wrapper closes stdin. It
  is ignored with `--token-stdin`, which reads the token from stdin.
- A TLS private key password comes from `CRYSTAL_SERVER_TLS_PASSWORD`, never
  from the command line.
- No secret is a command flag.

## Web mode

`crystal web` serves the same session and the same API as `crystal server`,
and also serves a web front end that the operator provides. The server holds
no HTML, script, or style of its own.

```text
crystal web [every crystal server option except --api-base] [--spa-fallback on|off]
```

- The front end is the directory `web/` in the Crystal home, normally
  `~/.crystal/web`. `--home` and `CRYSTAL_HOME` move it. Crystal never creates
  the directory, writes into it, or ships a file for it. `index.html` is the
  entry page.
- The API prefix is fixed to `/api`. There is no `--api-base`, and
  `server.apiBase` in `config.json` does not apply to `crystal web`. Every
  route in this document lives under `/api`: `GET /api/health`,
  `POST /api/input`, `GET /api/events`, and so on. An unknown path under
  `/api` is a 404 problem response and never falls through to a file.
- `GET /config` is at the root, never under `/api`, and needs no token, because
  a page reads it before it can have one. It answers with
  `Cache-Control: no-store`:

  ```json
  {"product":"crystal-code","apiBase":"/api","authentication":true}
  ```

  It names only what a front end needs to start: `product`, `apiBase`, and
  `authentication`. It carries no token, path, workspace, or build detail.
  New fields may be added; a name is not changed or removed. `crystal server`
  has no `/config`.
- Files and `/config` need no token; only `/api` does. Authentication, scopes,
  tickets, and the failure limit apply to `/api` exactly as in
  `crystal server`. The Host check applies to every path.
- Origin: the page's own origin (`scheme://host[:port]` equal to the request's
  scheme and Host) is allowed without an entry, because a browser sends it on
  same-origin `POST` and stream requests. Any other origin needs
  `--allow-origin` or `server.allowOrigins`, exactly as in `crystal server`.
  The default is never `*`. Behind a proxy that changes the scheme or Host,
  list the public origin.
- Files are read through ASP.NET Core's `PhysicalFileProvider` rooted at
  `web/`. A request cannot leave that root: `..`, encoded and double-encoded
  dots and separators, backslashes, and NUL are never resolved to a file
  outside it, and a test sends them byte for byte. Dot-prefixed, hidden, and
  system files (`.env`, `.git/`) are never served. A symbolic link inside
  `web/` is followed, so the operator decides what `web/` contains. Only `GET`
  and `HEAD` read files. A file with an extension the framework does not know
  is a 404. Responses carry `X-Content-Type-Options: nosniff` and
  `Cache-Control: no-cache`.
- `/` and a directory path with a trailing slash serve that directory's
  `index.html`. A file in `web/` never shadows `/api` or `/config`.
- SPA fallback: a path with no file and no extension answers `index.html`, so a
  front end router works. A path with an extension and no file is a 404.
  `--spa-fallback on|off` overrides `web.spaFallback` in `config.json`
  (default `true`) for one process. The command line never writes it.
- If `web/` does not exist, or has no `index.html`, the server still starts and
  serves `/api` and `/config`, prints a warning on stderr, and answers file
  requests with 404.
- `--listen`, `--socket`, TLS, `--auth`, the token sources, `--allow-host`,
  `--allow-origin`, `--expose-header`, `--allow-private-network`,
  `--exit-on-stdin-close`, the session launch options, the discovery file, and
  the `listening` line behave as in `crystal server`. The `listening` line,
  the discovery file, and the startup summary add `apiBase` (`/api`), and the
  summary adds the `Web` directory.

## Startup

The server moves through `starting`, `awaiting_operator`, `ready`,
`closing`, or `failed`. It reports the state in `GET /health`, `GET /info`,
and the `server.state` event.

- The listener starts first, so clients can connect before the session
  exists. Requests that need the session return 503 until it is ready.
- Launch uses `SessionLauncher`, the same path as the terminal. When the
  workspace needs trust (the `workspaceTrust` switch applies) or `--resume`
  needs a choice, the state is `awaiting_operator` and the question is an
  interaction. A declined trust or session choice, or an invalid launch,
  sets `failed`, prints the reason on stderr, and exits with code 1.
- A saved session that another process has open cannot be resumed. The
  server enters the `failed` state with `Session is already open  <id>`, and
  `/resume` of such a session reports the same text and keeps the current one.
- Once listening, the server writes one JSON line to stdout for a wrapper:

  ```json
  {"event":"listening","url":"http://127.0.0.1:52144","pid":4242,"workspace":"/repo","discovery":"/home/me/.crystal/server/4242.json"}
  ```

  The line never carries a token. While the server runs it is the only line
  on stdout; the `stopped` line (see Shutdown) is the other.
- On stderr, for the operator, it then prints a summary: server URL, listen
  address, port, workspace, auth mode, the token (only a generated token, and
  only when stderr is a terminal; otherwise where to find it), the discovery
  file, the pid, and `Ctrl+C stops the server.` It also prints
  `Waiting for a client to answer a startup question`, `Session ready`,
  `Stopping  <reason>`, `Session saved  <id>`, and `Server stopped` as they
  happen.
- It writes the discovery file `~/.crystal/server/<pid>.json` with owner-only
  permissions in an owner-only directory: url, pid, workspace, build
  identity, and the token when the server generated it. The session id is not
  in the file because `/clear`, `/resume`, and `/fork` change it; read
  `GET /info`. The file is deleted on exit. A file left by a crashed process
  names a dead pid.

## Authentication

- `--auth token` is the default on every listener, including loopback and a
  Unix socket, because other local processes and browser pages can reach
  loopback.
- Token sources, first match wins: `CRYSTAL_SERVER_TOKEN`, `--token-file`
  (an owner-only file), `--token-stdin` (one line), otherwise a generated
  256-bit random token written to the discovery file and printed on stderr
  only when stderr is a terminal. A supplied token has at least 16
  characters. Tokens never appear in arguments, the listening line, or logs.
  Only the SHA-256 of each token is kept, and comparison is constant time.
- `--auth none` turns token checks off. Every request then has every scope.
  The server prints a warning at start. Host and Origin checks still apply.
  Without `--auth`, `crystal server` uses `server.auth` and `crystal web` uses
  `web.auth` from `config.json`. Their defaults are `token` and `none`. A
  token source (`CRYSTAL_SERVER_TOKEN`, `--token-file`, `--token-stdin`)
  with no `--auth` means `token`. The configured value is applied on any
  listen address; the warning is the only guard.
- A non-loopback listener without TLS is allowed. The server prints a warning
  that tokens and session content travel in clear text.
- Requests send `Authorization: Bearer <token>`. `GET /health` needs no token
  and returns only the state.
- Scopes:
  - `observe`: snapshot, events, attachments, export, children, quick prompt list,
    and the read-only queries (`/sessions`, `/models`, `/options`, `/agents`,
    `/skills`, `/mcp`, `/plugins`, `/tasks`, and task logs).
  - `operate`: input, interrupt, recall, queue retract, mode, options (an option whose
    command needs `admin` still needs it), verbose, draft, image upload,
    quick prompt send, side question control, interaction answers, and the
    slash commands that only report or act inside the session: `/help`,
    `/status`, `/stats`, `/btw`, `/clear`, `/fork`, `/child`, `/sessions`,
    `/compact` and `/compact full`, `/todos`, `/pursue` with no argument or `status`, `start`, `pause`, `resume`, or `clear`, `/quick` (alias
    `/shortcuts`, including `list` and `send <name>`), `/export`, `/tools`, `/native`,
    `/plugins`, `/skills`, `/notify`, `/formatters`, and `/mcp` without arguments, `/mcp list|show`,
    `/cd` without a path, `/web` without an argument, `/plan`, `/mode`, and plugin or MCP prompt commands.
  - `admin`: shutdown, token management, answering a `trust` or `login` interaction,
    and slash commands that change trust, directory access, approval, the
    model or its slots, prompt sets, rules, agents, the workspace, saved
    configuration, or quit the session (`/approval`, `/thinking`, `/context`,
    `/tier`, `/speed`, `/tokens`, `/model`, `/promptset`, `/promptattach`,
    `/statusline`, `/title <text>`, `/cd <path>`, `/space`, `/trust`, `/rules`, `/access`,
    `/resume`, `/agents`, `/verbose`, `/login`, `/logout`, `/quit`, and the argument forms of
    `/compact`, `/todos`, `/tools`, `/skills`, `/plugins`, `/notify`, `/formatters`, `/web`, and `/mcp`, and `/pursue model|thinking|tier|speed|context|limit`, which write `config.json`).
    `/native on` and `/native off` require `admin` and affect the running session only.
    `/notify test` runs the operator's `operatorNotify` command on the server
    host, so it needs `admin`.
    `ServerScopes.ForVerb` throws for a verb it does not classify, and a test
    covers the whole enum.
- The startup token has every scope. `POST /auth/tokens` issues a narrower
  token (for example observe only) that lives for this process and can be
  revoked with `DELETE /auth/tokens/{id}`. Issued tokens are not persisted.
- Browsers cannot set headers on `EventSource`. `POST /auth/ticket` returns a
  single-use ticket valid for 30 seconds. Only `GET /events?ticket=` accepts
  it, with the scope of the token that asked for it. A long-lived token never
  goes in a URL.
- The `Host` header must name `localhost`, an IP address, or an
  `--allow-host` value, which blocks DNS rebinding; otherwise the response is
  421. An IP literal cannot be a name an attacker controls, so a server on
  `0.0.0.0` reached by a LAN address needs no `--allow-host`; a DNS name does.
  CORS is off unless `--allow-origin` lists an
  origin. A request with an `Origin` header that is not listed is rejected
  with 403, even with `--auth none`.
- `--allow-origin '*'` lists every origin. Each response then echoes the
  request's own `Origin`, so the Host check and token authentication still
  apply. The server prints a warning at start. With `--auth none` it leaves
  nothing between a web page and the workspace, so pair `*` with a token.
- CORS headers (`Access-Control-Allow-Origin`, `Vary: Origin`, and
  `Access-Control-Expose-Headers`) go on every response to a listed origin,
  including 401, 421, and 429, so a page can tell the cause apart. A rejected
  origin gets no CORS header, so a 403 for it is opaque to the page by design.
  A listed origin that reaches a disallowed `Host` gets a readable 421.
- `Access-Control-Expose-Headers` always names `Retry-After`,
  `Content-Disposition`, and `WWW-Authenticate`. `--expose-header <NAME>` and
  `server.exposeHeaders` add more.
- `--allow-private-network` (or `server.allowPrivateNetwork`) answers
  `Access-Control-Allow-Private-Network: true` to a preflight from a listed
  origin that sends `Access-Control-Request-Private-Network`. It is off by
  default; current Chrome asks the user instead of sending this preflight.
- `GET /health` goes through the same Host and Origin checks as every other
  route. It needs no token.
- `config.json` may hold the same lists under `server`: `allowOrigins`,
  `allowHosts`, `exposeHeaders`, and `allowPrivateNetwork`. Command-line
  values are added to the config values. `server.apiBase` is a single value
  and the command line replaces it. Invalid entries stop startup.
- Twenty failed authentications from one address within a minute return 429
  for the rest of that minute. JSON bodies are limited to 1 MiB; attachment
  uploads use the active session's media limits.

## Message content and attachments

Upload bytes to `POST /resources/{kind}` and use the returned `kind` and
`number` in the prompt's ordered `content` array. Send uploads, draft
updates, and the prompt with the same client identity.

```json
{
  "content": [
    { "type": "text", "text": "Compare " },
    { "type": "attachment", "kind": "image", "number": 2 },
    { "type": "text", "text": " with this recording. " },
    { "type": "attachment", "kind": "audio", "number": 3 }
  ]
}
```

`kind` is `image`, `audio`, `video`, or `document`. Attachment references
carry no bytes. Fetch the media at `GET /resources/{kind}/{number}`. An
operator can preview their own unsent draft. Committed media can be read
with observe scope. Listen for `attachments.invalidated` to clear cached
attachment content. The terminal’s `/attach` command is replaced by the upload route for HTTP clients.

Use `{"text":"..."}` for plain input, slash commands, and empty text to
release the queue. Use `content` for literal prompts, including text that
starts with a slash. A string such as `[Image #2]` is literal text in either
form. Send exactly one of `content` and `text`.

## Conventions

- JSON with camelCase fields over UTF-8. Server-sent events for the stream.
- Every request carries `X-Crystal-Client: <random id>` chosen by the client
  for that page or window (letters, digits, `-`, `_`, `.`, at most 128). A
  browser stream that cannot set the header passes `?client=`. It routes
  targeted events and records which client started a request.
- A state-changing JSON request may carry `clientRequestId`.
  `POST /resources/{kind}` takes it as a query parameter. A repeat from the
  same client within ten minutes returns the first result without running again.
- Requests that need the live session return 503 before it is ready.
- Errors are `application/problem+json` with English text.
- Clients ignore event types and fields they do not know.

## Endpoints

| Route | Scope | Purpose |
| :--- | :--- | :--- |
| `GET /health` | none | `state` and `startedUtc` (when this server process started, UTC) |
| `GET /info` | observe | Build identity, `startedUtc`, capability lists (event types, operations, slash commands, interaction kinds, `sessionCategories` for saved sessions), session id, workspace |
| `GET /session/stats` | observe | Current `sessionStats` and `lastSeq` without conversation history |
| `GET /stats` | observe | [Historical statistics](#historical-statistics) and paged daily activity groups |
| `GET /snapshot` | observe | Session state, `lastSeq`, pending interactions, server state |
| `GET /events?after=<seq>` | observe | Event stream; honors `Last-Event-ID` |
| `POST /input` | operate | `{"content":[...]}` for a structured prompt or follow-up. `{"text":"..."}` also handles slash commands and empty input. Returns `accepted` (false when the engine refused the input), `pending` (a setting was recorded for the next turn), `error` (the refusal text or null), `turnActive`, and `quit` |
| `POST /interrupt` | operate | `TryInterrupt` |
| `POST /recall` | operate | `TryRecall`; the client states that its composer can take the message back |
| `POST /queue/retract` | operate | Accepts an optional `clientRequestId` for safe retries. Returns `retracted`, `text` (null when the queue is empty), and the ordered `content` when a follow-up was retracted. Its attachments return to the caller’s draft. The active turn continues and deferred commands stay queued. `queue.changed` follows for every client |
| `POST /mode` | operate | `cycle` moves forward through Work, Plan, and enabled custom modes in name order. Also accepts `toggle-plan` or `set` with a name. Returns `mode`, `planMode`, and `pending`. During a turn the change applies on the next turn |
| `POST /verbose` | operate | `{"target","enabled"}`: `SetVerbose` (Ctrl+O and Ctrl+G) |
| `PUT /draft` | operate | `{"content":[...]}`: releases unreferenced attachments in this client's draft. An empty array clears the draft |
| `POST /resources/{kind}` | operate | Upload raw `image`, `audio`, `video`, or `document` bytes. Optional `name` and `clientRequestId` query fields. Returns `kind`, `number`, and `mimeType`. Submit the reference in the same client's `content`. The default limit is 20 MiB. With Files API enabled, Gemini accepts audio and video up to 100 MB and documents up to 50 MB, Anthropic accepts documents up to 100 MB, and OpenAI Responses accepts documents under 50 MB. Oversize bodies return 413. |
| `GET /resources/{kind}/{number}` | observe | Reads a committed attachment, or an owning operator’s draft attachment. Returns the original MIME type and bytes, with a filename for documents when available. Remote images return `{ mimeType, uri }`. Missing content returns 404. Audio and video support byte ranges. |
| `GET /quick-prompts` | observe | The F6 catalog |
| `POST /quick-prompts/{name}/send` | operate | `SubmitQuickPromptAsync`; Fill stays in the client |
| `POST /side/cancel`, `POST /side/clear` | operate | Side question control; `/btw` itself goes through `/input` |
| `GET /children`, `GET /children/{id}` | observe | Child list, archive, events, usage, and todos (F7 and `/child`) |
| `GET /pursue` | observe | `pursue`: current objective state or null, including `id`, `runId`, `checkCount`, and `latestCheck` |
| `GET /pursue/configuration` | observe | `configuration`: checker `model`, `compaction`, and `limits`, available without an objective |
| `PUT /pursue/limits/{name}` | admin | `{"value": integer or null}`: edits one limit through `/pursue limit`; returns `configuration`. Names: `continuations`, `stalls`, `model-calls`, `tool-calls`, `duration`, `wait`. Times are seconds; null is unlimited except for stalls. Invalid names, types, or ranges return 400; busy refusal returns 409 |
| `GET /pursue/checks?after=0&limit=50` | observe | Checks oldest first: `objectiveId`, `checks`, `nextOffset`, `hasMore`. `after` is the number already read; `limit` is 1–100. No objective returns an empty page with null `objectiveId`. Invalid parameters return 400 |
| `GET /pursue/checks/{id}` | observe | `check`: one retained checker attempt with evidence; 404 for an unknown id |
| `GET /export?format=markdown\|json&system=true\|false` | observe | `TryExport` as a download; `/export` still writes on the server |
| `GET /sessions?all=true\|false&category=…` | observe | `ListSavedSessions`: saved sessions with content, newest first, for this workspace or every workspace. Omit `category` to include all categories or pass a value from `GET /info` → `sessionCategories`. Each has `id`, `workspace`, `mode`, `source` (creation entry or `unknown`), `category` (effective `interactive`, `automation`, or `archived`), `defaultCategory` (what reset restores), `createdUtc`, `updatedUtc`, `userTurns`, `preview` (the first user message), `topic` (the session topic, or `null`), `current`, and `open` (another process, or this one, holds it). Resume one with `/resume <id>` through `POST /input` |
| `PUT /sessions/{id}/category` | admin | Send `{"category":"archived"}` to move or `{"category":null}` to reset. Accepts an optional `clientRequestId`. Returns `{}` on success. Invalid categories return 400. Missing or locked sessions return 409. The current session can be moved. Read the list again to refresh the category and lock snapshot. |
| `GET /models` | observe | `ListModels`: every catalog model with `provider`, `model`, `protocol`, `current`, `credentialReady`, `contextWindows`, `thinking`, `thinkingCanDisable`, `thinkingEfforts`, `serviceTiers`, `speeds`, `imageInput`, `maxTokens`, and `type` (`default` for an API key provider, `authentication` for an account provider whose `credentialReady` is true only while signed in), plus `pending`. No base address, header, or key |
| `GET /estimators` | observe | `estimators` array of structured choices |
| `GET /estimator` | observe | `active`, `configured`, `resolved`, `restartRequired`, `provider`, `model` |
| `PUT /estimator` | admin | Save a choice for the next launch while idle. Returns the same fields as GET |
| `POST /estimator/estimate` | operate | Offline text preview, including during a turn |
| `GET /estimator/statistics` | observe | Aggregate learning statistics for the active learner and model |
| `DELETE /estimator/statistics` | admin | Reset the active learner and model while idle. Returns the cleared statistics |
| `GET /options` | observe | `ListOptions`: the same option list as `options.changed`, plus `pending` |
| `PUT /options/{id}` | operate for mode; admin otherwise | `{"value"}`: a listed `value` as a string, or `true`/`false` for a switch. Applies the setting directly, with the same validation, next-turn rules, and `config.json` writes as in the terminal. Returns `pending` (the change applies on the next turn), `options`, and `pendingSettings`. 404 for an unknown option, 400 for a value not offered for selection, 403 for insufficient scope, 409 with the engine's text when the engine refuses it |
| `GET /agents` | observe | `ListAgents`: `enabled`, `concurrency`, `limits` (`modelCalls`, `toolCalls`, `durationSeconds`; null is unlimited), `agents` (`name`, `description`, `custom`, `model` with null for inherit, `tools` or null for the default set), and `notes` |
| `GET /skills` | observe | `ListSkills`: `enabled` and `skills` (`name`, `description`, `source` `home` or `project`, `location`), without bodies |
| `GET /mcp` | observe | `ListMcp`: `enabled`, `servers`, and `notes`. `servers` lists every configured Home and Project server, as `/mcp list` does, then front-end session servers. Each has `name`, `source` (`home`, `project`, or `session`), `transport` (empty for an invalid definition), `status` (`connected`, `connecting`, `failed`, or `disconnected`, or `disabled`, `replaced` when a later source of the same name takes effect, or `invalid`), `tools` (empty unless connected), `error`, `enabled` (the saved switch), and `effective` (false for a replaced server). A disabled server stays listed so `/mcp enable <server> [home\|project]` can turn it back on. No command, argument, environment, header, or URL |
| `GET /plugins` | observe | `ListPlugins`: `enabled` and `plugins` (`directory`, `source`, `name` when loaded, `enabled` or null, `effective`, `loaded`, `tools`, `commands`, `hooks`, `error`), and `notes` |
| `GET /bash/previews` | observe | `ListBashPreviews` returns `previews`, an array of active Bash tails with `id` (call or task ID), `background` (boolean) and `text` (last 8192 UTF-16 units at most). Use this on open or reconnect. Follow `bash.preview` and `bash.task` over SSE. Treat text as untrusted output and escape terminal controls. This snapshot can skip output. |
| `GET /tasks` | observe | `ListBackgroundTasks`: background Bash tasks, newest first, with `id`, `command`, `workingDirectory`, `status` (`starting`, `running`, `exited`, `failed`, `timed_out`, `stopped`), `exitCode`, `startedUtc`, `finishedUtc`, `logStartOffset`, and `logEndOffset` |
| `GET /tasks/{id}/logs?offset=&limit=` | observe | `TryReadBackgroundTaskLog`: `text`, `nextOffset`, `hasMore`. 404 for an unknown task, 410 when the offset left the bounded log, 400 for a bad limit |
| `GET /interactions`, `POST /interactions/{id}` | operate | Pending interactions and answers |
| `POST /auth/ticket` | observe | Event-stream ticket |
| `GET /auth/tokens`, `POST /auth/tokens`, `DELETE /auth/tokens/{id}` | admin | List, issue (`scope`, optional `label`), and revoke process-local tokens; the startup token cannot be revoked |
| `POST /shutdown` | admin | Same as `/quit` |

Queued follow-ups run one per turn in submission order. Each release
starts only the oldest waiting follow-up. `queue.changed` lists the
remaining items, and each follow-up produces its own `message.sent`.

Slash commands, including the commands run by `PUT /options/{id}`, do not
consume the client's draft attachments. Report removal through `PUT /draft`.
If the model or adapter cannot accept a submitted attachment, the prompt
returns `accepted: false` and the client keeps its draft attachment. Queued
follow-ups submit together. They share the 20 MiB limit for non-image files
at or below 20 MiB and the 100 MB limit for larger files. An addition that
would exceed either budget is refused before it enters the queue.

During provider file transfer and processing, `activity.changed` and the
snapshot report `uploading`. The activity returns to `waiting_for_model`
when preparation finishes. A failed provider upload ends the turn with a
sanitized error and leaves the submitted attachment available in history.
OpenAI Responses caps the known combined document bytes at 50 MB per model
request, including replayed history.

`POST /input` accepts `/quick` or `/quick list` (alias `/shortcuts`) to list
the Home catalog through `report.document`, including disabled reasons.
`/quick send <name>` treats the entire remainder as the name, including spaces,
and uses `SubmitQuickPromptAsync`: exact template text, no draft or pending
images consumed, and a busy send queues without interrupting the turn. The
terminal still opens its picker for bare `/quick`. The dedicated quick-prompt
routes above are unchanged; Fill stays in the client.

`/promptattach` and its successful `enable`, `disable`, `up`, `down`, and
`reload` forms send `report.document` to the requesting client. Render
`data.document` using the standard document blocks. The report is titled
`Prompt Attachments`; a successful change adds a leading acknowledgement.

## Dedicated model configuration

| Switch id | Model picker id |
| :--- | :--- |
| `approval_model_enabled` | `approval_model` |
| `extended_approval` | `extended_model` |
| `agent_default_model_enabled` | `agent_default_model` |
| `compaction_model_enabled` | `compaction_model` |
| `image_model_enabled` | `image_model` |
| `audio_model_enabled` | `audio_model` |
| `video_model_enabled` | `video_model` |
| `document_model_enabled` | `document_model` |

Set the model picker to a `provider/model` value and use the switch to
enable it. Every tier and speed option lists `unset` first, and `PUT` with
`unset` clears that slot; `unset` is not a catalog token, so it never names a
model's own value. A value with no command, such as a stored model that left
the catalog, appears only while current and is rejected by `PUT`. A picker shows `unset` until a model has been configured. Turning
the switch off retains the model and its tuning. Changing the model preserves
the switch state. Enabling requires a configured model. These writes require
admin scope. Clients that previously sent `off` to a model picker now use its
switch, and clients that picked a model through `extended_approval` now use
`extended_model`.

The default Agent model uses `agent_default_thinking`, `agent_default_context`,
`agent_default_tier`, and `agent_default_speed` when the selected model offers
those choices. Tuning remains available with the switch off. The switch is
independent of `agents`; it only affects new children without their own model.
These settings publish `options.changed` and return 409 while the session is busy.

## Offline token estimation

Send a selection object from `GET /estimators` directly to `PUT /estimator`,
for example `{"type":"builtin","name":"adaptive"}`. The `token_estimator`
option in `GET /options` is the configured next launch choice. To write it
use `PUT /options/token_estimator` with a listed value such as
`{"value":"heuristic"}`. The change is visible through `options.changed`.
`active` is the launch strategy, `resolved` its model-specific implementation,
and `restartRequired` indicates a difference between launch and saved choices.

Send `{"text":"hello"}` to `POST /estimator/estimate`. Optional `provider` and
`model` must appear together and identify a configured model. Optional
`estimator` is a selection object. The response has `tokens`, `estimated`
(true), `estimator` (actual choice), `provider`, `model` and `fallback`
(true when classic replaced another choice). Preview does not save the
selection, train a learner or make a provider request. The HTTP body limit
applies. Text and reasoning stream events also carry `estimatedTokens`
when available, cumulative for the model attempt.

Statistics include `supported`, `samples`, `acceptedSamples`, `rejectedSamples`
and, when available, `stateVersion`, `lastUpdated` (UTC) and
`meanAbsolutePercentageError` (fraction, 0.1 means 10%). Only eligible
plain replies offered to the learner are counted. Existing learning data
without statistics begins with zero recorded samples. Reset is shared by all
workspaces using this identity. A busy session or unsupported reset returns 409.

## Native tools

The `native_tools` switch in `GET /options` reports the current provider's
session setting. An admin can send `{"value":false}` or `{"value":true}` to
`PUT /options/native_tools`. Enabling the switch leaves declarations and
global scope restrictions intact. No settings file changes.

## Pursue configuration

Pursue model settings are offered by `GET /options` and set with
`PUT /options/{id}`: `pursue_model`, `pursue_thinking`, `pursue_tier`,
`pursue_speed`, `pursue_context`, and the same suffixes under
`pursue_compaction_`. Both model pickers use `session` to restore inheritance.
Side model `*_thinking` options may offer `session` (follow the live session
gear) independently of `default` (provider behavior). Send the chosen value
to the same option endpoint. Only offer values listed by the server.
Tuning depends on the selected model's capabilities; checker tier, speed,
and context are omitted while it uses the session model. Changes publish
`options.changed`. Writes need admin scope and are refused while busy.

`configuration.model` has `usesSessionModel`, nullable `provider`, `model`,
`tier`, `speed`, `context`, and `thinking`. `configuration.compaction` uses
the same fields with `usesSessionSetting` instead of `usesSessionModel`:
inheritance falls back to session compaction, then the checker model.
`configuration.limits` has `continuations`, `stalls`, `modelCalls`,
`toolCalls`, `durationSeconds`, and `waitSeconds`. Null means unlimited.
These are configured choices; inherited slots are resolved at runtime.
Configuration edits also emit the formatted `report.document` acknowledgement
to their originating client. Read configuration again to refresh limits;
there is no dedicated configuration-change event.

## Events

Each event is one SSE message whose `id` is `seq`:

```json
{"seq":1042,"type":"stream.text","time":"2026-10-26T02:36:20Z","sessionId":"…",
 "origin":"client-7f3a","target":"client-7f3a",
 "source":{"childSessionId":"…","invocationId":"…"},
 "data":{"delta":"…"}}
```

`sessionId` is null before the session exists. `origin` names the client
whose request produced the event. `target` appears only on events meant for
one client. `source` appears only on child events: `ChildEventReceived` is
unwrapped, so a child's text arrives as `stream.text` with a `source`. Every
`SessionEvent` and every Crystal `ChatStreamEvent` maps to one type:

| Engine event | Type |
| :--- | :--- |
| `SessionStarted`, `ChromeChanged` | `session.started`, `chrome.changed` |
| `PreferencesChanged`, `StatusFieldsChanged` | `preferences.changed`, `status-fields.changed` |
| `SessionOptionsChanged` | `options.changed`: each option's `id`, `name`, `category`, `current`, `switch`, and `values` (`value`, `name`, the slash `command` that selects it, optional `description` and `group`). An empty `command` cannot be chosen directly. Send the command through `POST /input` |
| `SlashCommandsChanged`, `PromptHistoryLoaded` | `commands.changed`, `prompt-history.loaded` |
| `ImageHistoryInvalidated`, `ActivityChanged` | `attachments.invalidated`, `activity.changed` |
| `LoadingProgressed` | `loading.progressed`: `kind` (`tool_set`, `plugin`, or `mcp_server`) and `name`, sent while `activity.changed` reports a loading activity. Not part of the snapshot |
| `UserMessageSent`, `UserMessageRecalled` | `message.sent`, `message.recalled` |
| `TurnStarted`, `TurnFinished`, `ModelRoundClosed` | `turn.started`, `turn.finished`, `round.closed` |
| `ModelRoundStarted`, `ModelRoundFinished` | `round.started`, `round.finished`. Finish provides reason and available final-response usage |
| `StreamReceived` | `stream.text`, `stream.reasoning`, `stream.reasoning-state`, `stream.tool-call`, `stream.usage`, `stream.completed` |
| `ToolCallsIssued`, `ToolResultsReceived` | `tools.called`, `tools.results` |
| `RetryScheduled`, `UsageChanged`, `CacheUsageChanged`, `ContextEstimated` | `retry.scheduled`, `usage.changed`, `cache-usage.changed` (`cacheUsage`), `context.estimated` |
| `TurnBudgetChanged` | `turn.budget` includes `model` and/or `tool`, each with `used` and `limit`. An unlimited dimension is absent; after the turn both are absent. |
| `AttachmentUploadsChanged` | `attachments.uploads` reports `reused` and `total` remote attachment slots prepared for an outbound attempt, excluding inline slots. |
| `BashPreviewChanged` | `bash.preview` replaces a foreground tail by call `id` with `text` (up to 8192 UTF-16 units). Remove it when `finished` is true. Short calls may only emit removal. |
| `BackgroundTaskChanged` | `bash.task` carries `task` in the GET /tasks item shape plus `text`, the newest suffix of newly appended output (up to 8192 UTF-16 units, possibly empty). It starts at `task.logEndOffset - text.length` in UTF-16. Skip overlap and recover missing ranges from GET /tasks/{id}/logs starting no earlier than `task.logStartOffset`. |
| `QueueChanged`, `TodosChanged` | `queue.changed`, `todos.changed` |
| `PursueChanged`, `PursueChecked` | `pursue.changed` (`pursue`: null, or `objective`, `status`, `phase`, `reasonCode`, `reason`, `checks`, `continuations`, `stalls`, `nextStep`), `pursue.checked` (`index`, `verdict`, `reason`, `nextStep`, `evidence`, `usage`). `/pursue start` and `resume` run as one turn: one `turn.started` and one `turn.finished`, with stop reasons `pursue_blocked` and `pursue_limit_reached` in addition to the usual ones. Activity values `checking_objective` and `waiting_for_task` appear while the checker runs or a background task is awaited |
| `HistoryReplayed`, `ConversationCleared` | `conversation.replayed`, `conversation.cleared` |
| `CompactionStarted`, `CompactionFinished` | `compaction.started` (`id`, `manual`), `compaction.finished` (`id`, `status`: `completed`, `unchanged`, `failed`, or `cancelled`; `summary`, the stored summary of a completed compaction or null; `shown`, whether the operator's summary display setting draws it) |
| `NoteWritten`, `ErrorWritten` | `note` (`text`), `error` (`text`, `turnFailure`, and `failure` for failed turns: `summary`, optional `httpStatusCode`, optional `errorCode`, `message`, optional `providerMessage`) |
| `ModelsReported` | `report.models` replaces the bare `/model` note. Its `models` array contains ordered `provider` and `model` strings and a `current` boolean per entry. |
| `AccessReported` | `report.access` (`scope`, `rules`, and for session listings `workspace` and `description`) |
| `HelpRequested`, `StatusReported`, `StatsReported`, `ToolsListed`, `TodosListed`, `DocumentWritten` | `report.help`, `report.status`, `report.stats`, `report.tools`, `report.todos`, `report.document` (`document`: `title` and `blocks`, each with `type` of `paragraph`, `keyValues`, `table`, or `list`, plus `columns`, `rows`, `lines`, and `omitted`) |
| `SideQuestionSnapshot` | `side.changed` |
| `ApprovalPassed`, `ApprovalReviewing` | `approval.passed`, `approval.reviewing` (with stage `primary` or `extended`) |
| `ApprovalDecisionReported`, `OperatorInputUnavailable` | `approval.decision` with call ID, stage, outcome and reason. `input.unavailable` includes the input source and call ID if known |
| `ChildSessionChanged`, `ChildViewRequested` | `child.changed`, `child.view` |

Clients reading directory listings from `note` should switch to `report.access`.
Each successful `/access` or `/access default` query emits one report.
Its `data.scope` is `session` or `default`, and `data.rules` is an ordered
array of objects with `path` and `mode` (`read` or `write`). Session listings
also include `workspace` with the same fields and a `description` explaining
the limits of directory access. An empty `rules` array is valid.

When `/status full` has provider request diagnostics, `report.status` includes
`status.requestUsage`. Each entry carries `scope`, `provider`, `model`,
`httpAttempts`, `requestCount`, `usageReports`, and nullable `inputTokens`,
`outputTokens`, `reasoningTokens`, `cacheReadTokens`, `cacheWriteTokens`,
and `uncachedInputTokens`. The `coverage` object gives each token field's
report count. Optional `cacheWritesByLifetime` entries carry
`lifetimeSeconds`, `tokens`, and `reports`.
Live `cache-usage.changed` events and the session snapshot use the same
explicit `cacheUsage` shape, or `null` when the session has no cache reports.
It includes reported input, miss, read, and write token totals with coverage
counts, plus comparable input and read totals used for the hit rate. When
requests carried a scope, a `cacheBreakdown` array beside `cacheUsage` lists
one row per `scope`, `provider`, and `model` with the same totals, so a client
can group them itself. `/status full` also sets
`status.cacheUsage` to the session's cumulative cache totals in this shape.

`report.stats` token totals are nullable. `report.tokenTrackedSessions`
and `report.reasoningTrackedSessions` give the coverage of the session totals
and reasoning counters. `report.cacheWindowDays` is present for a cache
request time window. `report.cacheTrackedSessions` counts sessions that
contributed cache diagnostics. The optional `report.cacheUsage` summary carries `requestCount`,
nullable `inputTokens`, `readTokens`, `writeTokens`, and `missTokens`, their
coverage counts, `comparableRequests`, `comparableInputTokens`,
`comparableReadTokens`, and nullable `readRatePercent`. Optional
`writesByLifetime` entries carry
`lifetimeSeconds`, `tokens`, and `reports`.

The chrome object includes `metrics`. Session totals are `retries`,
`compactions`, `succeeded`, `failed`, `rejected`, `timedOutputTokens` and
`timedRequestTicks`. The last main round supplies `firstTokenTicks`,
`requestTicks` and `outputTokens` when available. The latest applied
compaction supplies `lastCompactionUtc` and `lastCompactionTicks`.
Each tick is 100 nanoseconds. Missing optional values are omitted.

Chrome also includes `startedUtc`, `userTurns`, `modelCalls`, `toolCalls`,
`reportedReasoningTokens` when known, and the capability fields
`skillsEnabled`, `externalToolsEnabled`, `externalTools`, `workTools`,
`planTools`, `pluginsEnabled`, `plugins`, `mcpEnabled`, `mcpServers`,
`mcpTools`, `globalRulesEnabled` and `projectRulesEnabled`. The counts
reflect the session ledger and connected tool catalogs.

The chrome object in `session.started`, `chrome.changed`, and the snapshot
names the active `provider` and `model` along with the `sessionId`, workspace, mode, approval,
thinking, prompt set, context window, service tier, and speed. Its `pending`
object lists settings chosen during a turn that apply on the next turn:
`provider` and `model` together, `contextWindow`, `serviceTier`, `speed`
(`unset` clears the slot), `thinking`, `mode`, `approval`, `approvalThinking`,
`extendedApprovalThinking`, `extendedApprovalTrigger`, the boolean
`extendedApprovalPrimary`, and `webTools` (`enabled`, `provider` when one is
chosen, `fallback`, and `fallbackOrder`). A key appears only while that setting waits.
`report.status` carries the same `pending`.
Chrome also carries the resolved `tokenEstimator`, `tokenEstimatorFallback`,
and `compactionLimit` in tokens when known. `tokenEstimatorFallbackFrom`
names the launch selection on fallback; `tokenEstimatorNextLaunch` is
present only when the saved selection differs from the launch selection.
`reviewer` and `extendedApproval` are `null` while that reviewer is off.
Otherwise each holds the reviewer's `provider`, `model`, and display labels
`thinking`, `serviceTier`, `speed`, and `context` (blank when unset); `extendedApproval`
adds `trigger` and `includePrimaryReview`.
`compaction` is `null` while the compaction model is off, and `image`,
`audio`, `video`, and `document` while the corresponding model is off. Audio,
video, and document description models have no runtime tool integration. `topic` is the session topic, or empty. Topic
naming runs in the background and has no origin, so its `note`,
`chrome.changed`, and `activity.changed` (`naming_topic`, then `idle`) go to
every client, including after `/topic regenerate` from one of them. Otherwise each holds that model's `provider`, `model`,
and display labels `thinking`, `serviceTier`, `speed`, and `context` (blank
when the model does not set its own).

Server events: `server.state`, `server.closing` (with the session id and
whether it was saved), `interaction.opened`, `interaction.resolved`,
`interaction.cancelled`, and `resync`.

`stream.reasoning-state` reports that opaque provider state arrived, with its
format name only. Message and tool result events and snapshots write
`content` in submitted order and `text` as the concatenation of their text
parts. `message.recalled` carries the same fields for the composer.
`queue.changed.items` and `snapshot.queue` are arrays of objects with
`text` and `content`.

Delivery: state events go to every client. Reports, `child.view`, and the
notes and errors a request produced go only to the client that sent that
request. A running turn, a child, and a queued follow-up have no origin, so
everything they produce goes to every client.
An `error` with `turnFailure: true` carries `failure`: a host-authored
`summary`, optional HTTP status and provider error code, `message` with the
adapter failure context, and optional bounded `providerMessage` containing the
provider's parsed HTTP error message. `text` is the readable
multi-line rendering. It ends the live round and appends a conversation item
with `kind: "turn_failure"`, `text`, and `failure`; snapshots and conversation
replay preserve the same data.

## Historical statistics

`GET /stats?scope=current&days=7&kind=round&offset=0&limit=100` reads the
engine directly. In web mode use `/api/stats`. It needs only `observe` and
never runs a slash command or publishes `report.stats`. Invalid parameter
values return HTTP 400. Bridge uses the same fields on `_crystal/stats`.

| Parameter | Meaning |
| --- | --- |
| `scope` | `session` for the active session only, `current` (default) for the current workspace, or `all` for all workspaces |
| `days` | Rolling window of 1–36500 days through now, inclusive. Omit for all time. |
| `topTools` | Number of tool names in the report, 1–100, default 10 |
| `kind` | Optional activity filter: `session`, `turn`, `request`, `round`, `retry`, `tool`, `agent`, `compaction` |
| `offset`, `limit` | Zero-based group offset (default 0) and page size (1–500, default 100) |

The response contains `scope`, `report` (the historical command totals plus
`allWorkspaces`), `activities`, `offset`, `limit` and `total`. `total` counts
matching groups before pagination. `kind`, `offset` and `limit` never change
`report`. Pages are fresh reads, not a frozen cursor. Rows sort by UTC `day`
(`YYYY-MM-DD`) descending, then by the remaining grouping fields in ordinal
order: `workspace`, `kind`, `scope` (Main, Child or Auxiliary), `provider`,
`model`, `purpose`, `name`, `outcome`. Non-applicable dimensions are null.

Each row gives `count` and nullable sums `inputTokens`, `outputTokens`,
`reasoningTokens`, `httpAttempts`, `durationTicks`, `firstTokenTicks`,
`beforeTokens`, `afterTokens`. `inputReports`, `outputReports`,
`reasoningReports` and `firstTokenReports` count measurements, including
reported zeros. A tick is 100 ns. For mean first-token latency in ms divide
`firstTokenTicks` by `firstTokenReports` and by 10000 when coverage is positive.
Use `request` for provider usage and `round` for logical calls; **do not sum
both**. Tool time includes approval and batch waits, retry time is scheduled
backoff, and compaction token counts are estimates. Rows include only recorded
activity, so older session totals can exist without rows. Use `/session/stats`
for the live snapshot rather than repeatedly reading historical pages.

## Live session statistics

Use `GET /session/stats` or read the same `sessionStats` field on
`GET /snapshot`. In web mode use the `/api` prefix. Both reads return
`lastSeq` atomically with the data. Subscribe to `GET /events?after=<lastSeq>`
and replace the entire value with `data.sessionStats` on each
`session.stats.changed` event. On resync fetch again. Interim usage updates
within 100 ms can be coalesced. Final usage and turn completion flush
pending changes. Identical statistics are not repeated.

Before session startup the value is null. Once available it contains
`sessionId`, `startedUtc`, `turns`, `modelCalls`, `toolCalls` and these objects.

| Object | Fields |
| --- | --- |
| `context` | `capacity`, `usedTokens`, `remainingTokens`, `usedPercent`, `remainingPercent`, `estimated`. An estimate takes precedence while active. |
| `lastRequest`, `cumulative` | `inputTokens`, `outputTokens`, `reasoningTokens`, `totalTokens`, `cache`. The last cache sample is from the main model only. Cumulative cache includes children and auxiliary calls. |
| `performance` | `firstTokenMs`, `durationMs`, `outputTokensPerSecond`, `averageOutputTokensPerSecond`, `retries` |
| `compaction` | `count`, `lastCompletedUtc`, `lastDurationMs` |
| `tools` | `succeeded`, `failed`, `rejected`, `successRatePercent` |

Unknown measurements are null. Zero is a reported value. Cache uses the
existing `cacheUsage` format including optional `writesByLifetime`, plus
`hitRatePercent` and `missRatePercent`. Percentages use the 0–100 scale.
The existing `chrome`, `usage`, `cumulativeUsage`, `cacheUsage` and their
events remain available. The historical command report remains `report.stats`.

## Snapshot

Pursue state includes `id` (objective identity), `runId` (latest run),
`checkCount` (all retained attempts), and `latestCheck` (or null), in both
the snapshot and `pursue.changed`. A check has `id`, `objectiveId`, `runId`,
`index` (per run), `checkedUtc`, `verdict`, `reason`, `nextStep`, `evidence`
(integer citations), `evidenceContent` (`number`, `kind`, `text`), `waitFor`
(background task ids), and `usage`. `pursue.checked` carries these same fields.
Failed attempts use verdict `failed` and an explanatory reason, with no
citations. Evidence is the exact rendered text the checker saw, including
any truncation; its numbers are not parent conversation array indexes.
History survives session resume and restart, including after SSE resync.
Start and clear replace it. Clients merge by check id and discard responses
whose objective id no longer matches. Older saved files contain no history.

`GET /snapshot` returns the state a client needs to draw the session without
replaying history: `state`, `sessionId`, chrome, preferences, slash
commands, prompt history, `conversation` (messages, readable reasoning, tool
calls, and tool results), `live` (the in-progress model round: text,
reasoning, tool-call arguments so far, retries), `turnActive`, activity,
queue, todos, `pursue` (same shape as `pursue.changed`, or null), status fields, usage, context window and estimate, the
side-question thread, child summaries, the last turn's stop reason and
counts, `approvals` (each call that passed approval in this conversation,
with the same fields as `approval.passed`), the pending interactions this
client may answer, and `lastSeq`. A compaction summary is a `system` message
in `conversation` whether or not it was shown, and prompt history drops
entries with attachment markers after `attachments.invalidated`. Display settings do
not change what the snapshot holds.

While the parent turn is active, the snapshot includes
`turnElapsedMilliseconds` (monotonic time since the turn started) and
`turnToolCalls` (completed tool results, initially zero). After the snapshot,
count each parent `tools.results` batch once. A new `turn.started` resets
both values. The parent's `turn.finished` data and snapshot `lastTurn`
carry the same final `elapsedMilliseconds` and `toolCalls`. A child does
not advance these counters. Clearing or replacing the conversation clears
the last turn. Cache `missTokens` follows the terminal's reported or
comparable-input calculation.

During parent activity the snapshot can include `progress`. Its
`elapsedMilliseconds` measures time in the current phase on the server,
independent of the connection and event buffer. `phase` is `waiting`,
`thinking`, `writing`, `calling` (name in the live round), `running`
(`detail` is the tool name), `reviewing` (`detail` is the review stage),
`activity` (`detail` is the activity), `loading` (`detail` is the loading
kind and `name` identifies the item), or `retrying` (with `attempt` and
`delayMilliseconds`). Child events do not advance the parent phase.
Pending interactions carry their own `elapsedMilliseconds` since opening.

The snapshot and `lastSeq` are taken under one lock, so a client that follows
with `GET /events?after=lastSeq` misses nothing and sees nothing twice. The engine supplies the session state. The server event hub adds the
sequence number and progress timing under the same lock.

## Interactions

Anything that asks the operator becomes an interaction with an `id`, a
`kind`, and a payload.

| Kind | Engine contract | Answer |
| :--- | :--- | :--- |
| `approval` | `IApprovalPrompt.AskAsync` | `once`, `session`, `always`, or `deny`; calls that cannot reuse a grant offer only `once` and `deny` |
| `question` | `IUserPrompt.AskAsync` | `{"answers":[["label"],…]}` in question order, custom text where a question allows it, or `{"dismissed":true}` |
| `trust` | `IWorkspaceTrustPrompt.ConfirmAsync` | `{"trust":true\|false}`; needs admin |
| `choose_session` | `ISessionChooser.ChooseAsync` includes `currentId`, `listWorkspace`, and `sessions` with the same category and lock fields as `GET /sessions`. A row with `open` and no `current` is unavailable. | `{"sessionId":"…"}` or `{"sessionId":null}` to decline |
| `choose_child` | `SessionFrontEnd.ChooseChildAsync` | `{"childId":"…"}` or `{"childId":null}` to decline |
| `login` | `SessionFrontEnd.CreateLoginInteraction` | `{"address":"…"}`, the http or https address the browser ended on, or `{"cancelled":true}`; needs admin |

- An approval payload carries the call, the classification (a child's call
  has a summary prefixed with the child), the primary review verdict and the
  extended review verdict when they ran, and the allowed `choices`. The
  answer is `{"choice":"once|session|always|deny"}`. A `deny` answer may
  include a `reason`, for example
  `{"choice":"deny","reason":"Keep the file unchanged."}`. A missing, null,
  or blank reason is an ordinary denial. If present and not null, the
  reason must be a string with valid Unicode text; otherwise the server
  returns 400 and the prompt stays open. Other choices ignore the field.
  This applies to ordinary prompts and those reached after primary or
  extended review. A nonblank reason is sent to the model in the tool result,
  not in `interaction.resolved` or `approval.decision`. Do not include
  secrets in the reason.
- A `login` payload carries `provider`, `steps` (text the flow showed),
  `linkLabel` and `link` (the sign-in address, when the flow shows one), and
  `prompt`. `/login <provider>` (`POST /input`, admin) opens it. The server
  never opens a browser, because it may run on another machine: the client
  opens `link` on the operator's machine. When the browser can reach the
  server host, its callback finishes the sign-in and the interaction ends with
  `interaction.cancelled`; otherwise the client answers with the address the
  browser ended on. That address holds a one-time authorization code, so it is
  never written to an event, the snapshot, a log, or a diagnostic, and
  `interaction.resolved` carries only the id, kind, and client. `POST
  /interrupt` cancels a waiting sign-in, as does a `cancelled` answer, and
  either frees the next `/login`. A `GET /models` entry has `type`
  `authentication` for an account provider, with `credentialReady` true only
  while signed in.
- An answer the engine did not offer is rejected with 400 and the
  interaction stays open. An answer to an interaction that is gone or
  belongs to another client returns 409.
- Interactions raised by the model (approval, question) go to every client
  with `operate`. The first valid answer wins and the rest receive
  `interaction.resolved`.
- Interactions raised by a client command (`choose_session` from `/resume`,
  `choose_child` from `/child`, `trust` from `/cd`) go to that client. If it
  disconnects, they go to every client with `operate`.
- A cancelled turn cancels its interactions with `interaction.cancelled`.
  Otherwise an interaction waits, as the terminal card does. Shutdown
  cancels every interaction; the engine treats that as declined.

## Refresh and reconnect

- Events also go into a ring buffer bounded by count and bytes.
- Refresh: `GET /snapshot`, then `GET /events?after=lastSeq`.
- Reconnect: the browser sends `Last-Event-ID`. When that cursor has left the
  buffer the server sends `resync` and closes the stream; the client fetches a
  new snapshot.
- The stream sends a comment heartbeat every 15 seconds and `retry: 2000`. A
  slow client falls behind on its own cursor and never blocks the engine.
- `/clear`, `/resume`, and `/fork` change the session id. Each publishes
  `chrome.changed` before `conversation.cleared` or `conversation.replayed`,
  so the snapshot chrome carries the new session id and topic (`/clear` and
  `/fork` start with an empty topic). Every later envelope carries the new
  id, and the cleared or replayed event tells the client to redraw.

## Shutdown

`/quit`, `POST /shutdown`, Ctrl+C (SIGINT), SIGTERM, SIGQUIT, or stdin
closing with `--exit-on-stdin-close` start shutdown, also while the server
is still waiting on a startup question:

1. `server.state` with `state: closing` and a `reason` goes out at once,
   before a running turn has unwound. Reasons are `interrupt`, `terminate`,
   `quit_signal`, `request`, `quit`, `stdin_closed`, and `cancelled`. The
   first reason wins.
2. The turn is interrupted and collected without starting queued work, and
   pending interactions get `interaction.cancelled`.
3. `CloseAsync` runs, and `server.closing` reports the session id, whether it
   was saved, and the same `reason`. Before the session existed there is no
   `server.closing`.
4. The last stdout line is written for a wrapper:

   ```json
   {"event":"stopped","pid":4242,"exitCode":0,"reason":"interrupt","sessionId":"…","saved":true}
   ```

   `reason` is the stop reason, or `failed` with an `error` field when the
   launch failed. `sessionId` is null when no session was opened.
5. Every stream ends, the listener stops, and the discovery file and socket
   are deleted. The exit code is 0; a failed launch exits with 1.

A second Ctrl+C while the server is stopping ends the process at once.

## Parity guards

`CrystalCode.Server.Tests` fails the build when:

- a public `CodingSession` member or a `SessionFrontEnd` contract has no
  endpoint or interaction and no recorded exclusion
  (`PasteClipboardAttachmentsAsync` is excluded: it reads the server's clipboard;
  `POST /resources/image` replaces it);
- a `SessionEvent` subclass or a Crystal `ChatStreamEvent` has no wire type;
- a `SessionVerb` has no scope;
- a provider with a literal API key leaks that key into the snapshot, the
  stream, or `/info` after `/tools`, `/status full`, `/stats`, `/help`,
  `/model`, and `/todos`;
- the server assembly references the terminal, Spectre.Console,
  Terminal.Gui, or `System.Console`;
- a route or event type carries a version identifier.

## Not in scope

- Several active sessions in one server process, and several concurrent
  tasks in one terminal process. Both are deferred in `TODO.md`. Plugin and
  external tool load contexts are not collectible, so a long-lived process
  that loaded them per session would only grow.
- MCP servers supplied by a front end for one session (see MCP gaps in
  `TODO.md`).
- The front ends themselves.
