# 浮光歌词 · Windows

[下载 Windows 版](https://github.com/jackie9449/LumaLyrics/releases) · [Android 版](https://github.com/jackie9449/LumaLyrics-Android) · [更新记录](docs/release-notes.md) · [反馈问题](https://github.com/jackie9449/LumaLyrics/issues)

用 Apple Music 听歌时，可以把两行歌词放在桌面上，关掉主窗口，照常做手头的事。想坐下来看完整首歌的歌词，就打开独立的沉浸歌词窗。

浮光歌词也能跟着其他播放器走。只要 Windows 能读到它的媒体信息，就可以尝试匹配歌词。至于能不能切歌、暂停或跳到某一句，要看播放器开放了哪些控制。

![浮光歌词的六套窗口主题](docs/screenshots-ui-v0180/theme-collection.png)

## 下载安装

支持 **Windows 10 2004（内部版本 19041）及以上和 Windows 11，限 x64**。当前源码版本是 **1.5.0**。如果只想装来用，请到[发布页](https://github.com/jackie9449/LumaLyrics/releases)选安装包，页面上的版本号可能比源码早。

| 选哪个 | 怎么用 |
| --- | --- |
| 安装版 `setup-win-x64.exe` | 双击安装，之后从桌面或开始菜单打开「浮光歌词」。默认安装到当前用户目录，不需要管理员权限。 |
| 便携版 `portable-win-x64.zip` | 把整个 ZIP 解压到一个新文件夹，再双击里面的 `浮光歌词.exe`。 |

两种包都带了 .NET 运行时，也共用同一份个人资料。程序和安装包目前没有代码签名。发布附件里的 SHA-256 校验文件可以用来核对下载是否完整。

**升级前请先从系统托盘退出旧版。** 只关主窗口，程序可能还在运行。换用便携版也不用搬词库，原来的歌词、译文和偏移会继续沿用。

## 播放器和歌词窗

先在 Apple Music 里登录，放一首歌，再打开浮光歌词。默认优先跟随 Apple Music。电脑上同时开着几个播放器时，可以到「设置 → 常规 → 播放器管理」固定一个。固定后，即使它暂时退出，歌词也不会跟着浏览器里的视频跑。

想把歌词放在副屏上，到「设置 → 常规 → 悬浮歌词显示器」选屏幕。每块屏幕各记一个位置。拔掉外接显示器时，歌词会先移到可用的屏幕上，接回来后再回到原位。

悬浮歌词锁定后，鼠标能直接点到下方的窗口。常用的默认快捷键如下。

| 操作 | 快捷键 |
| --- | --- |
| 显示或隐藏悬浮歌词 | `Ctrl + Alt + L` |
| 解锁悬浮歌词 | `Ctrl + Alt + U` |
| 播放或暂停 | `Ctrl + Alt + Space` |
| 上一首或下一首 | `Ctrl + Alt + ← / →` |
| 调整歌词时间 | `Ctrl + Alt + ↑ / ↓` |

快捷键和其他软件冲突时，到「设置 → 快捷键」改掉就行。[快捷键说明](docs/keyboard-shortcuts.md) · [悬浮窗外观](docs/theme-memory.md) · [主题截图](docs/screenshots-ui-v0180/README.md)

## 换歌词、补译文

**配错了版本**，在歌词页点「更换歌词」，手动输入歌名和歌手。也可以到「设置 → 资料库与歌词 → 歌曲」里右键一首歌，选「手动查词」。选定后会保留这次绑定。手头有 LRC 文件或纯文本，也可以直接导入。纯文本没有时间轴，不会跟着播放进度逐行滚动。

**原词已经校好，只想补中文**，用「搜译文」看双语预览。整张专辑都想用同一个来源时，可以只应用译文。单独选过的歌词、译文和调过的时间偏移会受到保护。

有些精选集里的曲目只有制作人员署名。碰到这种情况，当前源码会继续查其他发行版，核对歌名、歌手、时长和录音版本。哪怕歌名一样，现场版的译文也不能直接套到录音室版上。

如果找不到合适的社区译文，可以按需安装 [Argos 离线翻译组件](docs/offline-translation.md)。支持英语、法语、德语、西班牙语、日语和韩语译成中文，除英语外会经英语中转。模型需要另行下载。

## 音乐库和个人资料

Apple Music 的本机资料库、播放队列、插播和原词校对需要 Windows 版 Apple Music。部分操作可能短暂唤起它的窗口。只想提前存好正在听的专辑，可以直接在播放页点「预缓存本专辑」。已保存的歌词离线也能看。

联网查词会向对应服务发送歌名、歌手、专辑和时长等信息。歌词、译文、封面、设置和诊断资料默认保存在 `%LOCALAPPDATA%\LumaLyrics`。如果你选过其他目录，升级后仍会用那个目录。

换电脑前，到「设置 → 个人资料」导出 ZIP 或文件夹。恢复时请选一个新目录，保留原来的资料。ZIP 也能导入 [Android 版](https://github.com/jackie9449/LumaLyrics-Android)，手机上可以接着用已经校好的歌词和偏移。

[音乐库与队列](docs/music-library.md) · [个人资料与备份](docs/personal-library.md) · [原词校对](docs/lyrics-review.md) · [资料库导入](docs/library-assets.md)

## 从源码构建

项目使用 C#、WPF 和 .NET 10。在 Windows x64 上打开 PowerShell，进入仓库根目录后运行下面的命令。脚本优先使用 `.tools/dotnet` 下的 SDK。

```powershell
./scripts/build.ps1
./scripts/test.ps1
```

需要打包时再运行下面两条。第一条生成便携包，第二条用同一批文件生成安装程序，需要 Inno Setup 6.7 或更高版本。

```powershell
./scripts/publish.ps1
./scripts/publish-installer.ps1 -Compiler 'C:/Program Files (x86)/Inno Setup 6/ISCC.exe'
```

只看界面可以用 `./scripts/publish-ui.ps1 -PreviewLabel manual-search`。运行 `--verify-ui` 时，请用 `--data-dir` 指向程序目录外的独立测试目录。这些检查不连接真实播放器，播放同步还要在 Apple Music 里实测。

[开发记录](docs/development-log.md) · [第三方组件与许可](THIRD-PARTY-NOTICES.md)
