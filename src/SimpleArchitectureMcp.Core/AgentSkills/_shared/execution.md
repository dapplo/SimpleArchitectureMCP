How to run it:
- Run the executable directly, as shown above. It is a compiled program, so it works where PowerShell scripts are blocked.
  In PowerShell, put `& ` in front when the path is in quotes. If the program isn't found, ask the user for its path.
- `scripts/run.sh` and `scripts/run.ps1`, if present, are optional wrappers. Don't use them when the direct call works.
- Never change the PowerShell ExecutionPolicy, and never run PowerShell with `-ExecutionPolicy Bypass`.
- Don't switch to another shell or interpreter to get around a restriction set by the user's organization.
- If running programs isn't allowed here at all, stop and tell the user that this environment doesn't permit the
  skill's integration mechanism (running simple-architecture-mcp).
