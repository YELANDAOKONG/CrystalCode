# Session storage formats

CrystalCode supports two session backends, selected by `sessionStorage` in
`~/.crystal/config.json` or by the process-only `--session-storage` flag:

- `sqlite` (default): `~/.crystal/sessions.db`, a relational database.
- `json`: one UTF-8 JSON document at `~/.crystal/sessions/<id>.json`.

`searchAllSessionStorages` is `false` by default. When it is `true`, reads
search both backends and resolve a duplicate id to the document with the later
`updatedUtc`; writes still target only the selected backend.

## Default categories by source

To list sessions created by `crystal run` under Interactive, add this setting
to `~/.crystal/config.json` and restart CrystalCode.

```json
{
  "sessionCategories": {
    "run": "interactive"
  }
}
```

Keys are `terminal`, `run`, `server`, `web`, and `bridge`. Each accepts
`interactive`, `automation`, or `archived`. Omitted sources keep their built-in
defaults. Run defaults to Automation. All other sources, including older
sessions without a source, default to Interactive.

The setting applies to new and existing sessions without rewriting them.
A manual move takes priority. Choose Default in the move menu to follow
the configured mapping again.

## Copy saved sessions

```sh
crystal sessions convert --from json --to sqlite --dry-run
crystal sessions convert --from sqlite --to json --id SESSION_ID \
  --from-home "/path/to/source" --to-home "/path/to/destination"
```

| Option | Behavior |
| --- | --- |
| `--from <sqlite\|json>`, `--to <sqlite\|json>` | Required backends. A copy within one Home requires different backends. Separate Homes also support copying between stores of the same kind. |
| `--home <PATH>` | Default for both paths. Without it, use `CRYSTAL_HOME` or `~/.crystal`. |
| `--from-home <PATH>`, `--to-home <PATH>` | Override either Home independently. Paths are directories. Relative paths are resolved from the current working directory. |
| `--id <ID>` | Copy one exact session id. By default, scan the source store. |
| `--dry-run` | Check source data, destination conflicts, and attachments for sessions that would be copied. A preview creates no session, lock, or media files and does not check whether a session is currently held. |
| `--overwrite` | Replace destination sessions with matching ids. The default skips an existing destination id. |
| `--format <text\|json>` | Choose plain per-session progress and a summary, or a single JSON summary. By default, a terminal gets a progress bar and redirected output gets plain text. |

The command preserves session ids, timestamps, workspace paths, and access
paths. It copies referenced local media when moving between Homes, including
media used by child sessions. Remote image references stay as URLs. Missing
source stores, invalid or missing media, and mismatched JSON ids are reported as errors. A copy
holds the source and destination session locks while processing each id.
The source session data remains available. The command leaves backend
selection and other Home settings to the operator.

The exit code is `0` when all sessions were copied or skipped because the
destination already has them, `1` for an error or an occupied session, and
`130` for an interruption. Sessions already committed remain available and
the command can be run again. The JSON summary contains `dryRun`,
`converted`, `wouldConvert`, `skipped`, `occupied` session ids, `errors`,
and `cancelled`.

## JSON session document

The JSON backend writes the Engine's session interchange document using
camelCase names, UTF-8 without a byte-order mark, and indented formatting. Null
properties are omitted. The file name is `<id>.json`; `id` is also stored in
the document. The format has no version field. JSON properties not listed
below are not part of this session document contract.

| Property | Shape | Meaning |
| --- | --- | --- |
| `id` | string | Session identifier. |
| `source` | string or null | Creation entry (`terminal`, `run`, `server`, `web`, `bridge`). Missing means unknown. |
| `category` | string or null | Operator override (`interactive`, `automation`, or `archived`). Missing uses the source default described above. |
| `workspace` | string | Workspace path saved with the session. |
| `planMode` | boolean | Whether the built-in mode is Plan. |
| `mode` | string or null | Custom mode name; null for the built-in modes. |
| `access` | array of `{ path, mode, sourcePath? }` | Saved directory access rules. |
| `disabledBuiltInTools` | `{ plan?, work? }` or null | Session-local disabled built-in tool names. |
| `createdUtc`, `updatedUtc` | ISO-8601 timestamp or null | Creation and latest-save timestamps. |
| `items` | array of transcript items | Live transcript used as model context. |
| `archive` | array of transcript items or null | Append-only operator history; null means use `items` when reading older documents. |
| `attachments` | array of attachment references | Required for parent and child session objects. Rows contain required `kind`, `number`, `mimeType`, optional base64 `data` or `contentHash`, optional document `fileName`, and optional remote image `uri`. |
| `children` | array of child session objects | Child Agent metadata, model settings, transcripts, todos, attachments, usage, and notes. |
| `attachmentMarkersTagged` | boolean | Whether transcript attachment references carry the provenance prefix. Imported untagged image references can be tagged from the saved image numbers. |
| `todos` | array of `{ id, content, status }` | Session todo list. |
| `userTurns`, `modelCalls`, `toolCalls` | integer | Session activity counts. |
| `usage`, `cumulativeUsage` | `{ inputTokenCount, outputTokenCount, reasoningTokenCount? }` or null | Last-turn and cumulative token usage. |
| `cacheUsage` | object or null | Cache totals, coverage, and writes grouped by lifetime. |
| `cacheUsageSamples` | array or null | Dated per-request cache usage samples. |
| `topic`, `topicSource` | string or null | Session title and whether it was model- or operator-set. |
| `pursue` | object or null | Pursued objective and retained checker history. |

Transcript items are typed by `kind`. Messages have `role`. Tool calls have
`callId`, `name`, `arguments`, and `inputKind`. Tool results have `callId`
and `status`. Reasoning items have `segments`, `stateFormat`, and opaque
base64 `stateData`. Messages and tool results store `text` for ordinary
text-only items. Items with attachments store an ordered `content` array
of `{ text }` and `{ attachmentKind, attachmentNumber }` parts. A literal
text part can contain a marker-shaped string. A saved reference may remain
after its media file disappears. Unused fields are omitted when null.

Image, audio, video, and document bytes are stored separately under
`~/.crystal/media` by content hash. The required `kind` is `image`, `audio`,
`video`, or `document`. The Engine uses that kind's format detector to
check inline and saved bytes against the recorded `mimeType`. Inline `data`
in JSON moves to the shared media store on save. A remote image uses `uri`.
JSON export inlines available bytes.

The SQLite schema stores the same logical data in PascalCase relational tables
and typed columns. Transcript items, reasoning segments, access rules, todos,
attachments, child state, cache usage, and Pursue history are separate rows.
The `Attachments` table stores the required `Kind` as text. `FileName`
holds the document filename, and `Uri` holds the absolute URL of a remote
image. Dates are stored as UTC ticks, provider reasoning state as a BLOB,
and attachment bytes remain in the shared content-addressed media files.

## Upgrade from SQLite schemas 3 through 6

Schema 7 adds the SessionMetrics table. Normal use upgrades the session
database automatically. Older executables supporting only schema 6 or
earlier cannot open an upgraded database. Upgrade all processes sharing a
home together. Back up the database before upgrading if you need to revert.

The equivalent JSON field is `metrics`. A session stores aggregate tool
outcomes, main request timing and retry statistics, and the number,
latest completion time and duration of applied context compactions.
Timing values use 100 ns ticks. Missing historical values cannot be
reconstructed. Tracking starts when the upgraded program runs the session.
Clearing or forking starts new counters.

Schema 6 adds nullable text columns `Source` and `Category` to `Sessions`.
Normal startup upgrades the database on first use. Existing rows keep both
columns null. Older executables that only support schema 5 cannot open the
upgraded database. Use the same release for processes sharing a home.

SQLite session schema 5 adds the `ReasoningTotals` table. A row with a null
count records that the session is tracked and no request has supplied a
count. Saved sessions without a row still use their legacy usage snapshots.
The equivalent JSON field is `reasoningStats`.

Opening a schema 3 or 4 database during normal operation adds the missing
tables in one transaction. Schema 3 also gains the `TranscriptContentParts`
table introduced in schema 4. Conversion reads schemas 3 through 6 without
upgrading the source. Reading legacy transcript rows restores trusted
attachment associations in order, and saving a resumed session writes
the recovered parts. Older JSON with saved marker text is also read and
converted on save.

## Upgrade from SQLite schema 1 or 2

Schema 3 introduced the required attachment `Kind`. This build requires the
conversion below for schemas 1 and 2 and JSON attachment rows missing `kind`.

1. Stop CrystalCode and back up its Home, including `sessions.db`,
   `sessions/`, and `media/`. Work on a copy first.
2. Set `CRYSTAL_HOME` to the copy. Use the executable that supports the old
   SQLite schema to run `crystal sessions convert --from sqlite --to json`.
   If an ID exists in both backends, choose the copy to keep before
   converting. The old executable exports saved document filenames as
   `fileName`.
3. For older JSON using `images`, rename that field to `attachments` on the
   session and each child. Rename the session's `imageMarkersTagged` field
   to `attachmentMarkersTagged`. Supply an empty `attachments` array where
   the old field was absent. In each attachment row, record the original
   kind as `image`, `audio`, `video`, or `document`. Use the original format
   and transcript marker to resolve ambiguous rows. Preserve media hashes,
   MIME types, filenames, and remote URIs. For exports, apply the edits
   inside `session`.
4. Move the old SQLite database and its sidecars out of the copied Home.
   With the new executable, run `crystal sessions convert --from json --to sqlite`
   to create the current schema, or keep the converted JSON in `sessions/`.
   Keep `media/` with either backend and verify a resumed session before
   replacing the active Home.
