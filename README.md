# File Browser

A headless ASP.NET Core 8 Web API + vanilla JavaScript SPA for browsing, searching, uploading, downloading, and managing files and folders.

## Run the server

```bash
cd ~/maplarge
docker compose up -d --build
```

Then open `http://localhost:5001`.

## Run tests

```bash
cd ~/maplarge
./test
```

This builds and runs the test project in a separate SDK container.

## Project layout

```
~/maplarge/
├── Dockerfile              # Production runtime image (aspnet:8.0)
├── Dockerfile.sdk          # Test/development SDK image
├── docker-compose.yml      # Server orchestration
├── docker-compose.test.yml # Test runner orchestration
├── .dockerignore
├── FileRoot/               # Default shared file storage
├── TestProject/            # Main ASP.NET Core Web API + SPA
└── TestProject.Tests/      # xUnit tests
```

## Configuration

All application settings live in `TestProject/appsettings.json` under the `FileBrowser` section.

```json
{
  "FileBrowser": {
    "RootDirectory": "/app/FileRoot",
    "Port": 5001,
    "AllowExtensions": [],
    "DenyExtensions": [ "exe", "msi", "bat", "cmd", "sh", "dll", "so", "dylib", "com" ],
    "MaxUploadFileSizeBytes": 104857600,
    "MaxUploadFileCount": 5,
    "AllowedIpRanges": []
  }
}
```

### Settings reference

| Setting | Default | Description |
|---------|---------|-------------|
| `RootDirectory` | `/app/FileRoot` | Directory managed by the app. In Docker this should point to a path inside the container; use a volume to map it to host storage. |
| `Port` | `5001` | HTTP port the server listens on. Must match the port exposed in `docker-compose.yml`. |
| `AllowExtensions` | `[]` | If non-empty, only these extensions may be uploaded. When empty, the deny list is used instead. |
| `DenyExtensions` | `exe, msi, bat, cmd, sh, dll, so, dylib, com` | Blocked file extensions when `AllowExtensions` is empty. |
| `MaxUploadFileSizeBytes` | `104857600` (100 MB) | Maximum size per uploaded file. |
| `MaxUploadFileCount` | `5` | Maximum number of files per upload request. |
| `AllowedIpRanges` | `[]` | Optional IPv4 exact addresses or CIDR ranges allowed to access the server. Empty means allow all. **IPv6 requests are always denied when this list is non-empty.** |

### Overriding configuration

ASP.NET Core loads settings from `appsettings.json` first. Values can be overridden with environment variables, which take precedence. In Docker Compose, use double-underscores for nested keys:

```yaml
environment:
  - FileBrowser__RootDirectory=/app/FileRoot
  - FileBrowser__Port=5001
  - FileBrowser__MaxUploadFileCount=10
  - FileBrowser__AllowedIpRanges__0=192.168.1.0/24
```

The `docker-compose.yml` includes a commented-out `environment` block as a starting point.

### Changing the managed directory

Edit `TestProject/appsettings.json` and set `RootDirectory` to the desired container path, then rebuild:

```bash
cd ~/maplarge
docker compose up -d --build
```

If you want the data to persist on the host, update the volume mapping in `docker-compose.yml` so the host path maps to the container path you configured.

### Why `AllowedIpRanges` may not block ngrok traffic

ngrok shows the original browser IP in its dashboard, but the request that reaches the ASP.NET Core app comes from the ngrok agent running on your machine. `Connection.RemoteIpAddress` is therefore the ngrok agent's local address (usually `127.0.0.1`, `::1`, or the Docker gateway IP), not the browser's public IP. To restrict by original client IP you would need to parse `X-Forwarded-For` headers, which is not implemented in this project.

## Security notes

- The runtime container runs as a non-root user (`appuser`, UID/GID 1000).
- All file paths are normalized and checked to prevent directory traversal.
- Empty directories can be deleted; non-empty directories cannot.
- IP restrictions only support IPv4 exact addresses and CIDR ranges.
- When `AllowedIpRanges` is configured, requests from IPv6 addresses are always rejected with `403 Forbidden`.
- `Connection.RemoteIpAddress` is the immediate TCP peer as seen by Kestrel. If the app is behind a reverse proxy, load balancer, or tunnel (e.g. nginx, ngrok, Cloudflare), Kestrel sees the proxy/tunnel's connection endpoint, **not** the original browser/client IP. The original client IP is usually carried in `X-Forwarded-For` headers instead.
