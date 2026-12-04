# Agent Skills without MCP

Some coding agents can't connect to an MCP server, for example because an organization turned MCP off. simple-architecture-mcp therefore also ships **downloadable Agent Skills**. They use a supported command-line interface of the same program instead of MCP:

```
coding agent → installed skill (SKILL.md) → simple-architecture-mcp(.exe) skill <domain> <operation> → the same services as the MCP tools → Confluence, Jira, GitHub, Archi
```

The agent runs the **compiled executable directly**; no script is needed. Each skill also ships optional `scripts/run.sh` and `scripts/run.ps1` wrappers, but the skills work without them, including on Windows machines where PowerShell script execution is disabled (see [Restricted environments](#restricted-environments)).

* **No MCP involved.** The skill runs a normal program on your computer, the way an agent runs `git` or `npm`. It is not an MCP client or proxy, and it doesn't start or talk to the server.
* **Same behavior as the tools.** Every command calls the same service as its MCP tool, with the same compact output, validation, path guards and version handling. A command works exactly when its tool would be listed.
* **Credentials stay in simple-architecture-mcp.** The CLI reads them from your settings (the settings page, the environment or `appsettings.json`). A skill holds no tokens; the only thing installed with it is the path of the executable.
* **Writes need your OK.** A command that changes Jira, Confluence or GitHub does nothing without `--confirm`. Instead it exits with code 4 and prints a preview. The skills tell the agent to show you that preview and ask first.

> **Not a way around a policy.** If your organization turned off MCP *because* it doesn't want AI agents to reach these systems, this doesn't change that; ask first. An administrator can switch the interface off or to read-only with `SimpleArchitectureMcp:SkillCli` (see [Policy](#policy)).

## One program per system (recommended)

Each system also has its own small program: `simple-architecture-jira`, `simple-architecture-confluence`, `simple-architecture-github`, `simple-architecture-archi` and `simple-architecture-migration` (about 10 to 13 MB each, no web server, no MCP, no port). Every user installs only the skill they need, for the system they use, with the token they created:

1. Get the program for your system and OS: download it from the [releases](../../../releases) (`simple-architecture-jira-win-x64.zip`, `…-linux-x64.tar.gz`, …), or on macOS and Linux `brew install dapplo/tap/simple-architecture-jira`. A browser download on macOS or Windows asks before it runs: see ["Unidentified developer" warnings](../README.md#unidentified-developer-warnings-browser-downloads).
2. Configure it yourself, **in a terminal**: `simple-architecture-jira config`. It opens a small terminal UI that explains each setting, checks what you enter, shows a summary to confirm, saves the settings and tests the connection; see [What `config` asks](#what-config-asks). `config --show` shows what is set and where (tokens only as *set*), `config --clear` removes the settings and the token (like `config` itself, only in a terminal).
3. Use it directly (`simple-architecture-jira search --query "…"`), or install the skill for your agent: `simple-architecture-jira install --client copilot` (your user folder), or `--client copilot --scope project --project-dir <repo>` (e.g. `<repo>/.github/skills`), or `--dir <skills folder>`. This creates one self-contained folder:

   ```
   simple-architecture-jira/
     SKILL.md                         runs bin/simple-architecture-jira by its full path
     bin/simple-architecture-jira     a copy of the program
     config.json                      optional: settings for this skill only; no secrets
     .gitignore                       `*`: the folder never ends up in the repository
   ```

   The downloaded file isn't needed afterwards. Installing again (a newer download) updates the program and `SKILL.md` and keeps `config.json`. With Homebrew, run `install` again after `brew upgrade`: the skill keeps its own copy of the program.
4. Start a new agent session so it picks up the skill.

### What `config` asks

`config` opens a small terminal UI (on stderr). Each setting comes with what it is, an example or its default, whether it's required, and for tokens the page where you create one (clickable in terminals that support links).

- Text fields start with the saved value already filled in: **Enter** keeps it, or edit it with the arrow keys and Backspace. Running `config` again only changes what you touch.
- Type **`-`** to clear an optional value. A required value can't be left empty.
- Choices (Deployment, Renderer, …) are picked with **↑ ↓** and Enter; the saved choice (or the default) is preselected.
- Web addresses must start with `https://` (or `http://`), e-mail addresses need an `@`; anything else shows a hint and is asked again.
- Tokens show as `*` while you type or paste them. Enter keeps a saved token.
- A summary table comes last; nothing is saved until you answer *y*. **Ctrl+C** stops at any point without saving.

```
── Jira ────────────────────────────────────────────────────────

Base URL (required)
  The address of your Jira site, as you open it in the browser.
  Cloud: https://your-site.atlassian.net
  Data Center: https://host/context-path
  Example: https://acme.atlassian.net
Base URL: https://acme.atlassian.net

Deployment (optional, default Auto)
  Auto: Cloud for *.atlassian.net or when an email is set, otherwise Data Center.
> Auto
  Cloud
  DataCenter

API token (required)
  Cloud: an API token, created at https://id.atlassian.com/manage-profile/security/api-tokens
  Data Center: a personal access token (your profile picture > Profile > Personal Access Tokens).
  Type or paste it; it shows as *.
API token: ************************

                        Summary
┌────────────┬──────────────────────────────────────────┐
│ Setting    │ Value                                    │
├────────────┼──────────────────────────────────────────┤
│ Base URL   │ https://acme.atlassian.net               │
│ Email      │ jane.doe@acme.com                        │
│ Deployment │ Auto (default)                           │
│ API token  │ new, goes to Windows Credential Manager  │
└────────────┴──────────────────────────────────────────┘
Save these settings? [y/n] (y):
```

The UI works in Windows Terminal and the Windows console, macOS Terminal and iTerm2, and Linux terminals. **`config --plain`** asks line by line instead (for screen readers, or a terminal that doesn't handle the UI); there, Enter keeps the value in `[brackets]` and a choice takes its name or number. `config` falls back to these plain questions by itself when the terminal can't move the cursor.

| Program | Asks for |
|---|---|
| `simple-architecture-jira`, `-confluence` | **Base URL**; **Email** (Cloud only, the address you sign in with); Deployment (*Auto* detects Cloud from `*.atlassian.net`); **API token** (Cloud: [create one](https://id.atlassian.com/manage-profile/security/api-tokens); Data Center: a personal access token from your profile). Confluence also asks which diagram apps to use. |
| `simple-architecture-github` | Enterprise URL (empty for github.com); default repository (`owner/repo`); **personal access token** ([create one](https://github.com/settings/personal-access-tokens/new): Issues read/write and Metadata read). |
| `simple-architecture-archi` | **Archi executable** (full path of `Archi.exe`, the Linux launcher or `Archi.app`); renderer (*HtmlReport* or *jArchi*); output folder. |
| `simple-architecture-migration` | The Jira and GitHub settings above, then the user map (`jdoe=octocat, …`), how attachments move (*Link* or *Commit*), the attachment branch and the migration record file. |

After saving, `config` tests each connection. If a test fails it says why (wrong URL, token rejected, Archi not found); run `config` again and press Enter for everything that was right.

**Where the settings go.** The URL, e-mail and other settings (never the token) are in a file per program in your user config folder, next to the server's `settings.json`: `~/.config/simple-architecture-mcp/jira.json` on Linux and macOS, `%APPDATA%\simple-architecture-mcp\jira.json` on Windows. The program on your `PATH` (Homebrew) or an extracted download uses that file, and so does every installed skill, so one `config` covers them all. An installed skill that should use other settings (another Jira for one repository) gets its own `config.json`: create it in the skill folder with `{}` and run `config` on its copy (`<skill folder>/bin/simple-architecture-jira config`). When that file exists, the skill uses it instead of the user file.

**Where the token goes.** Never into the skill folder or the repository. `config` stores it in the operating system's credential store: Windows Credential Manager, the macOS Keychain, or the Secret Service (GNOME Keyring, KWallet) on Linux. Where none is available (a server without a desktop session), it falls back to `~/.config/simple-architecture-mcp/credentials.json`, readable only by you (`SIMPLE_ARCHITECTURE_CREDENTIALS=file` forces that). The token is filed under the base URL it was entered for: if the settings file is changed to point to another host, the program finds no token for it and sends nothing. On macOS, the Keychain entry trusts the program that saved it: another copy (the Homebrew program and an installed skill, or a new build after an update) gets the macOS prompt once; *Always Allow* lets that copy read it from then on.

**The agent can't configure it.** `config` refuses to run without a terminal (an agent's piped input), and every *not configured* error tells the agent that the user runs `config` themselves and that it must never ask for tokens. The program reads only its settings file (above), the credential store and environment variables (`Jira__ApiToken`, … for CI), never an `appsettings.json` from the agent's working directory.

The rest of this page describes the other way: skills that call the full `simple-architecture-mcp` program, configured on its settings page. Both behave the same towards the agent (same operations, output and exit codes).

## Install (with the full program)

1. Start simple-architecture-mcp and configure the modules you need on its settings page (`http://localhost:5180/`), as for MCP. The skills don't need the server afterwards: when you're done (and have installed the skills, step 2), click **Stop server** at the bottom of the page.
2. Install the skills for your agent, in one of these ways:
   * **Settings page → Skills tab:** pick your agent and click **Install**, or **Download .zip** and unzip it into the folder shown.
   * **Command line:** `simple-architecture-mcp skill install --client claude-code` (add `--scope project` to install into the current repository instead of your user folder).
   * **Into a repository** (settings page: **In a repository**; command line: `--scope project --project-dir <repo>`): the skills go into the agent's project folder, e.g. `<repo>/.github/skills` for Copilot, and call `simple-architecture-mcp` by name instead of this machine's path, so you can commit them. Everyone who uses them needs simple-architecture-mcp on `PATH`. `--with-executable-path` writes the full path instead, for a repository only you use.
   * **Release download:** `simple-architecture-mcp-skills.zip` from the [releases](../../../releases). Unzip it into your agent's skills folder and put `simple-architecture-mcp` on your `PATH`: these skills call it by name, because the release can't know where you put it.
3. Start a new agent session so it picks up the skills.

**Install** and the page's **Download .zip** write this executable's full path into each `SKILL.md`, so the agent runs exactly this program and nothing has to be on `PATH`. If you move the executable, install again.

Only the skills of **configured** modules are installed, so unused ones cost nothing; `--all` (or the checkbox on the page) installs all of them. `--wrappers=false` (for `install` and `package`) leaves out the optional wrapper scripts entirely. Installing again updates the skills. A folder of the same name that isn't one of ours is never replaced (unless you pass `--force`).

### Where each agent reads skills

Agents follow the same [Agent Skills](https://agentskills.io) format (a folder with `SKILL.md`, here plus `scripts/`), but read it from different places and start skills differently.

| `--client` | Agent | User folder | Project folder | How a skill starts |
| --- | --- | --- | --- | --- |
| `claude-code` | Claude Code | `~/.claude/skills` | `.claude/skills` | Automatically by description, or `/simple-architecture-jira` |
| `codex` | OpenAI Codex | `~/.agents/skills` | `.agents/skills` | Automatically, or `$simple-architecture-jira`; `/skills` lists them |
| `copilot` | GitHub Copilot (VS Code agent mode, Copilot CLI) | `~/.copilot/skills` | `.github/skills` | Automatically in agent mode; `/` in chat |
| `cursor` | Cursor | `~/.cursor/skills` | `.cursor/skills` | Automatically in Agent chat; `/` |
| `gemini` | Gemini CLI | `~/.gemini/skills` | `.gemini/skills` | The model asks to activate it and you approve |
| `agents` | Others that read `.agents/skills` | `~/.agents/skills` | `.agents/skills` | Codex, Copilot, Cursor and Gemini CLI read this one too |

These folders come from the agents' documentation as of November 2026 and haven't all been tested with each agent yet; they move now and then. **Claude Desktop and claude.ai** run uploaded skills in a cloud sandbox that can't start a program on your computer, so these skills don't work there; use MCP (see [clients.md](clients.md)).

**Optional wrappers.** `scripts/run.sh` (POSIX shell) and `scripts/run.ps1` (PowerShell) are conveniences only. They add the domain and find the program: the `SIMPLE_ARCHITECTURE_MCP` environment variable, then the path in `scripts/executable.txt` (written by **Install** and the page's download), then `simple-architecture-mcp` on `PATH`. The skills never tell an agent to use them first, and nothing depends on them.

## Restricted environments

Each skill tells the agent how it may run the program, and the rules hold for every skill:

* **Run the executable directly:** `"C:\Tools\SimpleArchitectureMCP\simple-architecture-mcp.exe" skill jira search --query "…"` on Windows (in PowerShell with `& ` in front of the quoted path), `/opt/sam/simple-architecture-mcp skill jira search --query "…"` on Linux and macOS.
* **Never change the PowerShell ExecutionPolicy**, and never start PowerShell with `-ExecutionPolicy Bypass`.
* **Don't use another shell or interpreter** to get around a restriction your organization set.
* **If running programs isn't allowed at all,** the agent stops and tells you that the environment doesn't permit the skill's integration mechanism.

So the skills work on Windows where PowerShell script execution (`.ps1`) is disabled, as long as you may run `simple-architecture-mcp.exe` itself: running a compiled program doesn't involve the execution policy. The CLI doesn't start PowerShell, `cmd` or any other shell itself; the only programs it runs are Archi (and `xvfb-run` on headless Linux) for the Archi commands. A test generates the Windows version of every skill without wrappers, takes each operation its `SKILL.md` documents, and runs it through the executable's own argument handling, so the documented path never needs a `.ps1` file.

If your organization also blocks unknown executables (AppLocker, WDAC), `simple-architecture-mcp.exe` has to be allowed like any other tool; the skills can't and won't work around that.

## The skills

One skill per domain, so an agent loads only what the task needs, and each wrapper can only reach its own domain.

| Skill | Commands |
| --- | --- |
| `simple-architecture-confluence` | `search`, `get-page`, `get-children`, `export-page`, `export-tree` (also `--space`); writes: `create-page`, `update-page`, `append-page`, `add-drawio` |
| `simple-architecture-jira` | `search`, `get-issue`, `transition-issue` (lists transitions); writes: `create-issue`, `update-issue`, `transition-issue --transition`, `comment`, `attach-file` |
| `simple-architecture-github` | `search`, `get-issue`, `list-labels`; writes: `create-issue`, `update-issue`, `comment` |
| `simple-architecture-archi` | `create-model`, `render-model`, `capture-layout`, `convert-model --to drawio\|xml\|archimate` (local files only) |
| `simple-architecture-migration` | `migrate-issues` (the preview is the dry run) |

Each `SKILL.md` is about 3 KB. Agents load only the name and description (about 60 tokens per skill) until the skill is used.

## The command-line interface

```
simple-architecture-mcp skill <domain> <command> [--option value]... [--confirm] [--output json|markdown] [--verbose]
simple-architecture-mcp skill [<domain> [<command>]] --help
simple-architecture-mcp skill status
simple-architecture-mcp skill install --client <agent> [--scope user|project] [--all] [--wrappers=false] [--force]
simple-architecture-mcp skill package --out skills.zip [--all] [--with-executable-path] [--wrappers=false]
```

**Arguments.** `--name value` or `--name=value`. Repeat list options (`--label a --label b`). Booleans: `--overwrite`, `--overwrite=false`, `--no-render`. Long text (`--body`, `--description`, `--comment`, `--model`) can come inline, from stdin (`--body -`) or from a UTF-8 file (`--body-file page.md`). Files in hidden or AppData folders are refused, as for `jira_attach_file`. Unknown options and stray arguments are errors, so a typo never changes what a write does. Names follow the MCP tool parameters in kebab case (except that list options are singular and repeated, e.g. `--label` for `labels`, and Confluence's `format` is `--body-format`), and are stable: new options may be added, existing ones are not renamed.

**Output.** stdout carries exactly one UTF-8 JSON object (no BOM). Logs go to stderr (warnings only, everything with `--verbose`).

```json
{"v":1,"ok":true,"command":"jira search","result":"OPS-7 | Bug | Open | @amy | 2026-11-20 | Login fails\n..."}
{"v":1,"ok":false,"command":"jira create-issue","error":{"code":"confirmation_required","message":"Nothing was changed. ..."},"preview":"Would run jira create-issue\n  --project-key OPS\n  --summary Login fails"}
```

`result` is the same compact text the MCP tool returns: lines per hit for searches, front matter plus Markdown for single items, one confirmation line for writes. `--output markdown` prints only that text (or the preview), with errors on stderr. `v` is the envelope version; it changes only if fields are removed or change meaning.

| Exit code | `error.code` | Meaning |
| --- | --- | --- |
| 0 | | Success |
| 1 | `internal` | A bug; `--verbose` prints details to stderr |
| 2 | `usage`, `invalid_input` | Wrong arguments, or input the service rejected (bad key, missing file, invalid model) |
| 3 | `not_configured`, `unavailable`, `disabled` | Module not set up, remote app missing (draw.io), or turned off by policy |
| 4 | `confirmation_required` | A write without `--confirm`; nothing was changed; see `preview` |
| 5 | `remote_error`, `timeout` | Confluence, Jira, GitHub or Archi failed or didn't answer |
| 130 | `cancelled` | Ctrl+C |

**Secrets.** Error messages are the same short sentences the MCP tools use. On top of that, every configured token, API key and the Basic credentials made from them are replaced by `[redacted]` in stdout and stderr, so not even a remote error that echoes a header can leak one. Stack traces appear only with `--verbose`.

**Writes and `--confirm`.** These commands write: Confluence `create-page`, `update-page`, `append-page` and `add-drawio`; Jira `create-issue`, `update-issue`, `transition-issue --transition`, `comment` and `attach-file`; GitHub `create-issue`, `update-issue` and `comment`; and `migrate-issues` without `--dry-run`. Without `--confirm`, they exit with 4 and a preview: the command and its arguments, and for `migrate-issues` the dry run. The local commands (`export-page`, `export-tree`, Archi) don't need `--confirm`, because they never replace a file that simple-architecture-mcp didn't write unless you pass `--overwrite` (`export-tree` replaces files only with `--overwrite`, and never outside its target folder). `--confirm` guards against accidents and prompt-injected text. It doesn't stop an agent that is determined to misuse it; your agent's own approval prompt for shell commands is the second guard.

## Policy

`SimpleArchitectureMcp:SkillCli` (environment variable `SimpleArchitectureMcp__SkillCli`, or `appsettings.json` next to `simple-architecture-mcp`; the per-system programs don't read `appsettings.json`, so for them use the environment variable):

| Value | Effect |
| --- | --- |
| `on` (default) | All commands |
| `readonly` | Writes are refused with exit code 3 (`disabled`) |
| `off` | Every command is refused with exit code 3 (`disabled`) |

The CLI reads `appsettings.json` only from the executable's folder, never from the agent's working directory, so a cloned repository can't redirect your tokens to another host.

## Examples

```sh
simple-architecture-mcp skill jira search --query "project = OPS AND status = Open" --limit 10
& "C:\Program Files\SimpleArchitectureMCP\simple-architecture-mcp.exe" skill jira search --query "OPS-7"     # PowerShell, no script involved
simple-architecture-mcp skill jira get-issue --issue-key OPS-7 --comments 3
simple-architecture-mcp skill confluence export-page --page-id 123456 --save-to ./docs/
simple-architecture-mcp skill confluence export-page --page-id 123456 --save-to ./docs/page.zip       # Markdown + attachments/
simple-architecture-mcp skill confluence export-tree --page-id 123456 --target-dir ./docs/handbook --depth 2  # page + 2 levels of children, unpacked
simple-architecture-mcp skill confluence export-tree --space DOC --target-dir ./docs/doc-space        # every page of the space; a status line in a terminal
simple-architecture-mcp skill confluence export-page --page-id "https://acme.atlassian.net/wiki/spaces/DOC/pages/123456/Handbook" --save-to ./docs/   # a page URL works wherever a page id does
simple-architecture-mcp skill github create-issue --repo o/r --title "Flaky test" --body-file note.md            # exit 4: preview
simple-architecture-mcp skill github create-issue --repo o/r --title "Flaky test" --body-file note.md --confirm  # creates it
simple-architecture-mcp skill archi create-model --model-file shop.json
simple-architecture-mcp skill migration migrate-issues --target o/r --query "project = OPS" --limit 5           # exit 4: dry run as preview
```

The design and its open questions are in [design/agent-skills-cli.md](design/agent-skills-cli.md).
