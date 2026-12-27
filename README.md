# Crawl Online Multiplayer Mod

Cross-platform (**Windows x86 + Linux x64**) BepInEx 5 mod adding **online multiplayer with Steam Lobbies, Steam Friends List invites, and Steam P2P relay networking** to **Crawl** (Unity 5.4.2f2 Mono), plus a **Local / LAN UDP test mode** for testing multiple instances on one PC without needing multiple Steam accounts.

Windows and Linux players can host and join each other's Steam Lobbies directly — `CrawlOnline.dll` is a single `AnyCPU` managed assembly built against Crawl's exact Mono `2.0.5.0` runtime.

## Quick Install & Update (Auto-Updating from GitHub)

No GitHub Releases required — both installers download the latest `prebuilt/` files directly from `main` (resolving the latest commit SHA via the GitHub API to avoid CDN lag). Simply **re-run the installer** whenever new changes are pushed.

### Windows (`Crawl.exe` is 32-bit x86)
- **PowerShell one-liner** (recommended):
  ```powershell
  irm https://raw.githubusercontent.com/fubarberry/CrawlOnlineMod/main/install_crawl_online_windows.ps1 | iex
  ```
- **Or double-click installer**: download [`install_crawl_online_windows.bat`](install_crawl_online_windows.bat) and run it.
- Just click **Play** in Steam (**no launch options needed on Windows**).
- Press **F9** in-game to show/hide the Crawl Online window.

Optional flags (when running `install_crawl_online_windows.ps1` directly): `-GameDir "D:\Steam\steamapps\common\Crawl"`, `-Branch main`, `-ForceBepInEx`, `-Uninstall`.

### Linux / Proton / Steam Deck
Supports **both Native Linux (`x86_64`) and Windows / Proton (`Crawl.exe`)** Steam builds — the installer automatically detects which build is installed and installs the matching BepInEx loader.

- **One-liner**:
  ```bash
  curl -fsSL https://raw.githubusercontent.com/fubarberry/CrawlOnlineMod/main/install_crawl_online_linux.sh | bash
  ```
- **First-time Steam setup**: right-click **Crawl → Properties → Launch Options** and set:
  - **Native Linux (`Crawl.x86_64`)**:
    ```
    ./run_bepinex.sh %command%
    ```
  - **Proton / Steam Deck (`Crawl.exe`)**:
    ```
    WINEDLLOVERRIDES="winhttp=n,b" %command%
    ```
- Launch Crawl through Steam (required for Steam Lobbies & Friends List invites), then press **F9**.

Optional flags (pass via `bash -s -- ...` or `./install_crawl_online_linux.sh ...`): `--game-dir /path/to/Crawl`, `--platform auto|linux|proton` (or `--linux` / `--proton`), `--branch main`, `--force-bepinex`, `--uninstall`.

## Release Packages (`dist/`)

- **`CrawlOnline-Windows-v0.1.0.zip`** — Ready-to-share Windows package (includes **BepInEx 5.4.23.2 Windows x86** matching 32-bit `Crawl.exe` + `CrawlOnline.dll` + `INSTALL_WINDOWS.txt`).
- **`CrawlOnline-Linux-v0.1.0.zip`** — Ready-to-share Linux package (includes **BepInEx 5.4.23.2 Linux x64** + fixed Steam-compatible `run_bepinex.sh` + `CrawlOnline.dll` + `INSTALL_LINUX.txt`).
- **`CrawlOnline-PluginOnly-v0.1.0.zip`** — Just `BepInEx/plugins/CrawlOnline/CrawlOnline.dll` for players who already use BepInExPack Crawl / r2modman / Thunderstore.

## Installing & Playing

### Windows (`Crawl.exe` is 32-bit x86)
1. In Steam, right-click **Crawl → Manage → Browse local files**.
2. Extract **`CrawlOnline-Windows-v0.1.0.zip`** directly into the Crawl folder (so `winhttp.dll`, `doorstop_config.ini`, and `BepInEx\` sit next to `Crawl.exe`).
3. Click **Play** in Steam (**no launch options needed on Windows**).
4. Press **F9** to open/hide the Crawl Online window.

### Linux (Pre-installed in the linked `game/` directory)
The `game` symlink points to your Crawl Steam installation, where BepInEx 5.4.23.2 (Linux x64), the fixed `run_bepinex.sh`, and `CrawlOnline.dll` are already installed.

1. In Steam, right-click **Crawl → Properties → Launch Options** and set:
   ```
   ./run_bepinex.sh %command%
   ```
2. Launch Crawl through Steam (required for Steam Lobbies & Friends List invites).
3. Press **F9** to open/hide the Crawl Online window.

**What our fixed `run_bepinex.sh` solves on Steam Linux**:
- Inserts `run_bepinex.sh` **after the last `--`** of Steam's `reaper` / `steam-launch-wrapper` / `_v2-entry-point` chain (stock BepInEx 5.4.23.2 mis-rotates 4 args and breaks modern Steam Linux launches).
- Automatically promotes 32-bit `Crawl.x86` → 64-bit `Crawl.x86_64` on `x86_64` hosts so it matches 64-bit `libdoorstop.so`.
- Logs every launch attempt (including wrapper args and `LD_PRELOAD`) to `bepinex_launch.log`.

## Hosting & Inviting Friends via Steam

1. Open the Crawl Online window (**F9**).
2. Confirm the header reads **Steam Online: `<YourName>`**.
3. Click **Host Steam Lobby (Friends Only)** (or **Public**).
4. Invite friends using either:
   - **Invite Steam Friends (Overlay)** — opens the native Steam invite dialog.
   - **Friends List → Invite** — direct in-window Steam friends list (works even if the Steam Overlay is disabled on Linux).
5. Friends can also right-click you in their Steam Friends list and choose **Join Game** (supports both in-game joins and launching Crawl via `+connect_lobby <lobbyId>`).
6. Once players join (or you add `+Bot` slots), the Host clicks **Start Match**.

## Local / LAN Testing (No Second Steam Account Needed)

You can test 2–4 instances on one PC or across LAN using built-in UDP mode:

- **Via UI (`F9`)**: Expand **Local / LAN Test Mode (UDP)**, enter a display name, and click **Host Local** on instance 1 and **Join Local** (`127.0.0.1:27055`) on instance 2.
- **Via CLI (Linux)**:
  ```bash
  ./run_bepinex.sh ./Crawl.x86_64 --local-host --name HostP1
  ./run_bepinex.sh ./Crawl.x86_64 --local-join 127.0.0.1:27055 --name ClientP2
  ```

## Architecture

- **Hybrid Sync**:
  - Synchronized player inputs (redundant last-3-frame UDP/P2P packets with rising/falling button edge detection).
  - Shared RNG seed applied before scene loads and `MapGenerator.CoroutineBuildMap`.
  - Host-authoritative reconciliation for entity positions, health/kills, player economy/stats (Gold, Vitae, Favour, Ectoplasm, XP, Level, Boss Attempts, Hero Stats), hero swaps, and room state.
  - Automatic Bot takeover if a remote player disconnects mid-match.
- **Zero Impact on Offline Play**: All Harmony patches are no-ops unless an online lobby/match is active.

## Configuration

After first launch, BepInEx creates `BepInEx/config/com.crawl.online.cfg`:
- `ToggleUiKey` (default `F9`)
- `DefaultLocalPort` (default `27055`)
- `SnapshotRateHz` (default `20`)
- `ClientLocalPrediction` (default `true`) — predicts local player movement/actions immediately on non-host clients to hide high latency (toggleable in the F9 menu)
- `AutoOpenLobbyOnMainMenu` (default `true`)
- `EnableDebugOverlay` (default `false`)
- `BotDifficulty` (default `Easy`) — bot stat/AI difficulty preset (`VeryEasy`, `Easy`, `Medium`, `Normal`, `Hard`), selectable in the F9 multiplayer menu and applied to both lobby bots and disconnect-takeover bots

## Building, Testing & Pushing Updates

The `game` symlink points to the Crawl Steam installation directory used for assembly references, deployment, and packaging (override with `-p:CrawlGameDir=/path/to/Crawl` or `GAME_DIR=/path/to/Crawl`).

Building in **Release** mode automatically deploys to `game/BepInEx/plugins/CrawlOnline/CrawlOnline.dll` **and** updates `prebuilt/CrawlOnline.dll`:

```bash
DOTNET_ROOT="$HOME/.dotnet" "$HOME/.dotnet/dotnet" build CrawlOnline.csproj -c Release --no-restore
DOTNET_ROOT="$HOME/.dotnet" "$HOME/.dotnet/dotnet" test CrawlOnline.Tests/CrawlOnline.Tests.csproj --no-restore
```

To publish an update for everyone:
1. Build in `Release` mode (updates `prebuilt/CrawlOnline.dll`).
2. Run the unit tests.
3. Commit and push to `main`:
   ```bash
   git add -A
   git commit -m "Describe change"
   git push
   ```
4. Players re-run the Windows or Linux installer to pull the new build immediately.

Optional release zips:
```bash
./package_releases.sh
```
