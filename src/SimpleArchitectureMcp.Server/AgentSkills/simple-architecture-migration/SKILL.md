---
name: simple-architecture-migration
description: Copy issues between Jira and GitHub (comments, labels, status, assignees, attachments) with the local simple-architecture-mcp CLI, safely and resumably. Use when asked to migrate, copy or move issues between Jira and GitHub.
compatibility: Needs the simple-architecture-mcp executable on this computer with Jira and GitHub configured on its settings page. Runs it directly; no PowerShell or shell script needed.
metadata:
  module: migration
  publisher: simple-architecture-mcp
---
# Jira <-> GitHub migration via simple-architecture-mcp

Run the simple-architecture-mcp executable directly:

    __COMMAND__ skill migration migrate-issues [--option value]...

stdout is one JSON object: `{"ok":true,"result":"..."}`, or `{"ok":false,"error":{"code","message"},"preview":"..."}`.
Exit codes: 0 ok, 2 bad arguments, 3 not configured, 4 needs `--confirm`, 5 Jira or GitHub failed.

The copy runs inside simple-architecture-mcp. Never read issues yourself to recreate them.

1. Scope: agree with the user on the source (`--issue OPS-1 --issue OPS-2`, or `--query "<JQL or GitHub search>"`)
   and the `--target` (`owner/repo` to copy from Jira, or a Jira project key to copy from GitHub).
2. Preview: run with `--limit 5` and without `--confirm`. It writes nothing, exits 4, and `preview` holds the dry run.
   Show those lines. Check the labels, and that people come out as mapped users rather than plain names.
3. Small batch: once the user agrees, run the same command with `--confirm`. Ask them to check one created issue.
4. The rest: pass `--cursor` from "next cursor" until there is none, with `--limit` at most 25, adding `--confirm`
   only for runs the user approved. Report one line per batch.
5. Errors: rerun the same command. Copied issues are skipped, so a rerun resumes and never duplicates.

Don't edit the migration record file, and don't delete created issues without asking.

__EXECUTION__
