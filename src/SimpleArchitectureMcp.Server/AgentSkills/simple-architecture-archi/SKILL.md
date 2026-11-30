---
name: simple-architecture-archi
description: Create ArchiMate models from compact JSON, render their views to PNG and convert them to draw.io, Open Exchange .xml or .archimate with the local simple-architecture-mcp CLI and Archi. Use for ArchiMate diagrams.
compatibility: Needs the simple-architecture-mcp executable on this computer with Archi configured on its settings page. Runs it directly; no PowerShell or shell script needed.
metadata:
  module: archi
  publisher: simple-architecture-mcp
---
# ArchiMate via simple-architecture-mcp

Run the simple-architecture-mcp executable directly:

    __COMMAND__ skill archi <operation> [--option value]...

The operations below go in place of `<operation>`.

stdout is one JSON object: `{"ok":true,"result":"..."}`, or `{"ok":false,"error":{"code","message"}}`.
Exit codes: 0 ok, 2 bad arguments, 3 not configured, 5 Archi failed. `<operation> --help` lists options.
All commands write local files only. Existing files that simple-architecture-mcp didn't write are kept unless you pass `--overwrite`.

- `create-model --model-file model.json [--path out.xml] [--no-render]`: writes Open Exchange `.xml`, then renders PNGs.
  Returns the `.xml` path, then `view | png path | WxH` per view.
- `render-model --file model.archimate [--view "Overview"]... [--out-dir ./img]`
- `convert-model --file model.xml --to drawio [--view ..]... [--path out.drawio]`: `--to` is `drawio`, `xml` or `archimate`.

Model JSON (layout is automatic; ArchiMate 3.1 element and relationship type names):

```json
{"name":"Web shop",
 "elements":[{"id":"cust","type":"BusinessActor","name":"Customer"},{"id":"shop","type":"ApplicationComponent","name":"Shop"}],
 "relationships":[{"type":"Serving","source":"shop","target":"cust"}],
 "views":[{"name":"Overview"}]}
```

A view may list `elements` (auto layout) or nested `nodes` (`{"ref":"srv","nodes":[{"ref":"shop"}]}`). Errors come back
together in one message; fix them all and run again. Report PNG paths to the user instead of opening the images.
On `not_configured`, tell the user to set the Archi executable on the simple-architecture-mcp settings page.

__EXECUTION__
