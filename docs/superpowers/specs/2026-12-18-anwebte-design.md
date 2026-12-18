# ANWEBTE design

ANWEBTE ("ANother WEB TEsting") is an offline, account-free replacement for Postman: an Avalonia
desktop app whose collections, environments and settings are plain `.piml` files.

Status: design, 2026-12-18. Repo: `D:\Workhammer\Anwebte` (new; no remote yet).

## Why

Postman needs a cloud account to keep collections. The user wants every Postman capability with
none of the cloud: no sign-in, no sync, nothing leaves the machine unless a request sends it.
Collections live as text files the user can put in git, diff and share like code.

The look is the other half of the brief: the app must be as dense as WHDM and as faithful to its
look as possible, with better theming on top.

## Goals

- Every Postman capability that makes sense offline (inventory below), built in phases, each phase
  a usable app.
- Collections, folders, requests, environments, globals, themes and settings stored as `.piml`.
- Existing Postman scripts (`pm.*`) and collections run with little or no change.
- WHDM's visual language, reproduced faithfully in Avalonia (see Look).
- Fast: cold start well under a second on the user's machine, UI never blocks on a request,
  large responses (50 MB+) stay responsive.

## Non-goals

- Anything that needs a server we would run: accounts, team workspaces, cloud sync, comments,
  forks/pull requests, the public API network, cloud monitors, Postbot/AI.
- A git UI. Files are git-friendly; the user uses their own git tools.
- Porting or changing WHDM. WHDM is read-only reference material; nothing in its repo is touched.

## Anti-goals (failure even if it works)

- Any network call the user did not cause (no telemetry, no update pings without an explicit
  setting, no license checks).
- Secrets written into collection files that the user commits.
- A UI that looks like generic Fluent/Avalonia defaults instead of WHDM.
- A Node.js runtime, npm or a second process for scripts.

## Constraints

- C# / .NET 10, Avalonia 11.3 (the workspace's current line: 11.3.22 in Cogas/Lounge/osXos).
- Windows 10/11 x64 first. Code stays portable (Avalonia), with Windows-only pieces (WebView2,
  DPAPI, Mica) behind interfaces; macOS/Linux are not shipped in the first releases.
- Per-user settings and state in `%APPDATA%\fezcode\Anwebte` (house rule for fezcode desktop apps).
- PIML via `piml.net` (`D:\Workhammer\piml.net`, spec v1.2.0). It is not on nuget.org yet: consume
  it as a ProjectReference or local package source.
- House release flow: `version.ps1` / `build.ps1` / `installer.ps1` + Forge (`forge.toml`,
  `settings_dirs = ["${APPDATA}/fezcode/Anwebte"]`); the installer is the only release asset; the
  installer never enables autostart.
- Commits carry no Co-Authored-By line.

## Approaches considered (script engine)

The defining technical choice is what runs Postman's `pm.*` scripts.

| | Approach | Trade-off |
|---|---|---|
| **A (chosen)** | **Jint**, a pure-C# JavaScript engine | One self-contained exe, no native parts, fast startup, per-script time/memory limits. Slower than V8 for heavy loops (matters only for 10k+ iteration runs). |
| B | V8 through ClearScript | Full speed and compatibility; ~30 MB native per architecture, heavier build, slower per-script start. |
| C | Bundled Node.js runtime (Postman/Bruno style) | Maximum compatibility including `require` of npm packages; heavy, second process, against the user's no-Node preference. |

The user picked **A**. The engine sits behind an `IScriptEngine` interface so V8 can be swapped in
later if a real workload needs it.

Everything else is plain .NET: `SocketsHttpHandler`/`HttpClient` for HTTP (with a custom
`ConnectCallback` for DNS/TCP/TLS timing and per-request TLS and proxy settings), AvaloniaEdit for
text editors, `ClientWebSocket` for WebSocket, `Grpc.Net.Client` + `Google.Protobuf` for gRPC,
MQTTnet for MQTT, Kestrel for local mock servers, WebView2 for HTML preview and the visualizer.

## Capability inventory ("all of Postman", offline)

### Requests
- Methods: all standard plus custom verbs. URL with query params and `:path` variables, both
  editable as tables kept in sync with the URL.
- Headers table with enable/disable per row, duplicates allowed, auto-generated headers shown
  (and individually suppressible) like Postman.
- Bodies: none, form-data (text + files), x-www-form-urlencoded, raw (JSON, XML, text, HTML,
  JavaScript), binary file, GraphQL (query + variables).
- Per-request settings: follow redirects (and keep method/auth), TLS verification, timeout,
  HTTP/1.1 vs HTTP/2 vs HTTP/3, URL encoding, cookie jar on/off, max response size.
- Saved examples (request + response pairs) per request.
- Tabs, unsaved-change markers, duplicate, move, rename, drag reordering.

### Auth
Inherit from parent, none, Basic, Bearer, API key (header/query), Digest, OAuth 1.0,
OAuth 2.0 (authorization code + PKCE via the system browser and a loopback redirect, client
credentials, password, implicit, refresh; token manager per collection), Hawk, AWS Signature v4,
NTLM, Akamai EdgeGrid, JWT bearer, ASAP. Collection- and folder-level auth inherited down.

### Variables
Scopes in Postman's precedence: global, collection, environment, data (runner), local. Dynamic
variables (`{{$guid}}`, `{{$timestamp}}`, `{{$randomEmail}}`… the full Postman faker list).
Initial values live in files; current values live in local state (as in Postman). Variables
marked **secret** keep their value only in the local vault (DPAPI-encrypted under
`%APPDATA%\fezcode\Anwebte`), never in the workspace files. Inline variable highlighting and
hover-to-inspect in every field.

### Scripts and tests
- Pre-request and post-response scripts at collection, folder and request level, run in
  Postman's order.
- The `pm` API: `pm.request`, `pm.response`, `pm.variables`/`environment`/`collectionVariables`/
  `globals`/`iterationData`, `pm.cookies`, `pm.sendRequest`, `pm.test`, `pm.expect` (chai),
  `pm.execution.setNextRequest`/`skipRequest`, `pm.visualizer.set`, `pm.info`, plus the legacy
  `postman.*` and `tests[]` forms.
- Built-in libraries, bundled as JS and loaded on `require`: chai, lodash, moment, crypto-js,
  ajv, tv4, cheerio, xml2js, uuid, atob/btoa, csv-parse/sync, `buffer`, `url`, `querystring`.
- Local package library: reusable script modules in the workspace (`packages/*.js`), loaded with
  `pm.require`.
- Console: `console.log/info/warn/error`, plus the full raw request/response for every send.
- Script snippets panel.

### Responses
Status, time, size; timing breakdown (DNS, connect, TLS, first byte, download); body as pretty
(JSON/XML/HTML with folding), raw, preview (WebView2), JSON tree; search and JSONPath/XPath
filter; headers; cookies; test results; visualizer; save body to file; save as example. Large
bodies stream to a temp file and render virtualized.

### Collections and runs
- Collection runner: order and selection, iterations, CSV/JSON data files, delay, stop on
  failure, keep variable values or not, results table and export (JSON, JUnit, HTML).
- Performance runs: virtual users, ramp-up/fixed/spike profiles, duration; live throughput,
  latency percentiles and error rate charts.
- Command-line runner `anwebte run` (Newman equivalent) that runs a workspace collection with the
  same engine, for CI and Task Scheduler.
- Scheduled runs (local "monitors"): a schedule on a collection run while the app is open; the
  CLI covers running when it is closed. No autostart is ever set up by the installer.

### Protocols beyond HTTP
GraphQL (schema introspection, autocomplete, schema explorer), WebSocket (raw and Socket.IO;
message log, saved messages), Server-Sent Events, gRPC (unary and all streaming kinds; server
reflection or imported `.proto` files; message editor generated from the schema; metadata; TLS),
MQTT (connect, subscribe, publish), SOAP (XML over HTTP with WSDL import).

### Mock servers
Local mock servers (Kestrel on a chosen port) that answer from a collection's saved examples,
with Postman's matching rules (method, path, query, body, `x-mock-response-name`/`-code`
headers), delays, and a call log.

### Import, export, generate
- Import: Postman collection v2.0/v2.1, environments, globals, full data dump; OpenAPI 3.x and
  Swagger 2.0 (JSON/YAML); cURL; HAR; Insomnia v4; Bruno; WSDL; GraphQL schema.
- Export: Postman v2.1 (so the user can always go back), OpenAPI 3.1, cURL.
- Code generation for the current request: cURL (bash and cmd), PowerShell, C# HttpClient,
  JavaScript fetch and axios, Node, Python requests, Go, Java OkHttp, Kotlin, PHP, Ruby, Rust
  reqwest, Swift, wget, HTTPie.
- API documentation: static HTML site generated from a collection (descriptions are Markdown).

### Networking
Cookie jar with a manager and a per-domain allow-list for script access; client certificates per
host (PFX/PEM) and custom CA certificates; proxy (system, custom, per-protocol, bypass list,
auth); environment variables HTTP(S)_PROXY honored on request.

### Capture
A local capture proxy that records traffic into history or a collection (HTTP plain; HTTPS only
after the user explicitly installs a generated root certificate, with a one-click removal).

### Flows
Postman Flows (visual, node-based request chaining). Last phase; see Phases.

### App
Workspaces = folders on disk, several can be open; recent workspaces; history (per workspace,
searchable, kept in local state, not in the repo); global search; command palette (Ctrl+Shift+P);
keyboard shortcuts matching Postman's where sensible; settings dialog; themes (below).

## Beyond Postman

The user asked for an app that is better than Postman, not a clone. These go past it, each placed
in a phase:

- **No limits.** Unlimited collection runs, iterations, mock calls and performance runs (Postman's
  free plan caps runner usage). Zero telemetry; no network call the user did not cause. (all)
- **Speed as a feature.** Sub-second cold start, under 150 MB idle memory, 100 MB responses
  virtualized and searchable without freezing. (1)
- **Assertions and captures without code.** Per-request tables: assert (status, header, JSONPath/
  XPath value, schema, response time) and capture (JSONPath/header/regex into a variable). Stored
  in the `.piml` file, run in the runner and CLI, shown next to script tests. (1 captures,
  2 assertions)
- **Request waterfall.** Every hop of a redirect chain with its own timing, headers and TLS
  certificate details (chain, expiry, SANs), not just the final response. (1)
- **Response diff.** Compare any two responses (history vs now, two environments, response vs
  saved example) as a structural JSON/XML diff, with ignored paths. (1)
- **Snapshot tests.** Approve a response as a snapshot; later runs diff against it, with
  ignored paths for ids and timestamps. Snapshots are `.piml` files beside the request. (2)
- **Contract checking.** Link a collection to an OpenAPI file; every response is validated
  against its operation's schema, with violations listed in Tests. (4)
- **Environment compare.** Two or more environments side by side, highlighting missing and
  differing keys. (1)
- **Variable trace.** For any `{{var}}`, show the value it resolved to, the scope it came from,
  and every script line that changed it during the send. (2)
- **Benchmark a single request.** Send it N times with C concurrency and get a latency histogram
  and percentiles, without setting up a performance run. (2)
- **Every protocol in the runner and CLI.** WebSocket, gRPC, GraphQL, SSE and MQTT steps run in
  collections, the runner and `anwebte run`, with the same assertions. (3)
- **OpenAPI sync.** Re-importing an OpenAPI file updates the generated requests in place and
  keeps the user's edits, scripts and examples. (4)
- **Paste anything.** Pasting a cURL command, a HAR entry or a raw HTTP request into the URL bar
  turns it into a request. Bulk-edit headers, params and form fields as text. (1)
- **Split view.** Two requests or two responses side by side in one window. (1)

## Workspace on disk

A workspace is a folder the user picks (often inside a git repo):

```
my-apis/
  anwebte.piml                 # workspace marker: name, format version
  globals.piml
  environments/
    local.env.piml
    staging.env.piml
  collections/
    users-api/
      collection.piml          # description, auth, variables, scripts, item order
      list-users.req.piml
      admin/
        folder.piml            # folder auth, scripts, item order
        delete-user.req.piml
  data/                        # runner data files
  packages/                    # pm.require modules (*.js)
  flows/
```

One request is one file, so moves and diffs are small. File names are slugs of the request
name; the display name lives in the file. Item order lives in the parent's `order` list. A
sketch of a request file:

```piml
(anwebte) 1
(name) Get user
(method) GET
(url) {{base}}/users/:id
(params)
  > (param)
    (key) id
    (value) 42
(headers)
  > (header)
    (key) Accept
    (value) application/json
  > (header)
    (key) X-Debug
    (value) 1
    (disabled) true
(auth)
  (type) inherit
(body)
  (mode) raw
  (language) json
  (raw)
    {
      "include": ["profile"]
    }
(scripts)
  (test)
    pm.test("200", () => pm.response.to.have.status(200));
```

Headers, params and form fields are lists (HTTP allows duplicates; PIML forbids duplicate keys).
Byte-exact or binary bodies are stored as a sibling file referenced by path. Everything the user
should not commit (current variable values, secrets, OAuth tokens, cookies, history, run results,
open tabs) lives in `%APPDATA%\fezcode\Anwebte\workspaces\<workspace-id>\`.

PIML text rules matter here: a value containing ` #` is a comment unless quoted, multi-line
blocks trim trailing whitespace and rely on 2-space indentation, and there are no `\n` escapes.
Writes go through piml.net's canonical writer (or `PimlDocument.Set` for in-place edits that keep
user comments). A round-trip test suite covers bodies and scripts with `#`, quotes, leading
spaces, blank lines, tabs and CRLF; anything that cannot round-trip exactly moves to a sibling
file automatically.

## Look

Faithful to WHDM (`D:\Workhammer\WarHeadDownloadManager\src\WHDM\App.xaml` and
`Views\MainWindow.xaml` are the reference; read, never edit):

- Palette tokens with the same names and values: `ChromeFill #EB1E221B`, `ListFill #F523271F`,
  `HeaderFill #F5262B22`, `RowHover #2CE9EBE1`, `RowSelected #40E9EBE1`, `Rule #343A2D`,
  `TrackFill #3A4032`, `PageInk #E9EBE1`, `MutedInk #A1A694`, `FaintInk #737866`,
  `SignalFill/SignalInk #F2C230`, `OnSignal #1A1A12`, `FieldFill #1A1D17`; and WHDM's light set.
- Translucent surfaces over Mica, as WHDM does.
- Custom 40 px title bar holding the logo, wordmark (Bahnschrift SemiBold 15), a yellow primary
  button, 32×28 icon buttons, a search box, settings, and 46×40 caption buttons.
- 208 px sidebar with Bahnschrift 12 group labels and 30 px nav rows with a 3×14 yellow marker
  when selected; 36 px list rows with a 1 px rule and a 3 px full-height marker; 26 px status bar.
- Bahnschrift for numbers, sizes, times and column headers; Segoe UI for text; 5 px control
  corners, 8 px overlays.
- Shared column widths between headers and rows so columns line up exactly.
- HTTP methods as fixed-size colored tags, like WHDM's file-type tags (GET, POST, PUT, PATCH,
  DELETE, HEAD, OPTIONS, plus WS, GQL, gRPC, MQTT, SSE).
- Response status, timing and test results in the same compact type as WHDM's speed/size columns.

```
┌ ✦ ANWEBTE  [+ New ▾] ▷ ⋯                    [Search      ] ⚙ – □ ✕ ┐
│ Collections     │ GET ▾ {{base}}/users/:id           [ Send ]     │
│ ▸ Billing API  4│ Params Headers(3) Auth Body Scripts Settings    │
│ ▾ Users API    7│ ─────────────────────────────────────────────── │
│   GET  list     │ Key            Value             Description    │
│ ▌ GET  by id    │ id             42                               │
│   POST create   │ ═══════════════════════════════════════════════ │
│ Environments    │ 200 OK · 84 ms · 1.2 KB    Body Headers Tests   │
│ ● local         │ { "id": 42, ...                                 │
│ History         │                                                 │
├─────────────────┴─────────────────────────────────────────────────┤
│ ● local   3 sent today                              D:\my-apis    │
└───────────────────────────────────────────────────────────────────┘
```

### Themes

The WHDM palette is the default ("Olive", dark and light), as close to WHDM as Avalonia allows.
Themes are `.piml` files that set the palette tokens, the method-tag colors and the editor syntax
colors; layout and sizes never change between themes. The app ships several more (a graphite+blue
one in the house "Mist" style among them) and loads user themes from
`%APPDATA%\fezcode\Anwebte\themes\`, with live reload while editing. Follows the system's
dark/light setting or a fixed choice; a high-contrast variant maps to system colors as WHDM does.

## Architecture

```
src/
  Anwebte.Core        model (workspace, collection, request, environment), PIML storage,
                      variable resolution, auth, HTTP engine, runner, import/export, codegen
  Anwebte.Scripting   IScriptEngine + Jint implementation, pm API, bundled JS libraries
  Anwebte.Protocols   GraphQL, WebSocket, SSE, gRPC, MQTT, SOAP
  Anwebte.Mock        Kestrel mock server
  Anwebte.App         Avalonia UI (MVVM), themes, WebView2 host
  Anwebte.Cli         `anwebte run`
tests/                xUnit per project; PIML round-trip suite; Postman script compatibility
                      corpus; HTTP tests against a local Kestrel test server
```

Core has no UI dependency so the CLI and the app share one engine. Sends are fully async and
cancellable; responses stream.

## Phases

Each phase ends with a usable, released build.

1. **Core client.** Workspace/collection/environment files, HTTP requests with every body type,
   variables (incl. dynamic and secrets), all auth types, cookies, certificates, proxy,
   history, responses (all views but visualizer), Postman v2.1 import/export, cURL import,
   code generation, the WHDM look and the theme system.
2. **Scripts and runs.** Jint engine with the full `pm` API and libraries, console, collection
   runner with data files, CLI runner, saved examples.
3. **More protocols.** GraphQL, WebSocket/Socket.IO, SSE, gRPC, MQTT, SOAP/WSDL.
4. **Tooling.** Mock servers, performance runs, scheduled runs, OpenAPI/HAR/Insomnia/Bruno
   import and OpenAPI export, API documentation, visualizer, capture proxy.
5. **Flows.**

## Decisions from review (designer's calls, user to check)

1. **Credentials never land in files.** Sensitive auth fields (passwords, tokens, API key values,
   client secrets, AWS secret keys, certificate passphrases, OAuth tokens) hold either a
   `{{variable}}` reference or a literal. A literal is stored in the vault and the file keeps a
   `(secret) vault` placeholder for that field. Import does the same for every such field it finds
   and reports how many it moved.
2. **Workspace identity and shared secrets.** `anwebte.piml` holds a generated `id`, so every
   clone of a repo maps to the same local-state folder name; each machine fills its own vault.
   A workspace opened with missing secrets shows them in a "Missing secrets" list to fill in.
   `anwebte run` reads secrets from environment variables (`ANWEBTE_SECRET_<NAME>`) or a
   `--secrets <file.piml>` file. The app can export/import the vault as an encrypted file with a
   passphrase.
3. **A phase may ship as several releases** (for example phase 1 as 0.1 core HTTP + look,
   0.2 auth breadth, 0.3 codegen). Each release is usable on its own.
4. **Async scripts must work:** promises, `async/await`, `setTimeout`/`setInterval` and
   `pm.sendRequest` callbacks and chains. Scripting runs an event loop per script execution that
   finishes when no timers or pending requests remain (with the time limit as backstop).
5. **One window per workspace**, as in VS Code: File > Open Workspace opens a new window, the
   recent list is shared. Tabs, history and the status bar belong to the window's workspace.
6. **Files are watched.** External changes (git pull, branch switch, other editors) reload live.
   An open request with unsaved edits whose file changed shows a bar offering Reload or Keep
   mine (keep overwrites on save); a deleted file turns the tab into an unsaved draft.
7. **The CLI is a separate console binary** `anwebte.exe` beside the GUI exe (`Anwebte.exe`)
   in the same installer, from phase 2 on. The installer offers an opt-in "Add anwebte to PATH"
   option.
8. **Accent and glass work as in WHDM:** themes set the default signal color, and the settings
   keep WHDM's accent picker (overrides Signal/OnSignal) and glass (translucency) slider on top
   of any theme. WHDM is WinUI 3, so its control templates are rebuilt in Avalonia, not reused.

9. **Compatibility corpus.** The user has no Postman collections; the script compatibility
   corpus is built from public Postman examples and documentation snippets.
10. **Airlift.** When the first release is done, the app is added to the Airlift catalog
    (`properties.piml` with `(airlift) true`, then the catalog commit adds only ANWEBTE).
    The repo stays private for now.

## Left to the builder

- MVVM library choice (CommunityToolkit.Mvvm is the obvious fit) and project-internal structure.
- Exact control templates and spacing details, verified against WHDM screenshots measured
  pixel-for-pixel (WHDM's own `docs/images/main-window.png` is a good reference).
- Which faker library backs the dynamic variables, YAML parser for OpenAPI, `.proto` parser.
- Icon and logo design (in the WHDM family), and the extra built-in theme palettes.
- Exact `.piml` schema details beyond the sketch above, documented in `docs/file-format.md`.
