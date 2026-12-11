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
| `attachments` | array of attachment references | Required for parent and child session objects. Rows contain `number`, `mimeType`, optional base64 `data` or `contentHash`, optional document `fileName`, and optional remote image `uri`. |
| `children` | array of child session objects | Child Agent metadata, model settings, transcripts, todos, attachments, usage, and notes. |
| `attachmentMarkersTagged` | boolean | Whether transcript attachment references carry the provenance prefix. Imported untagged image references can be tagged from the saved image numbers. |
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
The `Attachments` table stores all four kinds. `FileName` holds the document
filename, and `Uri` holds the absolute URL of a remote image. Dates are stored as UTC ticks, provider reasoning state as a
BLOB, and attachment bytes remain in the shared content-addressed media
files.

## Upgrade from the previous attachment schema

SQLite session schema 2 requires an explicit upgrade. The new executable
refuses schema 1. JSON session documents and JSON exports now use
`attachments` and `attachmentMarkersTagged`.

1. Stop CrystalCode and back up its Home, including `sessions.db`,
   `sessions/`, and `media/`. Work on a copy first.
2. With the previous executable, run
   `crystal sessions convert --from sqlite --to json` against the copy if
   it contains a SQLite database. Set `CRYSTAL_HOME` to the copy for the
   conversion commands. If you have the same ID in both backends,
   choose which copy to keep before converting. The previous executable
   decodes document filenames from SQLite into the JSON `fileName` field.
3. In each session JSON, rename the top-level `images` to `attachments`
   and `imageMarkersTagged` to `attachmentMarkersTagged`. Rename every
   child's `images` to `attachments`. Supply an empty `attachments` array
   wherever the previous field was absent. For JSON exports, apply these
   edits inside `session`. Preserve media hashes, filenames, and remote URIs.
4. Move the schema 1 database and any SQLite sidecars out of the copy's
   active Home. To recreate SQLite with the new executable, run
   `crystal sessions convert --from json --to sqlite` there. For JSON-only
   use, keep the converted JSON in `sessions/`. Keep `media/` with either
   backend and verify a resumed session before replacing the active Home.
