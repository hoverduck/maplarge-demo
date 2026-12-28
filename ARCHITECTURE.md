# File Browser (`projects/maplarge`) — Architecture Overview

A lightweight ASP.NET Core 8 Web API paired with a single-file vanilla HTML/CSS/JavaScript SPA for browsing, searching, viewing, downloading, uploading, and managing files and folders inside a configured root directory.

## Project Layout

```text
projects/maplarge/
├── Dockerfile                    # Multi-stage build (sdk:8.0 -> aspnet:8.0, non-root appuser)
├── Dockerfile.sdk                # .NET 8 SDK image for running tests (non-root dotnetuser)
├── docker-compose.yml            # Runtime service (maplarge-dotnet, port 5001, ./FileRoot mount)
├── docker-compose.test.yml       # Test runner service (maplarge-dotnet-test)
├── .dockerignore                 # Excludes build outputs, IDE files, git, Dockerfile/compose
├── test                          # Shell wrapper running docker-compose.test.yml
├── README.md                     # Usage, config docs, and security notes
├── shared/                       # Sample/default host-mounted storage directory
├── TestProject/
│   ├── TestProject.csproj        # net8.0 Web SDK, no external NuGet packages
│   ├── Program.cs                # DI setup, middleware pipeline, IP filter, body size limit
│   ├── appsettings.json          # Default runtime configuration (FileBrowser section)
│   ├── appsettings.Development.json
│   ├── Properties/launchSettings.json
│   ├── Controllers/
│   │   └── FilesController.cs    # REST API under /api/files/*
│   ├── Models/
│   │   ├── FileBrowserConfig.cs  # Strongly-typed configuration options
│   │   └── FileSystemModels.cs   # DTOs for browse, search, move/copy
│   ├── Services/
│   │   └── FileBrowserService.cs # All filesystem operations, validation, path security
│   └── wwwroot/
│       └── index.html            # Entire frontend SPA (HTML, CSS, JS in one file)
└── TestProject.Tests/
    ├── TestProject.Tests.csproj  # xUnit + Microsoft.NET.Test.Sdk
    └── FileBrowserServiceTests.cs# 18 unit tests for FileBrowserService & config
```

---

## Backend (`TestProject/`)

All backend requests flow through `Program.cs` -> `FilesController` -> `FileBrowserService` (registered as a singleton) using options bound from `FileBrowserConfig`.

### Startup, Middleware & Access Control

**Files:** `TestProject/Program.cs`, `TestProject/Models/FileBrowserConfig.cs`, `TestProject/appsettings.json`

1. **Configuration Binding**
   - Binds the `FileBrowser` section of `appsettings.json` (overridable via `FileBrowser__*` env vars) into `IOptions<FileBrowserConfig>`.
   - Settings: `RootDirectory`, `Port` (default `5001`), `AllowExtensions` (default `[]`), `DenyExtensions` (default `exe, msi, bat, cmd, sh, dll, so, dylib, com`), `MaxUploadFileSizeBytes` (default `104857600` / 100 MB), `MaxUploadFileCount` (default `5`), `AllowedIpRanges` (default `[]`).
   - `FileBrowserService` resolves `RootDirectory` via `Path.GetFullPath(...)` (falling back to `Directory.GetCurrentDirectory()` if blank) and creates it if it does not exist.
2. **Static File Serving**
   - `app.UseDefaultFiles()` and `app.UseStaticFiles()` serve `wwwroot/index.html` and static assets **before** the IP filter middleware runs.
3. **IPv4 Allowlist Middleware (`IsIpAllowed`)**
   - Active only when `config.AllowedIpRanges.Count > 0`.
   - Inspects `context.Connection.RemoteIpAddress` directly (does not read `X-Forwarded-For`).
   - Rejects any non-IPv4 address (including IPv6 and IPv4-mapped IPv6) with `403 Forbidden`.
   - Supports exact IPv4 addresses and CIDR blocks (`/0` to `/32`) by converting bytes to a big-endian `uint` via `BitConverter.ToUInt32(bytes.Reverse().ToArray(), 0)` and applying a bitmask.
4. **Upload Request Size Middleware (`IsUploadEndpoint`)**
   - Matches `POST /api/files/upload*` (case-insensitive).
   - Sets Kestrel's `IHttpMaxRequestBodySizeFeature.MaxRequestBodySize` to `MaxUploadFileSizeBytes * MaxUploadFileCount`.
5. **Listener URL**
   - Explicitly calls `app.Urls.Add($"http://0.0.0.0:{config.Port}")` before `app.Run()`.

### Path Resolution & Security

**File:** `TestProject/Services/FileBrowserService.cs`

- `Normalize(relativePath)`: trims whitespace, replaces `/` with `Path.DirectorySeparatorChar`, and strips leading separators.
- `ResolvePath(relativePath)`: combines `_homeDirectory` with the normalized path, calls `Path.GetFullPath(...)`, and verifies `fullPath.StartsWith(_homeDirectory, StringComparison.OrdinalIgnoreCase)`. Throws `UnauthorizedAccessException("Path traversal is not allowed.")` otherwise.
- `GetRelativePath(fullPath, basePath)`: strips `_homeDirectory` prefix and converts separators to `/` for API responses.

### Feature / Workflow: Browsing & Directory Listing

**Endpoint:** `GET /api/files/browse?path=<rel>`  
**Method:** `FileBrowserService.Browse(string? relativePath)`  
**DTOs:** `DirectoryInfoResult`, `FileSystemEntry`

1. Resolves and checks directory existence (`DirectoryNotFoundException` -> `404`, `UnauthorizedAccessException` -> `400`).
2. Lists immediate children via `DirectoryInfo.GetFileSystemInfos()`.
3. Orders **directories first**, then **files**, sorted case-insensitively by `Name`.
4. Maps each entry via `ToEntry()`, computing `DirectorySize` recursively via `ComputeDirectorySize()` (which swallows per-file exceptions).
5. Returns `CurrentPath`, `Entries`, `FileCount`, `FolderCount`, `TotalSize` (direct files only), and `DirectorySize` (recursive total for the current directory).

### Feature / Workflow: Search

**Endpoint:** `GET /api/files/search?query=<term>`  
**Method:** `FileBrowserService.Search(string? query)`  
**DTO:** `SearchResult`

1. Trims `query`; returns an empty `SearchResult` if blank.
2. Recursively traverses the **entire `_homeDirectory`** via `SearchRecursive()` (does not scope to a subfolder).
3. Performs case-insensitive substring matching (`StringComparison.OrdinalIgnoreCase`) on both file names and directory names.
4. Catches and logs `UnauthorizedAccessException` when recursing into inaccessible subdirectories.
5. Sorts matches with directories first, then by `Name`, and returns `Query`, `Matches`, `FileCount`, `FolderCount`, and `TotalSize` (sum of matched file sizes).

### Feature / Workflow: File Download & Inline Viewing

**Endpoints:** `GET /api/files/download?path=<rel>&inline=<bool>`, `GET /api/files/view?path=<rel>`  
**Method:** `FileBrowserService.Download(string relativePath)`

1. `Download` resolves the path, checks `File.Exists` (`FileNotFoundException` -> `404`, `UnauthorizedAccessException` -> `400`), and returns `File.OpenRead(fullPath)`.
2. When `inline=false` (default), returns `application/octet-stream` with `Content-Disposition: attachment` using the file name.
3. `View` delegates to `Download(path, inline: true)`, which returns a `FileStreamResult` using a MIME type lookup in `GetContentType()` covering `.txt`, `.html`/`.htm`, `.css`, `.js`, `.json`, `.xml`, `.pdf`, `.png`, `.jpg`/`.jpeg`, `.gif`, `.svg`, `.webp`, `.mp4`, `.webm`, `.mp3`, `.wav`, and `.md` (defaulting to `application/octet-stream`).

### Feature / Workflow: Folder Download (ZIP)

**Endpoint:** `GET /api/files/zip?path=<rel>`  
**Method:** `FileBrowserService.CreateZip(string? relativePath)`

1. Resolves and verifies directory exists (`404` if missing, `400` on traversal).
2. Creates a `MemoryStream` and writes all files recursively into a `ZipArchive` (`AddDirectoryToZip`) using `/`-delimited relative entry names.
3. Resets stream position to `0` and returns `application/zip` named `<folder>.zip` (or `archive.zip` for root).
4. Empty subdirectories are omitted because only files are added as entries.

### Feature / Workflow: File Upload

**Endpoint:** `POST /api/files/upload?path=<rel>` (multipart form field `files`)  
**Methods:** `FileBrowserService.ValidateUpload(IReadOnlyList<IFormFile>)`, `FileBrowserService.Upload(string?, string, Stream)`

1. Controller rejects missing/empty `files` with `400`.
2. `ValidateUpload` validates the **entire batch** before writing any files:
   - File count `<= MaxUploadFileCount`.
   - Each file's `Length <= MaxUploadFileSizeBytes`.
   - Extension check (`IsExtensionAllowed`): normalizes lowercase without leading `.`. If `AllowExtensions` is non-empty, it acts as a whitelist (ignoring `DenyExtensions`); otherwise `DenyExtensions` acts as a blacklist.
3. For each file, `Upload` re-checks extension, verifies the target directory exists, strips directory components with `Path.GetFileName(fileName)`, deletes any existing file with the same name (overwrite), and copies the stream to disk.
4. Returns `200 OK` with `{ Count, TotalSize }`. Validation/path/directory errors return `400`.

### Feature / Workflow: Create Folder

**Endpoint:** `POST /api/files/mkdir?path=<rel>`  
**Method:** `FileBrowserService.CreateDirectory(string? relativePath)`

- Resolves the path and calls `Directory.CreateDirectory(fullPath)` (creates intermediate folders as needed; succeeds if it already exists).
- Returns `204 No Content` (or `400` on path traversal).

### Feature / Workflow: Delete File or Empty Folder

**Endpoints:** `DELETE /api/files/delete?path=<rel>`, `DELETE /api/files/deletedir?path=<rel>`  
**Methods:** `FileBrowserService.Delete(string relativePath)`, `FileBrowserService.IsEmptyDirectory(string?)`

- Both endpoints call `FileBrowserService.Delete(path)` identically.
- If the target is a file, deletes it.
- If the target is a directory, checks `IsEmptyDirectory` (`!Directory.EnumerateFileSystemEntries(fullPath).Any()`). If non-empty, throws `InvalidOperationException("Directory is not empty.")`; otherwise calls `Directory.Delete(fullPath, recursive: false)`.
- Throws `FileNotFoundException` if neither exists. Controller maps `FileNotFoundException`, `UnauthorizedAccessException`, and `InvalidOperationException` to `400 Bad Request`; success returns `204 No Content`.

### Feature / Workflow: Move & Copy

**Endpoints:** `POST /api/files/move`, `POST /api/files/copy`  
**DTO:** `MoveCopyRequest` (`{ Source, Destination }`)  
**Methods:** `FileBrowserService.Move`, `FileBrowserService.Copy`

- Both resolve `Source` and `Destination` within `_homeDirectory` and throw `FileNotFoundException` if source does not exist (`400 Bad Request` via controller).
- **Move:** `File.Move(src, dest, overwrite: true)` for files; `Directory.Move(src, dest)` for directories.
- **Copy:** `File.Copy(src, dest, overwrite: true)` for files; recursive `CopyDirectory()` for directories (creating target dirs and overwriting existing files).
- Returns `204 No Content` on success.

### Feature / Workflow: Configuration & Home Metadata

- `GET /api/files/config`: returns `{ maxUploadFileCount, maxUploadFileSizeBytes, allowExtensions, denyExtensions (distinct, case-insensitive), rootDirectory }`. Does not expose `Port` or `AllowedIpRanges`.
- `GET /api/files/home`: returns `{ path: _fileService.HomeDirectory }`. (Unused by the frontend.)

### Unit Tests (`TestProject.Tests/FileBrowserServiceTests.cs`)

- 18 xUnit `[Fact]` tests using an isolated temp directory per test (deleted in `Dispose`) and a mock `TestFormFile : IFormFile`.
- Covers: config defaults and `AllowedIpRanges` binding, root creation, `Browse` (entries, traversal rejection, `DirectorySize`), `ValidateUpload` (allow list, deny list, max size, max count), `Upload` (write, disallowed extension), `Move` (file), `Delete` (file, empty dir, non-empty dir), and `Search` (recursive file match).
- Does **not** cover: `FilesController`, `Program.cs` middleware (IP filter / body size limit), `Download`, `CreateZip`, `Copy`, `CreateDirectory`, or directory moves.

---

## Frontend (`TestProject/wwwroot/index.html`)

A single self-contained HTML file with inline CSS and vanilla JavaScript (no framework, bundler, or external assets).

### State, Configuration & Initialization

- **`state`:** `{ currentPath, entries, mode ('browse' | 'search'), currentDirectorySize }`.
- **`appConfig`:** holds client-side upload limits with hardcoded defaults matching backend defaults, updated on load from `GET /api/files/config` (`loadConfig()`).
- **`emptyFolderCache`:** `Map<string, boolean>` caching whether each subdirectory is empty; cleared on `refresh()`.
- **`modalState` / `pendingUploadFiles`:** transient state for the destination-picker and upload modals.
- **Startup sequence:** `loadConfig().then(parseHash)`.

### Feature / Workflow: Hash Routing & Breadcrumbs

**Functions:** `parseHash()`, `navigateTo()`, `renderBreadcrumb()`

- Uses URL hash routes and listens to `hashchange`:
  - `#/browse` -> root directory (`''`)
  - `#/browse/<encodedPath>` -> decoded relative directory path
  - `#/search/<encodedQuery>` -> populates `#searchInput` and runs search
  - Any other/empty hash -> root directory
- Renders clickable `root / part1 / part2` breadcrumbs in browse mode using `encodeURIComponent` and `escapeHtml`.
- In search mode, displays `root / search results`.

### Feature / Workflow: Browsing & Directory Stats

**Functions:** `loadDirectory()`, `renderEntries()`, `isEmptyDirectory()`, `renderStats()`, `getIconForEntry()`

1. Fetches `GET /api/files/browse?path=<currentPath>`, resets `searchInput`, renders breadcrumb, and stores `state.entries`.
2. For each subdirectory in `entries`, fires `isEmptyDirectory(entry.path)` (which issues a `GET /api/files/browse?path=<subdir>` request if not cached) and waits for `Promise.all(...)` before rendering rows.
3. Renders table rows with:
   - Emoji icon mapped by extension (`getIconForEntry()`).
   - Link: `#/browse/<encodedPath>` for folders, `/api/files/view?path=<encodedPath>` for files (both set `target="_blank" rel="noopener"`).
   - Size (`directorySize` for folders, `size` for files) formatted via `formatSize()` and modification date via `toLocaleString()`.
   - Row actions: `Download` / `Download Zip`, `Move`, `Copy`, `Delete` (disabled for non-empty folders).
4. Updates `#stats` with file count, folder count, total direct size, and recursive directory size.
5. Updates `Delete Current Folder` button via `updateDeleteCurrentFolderButton()`.

### Feature / Workflow: Search

**Functions:** `search()`, event listeners on `#searchBtn`, `#clearSearchBtn`, `#searchInput` (`Enter`)

- Clicking **Search** or pressing `Enter` navigates to `#/search/<encodedQuery>`.
- `search()` sets `state.mode = 'search'`, fetches `GET /api/files/search?query=<query>`, renders matches with `renderEntries(..., true)`, and updates stats.
- Empty query falls back to `loadDirectory('')`.
- Clicking **Clear** empties `#searchInput` and sets hash to `#/browse`.

### Feature / Workflow: Viewing & Downloading

- **Inline view:** clicking a file name opens `/api/files/view?path=<encodedPath>` in a new tab.
- **File download:** `downloadFile(path)` opens `/api/files/download?path=<encodedPath>` via `window.open(..., '_blank')`.
- **Folder ZIP download:** `downloadZip(path)` opens `/api/files/zip?path=<encodedPath>` via `window.open(..., '_blank')`.

### Feature / Workflow: Upload Modal & Conflict Resolution

**Functions:** `openUploadModal()`, `handleFileSelection()`, `updateUploadFileList()`, `setUploadAction()`, `performUpload()`, `generateUniqueName()`

1. **Open modal:** clears pending list/file input, disables Upload button, and populates `#uploadLimitsHint` from `appConfig` (count, max size, `denyExtensions`).
2. **File selection & client-side validation:** on `<input type="file" multiple>` change, each file is checked in order:
   - Extension against `appConfig.denyExtensions`.
   - Size against `appConfig.maxUploadFileSizeBytes`.
   - Valid-file count against `appConfig.maxUploadFileCount`.
   - Name conflict against `state.entries` (case-insensitive `fileExists()`).
3. **Conflict resolution:** non-errored conflicts default to `ignore` and display radio buttons:
   - **Ignore:** excluded from upload.
   - **Overwrite:** uploaded under original name (server overwrites).
   - **Rename:** uploaded as `<base>-2<ext>`, `<base>-3<ext>`, etc., via `generateUniqueName()`.
4. **Submit:** packs non-ignored, non-errored files into `FormData` under field name `files` with `item.targetName`, POSTs to `/api/files/upload?path=<currentPath>`. On success, closes modal, shows count message via `setError()`, and refreshes.

### Feature / Workflow: Create & Delete Folders/Files

**Functions:** `createFolder()`, `deleteEntry()`, `deleteCurrentFolder()`, `updateDeleteCurrentFolderButton()`

- **New Folder:** prompts via `window.prompt('New folder name:')`, builds `target`, sends `POST /api/files/mkdir?path=<target>`, and calls `refresh()`.
- **Row Delete:** confirms via `window.confirm(...)`, sends `DELETE /api/files/delete?path=<path>`, and calls `refresh()`.
- **Delete Current Folder:** disabled at root or when `state.entries.length > 0`. Confirms, sends `DELETE /api/files/deletedir?path=<currentPath>`, and navigates to the parent path.

### Feature / Workflow: Move / Copy Modal

**Functions:** `moveOrCopy()`, `pickDirectory()`, `closeModal()`

1. Clicking **Move** or **Copy** calls `pickDirectory(state.currentPath)`, which opens `#modal` and returns a `Promise`.
2. Modal displays a non-clickable breadcrumb, a `.. (up)` item, and subdirectories loaded via `GET /api/files/browse?path=<modalState.currentPath>`. Clicking a folder drills into it.
3. **Select this folder** resolves with `modalState.currentPath`; **Cancel** resolves with `null`.
4. Computes `destination = destinationFolder ? "<folder>/<fileName>" : "<fileName>"` and POSTs JSON `{ source, destination }` to `/api/files/move` or `/api/files/copy`, then calls `refresh()`.

---

## API Endpoint Map

| Endpoint | Method | Backend Handler | Service Method | Frontend Caller |
|---|---|---|---|---|
| `/api/files/browse?path=` | `GET` | `FilesController.Browse` | `Browse` | `loadDirectory`, `isEmptyDirectory`, `pickDirectory` |
| `/api/files/search?query=` | `GET` | `FilesController.Search` | `Search` | `search` |
| `/api/files/download?path=&inline=` | `GET` | `FilesController.Download` | `Download` | `downloadFile` |
| `/api/files/view?path=` | `GET` | `FilesController.View` | `Download` | File link `href` |
| `/api/files/zip?path=` | `GET` | `FilesController.Zip` | `CreateZip` | `downloadZip` |
| `/api/files/upload?path=` | `POST` | `FilesController.Upload` | `ValidateUpload`, `Upload` | `performUpload` |
| `/api/files/mkdir?path=` | `POST` | `FilesController.Mkdir` | `CreateDirectory` | `createFolder` |
| `/api/files/delete?path=` | `DELETE` | `FilesController.Delete` | `Delete` | `deleteEntry` |
| `/api/files/deletedir?path=` | `DELETE` | `FilesController.DeleteDirectory` | `Delete` | `deleteCurrentFolder` |
| `/api/files/move` | `POST` | `FilesController.Move` | `Move` | `moveOrCopy` |
| `/api/files/copy` | `POST` | `FilesController.Copy` | `Copy` | `moveOrCopy` |
| `/api/files/config` | `GET` | `FilesController.Config` | — | `loadConfig` |
| `/api/files/home` | `GET` | `FilesController.HomeDirectory` | `HomeDirectory` | *(unused)* |

---

## Infrastructure & Deployment

- **Runtime image (`Dockerfile`):** builds and publishes Release with `mcr.microsoft.com/dotnet/sdk:8.0`, copies output to `mcr.microsoft.com/dotnet/aspnet:8.0`, creates `/app/FileRoot`, runs as non-root `appuser` (UID/GID `1000`), exposes port `5001`, sets `ASPNETCORE_URLS=http://0.0.0.0:5001`.
- **Runtime compose (`docker-compose.yml`):** builds `Dockerfile` as `maplarge-dotnet`, exposes `5001:5001`, bind-mounts `./FileRoot:/app/FileRoot`, includes commented-out `FileBrowser__*` environment variable overrides.
- **Test image & runner (`Dockerfile.sdk`, `docker-compose.test.yml`, `./test`):** runs `dotnet test TestProject.Tests/TestProject.Tests.csproj` inside `mcr.microsoft.com/dotnet/sdk:8.0` as non-root `dotnetuser` (UID/GID `1000`) with the project root bind-mounted at `/project`.

---

## Notable Discrepancies, Quirks & Potential Bugs

### Configuration & Security
- **`appsettings.json` vs `README.md`:** `TestProject/appsettings.json` sets `RootDirectory` to `"/app"` (exposing application binaries and config) and `AllowedIpRanges` to `["192.168.1.0/24"]`, whereas `README.md` documents `"/app/FileRoot"` and `[]`.
- **Static files bypass IP filtering:** `UseDefaultFiles()` and `UseStaticFiles()` run before the IP filter middleware in `Program.cs`, so `index.html` is reachable from blocked IPs while `/api/*` returns `403`.
- **Path traversal prefix check:** `ResolvePath` checks `fullPath.StartsWith(_homeDirectory, StringComparison.OrdinalIgnoreCase)` without enforcing a trailing directory separator, which would allow sibling directories sharing the same prefix (e.g., `/app/File` vs `/app/FileRoot`).
- **Inline HTML/SVG XSS:** `GetContentType` serves `.html`, `.htm`, and `.svg` inline from the same origin, and those extensions are not blocked by default `DenyExtensions`.
- **Upload body limit mismatch:** `Program.cs` increases Kestrel's `MaxRequestBodySize` to `MaxUploadFileSizeBytes * MaxUploadFileCount` (without multipart framing overhead) but does not increase ASP.NET Core's default `FormOptions.MultipartBodyLengthLimit` (128 MB).

### Backend Behavior & Performance
- **Repeated recursive directory walks:** `Browse` calls `ComputeDirectorySize` for every child directory and again for the current directory, rescanning nested subtrees multiple times.
- **In-memory ZIP buffering:** `CreateZip` builds the entire archive in a `MemoryStream` before streaming it to the client.
- **No HTTP range support:** `Download` / `View` do not set `enableRangeProcessing: true`, preventing seeking in streamed audio/video.
- **Undisposed upload stream:** `FilesController.Upload` passes `file.OpenReadStream()` to `FileBrowserService.Upload` without a `using` block.
- **Move/Copy edge cases:** no guard against moving/copying a directory into itself or a descendant; `FileNotFoundException` returns `400` instead of `404` on `Delete`, `DeleteDirectory`, `Move`, and `Copy`.
- **Duplicate delete endpoints:** `DELETE /api/files/delete` and `DELETE /api/files/deletedir` invoke the exact same `FileBrowserService.Delete` method.

### Frontend Behavior & UX
- **N+1 browse calls:** `renderEntries` fires a separate `GET /api/files/browse?path=<subdir>` request for every visible subfolder just to determine whether its `Delete` button should be enabled.
- **Folder links open in new tabs:** `renderEntries` sets `target="_blank"` on directory links as well as file links.
- **`AllowExtensions` ignored client-side:** `loadConfig()` reads `denyExtensions` only; if `AllowExtensions` is configured on the server, the upload hint and client validation will not reflect it.
- **Search mode state leaks:** `search()` leaves `state.currentPath` pointing at the last browsed folder, so `updateDeleteCurrentFolderButton()` evaluates emptiness against search results, and upload conflict checks compare against search results instead of the target folder's contents.
- **Success message styled as error:** `performUpload()` displays `"Uploaded N file(s)."` via `setError(...)` (red text).
- **Root deletion guard is client-only:** `FileBrowserService.Delete("")` will delete `_homeDirectory` itself if it is empty and invoked directly via the API.
