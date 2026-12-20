# Plugins

Operators add in-process extensions as **plugins**. A plugin is one
directory, one `plugin.json`, and one assembly in its own load context.
It can contribute tools, a protocol client, approval classifiers, slash
commands, process commands (admitted, not yet run), hooks, raw hooks, prompt
placeholders, syntax tokenizers, file formatters, operator notifiers,
account logins, and web search providers. A
plugin is executable code the operator chose to install, so the contract does
not fence what it replaces: it may take over built-in tools, slash verbs,
and protocols. After the host has
loaded plugins, external tools, and skills, it calls `Attach` with a
read-only snapshot of those catalogs, then `AttachSession` with the live
session and review model. A plugin that implements `IPluginModelClient`
also receives clients for those models. A plugin with an admitted status
field then receives `AttachStatus`.

The host owns catalog registration, approval, workspace fencing, output
truncation, and timeouts. Plugin tool calls do not bypass
`ToolInvocationPolicy`. A tool that replaces a built-in is approved under the
built-in's name and classification.

## What this is not

| Mechanism | Role |
| :--- | :--- |
| `PluginRegistry` | First-party in-process contributions (built-in tools and the six wire protocols). |
| External tool sets | Model-callable tools under `tools/`. They do not implement this contract and have no hooks. See [external-tools.md](external-tools.md). |
| Skills | Markdown instructions loaded through the `skill` tool. |
| MCP | Servers the session connects to. It is not a plugin runner. See [mcp.md](mcp.md). |
| ACP | Deferred. It is an editor-facing front end, not a plugin runner. |

## Identity

The plugin has no JSON identity field. The plugin **is** its directory
under `plugins/`.

```text
~/.crystal/plugins/<directory>/plugin.json
<workspace>/.crystal/plugins/<directory>/plugin.json
```

Runtime data lives separately under `data/plugins/<directory>/` in the same
two trees; see [Data directories](#data-directories).

Overlay key: the directory name. A project directory replaces the home
plugin of the same name as a whole. Directory names are 1–64 characters,
start with a letter, then `A–Z` `a–z` `0–9` `_` `.` `-`.

`IPlugin.Name` is the name shown by `/plugins`. It must be non-empty.
Two loaded plugins cannot share it.

## Discovery

`config.json` field `plugins` enables discovery (default `true`). When
`true`, the field is omitted from the written file. When `false`,
manifests are not scanned. `crystal run --plugins on|off` overrides that
switch for one process and is not written back.

`plugin.json` field `enabled` turns one plugin on or off (default
`true`). `"enabled": false` omits that plugin after overlay, with no
operator note. A missing, unreadable, or invalid manifest skips that
plugin and records an English note. The session still starts.

`/plugins` lists loaded plugins and any directory that is not loaded.
`/plugins on`, `/plugins off`, and `/plugins reload` persist the discovery
switch when it changes and reload catalogs. `/plugins enable <directory>`,
`/plugins disable <directory>`, and `/plugins show <directory>` change or
show one manifest. Prefix `home` or `project` to choose that tree. Without
a prefix, a project directory wins over Home. The command reloads catalogs
after a change. It does not create a directory. A broken manifest is left
unchanged.

`crystal plugins list`, `show`, `enable`, and `disable` do the same outside
a session. `--source home|project` chooses the tree. `--workspace` chooses
the project root. `--home` chooses the data directory. The default output
is a Spectre.Console table. `--format text` prints the same fields as
aligned plain text. These commands write `enabled` in `plugin.json` and
do not write `config.json`. Turning one plugin on does not turn discovery
on. `crystal run --plugins` remains a process-only override.

## Manifest

`plugin.json` is JSON. Unknown fields are ignored.

```json
{
  "enabled": true,
  "assembly": "Acme.Plugin.dll",
  "type": "Acme.AcmePlugin"
}
```

`assembly` is a path inside the plugin directory. `type` is the public
entry type. It implements `CrystalCode.Plugins.Interfaces.IPlugin` and has a public
parameterless constructor.

## Contract

Reference `CrystalCode.Plugins`. Reference `CrystalCode.Tools` only when
a tool needs `ToolHostContext`. Do not reference `CrystalCode.Engine`,
`CrystalCode`, `CrystalCode.Display`, or `CrystalCode.Providers`.

`Contribute` returns tools, client factories, classifiers, commands,
hooks, raw hooks, prompt placeholders, status fields, syntax tokenizers,
account logins, and web search providers. A null entry is omitted with a note. One bad plugin does not
stop the others.

`Attach` runs after `Contribute`, once plugins, external tools, and skills
are loaded, and again when those catalogs reload. It runs before the
session-start hook. The default method does nothing. Reading the snapshot
inside `Contribute` is too early: the host has not finished the other
catalogs.

### Tools

A tool implements `IPluginTool`: a model-facing `Name`, `Catalogs`,
an `ITool`, and an optional `IMultimodalTool` with the same name.
`Catalogs` is `PluginToolCatalogs.Plan`, `Work`, or `PlanAndWork`.
A tool must name at least one catalog. The same choice applies to its
multimodal tool.

Names match `^[A-Za-z][A-Za-z0-9_-]*$` (1–64 characters) and must not be
a built-in name unless the tool sets `ReplacesBuiltIn` (below). The
definition name must match `Name`. Later duplicates are omitted with a note.

#### Replacing a built-in tool

`IPluginTool.ReplacesBuiltIn` defaults to false. When true, `Name` must be a
built-in tool name. The tool, and its `Multimodal` tool when present, take
the place of the built-in in each catalog `Catalogs` names. The replacement
does not inherit the built-in image variant: a replaced tool with no
`Multimodal` loses it. A catalog that does not hold the built-in (for
example `bash` in Plan, or a tool the operator disabled with `/tools builtin`)
does not gain it. The first plugin in load order wins a name; later ones are
omitted with a note. The host notes each replacement. Approval uses the
built-in name's classification, so keep the effect no larger than the
built-in's.

#### Skipping approval for read-only network tools

`IPluginTool.AutoApprovesReadOnlyNetwork` defaults to false. A search or
fetch tool can set it to true so its calls run without a prompt or Review.
The host honors it only when all of these hold: the plugin is installed under
Home (a project plugin is never trusted), the tool is not a built-in
replacement, a plugin classifier rates the call Read risk with Network
authority, and the classification does not force a prompt. Any other risk or
authority, a forced prompt, or a hook that raises the classification still goes
to the operator or Review. The classification itself is unchanged, so the
approval card and the review model still see Network. This does not affect
external tool sets, which use `approval` in `tools.json`.

Catalog order is built-in plugin tools, disk plugin tools, external
tools, then `skill` when enabled. A disk tool name is reserved against
external tools.

The plugin constructs the tool. Host facts arrive per call when the tool
implements `IHostTool` or `IHostMultimodalTool`. The tool does not
receive the question prompt.

### Protocol factories

`IPluginClientFactory.CanCreate` returns true only for protocols that
factory owns. A factory that returns true for `deepseek`, `openai`,
`responses`, `anthropic`, `gemini`, or `ollama` is omitted unless it sets
`OverridesBuiltIn`. Such a factory is asked before the built-in adapters, in
plugin load order, for text and image clients, and the host notes it. Other
factories run after the built-in adapters. A custom protocol is a token of 1–64 characters:
a letter, then letters, digits, `_`, or `-`. Put that token in
`providers.json` as `protocol`.

`PluginClientRequest` carries the endpoint and API key for that call. Do not
log the key. `HttpHeaders` contains the effective global and endpoint request
headers. Apply them to each request, validate them for the protocol, and keep
their values out of diagnostics.
`RequestContext` is an optional accessor. Invoke it for each model request
and retain that request's result through completion, failure, or cancellation.
Call `ReportUsage` once with the actual inference attempts and the fields the
provider reported. Leave unavailable fields null and preserve explicit zero
counts. Cache write breakdown keys are lifetimes in seconds. Both ordinary and
built-in override factories receive this accessor for text and multimodal clients.
`ModelOptions` carries the model's JSON `options` object, or null
when omitted. The factory interprets and validates the object. The host no longer
has sampling settings. The per-request `RequestContext` callback exposes `NativeTools` when
authorized. Append these objects to local declarations before applying
the body overlay if your protocol supports provider-executed tools.
`RequestBody` carries the merged endpoint and model `body`
object, or null. Merge it into each request body after the factory writes it:
objects merge by key, other values replace, and null removes a field.
The request also carries the model's input
declarations (`AudioInput`, `VideoInput`, and `FileInput`), plus `ServiceTier`
and `Speed` when those slots are set.
A factory that cannot write a non-null slot must throw
`NotSupportedException` from `Create` or `CreateMultimodal`. The host
surfaces that when it builds the client, including the first connection
and a later `/tier` or `/speed`. `CreateMultimodal` is used only when
the selected model accepts image input and no built-in factory owns the
protocol.

`PluginModel` and `PluginClientRequest` group constructor parameters by
responsibility. Plugins that construct either type with a previous signature
must rebuild against the current contract. Update positional calls to the
current parameter order or use named arguments.

### Account logins

A provider entry with `"type": "authentication"` names an `integration`. A
plugin supplies one with `IPluginAuthentication`, added through
`PluginContribution.WithAuthentications`. The original constructor is
unchanged and leaves `Authentications` empty.

| Member | Meaning |
| :--- | :--- |
| `Id` | The token a provider entry puts in `integration`: a letter, then letters, digits, `_`, or `-`, 1 to 64 characters. A missing, invalid, or repeated id is omitted with a note. A first-party integration with the same id wins |
| `Validate(PluginAccount)` | Returns null, or a plain-English reason the entry is refused. Check that tokens go only to the address you issued them for |
| `LoginAsync(account, vault, login, token)` | Runs the sign-in and saves the result through `IPluginVault` |
| `CreateHandler(account, vault)` | The handler that attaches the credential, renews it, and retries once after a 401 |
| `RevokeAsync(...)` | Optional. Ends the remote session before the host deletes the saved login and returns a warning when it was not confirmed |

`PluginAccount` carries the provider name, protocol token, `BaseUri`, and
model names, and no credential. `IPluginVault` is the plugin's slot in
`~/.crystal/authentication-credentials.json`: opaque JSON text that the host
writes atomically with owner-only access, and `RunExclusiveAsync`, a
cross-process lock for a rotating refresh token. Never log what the vault
holds. `IPluginLogin` shows text and a link, asks for pasted text, and tries
to open a browser; the terminal draws it as a popup, Server as a `login`
interaction, and Bridge as a form. When `OpenLinkAsync` returns false, call
`ShowLinkAsync`.

The host passes the handler to the plugin's client factory in
`PluginClientRequest.Handler`, with `ApiKey` empty. The factory must send
every request through it; build the client with
`PluginClientRequest.CreateInferenceHttpClient` for model inference. That
client includes account authentication and the session's HTTP raw hooks.
`CreateHttpClient` builds a client with the account handler alone. A factory
that ignores `Handler` sends requests with no
credential. Every built-in factory sends through the handler; a host factory
that does not support one refuses it instead of dropping it.

Throw `PluginAuthenticationException` for a failure the operator can act on;
the host shows its message as written. From `Validate`, `LoginAsync`, and
`RevokeAsync` any other exception is shown with the plugin name and its type,
followed by its message. Keep tokens and authorization codes out of every
message. `crystal
login` and `crystal logout` load only the operator's plugins under
`~/.crystal/plugins`, and only when the integration is not first-party,
because nothing has asked to trust the current directory.

### Web search providers

The executable supplies the built-in search providers directly when it opens
a session. They are available with plugin discovery off.

A plugin adds a search provider with `IPluginSearchBackend`, through
`PluginContribution.WithSearchBackends`. The original constructor is unchanged
and leaves `SearchBackends` empty. `/web provider` lists it, `/web provider
<name>` selects it, and `websearch` calls it, including as a fallback.

| Member | Meaning |
| :--- | :--- |
| `Name` | Lower-case letters, digits, hyphen, or underscore. A missing, invalid, or repeated name is omitted with a note. A built-in provider with the same name wins and the plugin's is ignored with a note |
| `Title` | The name shown to the operator |
| `RequiresKey` | When true, a search with no key fails before the plugin is called |
| `KeyVariable` | The environment variable that supplies the key, or null. The key saved under `Name` in `web-credentials.json` is used when the variable is empty |
| `SearchAsync(request, apiKey, token)` | Returns model-ready text for a `PluginSearchRequest`. Return an empty string for no results. The host applies `maxCharacters` to the returned text |

Throw `PluginSearchException` for a failure the model may see. Its message is
shown as written, and `canFallBack` says whether another provider may be tried.
Any other exception reaches the model as "Plugin '<directory>' failed to
search." with no detail. The plugin receives the search text and the key and
runs in the host process, so keep both out of messages.

### Process commands

`IPluginCliCommand` describes `crystal <name> ...`. It is added with
`PluginContribution.WithCliCommands`, and `PluginCatalog.CliCommands` lists
the admitted ones (a bad or duplicate name is omitted with a note). **No
executable entry point runs them yet.** `crystal` does not look at plugins
before parsing its command line, so a registered process command does
nothing today. The runner is deferred because it must decide, before any
plugin code runs, how to avoid loading plugins for arbitrary first arguments
and which workspaces may supply project plugins. Do not rely on this
contract until a runner exists.

### Classifiers

`IPluginClassifier` runs only after the built-in switch misses. It
assigns risk and authority for an unknown tool. It does not reclassify
`read`, `bash`, or the other built-in names.

### Slash commands

`IPluginCommand` adds a `/name` verb. Built-in verbs and their aliases
win unless the command sets `OverridesBuiltIn`, in which case the plugin
runs instead, also while a turn is active, and the host notes the takeover.
`/help` and completion still list the built-in entry. Names use the same
pattern as tool names. `IPluginCommand.Arguments` optionally supplies a tree
of `PluginCommandArgument` values for argument completion. Each node has a
name, help text, completion keys (default: its name), nested arguments, an
`ArgumentsOptional` flag, and optional `ArgumentsAfterValue` choices. The
tree reaches every front end as `SlashCompletion` values. It is advisory:
execution still receives the original argument string. `IPluginOutput.Write`
and `Fail` become session notes.

#### Documents

`IPluginOutput.WriteDocument(PluginDocument)` writes a titled card into the
transcript. A `PluginDocument` is a title and up to 50 blocks, each one of:

| Block | Content |
|-------|---------|
| `PluginParagraph` | Plain text |
| `PluginKeyValues` | Labelled values, labels aligned |
| `PluginTable` | 1 to 8 columns and rows of the same width |
| `PluginList` | Items, one per line |

Text is plain. The host never reads markup in it, and the plugin picks no
color or width. The terminal draws a rounded card in the current theme. The
server and the bridge send the structured fields, and `PluginDocument.ToText`
is the plain form used where nothing can draw. A cell or paragraph is cut at
500 characters, and a block keeps at most 200 rows or items. Whatever is cut
is counted in `Omitted` and shown as `(N more omitted)`. A table row of the
wrong width throws when the table is built. A host that cannot draw documents
writes `ToText()` as a note, so a plugin written for this call still works
there. Full-screen pages and interactive overlays are not available; see
`TODO.md`.

### Placeholders

`IPluginPlaceholder` adds a `{{name}}` token. The name is 1–64 characters:
a letter, then letters, digits, or `_`. Matching is case-insensitive. The
host rejects a name it already owns. Two plugins cannot share a name; the
first in load order wins and the later one is omitted with a note.

The host calls `Resolve` each time it binds a template, including
attachments, Review, compaction, and image description. The context carries the mode,
workspace, session id, approval mode, provider, model, the current
catalog snapshot, and the live session and review model. Strings the host
does not have yet are empty. The
returned text is inserted as-is. Tokens inside that text are not expanded
again. A throw, or a missing return, leaves the original token and records
an English note.

Before the first `Attach`, the snapshot on that context is empty.

### Status fields

`IPluginStatusField` names one custom status-line field. Add it with
`PluginContribution.WithStatusFields`. The original constructor stays
unchanged. The name starts with a letter, then letters, digits, or single
hyphens, at most 32 characters. Admission is case-insensitive and the host
stores the lowercase form. A built-in status field, `on`, `off`, `reset`,
an illegal token, or a duplicate is omitted with a note. The first loaded
plugin wins.

The host does not place the field on the adaptive status bar, the progress
row, `/status`, or `/stats`. The operator adds the lowercase name to
`statusLine` or `/statusline`. A saved name is kept when the plugin is not
loaded; the custom line omits it and `/statusline` marks it unavailable.

After data directories, the host calls `AttachStatus` with
`IPluginStatusUpdates` when at least one of this plugin's fields was
accepted. That call happens once for the loaded instance. Reloading tools
or changing tool approval does not call it again. A later plugin reload
retires the previous sink first.

`Set` replaces that field's text. `Clear`, or blank text, removes it. The
plugin pushes. The host does not poll and does not run a status timer. A
plugin may call `Set` from any thread it already has, including a timer it
owns. The host keeps one line: control characters and escapes are dropped,
newlines and tabs become spaces, and text longer than 64 characters is cut.
The description shown by `/statusline` is at most 80 characters. The same
text is not published again. A name this plugin did not register is ignored,
and that name is noted once. A sink from an older catalog ignores later
calls. If `AttachStatus` throws, that sink is closed and any text it already
published is removed. The plugin does not choose color, markup, or an extra row.

### Token estimators

Use `CrystalCode.Plugins.Estimation.Interfaces`. A standalone estimator implements
`ITokenEstimator`. Register instances with `PluginContribution.WithTokenEstimators`.
Choose a stable name without spaces. Select it with
`/estimator plugin <directory> <name>`. A provider factory can independently
implement `IProviderTokenEstimator` and expose its estimator through
`TokenEstimator`. This path is selected by `provider` or `auto`.

`Estimate` receives a `PluginModel`, text, and an immutable numeric snapshot.
Return a positive count or null to defer to classic. The host handles empty text.
The model includes the provider, protocol, model identifier, endpoint, limits,
modalities and thinking settings. Text may include private prompts, code and
tool output. Implementations run in process and must be fast, thread-safe and
offline. Do not log text or put it in state.

For incremental progress implement `IStreamingTokenEstimator`. `CreateStream`
receives model facts and the current state. Return a fresh function that
accepts each new reasoning or writing string and returns the cumulative count.
A null or invalid result or an exception switches that attempt to classic.
Without this interface the host estimates buffered text with `Estimate`,
committing each block once it reaches 256 UTF-16 code units. This bounds
rescanning but can introduce rounding differences at block boundaries.

Implement `ITrainableTokenEstimator` for host-managed persistence. `Learn`
receives the model, one complete plain assistant reply, its reported output
token count and the latest state. Return the same array to skip, or a new
immutable array of up to 4096 finite doubles containing aggregate statistics.
Empty means cold start. Keep updates pure and brief. The host runs callbacks outside the file lock
and may repeat them against newer state if a concurrent session commits first. Bump `StateVersion` when the representation changes. No path, credential,
file locking or serialization is required from the plugin.

### Syntax tokenizers

A plugin may supply token colors for assistant Markdown fences in the terminal.
Register `CrystalCode.Plugins.Syntax.Interfaces.IPluginTokenizer` instances with
`PluginContribution.WithTokenizers`. The original `PluginContribution`
constructor is unchanged and leaves `Tokenizers` empty. No language tokenizer
ships with CrystalCode; repository implementations are test samples only.

Existing tokenizer plugins must update the interface namespace to
`CrystalCode.Plugins.Syntax.Interfaces` and rebuild against the current contract.

`Languages` lists aliases owned by the plugin. Each alias is 1–64 ASCII
characters, starts with a letter, and then uses letters, digits, `+`, `#`, `_`,
or `-`. Matching is case-insensitive; the first loaded registration wins each
alias, and later duplicates are omitted with a note. An empty or invalid alias
list omits that tokenizer. The first whitespace-delimited word of a fence's
info string selects the alias: `CS extra-info` selects `cs`. CrystalCode does
not detect languages from filenames or extensions. The host passes the
lowercase alias and the complete fence body with LF line breaks, without the
fence markers or info string, to `TokenizeAsync`.

`PluginSyntaxToken(Start, Length, Kind)` uses zero-based UTF-16 code-unit
offsets into that body. Return an ordered, non-overlapping list of positive
length ranges entirely inside the input. Neither end may split a surrogate
pair. Gaps are allowed and retain the ordinary code style. Return an empty
list for no token colors; do not return null. The kinds and theme names are:

| `PluginSyntaxKind` | Theme name |
| :--- | :--- |
| `Keyword` | `syntax.keyword` |
| `String` | `syntax.string` |
| `Number` | `syntax.number` |
| `Comment` | `syntax.comment` |
| `Type` | `syntax.type` |
| `Function` | `syntax.function` |
| `Operator` | `syntax.operator` |
| `Punctuation` | `syntax.punctuation` |

For example, this deliberately small sample colors just the leading `let`
word for a made-up language. It is not a shipped language tokenizer:

```csharp
using CrystalCode.Plugins;
using CrystalCode.Plugins.Syntax;
using CrystalCode.Plugins.Syntax.Interfaces;

public sealed class SampleTokenizer : IPluginTokenizer
{
    public IReadOnlyList<string> Languages { get; } = ["sample"];

    public Task<IReadOnlyList<PluginSyntaxToken>> TokenizeAsync(
        string language, string text, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<PluginSyntaxToken> tokens = text.StartsWith("let ", StringComparison.Ordinal)
            ? [new PluginSyntaxToken(0, 3, PluginSyntaxKind.Keyword)]
            : [];
        return Task.FromResult(tokens);
    }
}
```

Return `new PluginContribution().WithTokenizers([new SampleTokenizer()])`
from the plugin's existing `Contribute` method to register it. A fence whose
info string starts with `sample` can then use it. Plugins return kinds and
ranges only; the terminal chooses styles from the current theme.

The engine runs plugin entry and result collection access off the calling
thread. It accepts at most 65,536 UTF-16 code units and 16,384 tokens, validates
and copies the result, and waits at most 200 ms. A timeout, exception, or
invalid result disables that tokenizer instance and all its aliases until
plugin reload. `/plugins reload` creates a new service. Diagnostics identify
the plugin directory with a host-authored reason and never include plugin
exception text or the fence body. Oversize input, an unknown alias, or a full
running limit simply produces no tokens.

Two actual tokenizer invocations may run at once per session, shared across
service generations. Timeout requests cancellation and stops waiting; it does
not kill plugin code or release its running slot before it exits. Honor the
cancellation token, keep results stable after return, and allow concurrent
calls. These limits are not a security sandbox for executable plugin code.

The terminal uses a theme-independent cache bounded to 128 entries and 8 MiB,
a queue of 32 requests, two workers, and a 150 ms scheduling delay.
Changed content, viewport, or width requests fences in assistant entries
intersecting the viewport. Completion repaints only read cached ranges, so
evicted history cannot produce a repaint loop. Identical requests share work;
queue overflow drops the oldest pending request. Prefix-related fence bodies
remain independent; there is no stable block identity or per-block streaming
coalescing. Large entries and busy streams may keep ordinary code colors
until revisited. Null and empty results do not request repaint.
Replacing the service clears the cache and drops late results. Unavailable
results retain `code` on `codeBg`. Existing diff line colors and hunk styling
take precedence. User, thinking, tool, result, inline code, and approval content
do not request tokenization. The archive, model requests, and exports keep the
original text. Server, Bridge, and `crystal run` never request tokenization and
add no syntax wire fields or routes. A front end may opt into the engine's
controlled `SyntaxService` through `SessionFrontEnd.SyntaxReady`, called after
plugin attachment; no plugin object is sent in a session event.

All three built-in themes define the eight `syntax.*` names. Custom themes
may override the dotted names directly or use a `syntax` object, including
inside `fallback256`; see [Syntax highlighting](user-guide.md#syntax-highlighting)
for a theme example. Theme changes reuse ranges without calling the plugin
again.

### File formatters

A plugin may format files in process instead of the operator running an
external command. Register `CrystalCode.Plugins.Formatting.Interfaces.IPluginFormatter`
instances with `PluginContribution.WithFormatters`. The original constructor
is unchanged and leaves `Formatters` empty. No formatter ships with
CrystalCode.

A registered formatter does nothing by itself. The operator turns it on by
naming it in `formatter.entries` in `config.json`, in the order formatters
should be tried:

```json
"formatter": {
  "enabled": true,
  "entries": {
    "roslyn": { "plugin": "sample-format", "timeoutSeconds": 20 }
  }
}
```

`Name` is the value an entry writes as `plugin`: 1 to 64 ASCII letters, digits,
hyphens, underscores, or dots, compared without case. The first loaded
registration of a name wins and later duplicates are omitted with a note.
`Extensions` lists the file extensions the formatter handles, each starting
with a dot and holding no path separator, compared without case. An invalid
name or extension list omits that formatter. An entry that names a formatter
that is missing or was disabled shows as unavailable in `/formatters`.

`FormatAsync` gets a `PluginFormatRequest` and returns the formatted text, or
null to leave the file alone:

| Member | Value |
| :--- | :--- |
| `Path` | The workspace-relative path with forward slashes, or the absolute path when the file is outside the workspace |
| `InWorkspace` | `false` for a file in a session-authorized directory outside the workspace. Decide whether to format it |
| `Text` | The file text without its UTF-8 byte order mark |

The plugin never touches the file. The host reads it, skips a file that is
binary, over 2 MiB, or not valid UTF-8, and applies the result: it restores or
normalizes line endings according to the entry's `formatter.lineEndings`,
keeps the byte order mark, refuses a result over the write limit or that is not
valid text, and writes only if the file still holds the bytes it sent. A
failure leaves the file as the tool wrote it, and the next matching entry is
tried.

```csharp
using CrystalCode.Plugins;
using CrystalCode.Plugins.Formatting;
using CrystalCode.Plugins.Formatting.Interfaces;

public sealed class SampleFormatter : IPluginFormatter
{
    public string Name => "sample-format";

    public IReadOnlyList<string> Extensions { get; } = [".sample"];

    public Task<string?> FormatAsync(PluginFormatRequest request, CancellationToken cancellationToken)
    {
        var trimmed = string.Join('\n', request.Text.Split('\n').Select(static line => line.TrimEnd()));
        return Task.FromResult<string?>(trimmed);
    }
}
```

Return `new PluginContribution().WithFormatters([new SampleFormatter()])` from
`Contribute`. The call waits at most the entry's `timeoutSeconds` (default 10,
at most 120). A timeout, an exception, or unusable text disables that formatter
until plugin reload, and the host writes one note naming the plugin directory
without plugin exception text or file text. Two formatter calls may run at once
per session, and a timeout does not kill plugin code or free its slot before it
exits. Honor the cancellation token and allow concurrent calls. These limits
are not a security sandbox for executable plugin code. See
[Formatters](user-guide.md#formatters) for the operator's side.

### Operator notifiers

A plugin may deliver operator notifications in process instead of the operator
running an external command. Register
`CrystalCode.Plugins.Notifications.Interfaces.IPluginNotifier` instances with
`PluginContribution.WithNotifiers`. The original constructor is unchanged and
leaves `Notifiers` empty. No notifier ships with CrystalCode.

A registered notifier does nothing by itself. The operator turns it on by
naming it in `operatorNotify.plugin` in `config.json`, instead of `command`:

```json
"operatorNotify": {
  "plugin": "sample-notify",
  "events": ["approval", "question", "turn"],
  "timeoutSeconds": 10
}
```

`Name` is the value `plugin` writes: 1 to 64 ASCII letters, digits, hyphens,
underscores, or dots, compared without case. The first loaded registration of a
name wins and later duplicates are omitted with a note. `NotifyAsync` gets a
`PluginNotice`:

| Member | Value |
| :--- | :--- |
| `EventName` | `approval`, `question`, `turn`, or `test` |
| `Text` | One plain line, such as `Approval needed: Run bash: git push` |
| `Fields` | The extra values keyed by the suffix a command would see after `CRYSTAL_NOTIFY_`, such as `TOOL`, `SUMMARY`, or `STOP` |
| `Workspace`, `Session` | Workspace root and session id |

Each text and field value is one line of at most 500 characters. An approval
summary can quote the command or path being approved, so it reaches whatever
the plugin sends it to.

```csharp
using CrystalCode.Plugins;
using CrystalCode.Plugins.Notifications;
using CrystalCode.Plugins.Notifications.Interfaces;

public sealed class SampleNotifier : IPluginNotifier
{
    public string Name => "sample-notify";

    public Task NotifyAsync(PluginNotice notice, CancellationToken cancellationToken)
    {
        Console.Error.WriteLine(notice.Text);
        return Task.CompletedTask;
    }
}
```

Return `new PluginContribution().WithNotifiers([new SampleNotifier()])` from
`Contribute`. The call waits at most `timeoutSeconds` (default 10, at most 600).
A timeout or an exception disables that notifier until plugin reload, and the
host writes one note naming the plugin directory without plugin exception text.
A timeout does not kill plugin code, so honor the cancellation token. These
limits are not a security sandbox for executable plugin code. See
[Operator notification](user-guide.md#operator-notification) for the
operator's side.

### Catalog snapshot

`IPluginEnvironment` is read-only. `HomeDirectory` is the resolved absolute
Home root for this process, including a path selected by `--home`; it is not
reconstructed from `CRYSTAL_HOME` or the default location. The environment
does not enable, disable, invoke, or reorder anything, and it does not declare
a load dependency.

| List | Contains |
| :--- | :--- |
| `HomeDirectory` | The resolved absolute Home root. |
| `Plugins` | Every discovered plugin directory, including this plugin. Directory, source (`home` or `project`), display name, enabled, effective, loaded, and skip reason. No assembly path, type name, or manifest path. |
| `ToolSets` | Every discovered external tool set, with the same directory fields. |
| `ExternalTools` | Tools that loaded: name, set, source, and whether the tool is in Plan, Work, or both. |
| `Skills` | Skills the `skill` tool can load right now: name and description. One entry per name. Empty when Skills is off. No file body and no path. |

`enabled` is null when the manifest could not say. Display name is empty
until that plugin loads. Built-in tools are not listed.

### Model facts

`AttachSession` runs with `Attach`, after `Contribute`, and again when
that plugin instance is loaded again. The object stays live. `/model`,
`/approval model`, `/approval thinking`, `/thinking`, `/tier`, and
`/speed` show up on the next read. The host does
not call `AttachSession` again for those changes.

`Session` carries the provider, protocol, model name, context window,
maximum tokens, image input, declared audio, video, and file input, the
current thinking gear, and the selected
service tier and speed. Audio and video
flags copy the model entry. They do not make a turn, a tool result, or
`CreateMultimodal` accept audio or video.
`default` and `off` are host sentinels for thinking. Other thinking values are effort
tokens the model lists. Tokens are stored in lowercase and forwarded
unchanged. `max` and `maximum` are different tokens.
`ServiceTier` and `Speed` are null when that slot is unset. A listed
`default` is a service-tier token, not the thinking sentinel. The plugin
sees the token, not the JSON field name.

`Review.Independent` is true only when review uses its own model. That
model's thinking gear is its stored `thinkingEffort`, `default` when
unset. Its service tier and speed are the tokens saved for that model.
While the switch is off, review uses
the session model, `Model` is null, and a saved provider or model name is
omitted. The facts include the provider's `BaseUri` with user information removed, and no API key, organization, or project.

`PluginPlaceholderContext.Models` is the same live view. It is empty until
the session publishes it.

### Model clients

A model call spends the operator's credentials. It does not enter the
transcript, the approval path, or the turn budget. The entry type receives
clients only when it implements `IPluginModelClient`. The host names that
plugin when it loads, for example `Plugin 'Acme' can call the session and
review models.` Built-in plugins do not receive these clients.

`AttachClients` runs after `AttachSession`. The clients are new instances
on the same provider and model. They are kept apart from the instances
inside a turn or a review.

| Member | Meaning |
| :--- | :--- |
| `Session` | Text client for the session model. |
| `Images` | Image client for the session model, or null when that model does not accept images. |
| `IndependentReview` | True only when review uses its own model. Reading it does not create a client. |
| `Review` | Text client for the review model while `IndependentReview` is true. Null while review uses the session model. |

When `IndependentReview` is true and the review client cannot be created,
reading `Review` fails. The host leaves the session client in place.

The first read creates a client. Later reads return that instance until
the host drops it. The host drops the session and image clients when it
rebuilds the session client, and drops the review client when it rebuilds
the review client or the switch turns off. Read the property again after
that.

`IPluginClientFactory` remains the other direction. It builds a client for
a protocol the built-in adapters do not own.

### Data directories

A plugin that keeps its own runtime state implements
`CrystalCode.Plugins.Data.Interfaces.IPluginDataDirectory`. The host calls
`AttachDataDirectories(globalDataDirectory, projectDataDirectory)` after
`Attach`, and again when the plugin instance is loaded again. The interface
is opt-in, like `IPluginModelClient`.

The global directory is `{home}/data/plugins/<directory>` and is shared
across workspaces. The project directory is
`<workspace>/.crystal/data/plugins/<directory>` and belongs to the current
workspace. The host creates both before that call; a directory that
cannot be created is not reported, so create it when it is missing. They are
separate from the `plugins/` install directory and are not a secret store:
do not write credentials there, and the project directory is inside the
workspace.

A plugin tool that implements `IHostTool` or `IHostMultimodalTool` also
receives the same two directories on `ToolHostContext`.

## Hooks

Hooks run in plugin load order. The next hook sees the previous
replacement. The same pipeline wraps built-in tools, other plugins, and
external tools. A hook that throws is skipped with an English note.

| Hook | May | May not |
| :--- | :--- | :--- |
| `OnSessionStartedAsync` / `OnSessionEndedAsync` | Read workspace root, session id, and approval mode | Prompt the operator, or write `config.json` |
| `OnPrompt` | Append text to the instruction block | Replace Work, Plan, or Review |
| `OnUserMessageAsync` | Rewrite each literal user text part before it is stored | Leave the stored message blank, change its attachment bindings, or run for a side question |
| `OnTurnStartedAsync` / `OnTurnFinishedAsync` | Read the stored user text, mode (`plan`, `work`, or a custom mode name), and, when the turn ends, the stop reason | Change the transcript |
| `TransformModelAsync` | Change user, assistant, or tool-result text for one outbound call, or drop image references already on an item | Reorder, add, or drop items, edit a system message, add an image, or write the archive |
| `TransformModelResponseAsync` | Replace one assistant text block after raw response hooks | Change roles, reasoning, tools, finish reasons or usage |
| `OnModelResponseAsync` | Read the purpose, finish reason, returned items, and usage of one completed model call | Change the transcript, the archive, or the response the host uses |
| `OnToolCallAsync` | Replace the name or arguments | Change the call id, skip the call, or skip approval |
| `OnToolResultAsync` | Replace the text result and, on an image-capable turn, its images | Mark an approval as passed |
| `OnApproval` | Raise risk, or require another prompt | Lower the host risk, or auto-pass |
| `OnCompaction` | Append facts to the summary prompt or the summary body | Drop history, or replace the compactor |

A rewritten tool call is classified and approved again before it runs.
Text-only turns ignore images returned by `OnToolResultAsync`. Image
types are `image/png`, `image/jpeg`, `image/gif`, and `image/webp`.

`RebuildModelAsync` runs before `TransformModelAsync`. Both receive
`PluginModelRequest.Purpose`. The same purpose appears on the read-only
first candidate passed to `OnModelResponseAsync` after completion.

| HTTP purpose | Model purpose |
| :--- | :--- |
| Turn | Work or Plan |
| SideQuestion | Side |
| Compaction | Compaction |
| Review, ExtendedReview | Review, ExtendedReview |
| TopicNaming, ResourceDescription | TopicNaming, ResourceDescription |
| Pursue, PursueCompaction | Pursue, PursueCompaction |
| PluginClient | PluginClient |

Review includes the shared session model. Changing review evidence can
change the verdict. Filter by purpose before rewriting requests. Auxiliary
retries may invoke hooks again. Calls from inside model callbacks skip the
model callbacks to prevent recursion. HTTP hooks still apply.

Turn compaction projects the older turns selected for summarization.
Resource descriptions and multimodal plugin clients expose message text
blocks individually. Their projected requests and completed responses
also include available reasoning text, tool calls and tool results in order.
Read `PluginModelReasoning.Text` in `OnModelResponseAsync` for the first
candidate. Text segments are joined with LF. Opaque provider state alone
produces an empty string. `TransformModelResponseAsync` receives only
assistant message text. For live reasoning events use the text or multimodal
stream callback on `IPluginRawHook`.

In these auxiliary multimodal requests, `RebuildModelAsync` and
`TransformModelAsync` must pass reasoning and tool items through unchanged.
Raw hooks can rewrite system text here too, but must
preserve block IDs, order and roles. The host keeps attachments and other
non-text blocks in place. These message projections exclude attachment bytes. Full raw requests can contain inline media.

`TransformModelAsync` changes only the items sent on that one call. The
stored transcript and the archive stay as they were. Rewriting user,
assistant, or tool-result text can make the model answer from a
conversation the operator did not store. A replacement that reorders,
adds, or drops items, changes a role or a tool call, or edits a system
message is skipped with an English note. Structural changes belong to raw
hooks.

Session start runs after the plugin load, and again when another coding
session becomes active. Session end runs when the session closes, when
`/clear`, `/resume`, or `/fork` replaces it, and before a `/cd` or
`/space` reload. The end callback still carries the workspace and session
being left. A resume that also changes workspace is one end and one start.
`crystal run` closes the session when the process finishes.

## Raw hooks

A raw hook is a privileged, low-level extension point. `IPluginRawHook`
is a separate interface. A plugin registers raw hooks on
`PluginContribution.RawHooks`, apart from `Hooks`. The operator does not
approve them. The host writes one note for each plugin that registers
one, for example `Plugin 'Acme' registered a raw hook.`

To hide these notes at startup and on plugin reload, set
`"showRawHookNotices": false` in `~/.crystal/config.json` and restart
the session. The default is `true`. Hooks still run, `/plugins` still lists
their counts, and failure diagnostics remain visible.

Raw hooks run in plugin load order. The next raw hook sees the previous
replacement. A raw hook that throws is skipped with an English note. The
host does not hold a raw hook to the rules that bind ordinary hooks. It
refuses only what it cannot represent.

| Raw hook | May | May not |
| :--- | :--- | :--- |
| `RebuildModelAsync` | For one outbound call, drop, reorder, add, or rewrite items of any kind. That includes the live system prompt, roles, tool calls, tool results, and reasoning, and it may split a call from its result | Repeat an item id, return empty reasoning text, name an image the session does not hold, add an image to a request that cannot carry images, or write the archive |
| `RewritePrompt` | Replace the composed system text for `work`, `plan`, `review`, or `compaction` with any string, including an empty one. Work and plan text becomes the live system message and is archived | Write `~/.crystal/prompts` |
| `RewriteCompaction` | Replace the compaction user prompt, or the summary body that is stored, with any string, including an empty one | Choose which history is folded, or replace the compactor |
| `RewriteApproval` | After ordinary approval hooks, set any risk, any authority, any summary, and either prompt requirement. The approval policy then uses that classification | Skip that policy |
| `RewriteHttpRequestAsync` | After authentication, replace the method, absolute HTTP(S) URI, headers, content headers, or buffered body of a model inference send | Change the HTTP version, version policy, or private request options through this callback |
| `RewriteHttpResponseAsync` | After account authentication handles any retry, replace the effective status, headers, content headers, or streaming body before the model adapter reads them | Change the 401 already handled by the account integration |

`RebuildModelAsync` sees the same requests as `TransformModelAsync` and
runs first. The stored transcript and the archive stay as they were.

- **Ids.** An item keeps the id the host gave it. A new item needs an id
  the request does not use. An id that returns with a different kind of
  item is a new item.
- **New items.** A new tool result ignores its `Name`, which the host
  derives from the call. New reasoning carries text only, with no
  provider state. Rewriting the text of existing reasoning drops that
  state too.
- **Images.** The host stores image bytes in the session and references
  them by marker. A raw hook can keep, drop, or move an attachment that is
  already in the request, with the same media type. It cannot create an
  image. `PluginModelImage` carries no bytes. Support for new images is
  planned. Only user messages and tool results carry images to the model.
  Images on assistant and system messages become plain text.
  `PluginModelRequest.AcceptsImages` is true only for a work or plan call
  on an image-capable model. Text-only turns, side questions, and
  compaction never send images, so the host skips a replacement that adds
  one there.
- **Provider rules.** The host does not check what a provider accepts. A
  request that splits a tool call from its result, or moves the system
  prompt, can be rejected by the provider. When a work or plan call fails
  after a raw hook changed its request, the host writes a note such as
  `Raw hook 'Acme' changed this model request. The failure may be related.`
  The note is a hint, not a diagnosis.
- **Prompt text.** `OnPrompt` still only appends. `RewritePrompt` then
  replaces the composed system text for that mode. Any returned string is
  used, including an empty one. Work and plan text is what the session
  stores. The files under `~/.crystal/prompts` stay as the operator saved
  them. `RebuildModelAsync` can still change the system item of one outbound
  call after that, without writing the archive.
- **Compaction text.** `OnCompaction` still only appends. `RewriteCompaction`
  then replaces the full compaction user prompt or the stored summary body.
  An empty replacement is kept.
- **Approval.** `OnApproval` can still only raise risk or require another
  prompt. `RewriteApproval` then replaces the classification and may lower
  risk, change authority, change the summary, or clear the prompt
  requirement. The approval policy uses the result.

Both HTTP raw hooks receive the same immutable `PluginHttpContext`.
`Purpose` distinguishes normal turns, compaction, review, extended review,
side questions, topic naming, resource descriptions, Pursue checks and
compaction, and plugin client calls. A `ParentSessionId` identifies a child
call. `InferenceId` correlates the request, any authentication resend, and
the final response. Context also includes the mode, resource kind when
available, provider, protocol, model, service tier, speed, and token limits.
`SessionThinking` is the operator's session selection. `Reasoning` contains
the actual Crystal reasoning options passed to the adapter, including mode,
effort, output, and token budget when set. Built-in adapters also supply
`IsStreaming` and `IsMultimodal`. Custom factories can populate those
optional facts on the HTTP request with `ProviderHttpRequestOptions`. The
older request hook overload with separate provider and model strings is
still called when a plugin only implements that overload.

The hooks return `null` to keep the current message, or use `with` to replace
fields. Header names in snapshots are case-insensitive and values can
repeat. A null request body means no content. The returned URI receives
the returned headers and body, including any credentials the hook kept.
A thrown hook exception or invalid replacement leaves the previous
message in place. Cancellation propagates.

For a response body change, set `PluginHttpResponse.TransformBodyAsync`.
The callback opens a readable stream over the previous body, or supplies a
replacement stream. The host calls it on the first body read and pulls
streaming data as the consumer reads. Forward the cancellation token to
asynchronous reads. The host owns both streams and releases them with the
response. An inherited `Content-Length` is removed when the body changes.
If a transform or its stream fails after the response is accepted, the
read fails and a diagnostic names the plugin and exception type.

The hook runs for built-in text and multimodal inference, including Review,
compaction, and other auxiliary model calls. The request hook runs again
on application retries and authentication resends. The response hook runs
for each response delivered to the adapter. Custom factories can opt in with
`CreateInferenceHttpClient`. Uploads and file metadata, login and token
endpoints, web tools, MCP, and transport-internal redirects are outside
this hook.

More hook methods will be added later. A new method joins `IPluginHook` or
`IPluginRawHook` when its behavior is defined. This build does not reserve
empty methods for them. Whether plugins declare dependencies on one another,
and related loading questions, are under consideration and are not decided.

### Complete model requests and responses

Implement these methods on `IPluginRawHook`. Each accepts the corresponding
Crystal value, a `PluginHttpContext` and a cancellation token. Return
`null` to keep the current value. Replacements reach the next plugin in
load order. The two columns follow the actual client used for the call.

| Text client | Multimodal client |
| :--- | :--- |
| `RewriteModelRequestAsync` | `RewriteMultimodalModelRequestAsync` |
| `RewriteModelStreamEventAsync` | `RewriteMultimodalModelStreamEventAsync` |
| `RewriteModelResponseAsync` | `RewriteMultimodalModelResponseAsync` |

1. The host prepares messages with `RebuildModelAsync` and
   `TransformModelAsync`. The raw request hook then receives the complete
   `ChatRequest` or `MultimodalChatRequest`, including `Items`, `Tools`,
   `Reasoning` and `JsonOutput`. Keep any fields you want to preserve.
   Full requests can contain sensitive media. Separate file upload handles
   remain host-owned. Editing tool definitions only changes the model's view.
2. HTTP hooks run around the actual provider send. Use `InferenceId` to
   correlate model and HTTP callbacks. Authentication resends share it.
   A new provider attempt gets a fresh ID. `Purpose` is the HTTP purpose,
   and `ModelPurpose` distinguishes Work and Plan. Request hooks see the
   initial reasoning options and response hooks see the effective options.
3. For streaming calls each raw event hook returns a list. An empty list
   drops the event. Multiple events expand it. Preserve valid candidate and
   item indices and completion events. Event-only plugins stream live.
4. Raw response hooks receive all candidates and usage. They can replace
   messages, reasoning, tool calls, finish reasons or usage. Tool calls
   still pass through the normal executor and approval checks. The ordinary
   `TransformModelResponseAsync` then receives each assistant text block.
   The host gives `OnModelResponseAsync` the effective first candidate.
   Changes can affect review verdicts, stored text and usage accounting.

Implementing a complete response hook buffers streams of the corresponding
type, even when the hook returns `null`. The ordinary text transform buffers
both types. The host replays the final response so displayed and stored
output agree. Chunk boundaries and intermediate usage updates can change.
Use only the event hook if immediate output matters.

For example, this raw hook removes tools from a text topic naming request
while preserving reasoning and JSON output settings.

```csharp
public ValueTask<ChatRequest?> RewriteModelRequestAsync(
    ChatRequest value, PluginHttpContext context, CancellationToken cancellationToken = default) =>
    ValueTask.FromResult<ChatRequest?>(context.ModelPurpose == PluginModelPurpose.TopicNaming
        ? new ChatRequest(value.Items, [], value.Reasoning, value.JsonOutput)
        : null);
```

## Load context

Each plugin gets one non-collectible `AssemblyLoadContext`.

Shared assemblies come from the host: `Crystal`, `Crystal.Tools`,
`CrystalCode.Tools`, and `CrystalCode.Plugins`. Other dependencies must
resolve inside the plugin directory. The host does not probe the NuGet
cache or the workspace.

`CrystalCode`, `CrystalCode.Engine`, `CrystalCode.Display`, and
`CrystalCode.Providers` are refused, including as the entry assembly.
The context is not collectible. There is no hot reload, signing check,
or marketplace.

## Not included

- MCP. It is a separate client, not a plugin. See [mcp.md](mcp.md).
- ACP. The Agent Client Protocol is a high-priority front end named Bridge
  (`crystal bridge`). It is not in this build and not a plugin.
- Collectible unload and hot reload.
- Adjusting a built-in tool's description or schema in place. A plugin
  replaces the whole tool instead. Disabling a built-in tool is the
  operator's `/tools builtin` and `--disable-tool`.
- Hooks on external tool sets.
- A module system below plugins and raw hooks. A later one may reach the
  host through reflection or another mechanism. Its behavior and ownership
  are not defined, and this build does not reserve types for it.
- Further plugin capabilities, including custom tool execution modes. They
  are deferred. The set is not closed. This build does not reserve a flag,
  configuration field, or public type for them. A custom execution mode
  cannot bypass approval or `ToolInvocationPolicy`, and it does not change
  the serial execution of ordinary tools.
