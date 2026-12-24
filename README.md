# Overseer

Avalonia desktop app for managing a LAN fleet of Windows (and SSH-capable) hosts from one place. Browse files over **SMB** or **SFTP**, open an **SSH** terminal, and view desktops over **VNC** (including UltraVNC multi-monitor stitching). Hosts, credentials, and per-machine paths live in a local SQLite database.

The product, solution, and projects are **Overseer**. Existing `%LOCALAPPDATA%\SmbFleetBrowser` databases are copied into `%LOCALAPPDATA%\Overseer` on first launch. The GitHub repository is still [stancheung/smb-fleet-browser](https://github.com/stancheung/smb-fleet-browser) until it is renamed in repository settings; GitHub keeps the old URL working after that rename.

## Requirements

- **OS:** Windows 10/11 or Windows Server for SMB + DPAPI. SSH/SFTP work on Windows and Linux.
- **Network:** TCP **445** (SMB), TCP **22** (or per-host SSH port), and TCP **5900** (or per-host VNC port) as needed.
- **.NET:** [.NET 10 SDK](https://dotnet.microsoft.com/download) on the build/run machine.

## Build & run (Windows Server / Win11)

```powershell
git clone https://github.com/stancheung/smb-fleet-browser.git
cd smb-fleet-browser
dotnet restore
dotnet build Overseer.sln -c Release
dotnet run --project src/Overseer/Overseer.csproj -c Release
```

The published binary is **`Overseer.exe`**. Solution, project, and namespace names match that.

**Native AOT publish (win-x64):**

```powershell
dotnet publish src/Overseer/Overseer.csproj -c Release -r win-x64 -p:PublishAot=true
# Output: src/Overseer/bin/Release/net10.0/win-x64/publish/Overseer.exe …
```

### Linux / CI note

The solution **builds on Linux** (including `-r win-x64`) for CI and cloud agents. **SMB connect and DPAPI encryption only work on Windows.** SSH/SFTP and the SSH terminal run on Linux as well.

## Usage

1. **Add host** — IP, SMB username/password, optional share path, optional display name and domain, plus VNC and SSH/SFTP fields.
2. **Import / Export CSV** — bulk add hosts from CSV; use the **Export** menu next to **Add host** to export the current fleet or a blank template (`samples/hosts.sample.csv`).
3. **Sidebar** — lists IP (and display name) with reachability (TCP 445 and/or SSH port probe / connected / auth error). Ctrl- or Shift-click to select multiple hosts; **Delete** removes every selected row after confirmation.
4. **Open VNC** — monitor button opens the built-in (or UltraVNC) viewer for the selected host.
5. **Open SSH** — console button opens a separate SSH terminal window for the selected host.
6. **SMB / SFTP toggle** — switch the file browser protocol. SMB uses UNC paths; SFTP uses POSIX paths and the host’s SSH credentials (falling back to the SMB username/password when SSH fields are empty).
7. **Browse** — click a host to connect and list files. Upload, download, delete, and in-app text edit work for both SMB and SFTP.
8. **Open in Explorer** — SMB only; opens the current UNC in `explorer.exe`.
9. **Monitor** — opens the fleet monitor. Polling never starts on its own: press **Start polling** after hosts have SSH passwords. Commit, RAM, CPU, disk, and NIC rates prefer Libre Hardware Monitor on port 8085 and fall back to CIM. Temperatures come only from LHM. History is stored in `%LOCALAPPDATA%\Overseer\monitor.db`.

### SSH / SFTP

Each host can carry an SSH port (default **22**), optional SSH username/password overrides, and an optional SFTP start path. Empty SSH credential fields reuse the SMB username and password.

- **Open SSH** opens a non-modal terminal window (SSH.NET shell stream plus an embedded VT emulator). Backspace, `clear` / `cls`, colors, and the alternate screen are interpreted locally; keystrokes are sent to the remote PTY.
- **SFTP** supports list, upload (files/folders), download, delete (recursive folders), and the same text editor used for SMB (encoding preserved, 2 MB limit).

### Remote desktop (VNC)

Unchanged from before: built-in RFB 3.8 client, UltraVNC monitor cycling / combined desktop stitching, optional UltraVNC external viewer, and Windows system-shortcut capture. See the VNC section in git history for the full behaviour notes if needed.

Share path format for SMB (optional):

- *(empty)* → list all disk shares at `\\{ip}`
- `Data` → `\\{ip}\Data`
- `Data\Reports` → starts in `\\{ip}\Data\Reports`

## CSV import / export format

Required columns: `ip`, `username`, `password`.

Optional: `share_path`, `display_name`, `domain`, `vnc_port`, `vnc_password`, `ssh_port`, `ssh_username`, `ssh_password`, `sftp_home_path`.

With a header row the columns are matched by name. Without a header the positional order above is used.

Example:

```text
ip,username,password,share_path,display_name,domain,vnc_port,vnc_password,ssh_port,ssh_username,ssh_password,sftp_home_path
192.168.10.11,fleet_user,secret,Data,WS-PC-011,CORP,5900,secretVnc,22,,,/home/fleet_user
```

Re-importing updates by IP; omitted columns keep stored values.

## Database location

```text
%LOCALAPPDATA%\Overseer\hosts.db
%LOCALAPPDATA%\Overseer\monitor.db
%LOCALAPPDATA%\Overseer\monitor-settings.json
%LOCALAPPDATA%\Overseer\monitor.log
```

Schema columns include the previous SMB/VNC fields plus `SshPort`, `SshUsername`, `SshPasswordBlob`, `SftpHomePath`. Older databases are migrated in place with `ALTER TABLE`.

## Security

- Passwords are encrypted at rest with **Windows DPAPI** (`CurrentUser` scope) via `System.Security.Cryptography.ProtectedData`. On non-Windows, a plaintext protector is used for local development only.
- SSH and VNC passwords use the same protection as the SMB password.
- Do not commit real credentials; use the sample CSV pattern for testing.

## Solution layout

```text
Overseer.sln
src/Overseer/
  Data/                       SQLite host repository
  Models/
  Services/                   DPAPI, CSV, SMB (Windows WNet), SFTP/SSH.NET, RFB/VNC
  Monitor/                    Fleet poll, LHM merge, SQLite history, alerts
  ViewModels/
  Views/                      Main, host editor, file editor, VNC, SSH terminal, fleet monitor
samples/
  hosts.sample.csv
```

## License

Private repository — use internally unless otherwise specified.
