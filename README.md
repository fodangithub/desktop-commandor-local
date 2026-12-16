# Desktop Commander Local

A Windows MCP server for one operator. It listens on **`http://127.0.0.1:9999/mcp`** by default using Streamable HTTP and checks an `Authorization: Bearer <token>` header on every request. The live configuration starts with an empty workspace list. No files or commands are available until you approve a project locally.

Use it to let an MCP client inspect and edit text files in a specific Windows project, run its .NET build or tests when enabled, and retrieve the output. The included WPF manager controls the server, workspace permissions, and credentials.

## Quick start

Install Git, PowerShell 7.2 or later, and the .NET 10 SDK on Windows x64. Open PowerShell 7 (`pwsh`) and run the following commands from the directory where you want to clone the project.

```powershell
git clone https://github.com/fodangithub/desktop-commandor-local.git
Set-Location desktop-commandor-local
.\scripts\Build.ps1
.\artifacts\manager\DesktopCommander.Manager.exe
```

1. Click **Start server**, then **Test connection** to verify that the server responds and advertises its MCP tools.
2. Copy the endpoint and token from the manager into your [MCP client](#connect-a-client). Call `list_workspaces` to verify that the client can connect. A fresh profile returns an empty list.
3. Use **Add workspace** to approve a project, or [try the separate calculator demo](#try-a-separate-demo) to practice file and test operations on a disposable copy.

The build restores locked NuGet dependencies and publishes the server to `artifacts\publish` and the manager to `artifacts\manager`. If `dotnet` cannot find the SDK, check `dotnet --list-sdks` for a 10.x installation. If publish reports a file in use, stop the server and close the manager before rebuilding. For terminal-only use, see [Run locally](#run-locally).

## Repository layout

| Path | What lives there |
| --- | --- |
| [`src/`](src/) | ASP.NET Core MCP server. `Program.cs` wires up the endpoint, `EndpointPolicy.cs` checks requests, and `WorkspacePaths.cs` and `WorkspaceFiles.cs` handle workspace file access. `JobManager.cs` manages build, test, and diagnostic jobs. |
| [`manager/`](manager/) | WPF desktop manager. `MainWindow.xaml` defines the main interface and `ServerControl.cs` handles server and profile operations. |
| [`scripts/`](scripts/) | PowerShell entry points for publishing, launching the local server and demo, checking a connection, copying credentials, and managing the Windows Service. |
| [`demo/`](demo/) | Calculator project and tests used by the demo. |
| [`tests/`](tests/) | MCP integration checks and interactive WPF manager checks. See [Verify a release](#verify-a-release). |

## Desktop manager

Open **`artifacts\manager\DesktopCommander.Manager.exe`**. The WPF manager runs on .NET 10 for Windows. For a fresh checkout, run `.\scripts\Build.ps1` once to publish both executables. Keep the manager and server in their generated folders inside this project.

- **Start server**, **Stop server** and **Restart** control the selected instance. Closing the manager leaves a running server alone. A restart cancels active jobs.
- **Test connection** verifies the bearer and asks the local server for its MCP tools. The two copy buttons copy the endpoint and token separately. The eye reveals the token for 15 seconds or until the window loses focus. **Rotate token** requires confirmation and revokes the old credential immediately.
- **Add workspace** lets you browse for a project folder, set an alias and choose diagnostics, build or test. The pencil edits an existing workspace. The trash icon revokes access and leaves the files on disk. When the server is running, saving these changes restarts it. Refresh rereads changes made outside the manager.
- **Settings** lets you edit the HTTPS host allowlist while the server runs, change the local port while stopped, open the separate demo manager or install and manage the optional Windows Service. Service management uses an administrator window. Each profile has its own credentials and workspace list. The demo uses port 19999 and the service uses port 9999.
- **Settings folder** opens the active profile’s data folder. The local port is saved in `port.txt`, with `--port` taking precedence for an explicit command-line launch. The sun or moon button changes the manager's appearance.

## Run locally

Use PowerShell 7.2 or newer and the .NET 10 SDK on Windows x64. The framework-dependent release needs the .NET 10 ASP.NET Core runtime, included with the SDK. Run these commands in the repository root.

```powershell
.\scripts\Build.ps1
.\scripts\Start-Local.ps1 -Background
.\scripts\Test-Local.ps1
```

For an interactive console use `.\scripts\Start-Local.ps1` and press Ctrl+C to stop it. The background console stays active in your Windows session until stopped or signed out. Start it only once. To stop either console mode locally, run the following command.

```powershell
.\artifacts\publish\DesktopCommanderLocal.exe stop
```

The stop command uses a same-user local named pipe. There is no remote shutdown tool. Stop the console and close the manager before rebuilding. The background startup logs are in `%LOCALAPPDATA%\DesktopCommanderLocal`.

## Connect a client

1. Run `.\scripts\Copy-Token.ps1` in a local PowerShell window. It copies the token without printing it. Clear your clipboard and any clipboard history after pasting it into a client secret store.
2. Use Streamable HTTP at `http://127.0.0.1:9999/mcp`. Use the endpoint displayed in the manager if you changed the port. Configure the client to send `Authorization: Bearer <token>` on every request, including discovery. URLs and tool arguments cannot supply credentials.
3. Call `list_workspaces`. The initial result is `{"workspaces":[]}`.

The client on another computer needs an encrypted tunnel or a trusted gateway that can reach this loopback address. By default only the local Host headers (`127.0.0.1:9999` or `localhost:9999` at the default port) are trusted. This project does not create a tunnel, open firewall ports, implement OAuth, or register a hosted connector.

### HTTPS reverse proxies

When a proxy preserves the remote Host header, open **Settings → Allowed HTTPS hosts**. Enter one exact DNS name per line and choose **Save settings**. Use **Clear list** and save to return to loopback only. Changes from either interface take effect on the next request without restarting the server or interrupting jobs.

The CLI and GUI share the same per-profile allowlist. Run these PowerShell commands from the repository root, substituting your own hostnames.

```powershell
$server = '.\artifacts\publish\DesktopCommanderLocal.exe'
& $server hosts list
& $server hosts add pc.example.ts.net mcp.example.com
& $server hosts remove mcp.example.com
```

Use `hosts set pc.example.ts.net mcp.example.com` to replace the entire list and `hosts clear` to remove all proxy hosts. `hosts list` prints one proxy hostname per line. An empty result means only the built-in loopback hosts are accepted. For service settings append `--service` in an elevated shell. For a different profile append `--data PATH`.

- The local list is stored in `%LOCALAPPDATA%\DesktopCommanderLocal\proxy-host.txt`. Existing single-host files work unchanged. The manager checks for edits made while Settings was open. If it warns about a conflict, cancel and reopen Settings to load the latest list.
- Enter hostnames without schemes, paths, ports, IP addresses or wildcards. Duplicates are ignored. Invalid entries reject the entire update. An unreadable or malformed list blocks proxy requests and leaves loopback available.
- The server accepts listed hosts with or without `:443`. A proxy request can omit Origin or send the HTTPS origin matching its own Host. A different host in the same list cannot supply that origin. Local requests can omit Origin or send a local HTTP origin. The server ignores forwarded headers for this decision. All requests still need a valid bearer token.
- HTTP 403 indicates a rejected Host or Origin. HTTP 401 indicates a missing or invalid bearer. Use a Streamable HTTP POST for initialization or tool discovery. A standalone GET can return 405 on this stateless server.
- [Tailscale Serve](https://tailscale.com/docs/features/tailscale-serve) keeps access within the tailnet. [Funnel](https://tailscale.com/docs/features/tailscale-funnel) exposes the endpoint to the internet. The hostname check does not establish who is calling. Keep the token private and enable project execution only for trusted operators.

For ChatGPT, consult [Secure MCP Tunnel](https://developers.openai.com/api/docs/guides/secure-mcp-tunnels) and the [tunnel client configuration](https://github.com/openai/tunnel-client/blob/master/docs/configuration.md). A trusted HTTP tunnel client can add the final-hop Authorization header from a local secret reference. Restrict tunnel access to yourself. Anyone able to use such a tunnel can exercise the token’s permissions. The tunnel runtime key and this service token are separate credentials.

## Approve a project

Edit `%LOCALAPPDATA%\DesktopCommanderLocal\workspaces.json` in a local editor. Use a real, dedicated project directory on a fixed drive. Keep credentials, service binaries, configuration, and unrelated repositories outside it.

```json
{
  "workspaces": [
    {
      "name": "sample",
      "path": "D:\\projects\\sample",
      "commands": ["diagnostics"]
    }
  ]
}
```

Save the file, stop the server, and start it again. Check the loaded workspaces with `.\scripts\Test-Local.ps1`. To withdraw all access, use `{"workspaces":[]}` and restart. Configuration changes require restart. Token rotation takes effect immediately.

- `name` is the alias visible to the client. Use 1–64 letters, digits, underscores or hyphens. Use relative paths such as `src/Program.cs` in tool calls.
- Omit `commands` for diagnostics only or specify `[]` for file tools only. Allowable names are `diagnostics`, `build` and `test`. An unknown name, missing folder, or overlapping root prevents startup.
- `diagnostics` runs a fixed PowerShell version and OS check. `build` and `test` run `dotnet build` or `dotnet test` in the workspace with `--no-restore --nologo --disable-build-servers`. Restore dependencies locally first under the appropriate Windows identity. The root should contain a single project or solution.
- **Only enable build or test for trusted projects and operators.** An operator can edit a build script or test and run code with the worker’s Windows permissions. This can reach other files and the network. The file tools' path rules cannot sandbox project code. See [Microsoft’s MSBuild security guidance](https://learn.microsoft.com/en-us/visualstudio/msbuild/msbuild-security-best-practices). Use a separate low-privilege account or an isolated machine when stronger boundaries are needed.

## Try a separate demo

```powershell
.\scripts\Start-Demo.ps1
```

The demo uses `http://127.0.0.1:19999/mcp`, its own token (`.\scripts\Copy-Token.ps1 -Demo` from a second terminal), and settings in `%LOCALAPPDATA%\DesktopCommanderLocalDemo`. Its single `demo` workspace is a disposable copy in `artifacts\demo-project` with diagnostics, build, and test enabled. It leaves the main configuration untouched. Edits to the copy persist across demo restarts. Press Ctrl+C to stop it.

Try asking your client to find `Calculator.Add`, read the source, run the tests, and report the output. Use `start_command` with `{"workspace":"demo","command":"test"}`, then `read_job` with the returned `jobId` until the status is terminal and `hasMore` is false.

## Tools and bounds

| Tools | Behavior |
| --- | --- |
| `list_workspaces` | Returns configured aliases and allowed commands. |
| `list_directory`, `search_files` | List 200 entries per page. Search names and lines by literal, case-insensitive text, capped at 100 matches, 3,000 entries or about 8 MiB. |
| `read_file`, `create_file`, `create_directory` | UTF-8 text up to 256 KiB. Create one directory level at a time. Existing files are never replaced by create. |
| `edit_file`, `move_file` | Supply `expectedVersion` from a fresh read. Edits replace the full text. Moves stay in one workspace and cannot overwrite a destination. There is no delete tool. |
| `start_command`, `list_jobs` | Fixed command names only. Two concurrent jobs, a ten-minute limit per job and 32 recent jobs in memory. |
| `read_job`, `cancel_job` | Poll combined output using `nextOffset` as the next `offset`. Up to 16,384 characters per call and 131,072 retained per job. Cancellation targets the job’s process tree. |

File tools reject absolute paths, traversal, NTFS streams, reserved device names, `.git`, short-name aliases, links and junctions. The server verifies opened file handles and rejects multiply linked files for reading or writing. Use trusted local workspaces. Filesystem checks are not a boundary against a hostile local process that can change the tree concurrently.

## Credentials

`init` creates a random 256-bit bearer token if absent and preserves existing settings. Console mode uses Windows DPAPI under the current user. Only use `token show` locally if you explicitly need the plaintext on stdout. Avoid secrets in command arguments, logs, chat, and project files.

```powershell
.\artifacts\publish\DesktopCommanderLocal.exe token rotate
.\scripts\Copy-Token.ps1
```

Update your client after rotation. Earlier tokens fail on the next request. Rotation does not terminate jobs that are already running. Missing or unreadable credentials prevent startup or reject requests. There is no default password.

## Optional Windows Service

Run `.\scripts\Build.ps1` as your usual user, stop the console server, and review the release before installation. From an elevated PowerShell 7 window run the following commands.

```powershell
.\scripts\Install-Service.ps1
.\scripts\Test-Local.ps1 -Service
.\scripts\Copy-Token.ps1 -Service
```

The installer uses the `NT SERVICE\DesktopCommanderLocal` virtual account and automatic startup. It copies the release into `%ProgramFiles%\DesktopCommanderLocal`. The service has its own empty `%ProgramData%\DesktopCommanderLocal\workspaces.json` and token. It uses machine-scope DPAPI with directory permissions limited to Administrators, SYSTEM and the service identity. Keep these permissions intact. See [Windows DPAPI scopes](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.dataprotectionscope).

Grant the service identity only the filesystem permissions needed for approved projects. Restart with `Restart-Service DesktopCommanderLocal` after changing settings. Rotate the service token in an elevated shell with `& "$env:ProgramFiles\DesktopCommanderLocal\DesktopCommanderLocal.exe" token rotate --service`. Run `.\scripts\Uninstall-Service.ps1` to stop and unregister the service. It preserves the files and settings for your review.

## Verify a release

```powershell
.\scripts\Build.ps1
.\tests\Integration.ps1
```

Run `dotnet run --project .\tests\ManagerChecks\ManagerChecks.csproj -c Release` for the WPF checks on an interactive Windows desktop. They exercise the real controls, use a separate temporary profile, and save masked layout snapshots to `artifacts`.

The integration script starts short-lived loopback servers on a free port and restores a fresh copy of the demo. It checks HTTP authentication, rotation, MCP initialization, tool discovery, denied access, paths and links, version checks, command restrictions, job cancellation, and a failing-to-passing test cycle. It cleans up its own temporary directory. `.\scripts\Test-Local.ps1` checks an already-running server without changing any workspace files.
