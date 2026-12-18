<p align="center">
  <img src="docs/images/banner.svg" width="100%" alt="ANWEBTE: another web testing tool. Every Postman feature, no account, no cloud.">
</p>

<p align="center">
  <img alt="Version 0.10.0" src="https://img.shields.io/badge/version-0.10.0-F2C230?labelColor=23271F&style=flat-square">
  <img alt="Status: stable" src="https://img.shields.io/badge/status-stable-A1A694?labelColor=23271F&style=flat-square">
  <img alt="Windows 10 and 11" src="https://img.shields.io/badge/Windows-10%20%7C%2011-A1A694?labelColor=23271F&style=flat-square">
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-A1A694?labelColor=23271F&style=flat-square">
  <img alt="Avalonia 11" src="https://img.shields.io/badge/Avalonia-11-A1A694?labelColor=23271F&style=flat-square">
  <img alt="Collections in PIML" src="https://img.shields.io/badge/collections-PIML-A1A694?labelColor=23271F&style=flat-square">
  <img alt="No account, no telemetry" src="https://img.shields.io/badge/account-none-A1A694?labelColor=23271F&style=flat-square">
</p>

<p align="center">
  <a href="#what-it-does"><b>What it does</b></a>
  &nbsp;&middot;&nbsp;
  <a href="#beyond-postman"><b>Beyond Postman</b></a>
  &nbsp;&middot;&nbsp;
  <a href="#flows">Flows</a>
  &nbsp;&middot;&nbsp;
  <a href="#your-collections-are-files">Collections as files</a>
  &nbsp;&middot;&nbsp;
  <a href="#protocols">Protocols</a>
  &nbsp;&middot;&nbsp;
  <a href="#roadmap">Roadmap</a>
</p>

<br>

**ANWEBTE** (ANother WEB TEsting tool) is a desktop API client that does everything Postman does, and
more, without an account. There is no sign-in, no sync and no telemetry. Your collections,
environments and themes are plain [PIML](https://github.com/fezcode/piml) files in a folder you
choose, so they live in your git repository next to the code they test, show up in diffs and
code review, and never leave your machine unless you push them.

It is built to be fast and dense: it starts in well under a second, handles 100 MB responses
without freezing, and fits a lot on one screen.

<p align="center">
  <img src="docs/images/screenshot-main.png" width="100%" alt="ANWEBTE 0.1: the Users API collection in the sidebar with method tags, a GET request with a {{base}} variable and params, and a pretty-printed JSON response with status, time and size">
</p>

<p align="center"><img src="docs/images/divider.svg" width="100%" alt=""></p>

## What it does

**Every kind of request.** REST with every body type (form-data with files, URL-encoded, raw JSON,
XML, text, binary), GraphQL with schema autocomplete, WebSocket and Socket.IO, Server-Sent
Events, gRPC (unary and streaming, by server reflection or `.proto` files), MQTT, and SOAP with
WSDL import.

**Every auth scheme.** Basic, Bearer, API key, Digest, OAuth 1.0, OAuth 2.0 (authorization code
with PKCE, client credentials, password, implicit, refresh), Hawk, AWS Signature v4, NTLM, Akamai
EdgeGrid, JWT and ASAP, inherited from collection to folder to request.

**Your Postman scripts keep working.** Pre-request and post-response scripts at collection, folder
and request level, in Postman's order, with the `pm` API (`pm.test`, `pm.expect` with Postman's
response assertions, `pm.sendRequest`, `pm.environment`, `pm.cookies`, `pm.execution`), the legacy
`postman.*` and `tests[]` forms, `async`/`await` (top-level too) and timers, and the libraries
Postman bundles: chai, lodash, moment, crypto-js, ajv, tv4, uuid, cheerio, xml2js and csv-parse.
Scripts run in an embedded JavaScript engine with time and memory limits: no Node, no extra
process, no access to your files. Your own modules go in the workspace's `packages` folder for
`pm.require`.

**Runs without limits.** The collection runner takes CSV and JSON data files, iterations, delays,
ordering and `setNextRequest`, and exports JSON, JUnit and HTML reports. Approve a response as a
snapshot and every later run checks it still matches. Benchmark a single request at any
concurrency for a latency histogram. Load test a whole collection with virtual users and fixed,
ramp-up or spike profiles, with live charts of throughput, latency and errors and an HTML report.
Schedule collection runs while the app is open. `anwebte-cli run` and `anwebte-cli perf` run the same
collections from the command line for CI or Task Scheduler.

**Visualize and capture.** `pm.visualizer.set` renders a Handlebars template with the response's data in a
Visualize view (inline scripts run, nothing is fetched from the network). A local capture proxy records
the traffic of any browser or client you point at it into history or a collection; HTTPS is opened only
after you install ANWEBTE's own capture certificate, and one click removes it again.

**Mocks, docs and code.** Local mock servers that answer from your saved examples, matched by method,
path, query and body as Postman matches them, with delays and a call log (`anwebte-cli mock` too). Static API
documentation generated from a collection. Code generation for cURL, PowerShell, C#, JavaScript,
Python, Go, Java, Kotlin, PHP, Ruby, Rust, Swift and more.

**Moves in and out freely.** Import Postman collections and environments, OpenAPI 3 and Swagger 2
(JSON or YAML), HAR recordings, Insomnia exports, Bruno collection folders, WSDL, `.proto` files and
cURL. Export back to Postman v2.1, OpenAPI 3.1 or cURL at any time. Credentials found in an import go
to the vault, never into your files. Generate a self-contained HTML documentation page for any
collection, in the app or with `anwebte-cli docs`.

**Secrets stay secret.** Passwords, tokens and keys never land in your collection files. They are
kept in an encrypted vault on your machine, and the files hold a placeholder, so committing a
collection never leaks a credential.

<p align="center"><img src="docs/images/divider.svg" width="100%" alt=""></p>

## Beyond Postman

| | |
|---|---|
| **No limits** | Unlimited runs, iterations, mock calls and performance tests. Nothing is metered, because nothing is counted. |
| **Assertions without code** | A table of checks per request: status, header, JSONPath or XPath value, schema, response time. Stored in the request file, run everywhere. |
| **Captures without code** | Pull a value out of a response into a variable with JSONPath, a header name or a regex. Request chaining without writing a script. |
| **Request waterfall** | Every redirect hop with its own timing and headers, and the TLS certificate chain with expiry and names. |
| **Response diff** | Compare any two responses structurally: now against history, staging against production, a response against its saved example. |
| **Snapshot tests** | Approve a response once; later runs diff against it and ignore the fields you mark, such as ids and timestamps. |
| **Contract checking** | Link a collection to its OpenAPI file and every response is validated against its schema. |
| **Variable trace** | For any `{{variable}}`: the value it resolved to, the scope it came from, and every script line that changed it. |
| **One-request benchmark** | Send a request N times at a chosen concurrency and get a latency histogram, without setting up a run. |
| **Every protocol in the runner** | WebSocket, gRPC, GraphQL, SSE and MQTT steps run in collections, the runner and the CLI, with the same assertions. |
| **OpenAPI sync** | Re-import a changed spec and the generated requests update in place, keeping your edits, scripts and examples. |
| **Paste anything** | Paste a cURL command, a HAR entry or a raw HTTP request into the URL bar and it becomes a request. |
| **Environment compare** | Environments side by side, with missing and differing keys highlighted. |
| **Split view** | Two requests or two responses side by side in one window. |

<p align="center"><img src="docs/images/divider.svg" width="100%" alt=""></p>

## Flows

<p align="center">
  <img src="docs/images/screenshot-flows.png" width="100%" alt="The Flows page: a Start node feeding a Log in request, an If node checking the status, then a List orders request, a Set node and an Output, with green run statuses on every node that ran and the run log and outputs below">
</p>

A flow wires requests and logic together on a canvas, without writing a script. Add a request from the
toolbar, drag from one of its ports to the next node, and press Run.

| Node | What it does |
|---|---|
| **Start** | The value the flow begins with, in JSON or a JavaScript expression. A flow can have more than one. |
| **Request** | Sends a request from your collections. Its inputs turn the incoming value into `{{variables}}`, such as `token = value.body.token`. The response leaves by **success**, or by **fail** on an error, a status of 400 or more, or a failing test. |
| **Evaluate** | Reshapes the value with a JavaScript expression over `value` and `vars`. |
| **If** | Sends the value out of **true** or **false**. |
| **For each** | Sends each item of a list out of **each**, then the whole list out of **done**. |
| **Set** | Keeps a value in a flow variable. Every later request sees it as a `{{variable}}`. |
| **Delay** | Waits, up to a minute. |
| **Output** | Keeps what reaches it, for the run's results. |

Every node shows how it went: a green or red strip, plus its last value or error in the inspector. Each
value travels depth first, so everything a value causes runs before the next value is sent. Expressions
run in the same sandbox as scripts. A flow that loops stops after 10,000 steps, and a whole run stops after
five minutes. Flows are files too (`flows/<name>.flow.piml`), and `anwebte-cli flow` runs them in CI.

<p align="center"><img src="docs/images/divider.svg" width="100%" alt=""></p>

## Your collections are files

A workspace is a folder, usually inside the repository of the API it tests. One request is one
file, so moving, renaming and reviewing are small, readable diffs.

```
my-apis/
  anwebte.piml               workspace marker
  globals.piml
  environments/
    local.env.piml
    staging.env.piml
  collections/
    users-api/
      collection.piml        auth, variables, scripts, order
      get-user.req.piml
      admin/
        folder.piml
        delete-user.req.piml
  data/                      runner data files
  packages/                  shared script modules
```

A request, as it sits on disk:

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
(auth)
  (type) inherit
(assert)
  > (check)
    (target) status
    (equals) 200
(capture)
  > (var)
    (name) userEmail
    (jsonpath) $.email
(scripts)
  (test)
    pm.test("has a profile", () => pm.expect(pm.response.json().profile).to.be.an("object"));
```

Everything that should not be committed (current variable values, secrets, OAuth tokens,
cookies, history and run results) lives outside the workspace, in `%APPDATA%\fezcode\Anwebte`.

<p align="center"><img src="docs/images/divider.svg" width="100%" alt=""></p>

## Looks

ANWEBTE shares its look with [WHDM](https://github.com/fezcode/WarHeadDownloadManager): olive-drab
surfaces, one yellow signal color, 36 px rows with a marker on the selection, Bahnschrift for every
number, and a translucent window over Mica. Requests carry colored method tags the way WHDM's
downloads carry file-type tags.

The olive theme comes in dark and light, with more themes built in. A theme is a short `.piml`
file of colors: drop your own into `%APPDATA%\fezcode\Anwebte\themes` and it reloads live while
you edit it. Any theme can take your own accent color and glass level.

<p align="center"><img src="docs/images/divider.svg" width="100%" alt=""></p>

## Protocols

Pick a request's kind beside its URL: HTTP, WebSocket, Socket.IO, SSE, SOAP, gRPC or MQTT. Every kind goes through
the same engine, so variables, auth, cookies, proxy settings, CA trust and client certificates apply to
a socket exactly as they do to a GET.

| Kind | What you get |
|---|---|
| **GraphQL** | A GraphQL body with query, variables and operation name. Fetch the schema once (it is cached per endpoint) for a type tree and completion of fields, arguments and types as you write. A server with introspection turned off still works as a plain editor. |
| **WebSocket** | Connect with headers and subprotocols, send text or JSON, keep named messages in the request file, and watch a timeline of every frame with its time and size. |
| **Socket.IO** | Engine.IO v4 with namespaces, named events, emits with acknowledgements, and a list of events to listen for. |
| **Server-Sent Events** | A live event stream with ids and event types; reconnecting resumes after the last event seen. |
| **SOAP** | SOAP 1.1 and 1.2 envelopes, SOAPAction, and faults shown as faults. Import a WSDL from a file or a URL and every operation becomes a request with a sample envelope. |
| **gRPC** | Unary, server, client and bidirectional streaming calls, with types from server reflection or your `.proto` files (parsed in the app, no `protoc`). Messages are JSON with field completion and a sample body per method; the status, metadata and trailers show like any response. Import `.proto` files to get a request per method, or copy a call as `grpcurl`. |
| **MQTT** | MQTT 5 and 3.1.1 over TCP, TLS and WebSocket: subscriptions with QoS, publishing with QoS and retain, a last will, and the broker's reason when it refuses or drops you. The login is the request's Basic auth, so the password stays in the vault. |

An on-message script runs for every message received, with `pm.message`, `pm.socket.send()` and
`pm.socket.close()` and the same tests and limits as any script. In the runner and the CLI a streaming
request is a step like any other: it sends its saved messages, runs its tests on what comes back, and
stops after a message count, its timeout or when a script closes it, so a run never hangs on an open
socket. A gRPC call that ends with an error status fails its step with the status and the server's detail.

<p align="center"><img src="docs/images/divider.svg" width="100%" alt=""></p>

## Command line

`anwebte-cli.exe` is installed beside the app. It runs a collection exactly as the app's runner does,
for CI or Task Scheduler:

```
anwebte-cli run C:\src\my-api\api-tests --collection "Users API" --environment CI ^
  --data users.csv --reporters cli,junit,html --out reports
```

Flows run the same way:

```
anwebte-cli flow C:\src\my-api\api-tests --flow "Checkout smoke test" --environment CI --json flow.json
```

It starts from the workspace's initial values and never reads the app's vault: a variable marked
secret, say `token`, comes from `ANWEBTE_SECRET_TOKEN` or a `--secrets` file, and secret values
never appear in the output or the reports. Exit codes: 0 all passed, 1 a test or request failed,
2 the command or workspace is wrong. Run `anwebte-cli --help` for every option.

To call it as `anwebte-cli` from any prompt, add the install folder
(`%LOCALAPPDATA%\Programs\ANWEBTE` by default) to your user PATH.

<p align="center"><img src="docs/images/divider.svg" width="100%" alt=""></p>

## Roadmap

ANWEBTE ships in phases. Each one is a complete, usable release. **0.1** brought workspaces, every body
type, variables and secrets, cookies, history, the response pane and themes. **0.2** added every auth
scheme, client certificates, custom CA trust, proxy settings and a cookie manager. **0.3** completed
phase 1: Postman import and export, code generation, the waterfall, response diff and more. **0.4**
ran your scripts: the `pm` API and its libraries, a console, a Tests tab, assertions and captures
without code, and a variable trace. **0.5** completed phase 2 with the collection runner and data
files, reports, the `anwebte-cli` command line, snapshot tests and a single-request benchmark. **0.6**
added GraphQL schemas, WebSocket, Socket.IO, SSE and SOAP with WSDL import. **0.7** completed phase 3
with gRPC and MQTT. **0.8** started phase 4 with OpenAPI and Swagger import, sync and export, contract
checking, HAR, Insomnia and Bruno import, and API documentation. **0.9** added mock servers,
performance runs and scheduled runs. **0.10** completed phase 4 with the `pm.visualizer` Visualize
view and a capture proxy that records traffic into history or a collection. **1.0** (out now) completes
the roadmap with Flows: requests and logic wired together on a canvas, run in the app or with
`anwebte-cli flow`.

| Phase | Scope |
|---|---|
| **1. Core client** | Files on disk, HTTP with every body type, variables and secrets, all auth schemes, cookies, certificates, proxy, history, response views, waterfall, diff, Postman import and export, cURL/HAR/raw HTTP paste, code generation, themes. **Done in 0.3.** |
| **2. Scripts and runs** | The `pm` script API and libraries, console, assertions and captures, snapshots, variable trace, collection runner with data files, the `anwebte-cli run` CLI, single-request benchmark. **Done in 0.5.** |
| **3. More protocols** | GraphQL, WebSocket and Socket.IO, SSE, SOAP and WSDL, gRPC, MQTT. **Done in 0.7.** |
| **4. Tooling** | OpenAPI import, sync, export and contract checking, HAR/Insomnia/Bruno import, API docs (**0.8**); mock servers, performance and scheduled runs (**0.9**); visualizer and capture proxy. **Done in 0.10.** |
| **5. Flows** | Visual, node-based request chaining: requests, conditions, loops, variables and outputs on a canvas, with `anwebte-cli flow`. **Done in 1.0.** |

The full design is in [docs/superpowers/specs](docs/superpowers/specs/2026-12-18-anwebte-design.md).

## Built with

C# and .NET 10, [Avalonia](https://avaloniaui.net) 11, [Jint](https://github.com/sebastienros/jint)
for scripts, [AvaloniaEdit](https://github.com/AvaloniaUI/AvaloniaEdit) for editors, and
[piml.net](https://github.com/fezcode/piml.net) for files. Installers are built with Forge.

<br>

<p align="center">
  <img src="docs/images/mark.svg" width="56" alt="ANWEBTE mark">
  <br>
  <sub>ANWEBTE by fezcode. Nothing leaves your machine unless you send it.</sub>
</p>
