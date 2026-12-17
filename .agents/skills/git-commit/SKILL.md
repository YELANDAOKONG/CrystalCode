---
name: git-commit
description: >
  Use this skill when the user asks to commit the current change, write a
  commit message, or split work into commits in this repository. Covers how
  to group changes into commits and the mandatory Conventional Commits
  subject format. Trigger it for requests like "commit this", "write the
  commit message", or "make the commits", even when the user does not
  mention the format.
---

# Git Commit

## Select the requested action

Choose the row matching the request before running any command.

| Request | Action |
| --- | --- |
| Write a message | Use the supplied diff or inspect the requested changes. Return text only. Leave the index and history untouched. |
| Commit staged changes | Inspect git diff --cached and commit that exact selection. Leave unstaged hunks alone. |
| Commit this fix | Inspect git status --short, git diff and git diff --cached. Stage only changes belonging to the fix, including its tests and docs. |
| Split into commits | Group related hunks by independently understandable change. Verify and commit one group at a time. |

For mixed files select hunks. If unrelated changes are staged, isolate the
requested selection without disturbing the index contents for other work.
If scope remains genuinely ambiguous, ask which changes belong. Review the exact
commit diff, run required checks and verify status afterward. Report the hash
and any remaining changes. Pushing requires a push request.

## Workflow for a requested commit

1. Inspect the change with `git status`, `git diff`, and `git diff --staged`.
   Use `git log` to see recent subjects when the type is unclear.
2. If both staged and unstaged edits are requested and belong to the same change, stage the relevant hunks and
   make one commit.
3. If one commit is not enough, create multiple commits, each with a
   compliant subject.

## Message format (mandatory)

Use Conventional Commits. Write each subject on one line:

```text
<type>: <summary>
```

- Lowercase type, then a colon, then exactly one space.
- Allowed types: `feat`, `fix`, `docs`, `chore`, `refactor`, `test`, `perf`,
  `build`, `ci`, `revert`, `init`.
- Summary in plain English, imperative mood ("add", not "added").
- No trailing period. No emoji.
- Subject is 72 characters or fewer.

Examples:

```text
feat: add prompt set selection to crystal run
fix: keep composer cursor after paste
docs: describe bridge opt-in capabilities
```
