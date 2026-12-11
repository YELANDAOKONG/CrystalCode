# Session storage formats

CrystalCode supports two session backends, selected by `sessionStorage` in
`~/.crystal/config.json` or by the process-only `--session-storage` flag:

- `sqlite` (default): `~/.crystal/sessions.db`, a relational database.
- `json`: one UTF-8 JSON document at `~/.crystal/sessions/<id>.json`.

`searchAllSessionStorages` is `false` by default. When it is `true`, reads
search both backends and resolve a duplicate id to the document with the later
`updatedUtc`; writes still target only the selected backend. `crystal sessions
convert --from json|sqlite --to json|sqlite` copies sessions in either
direction. It skips destination ids unless `--overwrite` is specified and
leaves the source untouched. The default output uses a rich progress bar and
reports converted and skipped totals. Use `--format text` for plain per-session
progress and a plain-text summary.

## JSON session document

The JSON backend writes the Engine's session interchange document using
camelCase names, UTF-8 without a byte-order mark, and indented formatting. Null
properties are omitted. The file name is `<id>.json`; `id` is also stored in
the document. The format has no version field. JSON properties not listed
below are not part of this session document contract.

| Property | Shape | Meaning |
| --- | --- | --- |
| `id` | string | Session identifier. |
| `workspace` | string | Workspace path saved with the session. |
| `planMode` | boolean | Whether the built-in mode is Plan. |
| `mode` | string or null | Custom mode name; null for the built-in modes. |
| `access` | array of `{ path, mode, sourcePath? }` | Saved directory access rules. |
| `disabledBuiltInTools` | `{ plan?, work? }` or null | Session-local disabled built-in tool names. |
| `createdUtc`, `updatedUtc` | ISO-8601 timestamp or null | Creation and latest-save timestamps. |
| `items` | array of transcript items | Live transcript used as model context. |
| `archive` | array of transcript items or null | Append-only operator history; null means use `items` when reading older documents. |
| `images` | array of attachment references | Legacy property name for all four attachment kinds. Rows contain `number`, `mimeType`, optional base64 `data` or `contentHash`, optional document `fileName`, and optional remote image `uri`. |
| `children` | array of child session objects | Child Agent metadata, model settings, transcripts, todos, attachments, usage, and notes. |
| `imageMarkersTagged` | boolean | Whether image markers have been tagged in the transcript. |
| `todos` | array of `{ id, content, status }` | Session todo list. |
| `userTurns`, `modelCalls`, `toolCalls` | integer | Session activity counts. |
| `usage`, `cumulativeUsage` | `{ inputTokenCount, outputTokenCount, reasoningTokenCount? }` or null | Last-turn and cumulative token usage. |
| `cacheUsage` | object or null | Cache totals, coverage, and writes grouped by lifetime. |
| `cacheUsageSamples` | array or null | Dated per-request cache usage samples. |
| `topic`, `topicSource` | string or null | Session title and whether it was model- or operator-set. |
| `pursue` | object or null | Pursued objective and retained checker history. |

Transcript items are typed by `kind`. Message items use `role` and `text`; tool
calls use `callId`, `name`, `arguments`, and `inputKind`; tool results use
`callId`, `text`, and `status`; reasoning items use `segments`, `stateFormat`,
and opaque base64 `stateData`. Fields not used by a kind are omitted when null.

Image, audio, video, and document bytes are stored separately under
`~/.crystal/media` by content hash. MIME type identifies the attachment kind.
Inline `data` remains accepted in JSON and moves to the shared media store on
save. A remote image uses `uri`. JSON export inlines available bytes.

The SQLite schema stores the same logical data in PascalCase relational tables
and typed columns. Transcript items, reasoning segments, access rules, todos,
attachments, child state, cache usage, and Pursue history are separate rows.
The existing `Images` table stores all attachment kinds. Its `Uri` column
holds an absolute URI for remote images or an escaped relative filename for
documents. Dates are stored as UTC ticks, provider reasoning state as a
BLOB, and attachment bytes remain in the shared content-addressed media
files.
