# PostKid (Postman meets Claude or Codex MCPs)

A clean, local-first API client in the spirit of Postman, built on **.NET 10 + .NET MAUI**.
No accounts, no cloud, no sync: every collection, request, environment, history entry and
setting lives in **one SQLite file that you choose the location of**.

![PostKid main window: a collection imported from OpenAPI, a request and its JSON response](docs/screenshots/main-window.png)

## Screenshots

| History | Connect Claude or Codex (Help → F1) |
|---|---|
| ![History sidebar grouped by day, with status, time and size](docs/screenshots/history.png) | ![Welcome dialog: MCP setup for Claude Code](docs/screenshots/mcp-guide.png) |

The **MCP guide** opens on first launch and from **Help → Connect Claude or Codex** (F1). It has one tab each for
Claude Code, Claude Desktop and Codex, with copy-ready commands already filled in with the installed `postkid.exe`
path, or a one-line prompt to let the assistant set itself up:

![Welcome dialog: the Codex tab with the codex mcp add command and the config.toml snippet](docs/screenshots/mcp-guide-codex.png)

## Features

- **Requests**: any standard method, URL with `{{variables}}`, query params kept in two-way sync with the URL,
  headers, body (`raw` JSON/Text/XML/HTML/JS with *Beautify*, `x-www-form-urlencoded`, `form-data` with files, `binary`),
  auth (Bearer, Basic, API key in header or query, or *inherit from collection*), per-request notes
- **Responses**: status / time / size, pretty or raw body (JSON & XML), headers, and the exact request that was sent
  (resolved URL and headers); copy or save the body
- **Collections** with nested folders: add, rename, duplicate, reorder, delete from the right-click menu; collection-level
  variables and auth; search across names and URLs
- **Environments** plus a **Globals** scope. Lookup order: active environment, then collection, then globals.
  Dynamic variables: `{{$guid}}`, `{{$timestamp}}`, `{{$isoTimestamp}}`, `{{$randomInt}}`
- **History** of everything sent, grouped by day and filterable, with optional stored response bodies (size-capped and auto-pruned)
- **Tabs** with unsaved-change markers; open tabs are restored per workspace
- **Import / export** Postman v2.0/v2.1 collections and environments; **Copy as cURL**
- **OpenAPI import from a URL** (OpenAPI 3.x / Swagger 2.0, JSON): one folder per tag, one request per operation, with
  `{{baseUrl}}`, path params as `{{variables}}`, query/header params, example bodies generated from schemas and auth
  mapped from security schemes. The collection stays linked to the URL: right-click → *Update from OpenAPI…* re-downloads it
  and does a three-way merge (adds new endpoints, updates changed ones, removes deleted ones) while keeping every field you
  edited locally
- Light / dark / system theme, timeout, redirects, TLS verification, default headers
- **Update notifications**: a few seconds after start-up the app asks GitHub for the latest release (one anonymous
  request to `api.github.com`, nothing else is sent) and, when a newer version exists, shows a toast with *Download*
  (the setup), *What's new* and *Skip this version*. *Help → Check for updates…* checks on demand

### Keyboard shortcuts

| Keys | Action |
|---|---|
| Ctrl+Enter | Send |
| Ctrl+S | Save (asks for a collection the first time) |
| Ctrl+N / Ctrl+Shift+N | New request / new collection |
| Ctrl+W, Ctrl+Tab | Close tab, next tab |
| Ctrl+1 / Ctrl+2 | Collections / History sidebar |
| Ctrl+E | Environments |
| Ctrl+O, Ctrl+I | Open workspace, import Postman file |
| Ctrl+Shift+I | Import OpenAPI from a URL |
| F1 | Connect Claude or Codex (the welcome dialog) |

## Command line and MCP server (`postkid.exe`)

`postkid.exe` is installed next to `PostKid.App.exe` (a single self-contained file). It works on the same
workspace file as the app, and it hosts an **MCP server** so AI assistants (Claude Desktop, Claude Code, VS Code,
Cursor...) can browse your collections, send requests and edit them.

### Register the MCP server

The app shows a **welcome dialog** on first launch (again any time from **Help → Connect Claude or Codex**, or F1)
with copy-ready setup for Claude Code, Claude Desktop and Codex, already filled in with the path of the installed
`postkid.exe` (found next to the app, else on PATH). Whether it was shown is remembered in the OS preferences
(`welcome.shown`), not in the workspace.

```powershell
postkid mcp-config            # prints ready-to-paste config for Claude Desktop, VS Code, Cursor and Claude Code
```

For example, for Claude Desktop (`claude_desktop_config.json`):

```json
{ "mcpServers": { "postkid": { "command": "C:\\Users\\you\\AppData\\Local\\Programs\\PostKid\\postkid.exe", "args": ["mcp"] } } }
```

or for Claude Code: `claude mcp add postkid -- "C:\...\PostKid\postkid.exe" mcp`.

`postkid mcp` options: `--workspace <file>` (pin a workspace), `--read-only` (no tools that change collections or
environments), `--no-history` (don't record sent requests), `--log-level Debug` (logs go to stderr).

| Tools | |
|---|---|
| Read | `workspace_info`, `list_collections`, `get_collection`, `find_requests`, `get_request`, `list_environments`, `list_history`, `get_history_entry`, `export_curl` |
| Send | `run_request` (a saved request), `send_request` (ad-hoc); both resolve `{{variables}}`, use collection auth and the workspace HTTP settings, and go to the history |
| Edit | `create_collection`, `create_folder`, `save_request` (create or update), `delete_item`, `delete_collection`, `set_variable`, `create_environment`, `delete_environment`, `set_active_environment`, `import_openapi`, `sync_openapi`, `import_postman` |

Requests are referenced by id or by path (`"Collection/Folder/Request"`). Tool calls can pass extra `variables` that
override every scope, and an `environment` other than the active one. A running app picks up changes made through the
CLI or MCP server within ~2 seconds (it watches the `external.change` stamp in the workspace's settings table).

### Command line

```powershell
postkid workspace                                   # which file, what's in it
postkid list                                        # collections;  postkid list Petstore  → its requests
postkid run "Petstore/Pets/Get pet" -e Staging --var id=42 -i
postkid send POST https://api.example.com/items -H "Content-Type: application/json" -d '{"name":"x"}'
postkid curl "Petstore/Pets/Get pet"                # cURL with variables resolved
postkid history -n 10
```

The response body goes to stdout (pretty-printed JSON/XML) and the status line to stderr, so `postkid run ... > out.json`
works; `--json` prints everything as JSON. Exit codes: `0` HTTP 1xx-3xx, `2` HTTP 4xx/5xx, `1` request failed.

**Which workspace?** `--workspace <file>`, else `POSTKID_WORKSPACE`, else the file the desktop app last opened (read
from its preferences), else the app's default workspace. On macOS pass `--workspace` or set `POSTKID_WORKSPACE`.

## The workspace file

- Default: `%LOCALAPPDATA%\PostKid\dev.postkid.app\Data\workspace.postkid`
- **Settings → Workspace file** lets you *Open*, create *New*, *Move to…* (copy and switch, optionally deleting the
  original) and *Save a backup*. The header's workspace button also lists recent files.
- You can also start the app with a path: `PostKid.App.exe D:\Sync\api.postkid`
- The only data stored outside the workspace is the path of the last-used file, the recent-files list and whether the welcome dialog was shown (OS preferences).
- SQLite runs in rollback-journal mode (not WAL), so between operations the workspace is a **single file**. That makes it
  safe to keep in a synced folder (OwnCloud, Dropbox, OneDrive…). Avoid having the same file open on two machines at once.
- Schema is versioned (`meta.schema_version`); migrations live in `Workspace.MigrateAsync`.

## Project layout

```
PostKid.slnx
src/PostKid.Core/          UI-agnostic engine (net10.0), unit tested
  Models/                  RequestDefinition, Collection, CollectionItem, EnvironmentModel, HistoryEntry, AppSettings
  Http/                    VariableResolver, UrlHelper, RequestFactory, RequestExecutor, ResponseResult,
                           WorkspaceRunner (vars + send + history, shared by the app and the CLI)
  Storage/                 Workspace (SQLite schema, migrations, data access)
  Interop/                 Postman importer/exporter, OpenAPI importer + collection sync (3-way merge), cURL exporter
  Text/                    JSON/XML pretty printing, size/duration formatting
src/PostKid.App/           .NET MAUI desktop app (Windows; Mac Catalyst when built on a Mac)
  Services/                WorkspaceService (file location, reloads on CLI changes), RequestRunner, dialogs, navigation
  ViewModels/              CommunityToolkit.Mvvm view models
  Views/, Controls/        XAML pages; reusable key/value grid, auth editor, tab header
src/PostKid.Cli/           postkid.exe: CLI commands + MCP server (ModelContextProtocol SDK, stdio)
  Mcp/                     ReadTools, SendTools, EditTools (MCP tools), McpServerCommand
tests/PostKid.Core.Tests/  xUnit v3 tests (Microsoft.Testing.Platform), incl. an MCP stdio end-to-end test
```

## Build & run

Requires the .NET 10 SDK (pinned in `global.json`) and the MAUI workload.

```powershell
dotnet test --solution PostKid.slnx                                  # core + CLI/MCP tests
dotnet build src/PostKid.App -f net10.0-windows10.0.19041.0
dotnet run   --project src/PostKid.App -f net10.0-windows10.0.19041.0
dotnet run   --project src/PostKid.Cli -- list                       # the CLI (postkid.exe)
```

The Windows app is **unpackaged** (`WindowsPackageType=None`): it runs as a plain `.exe` with no MSIX needed.
Unexpected UI exceptions are appended to `crash.log` next to the default workspace.

### Windows setup

```powershell
winget install JRSoftware.InnoSetup     # once
.\installer\build.ps1                    # or: .\installer\build.ps1 -Version 1.2.0
```

This publishes a self-contained Release build (.NET and the Windows App SDK bundled, nothing to install on the target
machine), publishes `postkid.exe` into the same folder as a single self-contained file, and compiles `installer\PostKid.iss` into `artifacts\installer\PostKid-Setup-<version>-x64.exe`. The version
defaults to `ApplicationDisplayVersion` in the app `.csproj`.

The setup installs per user by default (no admin prompt; *Install for all users* is offered on the first page), adds a
Start-menu shortcut, an optional desktop icon, an optional `.postkid` file association and an optional *add `postkid` to
PATH* (user PATH, or system PATH for all-users installs; removed again on uninstall), and offers to launch the app.
Running a newer setup upgrades in place. Uninstalling (Settings → Apps) removes the app, shortcuts and association but
never the workspaces or preferences in `%LOCALAPPDATA%\PostKid`. Keep the `AppId` in `PostKid.iss` unchanged forever.
Silent install: `PostKid-Setup-1.1.0-x64.exe /VERYSILENT /CURRENTUSER`.

### Publishing a release

Installed apps look for updates in this repository's GitHub Releases, so a release needs a `v<version>` tag that
matches `ApplicationDisplayVersion` and the setup attached as an asset:

```powershell
.\installer\build.ps1                                          # version from the .csproj, e.g. 1.1.0
git tag v1.1.0; git push origin v1.1.0
gh release create v1.1.0 artifacts\installer\PostKid-Setup-1.1.0-x64.exe --title "PostKid 1.1.0" --notes "..."
```

Drafts and pre-releases are not offered to users.

### Logo and icons

The logo masters live in `design\logo\` (`postkid-icon.svg`, plus `postkid-icon-small.svg` with heavier strokes for
16-24 px). After changing them, run `.\design\logo\export.ps1` (needs Chrome or Edge, and an internet connection for the
wizard font) to regenerate `src\PostKid.App\Resources\AppIcon\appicon.ico` (embedded in the `.exe`, also the setup icon)
and the setup wizard images in `installer\assets\`. The MAUI icon layers (`appicon.svg`, `appiconfg.svg`), the splash
screen and `Resources\Images\logo.svg` (top-bar logo) are plain SVGs edited by hand.

## Status / next steps

Verified on Windows 11: build, launch, send/receive, params sync, history, save to collection, context menu,
environments and settings screens, light/dark theme, and session restore.

Not done yet:
- **macOS**: the Mac Catalyst target is configured but has not been built or run. Re-opening a user-picked
  workspace outside the sandbox after a restart needs security-scoped bookmarks.
- Cookie jar (cookies are currently sent only as explicit headers), drag & drop in the tree, syntax highlighting,
  pre-request/test scripts, OAuth 2.0, GraphQL/WebSocket/gRPC, a resizable request/response splitter.
