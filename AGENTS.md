# AGENTS.md — Cloudie

Notes for anyone (human or agent) continuing this code base.

## Layout and build

- `src/Cloudie.Core` targets plain `net10.0`; build and test it anywhere with `dotnet test tests/Cloudie.Core.Tests`.
  On macOS the SDK lives in `~/.dotnet` (installed with Microsoft's `dotnet-install.sh`), so prefix commands with
  `export PATH="$HOME/.dotnet:$PATH"`.
- `src/Cloudie.App` is WinUI 3 (`net10.0-windows10.0.26100.0`, Windows App SDK 2.x, MSIX). The XAML compiler
  and the packaging targets only run on Windows; `dotnet build` on macOS stops at restore / XAML, so UI changes are
  compiled by the person on the Windows machine. Keep UI code thin and push logic into Core, where it is testable.
- From WSL on a Windows machine, `scripts/wsl-dev.sh` does the whole loop without Visual Studio: `build` rsyncs the
  tree to `%USERPROFILE%\work\cloudie` and compiles it with a user-local Windows .NET 10 SDK
  (`%USERPROFILE%\.dotnet`, installed with `dotnet-install.ps1`; a UNC `\\wsl.localhost` path would not build),
  `run` starts the Debug exe on the desktop, `shot <name> [delayMs]` captures the window to
  `/tmp/cloudie-shots/<name>.png`, `ui invoke|click|keys|type|tree` drives it through UI Automation (icon buttons
  carry `AutomationProperties.Name`, so `ui invoke "下一首"` works), `log` tails the app log, `test` runs the Core
  tests with the Linux SDK in `~/.dotnet`. `run` kills a running Cloudie first, so the developer's own instance
  goes down with it. Environment variables only reach the Windows process through `WSLENV`; to make every
  NetEase call fail (error bars, retry buttons): `WSLENV=HTTPS_PROXY:HTTP_PROXY HTTPS_PROXY=http://127.0.0.1:9
  HTTP_PROXY=http://127.0.0.1:9 scripts/wsl-dev.sh run`.
- Design reference: Kumone (https://github.com/missuo/kumone, LGPL-3.0). Feature scope and visual style follow it, but
  no code is copied from it: Cloudie is MIT, so keep it that way — reimplement from the NetEase API behaviour, never port.

## Facts worth knowing

- Encryption: `NeteaseCrypto` is verified against UnblockNeteaseMusic's `crypto.js` (eapi hex vector, weapi params
  with a fixed key, `encSecKey` against a BigInt computation in node). The weapi secret key is fixed on purpose.
- eapi requests go to `interface.music.163.com` with the desktop header dict (`os=pc`, `appver=3.1.17`); weapi to
  `music.163.com`. `X-Real-IP: 118.88.88.88` is added when `AppSettings.SpoofDomesticIp` is on (default).
- Gray tracks: `PlayerService.ResolveAsync` asks NetEase first; a missing URL or a trial falls through to
  `UnblockService` (pyncmd → Navidrome). The Navidrome matcher requires an exact normalized title plus artist or
  duration confirmation; never "first result". There can be several Navidrome servers: `AppSettings.SubsonicServers`
  is one JSON list (`SubsonicServer`, key `unblock.navidrome.servers`; the three single-server keys of earlier
  versions read as one entry until the list is first saved), `UnblockService` takes a source *provider*, and
  `AppServices` rebuilds one `SubsonicAudioSource` per enabled server on every lookup, in list order after pyncmd,
  all sharing one `HttpClient`. Every server shares the source id `navidrome` (the one switch in `unblock.sources`)
  and is told apart by `DisplayName` ("Navidrome · 家里"), which is what the player bar shows, the cache stores and
  the log prints. Settings adds / edits servers through `SubsonicServerDialog`; `SubsonicAudioSource.ProbeAsync` is 测试连接, a one-song
  `search3` rather than `ping.view`, because one reverse proxy seen in the wild answers 403 to ping (and getLicense)
  while the search and stream calls work.
- Some Subsonic-compatible proxies hang on suffix Range requests (`bytes=-N`); Windows Media Foundation uses
  explicit ranges, but keep this in mind if playback from a Navidrome source stalls.
- WinUI compile gotchas met so far: `x:DataType` cannot name a nested type; a `Window` cannot use a converter inside
  `x:Bind` (microsoft-ui-xaml #4966), so expose a `Visibility` property instead; a lambda whose single parameter is
  named `_` turns `_ = SomeAsync()` into an assignment to that parameter (name it `sender`). Compile errors from CI
  are listed in the job summary and in the check-run annotations (packed, since GitHub shows ten per step).
- 歌曲缓存 (`AudioCache`, Core) stores whole files as `cache\{trackId}-{quality}.cache` plus `index.json`, keyed by the
  quality the user asked for. The folder defaults to `%LOCALAPPDATA%\Cloudie\cache` and can be moved
  (`AudioCache.Relocate`; `cache.audio.directory` in settings); `AppServices` falls back to the default when the
  configured folder fails `AudioCache.IsUsableDirectory` at start-up. Playback opens them with `MediaSource.CreateFromStream` and a MIME type from
  `AudioFormat` (magic bytes first: CDNs answer `application/octet-stream`); the file is opened with
  `FileShare.Delete` so eviction can remove a song while it plays. Fill happens from `PlayerService.Tick` after
  `AudioCache.ShouldStartCaching`, one download at a time, never on a metered connection or for a trial. Each entry
  records the VIP tier at hand when it was fetched: a copy that fell short of the requested level (a non-VIP
  account gets a downgrade, not a refusal) or came from a gray-track source is looked up again once a higher tier
  is available (`AudioCache.IsUpgradable`, a 5 s lookup, the cached file plays if nothing better comes) and
  replaced when NetEase now answers better (`AudioCache.IsBetter`, `DownloadAsync(replace: true)`); a lookup that
  finds nothing better is remembered with `Confirm` so it is not repeated.
- 音源账号 (`SourceAccount` + `SongUrlResolver`, Core): a second NetEase session in `cookies-source.json` that
  only answers `song/enhance/player/url/v1`; playlists, recommendations, likes and scrobbles stay with the main
  account. The resolver asks it *first* (a non-VIP account answers a lossless request with a quietly downgraded
  file, not an error, so the VIP account cannot be a fallback), asks the main account first for 云盘 songs, and
  retires it on 301 until the user scans again. `AccountService.PlaybackVipType` is the higher tier of the two,
  so VIP-only songs are not marked unplayable in lists.
- List pages (playlist, album, artist, 每日推荐) are cached as shown (`TrackListCache`, Core; one JSON file per list under
  `%LOCALAPPDATA%\Cloudie\lists`, the last few in memory). `TrackListViewModel` draws the cached copy at once and fetches
  behind it: one of the account's own or subscribed playlists is first checked against the small `/user/playlist` reply
  (`trackUpdateTime` + `trackCount`) and the heavy detail is skipped when they match; rows are rebuilt only when the song
  sequence differs. `AccountService` mirrors likes, adds, removals and renames into the cached playlists, so 我喜欢的音乐
  is right before its refresh. With a cached copy on screen a failed refresh is only logged. The home page keeps one
  snapshot (`HomeSnapshotStore`, `home.json`) keyed by account and *recommendation day*: NetEase renews 每日推荐 and
  推荐歌单 at 06:00 Beijing time (`HomeSnapshot.RecommendationDay`), so the same account on the same day paints the
  snapshot and fetches nothing; the 每日推荐 list page is keyed by that day too. Unlike a playlist, which the listener
  changes at any moment, these need no freshness check within the day.
- One Cloudie per data directory (`SingleInstance`, Core; `Program.cs`, App). A WinUI app starts as often as it is
  launched unless it refuses, and two processes over `%LOCALAPPDATA%\Cloudie` undo each other: each keeps its own
  copy of the settings, the cookies and the cache index and writes whole files back. `Program.Main` replaces the
  XAML-generated entry point (`DISABLE_XAML_GENERATED_MAIN`) and settles this before any XAML is loaded or any file
  read: a named mutex says who has the directory, a named pipe carries `?` from a later launch and `+` / `-` back.
  `-` means there is no window to show (still starting, or already closed); the launch then tries again, mutex
  first, for ten seconds, so a relaunch right after closing takes over once the old process is gone, and a hung
  instance costs the launch those ten seconds and a log line. Both names hash the data directory; Windows App
  SDK's `AppInstance` was not used because it keeps separate lists per app version, and an old and a new build
  would both run over the same files. Windows lets only the process the user has just started bring a window to
  the front: the newcomer calls `AllowSetForegroundWindow(ASFW_ANY)` before it asks, and the running app does the
  `SetForegroundWindow` (`MainWindow.BringToFront`, `SW_RESTORE` first when minimized). To check from WSL, start
  the exe a second time directly (`run` would stop the first): it exits with 0 at once and the first logs
  `launched again`. That alone does not prove the foreground part: on the dev machine a freshly started process is
  let through whoever started it, while a background process that has been running for a while is refused. It was
  verified with a small topmost window that clicked its own button (so it was the foreground process with the last
  input, as Explorer is on a double-click) and started the exe from that click.
- Settings, cookies and the log live in `%LOCALAPPDATA%\Cloudie` (`AppPaths`), not in ApplicationData, so the app
  runs unpackaged; `.github/workflows/build.yml` publishes unpackaged self-contained zips for x64 and ARM64 on every
  push and is the quickest way to compile the WinUI project without a Windows machine.

## Conventions

- Conventional commits (`feat(player): …`, `fix(lyrics): …`), one topic per commit.
- Chinese UI strings inline for now; localization is a later task.
- The icon (gold cloud with a cut-out eighth note on a dark tile) is generated, not hand-edited: change
  `scripts/make-icons.cs` and run `dotnet run scripts/make-icons.cs` (add `--preview` for a small-size contact
  sheet) to refresh every PNG, `Cloudie.ico` and `Logo.svg` under `src/Cloudie.App/Assets`.
- Add a test in `tests/` for anything in Core; UI-only changes are verified by running the app.
