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
  carry `AutomationProperties.Name`, so `ui invoke "下一首"` works; where a name occurs twice the element that can
  be invoked or selected is taken, pointer actions refuse a point outside the window, `ui hover x y` walks the
  pointer in to exactly that point, `ui value "音量" 0` sets a slider, `ui toggle "同步听歌记录" off` a switch,
  `ui focus "音量" "^{RIGHT}"` puts the keyboard focus on a control and sends keys to it, and `ui rawkeys` sends
  them to whatever has the focus, e.g. inside an open flyout), `log` tails the app
  log, `test` runs the Core tests with the Linux SDK in `~/.dotnet`. `run` kills a running Cloudie first, so the
  developer's own instance goes down with it. Environment variables only reach the Windows process through
  `WSLENV`; to make every NetEase call fail (error bars, retry buttons): `WSLENV=HTTPS_PROXY:HTTP_PROXY
  HTTPS_PROXY=http://127.0.0.1:9 HTTP_PROXY=http://127.0.0.1:9 scripts/wsl-dev.sh run`.
- Design reference: Kumone (https://github.com/missuo/kumone, LGPL-3.0) for the feature scope, but no code is copied
  from it: Cloudie is MIT, so keep it that way — reimplement from the NetEase API behaviour, never port. The visual
  language is Apple's Liquid Glass guidance (https://developer.apple.com/documentation/technologyoverviews/liquid-glass
  and "Adopting Liquid Glass" beside it), done with WinUI means; "Interface" below says how.

## Interface

- Two layers. The page in `ContentFrame` fills the whole window; the sidebar, the toolbar items, the player and the
  notices float over it as glass (`MainWindow.xaml`). Content has to be able to scroll *under* them, so a page never
  pads or insets its scroller: the room is `PagePadding` (Theme.xaml) on the content inside the scroller (a
  `ListView`'s own `Padding` already is). `ScrollViewer.Padding` would clip at the padding instead. Where content
  passes under the toolbar and the player it fades into the window colour (the scroll edge effect: `TopEdge`, which
  follows the page's scroll offset through `MainWindow.WatchScroller`, and a fixed one at the bottom).
- Glass is in-app acrylic with a low tint plus a rim and a shadow: `GlassPanelStyle` (a `Border`) and
  `GlassButtonStyle` in `Styles/Theme.xaml`, `Styles/GlassField.xaml` for the search field. It is for the floating
  layer only and never sits on glass (what is inside the player or the sidebar is plain icons and text; the queue
  flyout is lifted clear of the player). Windows' "transparency effects" switch and battery saver turn each brush
  into its `FallbackColor`; keep those opaque enough to read on. `AmbientBackdrop` paints two faint glows in the
  colour of the playing cover (or of the list on screen) at the bottom of the content layer, so the glass has
  something to pick up; `Services/Motion` is the "animation effects" switch for the app's own animations.
- `Styles/Overrides.xaml` (the tint, the corner radii, text fields, sliders) holds new values for keys WinUI's own
  styles read, and is merged *into* `XamlControlsResources` in App.xaml. Merged beside it, as `Theme.xaml` is, such
  an override only reaches elements under an explicit `RequestedTheme`: it looked right with 深色 / 浅色 and fell
  back to stock corners with 跟随系统 and in every dialog. Keys Cloudie invents go in `Theme.xaml`; an override for
  one control goes in that control's `Resources` (`PlayButton.xaml`, `GlassField.xaml`, the sliders in `PlayerBar`).
- The sidebar is a `ListView` over `MainViewModel.MenuItems`, not a NavigationView. Its selection follows the page
  (`MainWindow.Select`); headers are rows the window disables. A selection made in code is reported by
  `SelectionChanged` only after the list has loaded, long after `_suppressNavigation` is over, so the handler also
  ignores the row of the page already showing (without that the home page opened twice at start-up). A playlist
  row leads with its cover instead of a glyph (`NavigationEntry.CoverUrl`, a template of its own in the selector);
  我喜欢的音乐 keeps its heart.
- A list with no flat colour behind it (the sidebar and the queue flyout, which scroll *inside* glass, and the
  lyrics over the cover) has nothing to dissolve into, and WinUI has no opacity mask: `ScrollEdgeFade` thins out
  the rows themselves, each by how much of it lies beyond the top or bottom edge of its list. The queue's rows
  are `QueueItemStyle` (Theme.xaml): a rounded highlight like the sidebar's, and the tint on the name of the song
  that is playing. A cover anywhere carries a 1 px `CloudieCoverRimBrush` hairline over its edge, or a white
  cover has no outline on a light surface.
- An artist's or an album's name is a way to its page wherever it stands: in a song row, under a card, in the
  player, on the now-playing and FM pages, in an album's header. `LinkText` draws such a line from `TextLink`s
  (`TextLink.ForArtists`, `ForAlbum`, `ForCredits`): TextBlocks rather than buttons, since a list row carries two
  of them, underlined and with a hand under the pointer. A name takes the press itself, so the row, the card or
  the button around it does not answer the click as well. `MainWindow.Open` is the one way in for all of them
  (and for 查看歌手 / 查看专辑 in the row menu): it closes the now-playing page and ignores a request for the page
  already showing, which is also why such a name stays plain text there. The queue's rows are not linked (a click
  plays the row). `LinkText` is a `LinePanel`, which is what a line of several elements should be instead of a
  horizontal StackPanel: that one offers every child endless width, so a long song name never trimmed and was cut
  off mid-letter.
- Shortcuts made of arrow keys (Alt+Left / Alt+Right for back and forward, Ctrl+Left / Ctrl+Right for the previous
  and next song) are handled in `MainWindow.Root_PreviewKeyDown`, not as accelerators. An accelerator gets a key
  only if the focused control leaves it alone, and a slider takes every arrow whatever is held with it: measured
  with the volume and with the scrubber focused, Ctrl+Right moved the slider a step and the song stayed. The
  preview handler comes before the control. It only sees keys pressed inside the window's own tree, though: a
  flyout, a menu or a dialog is a tree of its own, so the two Ctrl+arrow accelerators stay for those (the open
  queue) and stand down when the focus is inside the tree (`FocusIsInContent`), or a song would be skipped twice.
  Text fields keep Ctrl+arrows for moving by words. The other accelerators (Space, Ctrl+L, Ctrl+F, Esc) are keys no
  slider wants.
- List rows and cards are read out by UI Automation through their item's `ToString()` (WinUI's default; the item
  template does not count). Every model that is shown in a list overrides it (`Track`, `TrackRow`, the summaries,
  `NavigationEntry`), or a screen reader says the class name for each row; `ui tree` shows what it would say.
- Spacing keeps a few lines: in the sidebar everything leading (wordmark tile, icons, covers, the avatar's centre)
  sits in one 24 px column and every text starts on the same line after it; in the player the cover and the last
  button's box are both 12 px from the island's ends, as the cover is from its top and bottom; a row's duration is
  as far from the highlight's right edge as its number from the left. When checking such things, measure the
  screenshot rather than judging a downscaled picture: `scripts/wsl-dev.sh ink <shot> x|y x0 y0 x1 y1` prints
  where the ink starts and ends inside a band (`scripts/png-ink.py`).
- The top 48 px (`TitleStrip`) are the window's caption: Windows takes every click there whatever XAML draws on top.
  Controls in that strip work only because `MainWindow.UpdateTitleBarRegions` hands their rectangles back as
  passthrough regions: a new control up there has to be added to `TitleBarControls`. Pages lend the window two
  things and get them taken back on navigation: `SetInlineTitle` (a list's name and play button in the toolbar once
  its header has scrolled away) and `SetPageArtwork` (the backdrop colour).
- The now-playing page covers the whole window (toolbar and sidebar included) and is dark in either theme; while it
  is up the player moves to the middle of the window and takes the dark theme too, and the caption buttons are
  painted light.
- Dialogs: show them with `ShowThemedAsync` (a `ContentDialog` is not a child of the window content and would follow
  the Windows theme instead of the app's), and give a class *derived* from `ContentDialog` an explicit
  `Style="{StaticResource DefaultContentDialogStyle}"` (WinUI's implicit style does not match subclasses; they
  fall back to the old square template).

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
  named `_` turns `_ = SomeAsync()` into an assignment to that parameter (name it `sender`); `UIElement`'s transition
  properties written as property elements on a UserControl (`<controls:NowPlayingView.OpacityTransition>`) pass the
  XAML compiler and fail in the XBF generator (WMC0612 "Property Not Found"), so they are set in code. Compile errors
  from CI are listed in the job summary and in the check-run annotations (packed, since GitHub shows ten per step).
  Some things only fail when the app starts, so a build that compiles has to be launched before it is trusted:
  `<KeyboardAccelerator Key="GoBack">` compiles and then throws a XamlParseException while the window loads (markup
  has no name for that VirtualKey). And a TextBlock does not count a trailing
  space towards its width, not even a no-break one: a separator `" / "` between two TextBlocks comes out as
  `"A /B"` (`LinkText` gives its slash margins instead).
- Pages and their view-models come and go (list pages and the FM page are built anew for every visit), the
  services live as long as the app. A subscription to `PlayerService` or `AccountService` made in a constructor
  keeps the page and all its rows alive for ever: subscribe on `Loaded` and unsubscribe on `Unloaded` (`TrackList`,
  `FmPage`), or detach when the page is left (`TrackListViewModel.Detach`).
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
- Testing anything that plays, on a machine where the app is somebody's player: copy `settings.json`, `queue.json`
  and `playback.json` out of the data directory, then `ui toggle "同步听歌记录" off` (on the settings page) and
  `ui value "音量" 0` before the first song, so nothing is heard and nothing reaches the account's listening
  history; afterwards stop the app and copy the three files back. 不喜欢 on the FM page writes to the account
  whatever the switches say: check where the focus is (`ui rawkeys ""` prints it) before sending Enter or Space.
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
