# Cloudie

[![build](https://github.com/indown/cloudie/actions/workflows/build.yml/badge.svg)](https://github.com/indown/cloudie/actions/workflows/build.yml)

一个 Windows 原生（WinUI 3）的网易云音乐第三方客户端：登录账号听自己的歌单，灰色歌曲自动从其他音源补上，海外也能直接播放。

> 仅供学习交流使用。音乐版权归网易云音乐及各音源平台所有，请支持正版。

## 功能（初版）

- 界面按 Apple 的 [Liquid Glass](https://developer.apple.com/documentation/technologyoverviews/liquid-glass) 设计规范来做：内容铺满整个窗口，侧边栏、顶部的返回与搜索、播放条是浮在内容之上的一层玻璃，内容从它们下面滚过并在边缘淡出；控件是胶囊和大圆角，整个应用只用一个强调色（图标的金色）；背景带一点当前封面的颜色。Windows 关掉"透明效果"或开着省电模式时，玻璃自动换成不透明的底色
- 扫码登录，账号歌单、每日推荐、推荐歌单、排行榜
- 歌单 / 专辑 / 歌手页，搜索（歌曲、专辑、歌手、歌单）
- 播放队列、随机 / 循环、系统媒体控制（SMTC）
- 逐行同步歌词（解析 yrc 逐字时间轴，供后续卡拉 OK 高亮）、翻译
- 沉浸播放页：铺满整个窗口，背景是虚化的封面（封面取色的渐变打底），封面在左、歌词在右
- 灰色歌曲解锁：pyncmd（网易原始文件）+ 多个 Navidrome / Subsonic 自建曲库（按列表顺序逐台查找），歌名精确匹配并以歌手或时长校验
- 海外解锁：向网易接口附带国内 `X-Real-IP`，海外账号可直接播放锁区歌曲
- 设置：音质、主题、解锁开关与音源、Navidrome 服务器列表、歌曲缓存
- 听歌记录同步：播放结束后上报网易云（可关），计入听歌排行并影响每日推荐
- 顶部搜索联想；侧边栏底部的账号菜单扫码登录 / 退出；歌手页专辑列表，歌曲右键"查看歌手 / 查看专辑"
- 快捷键：空格 播放/暂停，Ctrl+← / Ctrl+→ 上一首/下一首，Ctrl+L 歌词页，Ctrl+F 搜索，Esc 收起歌词页
- 启动时检查 GitHub Releases 的新版本（可关），设置页可手动检查；版本号由 CI 从 tag 写入
- 私人 FM：登录后侧边栏入口，不喜欢直接丢掉，队列快放完时自动续上
- 心动模式："我喜欢的音乐"页一键开始，或右键从某一首开始；列表快放完时按当前这首继续推荐，播放条上有模式标记
- 退出时记住播放队列、当前歌曲和进度，下次启动停在原处（按播放才去取链接）
- 列表里滚远了，右下角会出现"定位到正在播放"按钮，一键回到正在播放的那一行
- 歌曲缓存：播满 30 秒（或过半）的歌后台存到本地，再次播放直接读文件不再下载；默认上限 1 GB 可调，最久没播的先删，按流量计费的网络下不缓存，设置页可看占用、打开目录、一键清空，也可以把缓存挪到别的盘（启动时目录不可用会临时回到默认位置）
- 歌曲预热：当前这首开始播放几秒后，后台先把下一首的链接解析好（网易或解锁音源），临近结束再提前打开音频流，切歌基本不等待；随机、下一首播放、私人 FM 补歌都会跟着更新
- 歌单收藏 / 取消收藏；歌曲右键"添加到歌单"；自己的歌单可以移除歌曲
- 歌单新建（侧边栏"新建歌单"，可设隐私）、重命名、删除（侧边栏右键或歌单页"…"），我喜欢的音乐除外
- 记住窗口大小和位置（最小 960×600，显示器变了会挪回屏幕内）
- 单实例：Cloudie 已经在运行时再次启动（双击图标、开始菜单、任务栏），不会多开一个，而是把已有窗口调到前台，最小化的会还原

## 结构

| 目录 | 说明 |
| --- | --- |
| `src/Cloudie.Core` | 纯 .NET 10 类库：网易 weapi / eapi 加密与接口、模型、歌词解析、灰歌解锁、设置抽象、播放队列。可在任何平台编译和测试 |
| `src/Cloudie.App` | WinUI 3（Windows App SDK 2.x）应用：界面、播放、系统集成。只能在 Windows 上编译 |
| `tests/Cloudie.Core.Tests` | xUnit 单元测试，含与 UnblockNeteaseMusic 实现比对过的加密向量 |

## 构建

### Core 与测试（任意平台）

```bash
dotnet test tests/Cloudie.Core.Tests
```

### 应用（Windows）

需要 .NET 10 SDK；用 Visual Studio 2026（或 2022 17.12+）打开 `Cloudie.slnx` 的话请安装 **Windows App SDK / WinUI** 工作负载。

```powershell
# 非打包、自包含，产物在 out/ 下，解压即可运行
dotnet publish src/Cloudie.App/Cloudie.App.csproj -c Release -r win-x64 -p:Platform=x64 -o out/Cloudie-win-x64

# 需要 MSIX 包时
dotnet build src/Cloudie.App -c Release -p:Platform=x64 -p:Packaged=true
```

GitHub Actions 会在每次推送后编译 x64 与 ARM64 的 zip（Actions 页面的 Artifacts），打 `v*` 标签时自动发布到 Releases。

数据目录：`%LOCALAPPDATA%\Cloudie\`（`settings.json`、`cookies.json`、`cloudie.log`、`queue.json`、`playback.json`，歌曲缓存在 `cache\`）。

## 设置项

| 键 | 说明 |
| --- | --- |
| `playback.audioQuality` | 请求音质：Standard / ExHigh / Lossless / HiRes |
| `network.spoofDomesticIp` | 海外解锁，默认开 |
| `unblock.enabled` / `unblock.sources` | 灰歌解锁总开关与启用的音源（`pyncmd,navidrome`） |
| `unblock.navidrome.servers` | Navidrome 服务器列表（JSON：id、名称、地址、用户名、密码、是否启用，按询问顺序）；旧版的 `unblock.navidrome.url` / `user` / `password` 在列表首次保存时并入 |
| `playback.scrobble` | 同步听歌记录，默认开 |
| `app.checkUpdates` | 启动时检查更新，默认开 |
| `window.placement` | 上次的窗口位置、大小和是否最大化（JSON） |


## 许可与致谢

Cloudie 以 [MIT](LICENSE) 发布。代码为独立实现，没有包含下列项目的代码；它们是设计与资料上的参照，在此致谢：

- [Kumone](https://github.com/missuo/kumone)（LGPL-3.0）：功能范围的参照
- Apple 的 [Liquid Glass](https://developer.apple.com/documentation/technologyoverviews/liquid-glass) 与 [Adopting Liquid Glass](https://developer.apple.com/documentation/technologyoverviews/adopting-liquid-glass) 文档：界面设计的规范（用 WinUI 自己的材质与控件实现，并非 Apple 的组件）
- [UnblockNeteaseMusic/server](https://github.com/UnblockNeteaseMusic/server)（LGPL-3.0）：灰歌音源与匹配思路；pyncmd 指 [GD Studio 音乐 API](https://music-api.gdstudio.xyz/) 这一公开接口
- [NeteaseCloudMusicApi](https://github.com/Binaryify/NeteaseCloudMusicApi)（MIT）：网易接口与加密方式的资料
- [YesPlayMusic](https://github.com/qier222/YesPlayMusic)（MIT）：歌曲可播放性的判断规则
