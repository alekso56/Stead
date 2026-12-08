# Agentic Bridge

Let an AI app on one Windows PC use tools on another Windows PC, wherever it is, with the owner of that PC in control.

The person who owns the PC installs **RemoteHelp**, chooses what to share (folders, a terminal, MCP servers already on the PC) and approves what the AI asks to do. The person using the AI installs the **Bridge**, which shows every shared PC's tools to Claude Desktop, Claude Code or ChatGPT desktop as one MCP server. A small relay connects the two over the internet. Everything between the Bridge and RemoteHelp is end-to-end encrypted; the relay only forwards.

Version 0.3.5. Windows 10 22H2, Windows 10 Enterprise / IoT Enterprise LTSC 2021 and Windows 11, x64, English UI.

## Screens

| | |
| --- | --- |
| ![Bridge](screenshots/1-bridge-light.png) **Bridge:** paired PCs and AI apps | ![RemoteHelp Home](screenshots/2-remotehelp-home-light.png) **RemoteHelp Home:** what is shared, who is connected |
| ![Choose what to share](screenshots/3-remotehelp-choose-what-to-share-light.png) **Choose what to share:** folders, Terminal, servers | ![Approval](screenshots/4-remotehelp-approval-light.png) **Approval:** the owner allows or denies each request |
| ![Activity](screenshots/5-remotehelp-activity-light.png) **Activity:** everything the AI did, with the full command | ![Pairing code](screenshots/6-remotehelp-pairing-code-light.png) **Let someone connect:** a one-time pairing code |
| ![Chat](screenshots/7-remotehelp-chat-light.png) **Chat:** read what the AI says, answer its questions, write to it | ![Orb](screenshots/8-remotehelp-orb-light.png) **While an AI is connected:** an orb on the screen edge; point at it for Chat, Disconnect and Open |

Dark versions are in `screenshots/`. Names and paths in them are sample data.

## How it works

```
PC running the AI                                     PC being shared
Claude Desktop ┐                                      RemoteHelp (tray app)
Claude Code    ├─ rmb-mcp ─ named pipe ─ Bridge       ├─ Files (built in)
ChatGPT        ┘                           │          ├─ Terminal (built in)
                                           │          └─ MCP servers found on the PC or added by the owner
                                           └─ wss ─ Relay ─ wss ─┘
```

- **Relay** (`src/Rmb.Relay`): an ASP.NET Core service in Docker, published through a Cloudflare tunnel so no router port is opened. It matches pairing codes and forwards encrypted frames between paired devices. It stores device public keys and pairings, never content.
- **RemoteHelp** (`src/Rmb.Host.*`): the owner's tray app. Pairing and consent, what to share, approval windows, the Activity log (kept 90 days, with passwords and keys removed), the Chat page, Pause sharing. While an AI is connected, an orb on the screen edge shows it; it can be dragged to the left, right or top edge but not hidden. If RemoteHelp isn't running, nothing is shared.
- **Bridge** (`src/Rmb.Bridge.*`): the tray app on the AI side. It holds the relay connection, pairs with RemoteHelp PCs, prefixes each PC's tools with its name (for example `laptop_files_read_file`) and writes the AI apps' MCP configuration. It also gives the AI three chat tools for each PC (`tell_owner`, `ask_owner`, `read_messages`), unless **Chat with PC owners** is unticked under Advanced, and shows each PC's chat read-only. When an AI app needs it and it isn't running, the AI app starts it in the tray.
- **rmb-mcp** (`src/Rmb.Bridge.Shim`): the small stdio MCP server each AI app starts. It passes MCP messages to the Bridge over a named pipe that only the current user can open.

### Safety model

- Pairing needs a one-time code read out by the owner, a matching number on both screens, and the owner's **Accept**.
- Nothing is shared by default. Files can be read-only; changing files is a separate tick box.
- By default every Terminal command and every file change opens an approval window, which denies by itself after two minutes. The owner can allow a command until the AI disconnects, always allow it, or (opt-in, never saved) run every command without asking until the AI disconnects.
- The AI can add MCP servers only if the owner ticks a box, and the owner approves every add, change and removal.
- Chat works only with paired PCs while they're connected, and only between one Bridge and one PC. The chat tools change nothing on the PC and can't approve anything; owner messages reach the AI labelled as coming from the PC's owner, not the AI's user. Chat is plain text, at most 2,000 characters a message and 10 AI messages a minute, and is kept in Activity for 90 days.
- Updates are signed with an ECDSA P-256 release key and checked before they're applied.

## Quick start (build it yourself)

There are no prebuilt installers: the apps have the relay address and the update signing key built in, so you build them for your own relay.

You need Windows, the .NET SDK 10.0.404 or later, Docker on a server you own (for the relay) and a domain on Cloudflare (for access from outside your home).

1. **Run the relay.** Follow [`deploy/relay/README.md`](deploy/relay/README.md): first a test on your home network, then the Cloudflare tunnel.
2. **Make a release key** (keep the key file and its password private):

   ```powershell
   dotnet run --project src/Rmb.ReleaseTool -- keygen --out D:\keys\release-key.pem
   ```

   It prints `PUBLIC KEY …`; you need that value in the next step.
3. **Set the build settings:**

   ```powershell
   Copy-Item build/client.env.example build/client.env
   notepad build/client.env
   ```

   Set `RELAY_PUBLIC_HOST` to your relay (for example `relay.example.com`) and `UPDATE_PUBLIC_KEY` to the public key. Never commit `build/client.env`.
4. **Build the installers:**

   ```powershell
   dotnet tool restore
   pwsh build/package.ps1 -Version 0.3.5 -Output D:\rmb-package
   ```

   This publishes both apps self-contained for win-x64 and packs them with Velopack. The installers are `D:\rmb-package\host\RemoteHelp-win-Setup.exe` and `D:\rmb-package\bridge\RemoteMcpBridge-win-Setup.exe`.
5. **Install and pair.** Install RemoteHelp on the PC to share and the Bridge on the AI PC. In RemoteHelp, click **Let someone connect**; in the Bridge, click **Add a PC** and type the code; check the matching number and click **Accept**. Then click **Connect** next to each AI app in the Bridge and restart that app.

Both apps install per user and need no administrator rights. They aren't code-signed, so Windows SmartScreen will warn when you run the installers.

### Publishing updates

Sign each product's release folder, then copy the folders to the relay's update volume (see section 5 of the relay guide):

```powershell
dotnet run --project src/Rmb.ReleaseTool -- sign --key D:\keys\release-key.pem --product host --releases D:\rmb-package\host --notes notes.txt
dotnet run --project src/Rmb.ReleaseTool -- sign --key D:\keys\release-key.pem --product bridge --releases D:\rmb-package\bridge --notes notes.txt
```

Installed apps check for updates two minutes after they start and every six hours, and apply only releases signed with your key.

## Development

```powershell
dotnet build RemoteMcpBridge.slnx -nodeReuse:false
```

- Bridge: `src/Rmb.Bridge.Tray/bin/Debug/net10.0-windows/Rmb.Bridge.Tray.exe`
- RemoteHelp: `src/Rmb.Host.App/bin/Debug/net10.0-windows/RemoteHelp.exe`

To run a development build next to an installed one, give it its own data folder, for example `Rmb.Bridge.Tray.exe --data-dir D:\Temp\rmb-dev-bridge`.

Tests use xUnit v3 on Microsoft Testing Platform. Each test project builds to an executable, for example:

```powershell
.\tests\Rmb.Host.Tests\bin\Debug\net10.0\Rmb.Host.Tests.exe
```

`Rmb.Ui.Tests` targets `net10.0-windows`. `Rmb.Integration.Tests` starts the relay with Testcontainers, so it needs Docker. `tests/deploy` holds PowerShell checks for the relay's Compose files.

| Folder | What it is |
| --- | --- |
| `src/Rmb.Relay`, `src/Rmb.Tunnel`, `src/Rmb.RelayClient` | Relay server, end-to-end encrypted tunnel, relay client |
| `src/Rmb.Host*` | RemoteHelp: app, window logic, policy and approvals, Files, Terminal, server discovery and supervision |
| `src/Rmb.Bridge*` | Bridge: app, window logic, service and command line, `rmb-mcp` |
| `src/Rmb.Install`, `src/Rmb.ReleaseTool` | Signed updates (Velopack) and the release signing tool |
| `src/Rmb.Ui.Theme` | Shared WPF theme (Material 3 look, light and dark) |
| `deploy/relay` | Docker Compose files and the relay guide |
| `build` | Installer packaging |
| `tests` | Unit, UI, integration and deployment tests |

## Licence

Apache License 2.0; see [`LICENSE`](../LICENSE) at the root of this repository.
