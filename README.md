# SMB Fleet Browser

Avalonia desktop app for browsing the same SMB share layout across many Windows hosts on a LAN (for example ~34 Windows 11 PCs plus one file server). Hosts, credentials, and per-machine share paths live in a local SQLite database.

## Requirements

- **OS:** Windows 10/11 or Windows Server (SMB + DPAPI). The app is intended to run on your admin/jump machine on the LAN.
- **Network:** TCP **445** open to each target host (SMB). Sidebar status uses a quick port-445 probe; browsing uses authenticated SMB.
- **Remote desktop (optional):** TCP **5900** (or the per-host VNC port) open to hosts you want to view over VNC.
- **.NET:** [.NET 10 SDK](https://dotnet.microsoft.com/download) on the build/run machine.

## Build & run (Windows Server / Win11)

```powershell
git clone https://github.com/stancheung/smb-fleet-browser.git
cd smb-fleet-browser
dotnet restore
dotnet build SmbFleetBrowser.sln -c Release
dotnet run --project src/SmbFleetBrowser/SmbFleetBrowser.csproj -c Release
```

**Native AOT publish (win-x64):**

```powershell
dotnet publish src/SmbFleetBrowser/SmbFleetBrowser.csproj -c Release -r win-x64 -p:PublishAot=true
# Output: src/SmbFleetBrowser/bin/Release/net10.0/win-x64/publish/
#   SmbFleetBrowser.exe plus av_libglesv2.dll, e_sqlite3.dll,
#   libHarfBuzzSharp.dll, libSkiaSharp.dll
```

The project sets `PublishAot=true`, so every publish is ready-to-run and needs the
MSVC linker and C++ build tools from Visual Studio Build Tools. Without them the
publish stops at `MSB3073 ... link.exe`. A framework-dependent build only works
when AOT is explicitly turned off:

```powershell
dotnet publish src/SmbFleetBrowser/SmbFleetBrowser.csproj -c Release -r win-x64 -p:PublishAot=false --self-contained false
```

AOT and trimming disable reflection-based JSON serialization; new persisted types need
`[JsonSerializable]` metadata (see `Data/ViewerSettings.cs` and
[docs/native-aot-report.html](docs/native-aot-report.html)).

### Linux / CI note

The solution **builds on Linux** (including `-r win-x64`) for CI and cloud agents. **SMB connect and DPAPI encryption only work on Windows.** On non-Windows runtimes the app starts, but connecting shows a platform error.

## Usage

1. **Add host** — IP, username, password, optional share path (see below), optional display name and domain.
2. **Import CSV** — bulk add hosts (`samples/hosts.sample.csv` uses fake passwords only).
3. **Sidebar** — lists IP (and display name) with reachability (445 probe / connected / auth error). Ctrl- or Shift-click to select multiple hosts; **Delete** removes every selected row after confirmation.
4. **Click a host** — connects with that row’s credentials and lists files in the main panel.
5. **Navigate** — double-click folders (or disk shares when browsing at `\\server`); **Up** moves to the parent directory. The **address bar** shows the current UNC path, can be edited, and **Go** (or Enter) navigates. Paths on the connected host work immediately; if the server IP matches another fleet host, the app switches hosts and uses that host's stored credentials. Unknown servers are rejected (credentials are never invented).
6. **Upload** — pick one or more local files and they are copied into the open folder; existing files prompt before being replaced. The folder button copies a whole local folder under its own name, including subfolders, and asks before merging into a folder that already exists. **Drag and drop** files or folders from Explorer onto the file list (when connected inside a share folder); a confirmation lists the items and destination UNC first, then existing overwrite/merge prompts apply. Upload is disabled on the share list view (`\\ip` only).
7. **Download** — select one or more files or folders (Ctrl- or Shift-click) and press the download button; pick a local destination folder. Existing local files/folders prompt before replace/merge (same style as upload). Declining a prompt skips that item when several are selected. Disabled when disconnected, nothing is selected, or on the share list view.
8. **Open in Explorer** — opens the current UNC in `explorer.exe` (including `\\ip` on the share list). Credentials are not written to Windows Credential Manager. If Explorer cannot reuse the app's temporary WNet session, the status bar explains that; an Explorer credential prompt is acceptable.
9. **Delete** — select one or more files or folders and press the trash button; a confirmation dialog appears first. A single non-empty folder spells out how many items it contains. Several selected items are listed together, and folders are deleted with their contents.
10. **Edit** — select a single text file and press the pencil (or double-click it) to open it in the built-in editor; **Save** (Ctrl+S) writes it back to the share. The pencil asks you to pick one file when several rows are selected. See [Editing files](#editing-files-on-the-share).
11. **Remote desktop** — select a host and press the monitor button to open that machine's desktop over VNC. See [Remote desktop (VNC)](#remote-desktop-vnc).
12. **Refresh** — re-probes all hosts and reloads the current folder when connected.
13. **Disconnect** — closes the SMB session.

### Editing files on the share

The pencil button (or a double-click on a file) opens the file in an in-app editor, so a config file can be changed
without leaving the app or mapping a drive.

- **Text only, up to 2 MB.** Binary files and larger files are refused with a message instead of being loaded.
- **Format is preserved.** The editor detects the file's encoding (UTF-8 with or without BOM, UTF-16 LE/BE, or
  ISO-8859-1 for ANSI files) and its line endings (CRLF, LF or CR). Saving writes the text back with the same
  encoding, BOM and line endings — a Unix-style `.conf` keeps LF on a Windows share.
- **Nothing is written until you press Save.** Closing the window with unsaved edits asks first.
- **Reload** re-reads the file from the share (also asks before discarding edits).
- The editor writes with the credentials of the current SMB session, so the share ACL applies as usual. It replaces
  the whole file, so read-only files fail with the server's access error.

### Remote desktop (VNC)

Each host can carry a VNC port (default **5900**) and an optional VNC password, both set in the host editor.
Selecting a host and pressing the monitor button opens its desktop in a separate window; the file browser stays
usable while it is open.

- **Built-in RFB 3.8 client** — no external VNC viewer required. Security types: *None* and *VNC authentication*
  (DES challenge). Encoding: **raw** (plus copy-rect), which every mainstream server supports.
- **Input works both ways** — keyboard and mouse (including the wheel) are forwarded; the viewer window must have
  focus for keyboard input.
- **Fit-to-window** scaling; the window shows the server's desktop name and resolution.
- **Switch monitor** (UltraVNC servers) — cycles one monitor → next → … → full combined desktop, matching UltraVNC's SetSW toolbar action; the viewer accepts mid-session resizes without reconnecting.
- **Send system shortcuts** (Windows, built-in viewer) — optional toolbar toggle (off by default) installs a low-level
  keyboard hook while the viewer is connected and foreground. It swallows **Windows / Win+combos**, **Alt+Tab**,
  **Alt+Esc**, **Alt+Space**, **Alt+F4**, **Ctrl+Esc**, and **F10**, forwarding them to the remote as RFB key events.
  Ordinary typing still uses the normal Avalonia key path. While armed, a **Captured** badge is shown; press
  **Ctrl+Alt+Shift+Esc** to release capture (that chord is never forwarded). The last toggle state is saved in
  `settings.json`. **Send Ctrl+Alt+Del** sends a synthetic RFB combo (the real chord cannot be hooked). **Win+L** and
  **Ctrl+Shift+Esc** likewise cannot be captured and stay local.
- **Not supported:** Tight/ZRLE/JPEG-only servers, VNC over TLS/VeNCrypt, clipboard sync. If a server only offers
  those, use its own viewer.

> VNC authentication is DES-based and weak. Only use it on a trusted LAN, or tunnel it. The stored VNC password is
> encrypted with DPAPI on disk, but it is sent to the server with the RFB challenge — exactly like any other viewer.

Share path format (optional):

- *(empty)* → authenticate to the server and list all disk shares at `\\{ip}` (admin shares such as `C$` are included). Double-click a share to connect and browse it. **Up** from a share root returns to the share list unless the host was saved with a fixed share path (see below).
- `Data` → `\\{ip}\Data`
- `Data\Reports` → starts in `\\{ip}\Data\Reports`

When a host has a saved share path, **Up** still stops at that share's root (current behaviour). You can still type `\\{ip}` in the address bar to see all shares on that machine.

## CSV import format

Required columns: `ip`, `username`, `password`.

Optional column: `share_path` (may be empty to browse all shares).

Optional columns: `display_name`, `domain`, `vnc_port`, `vnc_password`.

With a header row the columns are matched by name, so they can appear in any order and common
spellings are accepted (`host`, `user`, `share`, `IP Address`, `VNC Port`, `VNC Password`, …). Without
a header the columns must follow the positional order above, with the optional ones starting at
position 5. `vnc_password` sets the remote-desktop password per host; `vnc_port` defaults to 5900 when
empty. Both are stored with the same DPAPI protection as the SMB password.

Example:

```text
ip,username,password,share_path,display_name,domain,vnc_port,vnc_password
192.168.10.11,fleet_user,secret,Data,WS-PC-011,CORP,5900,secretVnc
```

Re-importing is safe: a row whose IP already exists updates that host instead of adding a duplicate,
and columns the CSV omits keep their stored values — so you can import a plain four-column file to
refresh credentials without losing hand-edited display names, domains or VNC settings.

See `samples/hosts.sample.csv` for a safe template (no real secrets).

## Database location

SQLite file:

```text
%LOCALAPPDATA%\SmbFleetBrowser\hosts.db
```

Schema columns: `IpAddress`, `Username`, `PasswordBlob` (encrypted), `SharePath`, optional `DisplayName`, `Domain`,
`VncPort`, `VncPasswordBlob` (encrypted), `CreatedAt`.

Databases created by older versions are migrated in place on startup: the two VNC columns are added with
`ALTER TABLE` when they are missing, and existing rows keep working with the default VNC port 5900.

## Security

- Passwords are encrypted at rest with **Windows DPAPI** (`CurrentUser` scope) via `System.Security.Cryptography.ProtectedData`.
- Only the same Windows user profile that saved the database can decrypt passwords.
- The optional VNC password is protected the same way (`VncPasswordBlob`).
- Do not commit real credentials; use the sample CSV pattern for testing.

## SMB library choice

This app uses **`WNetAddConnection2` (Windows MPR)** plus standard **UNC paths** (`\\server\share\...`) and `Directory`/`FileInfo` for listing.

| Approach | Why we chose / didn’t |
|----------|------------------------|
| **WNet + UNC (selected)** | Native Windows SMB stack, NTLM with per-host domain/user/password, works with existing shares and ACLs, no extra native deps, simple folder listing. |
| **SMBLibrary (not used in v1)** | Pure managed and cross-platform, but heavier integration for v1, another dependency surface, and you still need solid Windows testing for a Win11 fleet tool. |

Alternative considered: map a drive letter — rejected to avoid letter exhaustion across ~35 hosts; temporary UNC connections are enough for v1.

## Solution layout

```text
SmbFleetBrowser.sln
src/SmbFleetBrowser/
  Data/           SQLite host repository
  Models/
  Services/       DPAPI, CSV import, SMB (Windows WNet), text-file codec, RFB/VNC client
  ViewModels/     CommunityToolkit.Mvvm
  Views/          Main window, host editor, remote file editor, VNC viewer
samples/
  hosts.sample.csv
```

## v1 scope

Included: host CRUD, CSV import, sidebar status, connect/browse/disconnect, optional share-less server browsing
(`NetShareEnum` disk/admin shares), upload (picker and drag-and-drop) and download with overwrite prompts, delete file
or folder with contents (confirmation spells out the item count), editable UNC address bar with fleet-aware navigation,
open current path in Windows Explorer, in-place text-file editing with encoding preserved, and remote desktop viewing over VNC.

Not included: copy/move between hosts, cross-host search, Windows service, bulk edit across hosts, Tight/ZRLE
encodings or VNC clipboard sync.

### Manual checks (Windows)

1. Host with empty share path: connect, verify share list at `\\ip`, open `C$` or a data share, upload/download disabled on the list, enabled inside a share.
2. Download file and folder to a local path; confirm replace/merge prompts match upload behaviour.
3. Drag files and folders from Explorer onto the file list; confirm the batch confirm dialog and per-item overwrite prompts.
4. Address bar: edit UNC, Go/Enter on same host and on another fleet host; verify unknown IP is rejected.
5. **Open in Explorer** on a folder and on `\\ip`; confirm no Credential Manager entries are added by the app.

## License

Private repository — use internally unless otherwise specified.
