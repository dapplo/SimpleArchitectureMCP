# Design: downloadable Agent Skills over a supported CLI

Status: implemented in this branch. This is the Phase 1 analysis, kept as a record of what was established and why.

## 1. Established facts (from inspecting the repository)

**Current skills**

* There are three workflow skills: `migrate-issues`, `confluence-writing` and `archi-to-confluence`. They live in `src/SimpleArchitectureMcp.Server/Skills/<name>/SKILL.md` and are embedded into the binary as `skills/<name>/<path>`.
* `Core/Skills/ModuleSkills.cs` serves them **only** over the MCP Skills extension (`io.modelcontextprotocol/skills`, `skills/list` plus `resources/read`). Nothing else reads them.
* Each skill names MCP tools in `metadata.requires`, and its text tells the agent to call MCP tools (`confluence_search`, `migrate_issues`, …). A client without MCP access cannot use them.

**Reusable internals**

* Every MCP tool is a thin `[McpServerTool]` method that calls one service method and wraps it in `ToolErrors.RunAsync`. The services (`ConfluenceService`, `JiraService`, `GitHubService`, `ArchiService`, `MigrationService`) already return compact Markdown or line-per-item text. They hold the validation, user and repository resolution, versioning, Markdown conversion, path guards and the migration record.
* Modules register through `Add<Name>Module(IMcpServerBuilder, IConfiguration, …)`. That registers the HTTP client, connection, service, MCP tools and a `ModuleDescriptor` (status, settings and the `ToolUnavailable` check) in one call.
* `ModuleRegistry.ToolUnavailableAsync(tool)` answers "can this tool run now?" (module inactive, draw.io app missing).
* `ToolErrors.Describe(ex, service, ct)` turns expected failures into one short, secret-free sentence and returns null for bugs.
* `SettingsStore.AddTo` adds the per-user `settings.json`, including the migration from the old devtools-mcp folder.
* `LocalFiles.ValidateUpload`, `LocalSavePath` and `PathGuard` refuse hidden and AppData paths, also through symbolic links.
* `ArchiService.DownloadOtherFormatAsync` converts between `.xml` and `.archimate`, but only for the settings page; no tool exposes it.

**Packaging**

* `.github/workflows/build.yml` publishes Native AOT binaries for five runtime identifiers, packages each binary with `appsettings.json` and creates a pre-release on every push to `main`.
* There is no `Main` with subcommands today. `Program.cs` treats `--stdio` and `--tools` specially and passes every other argument to the configuration.

## 2. Interpretations

* "Skill" here means the [Agent Skills](https://agentskills.io) format: a folder with a `SKILL.md` (YAML front matter `name` and `description`, then instructions) and optional `scripts/`. Claude Code, OpenAI Codex, GitHub Copilot, Cursor and Gemini CLI read it, but **from different folders**, and they activate skills in different ways (automatically by description, as a `/name` command, `$name` in Codex, or after a consent prompt in Gemini). Claude Desktop and claude.ai run uploaded skills in a cloud sandbox that cannot run a program on the user's machine, so they are out of scope.
* "Supported non-MCP interface" means a command-line program that the product documents and keeps stable, which an agent's normal shell tool can run. The skill is documentation that names the executable to run; the CLI does the work. (Originally a wrapper script was the entry point; see the addendum below.)
* "Explicit user authorization for writes" cannot be enforced against a malicious agent, because the agent controls the command line. The realistic goal is to make writes impossible **by accident or by prompt injection without the user noticing**. The CLI does that by refusing a write without `--confirm` and describing what it would do. The skill tells the agent to show that description to the user and ask first, and the client's own approval prompt for shell commands applies on top.

## 3. Decisions

1. **A CLI, not a loopback HTTP API.** `simple-architecture-mcp skill <domain> <command> [--option value]…` runs in the same executable. It builds the same services the server uses, through the same `Add<Name>Module` calls, without Kestrel or an MCP transport, and exits. The reasons:
   * it does not need a running server, an open port, an API key or origin checks, and leaves no network surface;
   * credentials stay where they already are (the per-user `settings.json`, the environment or `appsettings.json`) and are never passed on a command line;
   * a loopback task API would need its own authentication against other local processes and browsers, which the CLI gets for free from file permissions.
2. **Same services, same rules.** Every CLI command calls the same service method as the matching MCP tool, and is gated by `ModuleRegistry.ToolUnavailableAsync` with that tool's name. A command is available exactly when its tool would be listed. Path guards, overwrite protection, version handling and the migration record therefore apply unchanged.
3. **Output.** By default stdout carries exactly one JSON object, UTF-8, without a BOM: `{"ok":true,"command":"jira search","result":"…"}`. `result` is the same compact text the MCP tool returns, so nothing is parsed or duplicated. `--output markdown` prints only that text. Errors are `{"ok":false,"command":…,"error":{"code":…,"message":…}}`. Logs go to stderr at warning level, or information level with `--verbose`.
4. **Exit codes.** 0 = success, 1 = internal error, 2 = usage or invalid input, 3 = not configured, unavailable or disabled, 4 = confirmation required, 5 = the remote system (or Archi) failed, 130 = cancelled.
5. **Writes need `--confirm`.** Without it, the command exits with code 4, does nothing and returns a short preview (for `migration migrate-issues`, the dry run). Local file outputs (`export-page`, the Archi commands) don't need it, because they already refuse to replace files that the product didn't write.
6. **Secrets never leave.** Error messages are the existing secret-free sentences. In addition, every value of a `secret` setting and `McpAuth:ApiKey` is replaced by `[redacted]` in stdout and stderr, including logs. Stack traces are printed only with `--verbose`.
7. **Large text comes from files or stdin.** `--body-file`, `--description-file` and `--model-file` read UTF-8 files. A value of `-` reads stdin. Files go through `LocalFiles.ValidateUpload`, so `~/.ssh/id_rsa` can't become a Confluence page.
8. **Domain-bounded skills.** There are five skills: `simple-architecture-confluence`, `-jira`, `-github`, `-archi` and `-migration`. Each one documents only its own domain (`skill jira …`), and its optional wrapper can only reach that domain. They are separate from the MCP skills, because those talk about MCP tools.
9. **One source, generated packages.** The skills are embedded in the binary (`AgentSkills/`), with one shared template for the optional wrappers (`run.sh`, `run.ps1`). The binary writes them out:
   * `simple-architecture-mcp skill install --client claude-code|codex|copilot|cursor|gemini|agents [--scope user|project] [--all]` installs the skills of configured modules into that client's folder and records the executable's path in `scripts/executable.txt`;
   * `simple-architecture-mcp skill package --out <zip>` writes a zip;
   * the settings page has a **Skills** tab with the same choices and a download or install button;
   * CI runs `skill package --all` and attaches `simple-architecture-mcp-skills.zip` to every release.
10. **Policy switch.** `SimpleArchitectureMcp:SkillCli` = `on` (default), `readonly` or `off`. An administrator can set it in `appsettings.json` or the environment. The documentation says plainly that this interface is not a way around an organization's decision to block AI access to these systems.

### Addendum (2026-11-30): no dependency on script execution

Robin added a requirement after the first PR: skills must not depend on PowerShell script execution.

* The primary path is now the compiled executable itself. `SKILL.md` contains `__COMMAND__ skill <domain> <operation>`, and packaging fills in the installed executable's full path (quoted if it has spaces), or `simple-architecture-mcp` for the release zip, which calls it from `PATH`.
* `run.sh` and `run.ps1` are labelled optional everywhere. `--wrappers=false` leaves them out.
* Every skill includes the same execution rules (`AgentSkills/_shared/execution.md`): run the executable directly; never change the ExecutionPolicy or use `-ExecutionPolicy Bypass`; don't switch to another shell to get around a restriction; if running programs is prohibited, stop and report it.
* Tests generate each skill for a Windows `.exe` path without wrappers, check that it contains no script files, and run every documented operation through the CLI's own argument handling.
* Not covered: AppLocker or WDAC rules that block the executable itself. The skills treat that as "running programs isn't allowed" and stop.

## 4. Command set (adapted to the existing services)

| Domain | Read | Write (`--confirm`) |
| --- | --- | --- |
| `confluence` | `search`, `get-page`, `get-children`, `export-page`, `export-tree` (local files) | `create-page`, `update-page`, `append-page`, `add-drawio` |
| `jira` | `search`, `get-issue`, `transition-issue` without `--transition` | `create-issue`, `update-issue`, `transition-issue --transition`, `comment`, `attach-file` |
| `github` | `search`, `get-issue`, `list-labels` | `create-issue`, `update-issue`, `comment` |
| `archi` | (all local) `create-model`, `render-model`, `convert-model --to drawio\|xml\|archimate` | |
| `migration` | `migrate-issues --dry-run` | `migrate-issues` |

Plus `skill status`, `skill install`, `skill package` and `--help` at every level. `convert-model --to xml|archimate` reuses the settings page's conversion through a new `ArchiService.ConvertFormatAsync`, which applies the same path and overwrite guards as `archi_to_drawio`.

## 5. Affected parts

* `Program.cs`: hands `skill …` to the CLI before the web host is built.
* New code: `Core/Cli/` (parser, command table, host, output, redaction) and `Core/Skills/AgentSkillPackages.cs` and `AgentSkillClients.cs`.
* New skill content: `AgentSkills/<name>/SKILL.md` and `AgentSkills/_scripts/run.sh` and `run.ps1`, embedded as `agent-skills/…`.
* Settings page and endpoints: a **Skills** tab, `GET /api/skills`, `POST /api/skills/install` and `POST /api/skills/download`, with the same loopback and origin checks as the rest of the settings API.
* `ArchiService`: `ConvertFormatAsync`.
* CI: a CLI smoke test, and a skills zip in each release.
* Docs: README, `docs/skills.md` (new), `docs/clients.md`, `docs/examples.md` and `docs/token-savings.md`.

## 6. Compatibility and security notes

* MCP behavior is unchanged. The MCP skills still use the MCP Skills extension.
* The CLI reads the same settings file as the server, with the user's own file permissions. It never writes settings.
* Prompt injection: issue and page text is data. Writes need `--confirm`, the skills tell the agent to ask the user first, and file inputs and outputs go through the existing path guards.
* A skill never contains credentials. `executable.txt` holds only a path.
* Windows: the executable writes UTF-8 itself, so no console encoding needs setting, and no `.ps1` is involved. The optional PowerShell wrapper also sets UTF-8.

## 7. Assumptions to validate, and open questions

* The client skill folders (`~/.claude/skills`, `~/.agents/skills`, `~/.copilot/skills`, `~/.cursor/skills`, `~/.gemini/skills` and their project equivalents) come from current third-party guides and the Agent Skills specification, not from tests with each client. They need a test in each real client.
* Whether each client runs the executable with a full path without extra prompting differs by client and hasn't been tested.
* JSON `result` is a text field (the MCP tool output). If scripts need structured fields (for example an array of issues), that would be a version 2 of the envelope; `"v":1` is included for that reason.
* Should `skill install` also install for unconfigured modules by default? Currently it doesn't (`--all` does), so unused skills cost no description tokens.
* Robin's request ended with "never emit tokens, passwords, cookies, or authorization headers", which may have been truncated. Further requirements can follow.
