# 本地开发记录

每次完成改动，在此记录日期、改动范围、实际验证结果和仍待确认的事项。记录与改动一起提交到本地 Git。用 `git log --oneline -- docs/development-log.md` 查找对应提交。

## 2026-12-31 · Windows 1.5.1

将 12 月 28 日两次桌面液态折射修复从独立测试历史移入 Windows 发布分支，保留 Android 独立版本。便携包与安装包统一使用 1.5.1，未纳入个人资料、开发附件和历史压缩包。Release 编译映射本机工程路径，避免程序集和调试符号带出本机工作目录。此前验证的范围与限制见以下两条记录。

## 2026-12-28 — Android 底栏液态玻璃重影和连续帧专项修复

- 用户实测旧版文字、图标出现重影、运动卡顿。用独立资料目录和原创黑白文字/单线/图标场景复现旧版真实 HWND：镜片不透明度仅 0.78，直接混入 22% 未折射原图；每个 RGB 通道的稀疏九点取样又产生重复字形。实际旧版截图看到了这些伪影。
- 按 Android `BuildDock → LiquidBackdropHostLayout → LiquidGlassLensView.DrawLens → ApplyEffect → LiquidGlassSurfaceDrawable.Dock` 全链路移植：完整不透明镜片、Clamp 分离高斯、RGB 三次取样、1.03×放大、2.1次弯曲、18 DIP 折射和1.45 DIP色散、1.28饱和度、薄玻璃表层；3.2 DIP 是 RenderEffect 的半径，依据 [Android RenderEffect JNI](https://android.googlesource.com/platform/frameworks/base/+/7d59d89f035a/libs/hwui/jni/RenderEffect.cpp) 和 [HWUI Blur.cpp](https://android.googlesource.com/platform/frameworks/base/+/refs/heads/main/libs/hwui/utils/Blur.cpp) 转成 GPU sigma。仅在斜率可能反折时采用切线限制，0–10% 背景透明渐隐使镜片连续趋于原图。独立设置、普通玻璃/毛玻璃及 Android 源码保持不变。
- Window/DXGI 跨进程不同于 Android 同场景 RenderNode：双层 HWND 捕获排除、GPU 像素精确比较与异步查询、非阻塞亮度读回与 Present；缓存按覆盖范围复用，移动/缩放无效时切安全底板，恢复后不混用旧裁剪。运动时随 WPF 合成时钟，16ms 定时仅作看门狗，空闲解绑并按32ms检查。Android dirty 捕获冷却48ms不是显示帧率上限。
- Release 全量 Windows 单测 Core 586/586、Infrastructure 1486/1486（新增4个半径换算用例）。第三版便携包真实启动入口完整悬浮套件444/444布尔检查通过；GPU 0/90/180/270度四象限像素最大差为0，独立CPU离散高斯脉冲对比1/1.5/2倍DPI误差分别0.66/0.84/0.70（8位通道），均为单一峰谷；方向、圆角、折射与色散、亮度、预览、各回退均通过。
- RTX 5060 Laptop，2560×1600，系统180Hz。本机真实 HWND 合成基准：旧版4.008s源160次更新、85次Present；新包4.006s源159次、155次Present（38.69/s，97.5%更新覆盖）；更高速的WPF合成时钟驱动样本3.000s源535次、505次Present（168.33/s，94.4%更新覆盖）。成功提交给DXGI并非物理屏幕独立录像；正常样本呈现间隔中位29.306ms、P95 40.222ms、最大64.836ms。旧/新单次帧处理调用P95 3.529/0.362ms（下降89.7%），最大5.113/0.478ms，WPF渲染间隔P95 均16.76ms、最大均33.519ms。静止1.2s旧版26次重复Present，新包0次；其间捕获26次，说明仍存在外部桌面轮询成本。拖动、宽度变化及恢复检查通过。
- 同一文字/图标场景的实际初步修复截图对比：未折射黑线位置的残影对比度约52降至0/255，重复字形和图标目检消失。最后高刷新包真实入口测试时存在其他可见窗口覆盖夹具，安全护栏拒绝屏幕截图；没有存储被遮挡画面、也不把这一项计为通过。最终包的原创编辑器实际渲染已目检，透明圆角、背景光学弯曲和独立清晰字形正常。未接入 Android 真机，无法承诺 Skia、DXGI 及各设备逐像素相同；未进行物理屏幕录像或真实游戏/视频长时间测试。
- 保持1.5.0；保留旧预览包。最终独立可试用目录及 ZIP：`artifacts/LumaLyrics-1.5.0-ui-preview-dock-glass-20261228-3-win-x64`，分发隐私检查通过。本地提交，不安装、不推送、不发布。

## 2026-12-28 — Windows 可选液态折射移植 Android 底栏

- 从安卓 `MainActivity.BuildDock` 的真实镜头与 `LiquidGlassSurfaceDrawable.Dock` 移植：1.03×正向中心、SDF 边缘 2.1 次折射和 RGB 色散、薄的顶缘、描边和下缘。保持文字独立、尊重圆角及减少动态效果设置。窄边与高 DPI 限制折射斜率，不再因取样越过相邻纹理而倒折。设置预览用同一着色器处理原创示例壁纸，不抓取私人桌面。
- 按 DXGI 输出方向转换裁剪矩形、背景取样和亮度取样。屏幕区域变化后不使用之前位置的缓存做新采样；两层窗口未能全部排除自捕获则回退。Android 源码和旧 Windows 包未改。
- Release 构建完成；Core 586/586、Infrastructure 1482/1482。正式便携启动入口 `浮光歌词.exe` 以隔离资料目录运行，本机真实悬浮窗获 9 帧、渲染 10 帧，专项 28/28 个布尔检查通过。偏心四象限合成桌面在实际 GPU 上测试 0/90/180/270°，最大通道偏差 0/1/1/1（8 位）；透明角、亮度方向、预览开关、毛玻璃及受保护画面的模拟回退通过。实际看过渲染预览及四角对比。未旋转物理显示器、未改变用户设置，没有断言所有显卡或不同系统显示效果相同。
- 保持版本 1.5.0，隔离预览包 `artifacts/LumaLyrics-1.5.0-ui-preview-dock-glass-20261228-1-win-x64.zip`，分发隐私检查通过。不安装、不推送、不发布。

## 2026-12-26 · 同步 Windows 1.5.0 与 Android 1.3.40 源码，重写使用说明

- 两个仓库分别介绍安装、播放器、查词纠错和个人资料迁移。下载入口指向各自的 Releases，源码版本单独标明。保留 Windows 1.4.0 的历史说明和 Android 入口。此次未发布安装包。
- 桌面端和 Android 共用跨发行版补查、译文复用与分项提示。桌面端测试项目直接编译四个 Android 适配文件。单独检出桌面端后，锁定还原成功，Release 构建 0 警告、0 错误，单测 586 + 1482 全通过。清理两处行尾空白。Markdown 渲染检查覆盖标题、表格、代码块及本地链接。未重测在线播放或重新打包。

## 2026-12-25 · 桌面端 Batch 10：酷狗单语原词评估、Windows 1.5.0 与最终回归

- **酷狗原词评估**：核对已有双语 KRC 实现及过去仅目录/候选列表的九首记录。现行匹配不能保证不同哈希的唯一录音，单语入口缺乏独立可靠时间轴证据，亦未确认官方独立歌词接口、访问/展示/缓存/备份许可及长期稳定性。仅查 [酷狗官方用户协议](https://m.kugou.com/html/agreement.html) 和 [曲库开放计划](https://www.kugou.com/musiclibrary_openplan/?from=pcweb) 等资料，不调用真实歌词接口或下载歌曲/歌词，不改变原词自动/手动链或已有双语功能。详见 [独立评估](kugou-original-evaluation.md)。新增8个合成回归用例：缺失语言轨/仅注音/全空译文等六组合不成原词候选；原词全未命中不请求酷狗；伪造自动凭证不能提升原词或覆盖手动绑定。
- **版本及文档**：Directory.Build.props 1.5.0，Windows README/发布说明统一为未线上发布的 1.5.0 本地构建，保留此前1.4.0发布链接，不伪造1.5.0下载链接。发布脚本同时包含评估文档，保持默认系统玻璃及 opt-in GPU 折射、独立沉浸、播放器/队列/多屏及大库优化。禁止 Apple Music API 完整模式。Android 源码和 ApplicationDisplayVersion/ApplicationVersion 不改。
- **测试夹具修正（非产品运行时改动）**：原托盘验证把 Shell_NotifyIconGetRect 无可见矩形当成注册失败。按 [Microsoft Shell_NotifyIconW](https://learn.microsoft.com/en-us/windows/win32/api/shellapi/nf-shellapi-shell_notifyiconw) 和 [通知区域说明](https://learn.microsoft.com/en-us/windows/win32/shell/notification-area)，改用仅对本测试自身既存图标、同一 HICON 的 NIM_MODIFY 成功/失败确认注册、释放、重建，另记录矩形 HRESULT/有效边界，不改固定/溢出偏好。实际首次注册 HResult=0/有矩形，释放后 NIM_MODIFY 拒绝，重建时 NIM_MODIFY 成功但矩形 HRESULT=1/不可用，恢复窗口及资源释放 15/15。手动歌词验收首轮因测试窗未获得系统前台超时，改为仅在拥有前台时发原生输入，否则以原有真正 WPF 路由事件/局部键盘状态夹具检验 Shift/Ctrl、右键、菜单及绑定；复测27/27，实际本轮使用 WPF 路由，未向其他窗口注入鼠标/按键。
- **实际验证**：Windows Release 最终构建 0警告/0错误；全量 **1975/1975** 单测（Core585、Infrastructure1390），其中酷狗/QQ/双语/整专辑相关157/157。Android Debug x64 0警告/0错误，aapt 实查 APK package com.lumalyrics.android，versionName=1.3.36、versionCode=37；未安装。分发隐私2个合法夹具+80个私有文件案例通过。
- **WPF 全量非交互验收**：**6510/6510** 布尔检查（39套，含组合套件，跨套重复检查按套件计）；batch9-players 15、overlay-monitors 12、shared-queue 10、batch8 29、batch7 18、album-sources 203、batch-lyrics 16、lyric-acquisition 67、lyric-timing 40、library-manual-lyrics 27、search-hints 84、offline-translation 47、runtime-performance 62、playback-clock 15、control-rendering 328、language-fonts 208、local-space 19、interaction-updates 70、localization 143、library-layout 337、library-tabs 289、library-workspace 115、seek-sliders 124、playlists 134、manual-lyrics 42、overlay-transport 101、theme-collection 43、tray-icon 15、responsive-layout 427、application-design 352、queue-reordering 27、diagnostics 102、playback-sidebar 207、playback-queue 54、translations 145、library-browser 113、appearance-interactions 25、overlay-suite 424、full 2021。首轮有两项验证环境边界修正，停止旧二进制的完整组合套件后，以最终程序重新运行，详见上文。检查多显示器选择、播放器状态、沉浸歌词等真实截图；含真实 GPU 玻璃检查。
- **边界**：未运行要求用户真实鼠标/全局快捷键输入的 seek-input/shortcut-input，采用 seek-sliders 及原生注册/路由测试；未运行真实用户会话 live-clock、真实 Apple/非 Apple 播放长测、双屏热插拔/混合 DPI、真实 DRM/混合 GPU 与真实大型个人库长测，未改变真实个人资料或安装现有 Windows/Android。下一步在此提交基础上生成本地便携和安装包并单独记录版本/hash/启动验收；没有推送或发布。


- **本地打包结果（源码产物 `cd91d60`）**：使用项目 SDK 的自包含 win-x64 发布与本机 Inno Setup 6.7.3 编译。安装程序、中文启动器和 LumaLyrics.dll 文件版本均为1.5.0.0，主程序集 ProductVersion 对应源码提交 `cd91d60f7730ae4b2fd641032e2e64e1c3a88519`。便携 ZIP 901/901 文件与原目录逐一字节/哈希相符，两份 SHA-256 sidecar 相符，打包后及便携启动验收后分发隐私检查通过。实际从 `浮光歌词.exe` 启动随包 Microsoft host，隔离播放器管理15/15、玻璃与浮窗424/424，合计439/439；过程与退出均确认。本机已有 Windows 安装与开始菜单入口，按 test-installer.ps1 保护边界不覆盖现有安装，未执行安装/卸载测试、未发布或推送。结果保存在 artifacts/LumaLyrics-1.5.0-verification.json。
- **产物**：LumaLyrics-1.5.0-portable-win-x64.zip（131,366,097 字节，SHA-256 cf6d2ee12511d758c029f03fbc6b0825a5221f74a2785e0474c913c3cf20eeab）；LumaLyrics-1.5.0-setup-win-x64.exe（98,637,584 字节，SHA-256 773514990c0800e9d2626d2cf37a21d900221758a84b86d4909e5162fd2f6583）。


## 2026-12-25 · 桌面端 Batch 9：多显示器、播放器管理、共享队列与大库筛选

- **多显示器**：OverlayMonitorLayout / OverlayWindow.Monitors / OverlayMonitorPanel 复用单一悬浮窗，按 Windows 逻辑显示器 ID 保存工作区相对位置，迁移旧绝对坐标；常规设置立即移动或恢复当前目标默认位置。首选屏断开时临时回退且保留首选及旧位置，重连/布局调整按物理边界与最终 DPI 更新重新定位；保持显隐、锁定、点击穿透、原独立外观与 GPU 折射方案。关闭窗口释放操作与事件。
- **多播放器**：PlaybackSessions 与 GsmtcPlaybackSource 支持自动 Apple Music 优先、否则 Windows 当前/可用会话；固定准确 ID 断开等待，不转发给别的播放器。源选择和原生控制使用代次/录音复核、偏好切换取消、命令发出与选源顺序保护、Dispatcher 旧快照拒绝。常规与诊断共同提供选择和能力；非 Apple 播放、暂停、上一首、下一首、跳转按 GSMTC 和时间轴实际能力，禁止 Apple 原生队列/资料库点播/插播/原词读取及校对；本机目录浏览、缓存、歌词绑定和译文管理保留。自动选源不写入固定 Apple 偏好。Apple native handoff 仍按原有实际路径确认。
- **双队列**：SharedQueueSnapshots 与 AppleMusicSharedQueue 共享在途读取及最长 5 秒展示快照，保留原生顺序、完整/部分标记和重复 occurrence；显式刷新、录音/会话改变、任何原生命令开始及结束都会失效，页面离开或最小化取消独立等待，最后消费者离开取消提供者，旧读取即使忽略取消也不能发布。播放、插播、拖动仍独立重新读取和核验；已接受插播串行，显式播放器偏好变化时取消旧会话排队任务。
- **索引缓存**：NormalizedLibrarySearchIndex 对歌曲、专辑、歌单元数据归一化一次，复用前缀收窄及最近 4 个查询结果；目录准备移离 Dispatcher，刷新/切换来源后用新快照，取消旧构建。LibraryWorkspaceSearchIndex 组合原词、中文、封面、快捷状态桶与当前文化的搜索结果，冷却截止仍按当前时间判断；选中但当前隐藏的曲目保留，歌单原始位置与重复曲目不合并。5 万合成行对照原筛选逻辑通过，含文化、重载、冷却过期和取消测试；实际 WPF 浏览验证 3003 首测试库。
- **验证**：最终 Windows Release 0 警告/0 错误；全量单测 **1967/1967**（Core 585、Infrastructure 1382）。实际 WPF 隔离套件 **2421/2421** 布尔检查（按套件计，旧套件有共同检查）：responsive-layout 427, overlay-suite 424, queue-reordering 27, library-browser 113, playback-queue 54, overlay-monitors 12, playlists 134, batch7 18, translations 145, seek-sliders 124, local-space 19, batch8 29, localization 143, library-workspace 115, batch9-players 15, shared-queue 10, playback-sidebar 207, runtime-performance 62, control-rendering 328, playback-clock 15。首次目录验证固定 200 ms 未等到后台索引准备完成，改为等待真实目录出现后重新执行，113/113；旧时钟夹具的合成快照被新来源门禁按设计拒绝，改为隔离夹具直接走 Dispatcher 部分，实际过期来源拒绝单独验收；实际查看监视器设置、通用播放器能力与音乐库六主题相关截图。直接鼠标/键盘 seek-input 需交互，未操作用户桌面，主动停止该测试；独立 seek-sliders 124/124 通过。Android Debug x64 共享兼容编译 0 警告/0 错误，未安装。分发隐私通过 2 项合法夹具与 80 项私有文件用例。
- **边界**：本机仅一个显示器，断开回退和混合坐标通过模拟策略/单屏验证，不宣称真实双屏热插拔、混合 DPI 或混合 GPU。播放器与双队列 WPF 使用隔离模拟媒体/原生提供者，未真实操控用户 Apple Music 或第三方播放器；未在真实大型个人库长测。未改 Android 源码或版本、没有新增依赖、未打包/推送。下一步 Batch 10：酷狗单语原词评估（排除 Apple Music API 完整模式）、全量回归、Windows 统一升 1.5.0、更新发布记录和 Windows README。


## 2026-12-25 · 桌面端 Batch 8：独立沉浸歌词窗、主题独立字体、日志搜索与逐行脱敏

- **独立沉浸歌词**：MainWindowImmersiveLyrics / ImmersiveLyricsWindow 使用既有 PlaybackCoordinator 时间轴和显示用简繁/译文数组，不另查词、不改变绑定偏移。无边框最大化独立窗口，滚动居中当前行，保留静态词可读性、纯音乐空白、翻译开关联动；滚轮人工浏览后可回当前行，播放控制、空格、Esc 和 A−/A+，退出不关闭主窗/悬浮歌词。切行仅刷新旧/新行强调，窗口关闭释放引用；边缘渐隐保留主题色。
- **字体**：新增 DesktopLyricFontProfile / DesktopLyricTypography 并与 Android ImmersiveFontProfiles 及 OverlayAppearance 分离；主窗/沉浸分别按六主题存储语言字体、字重、字号（18–96，缺省维持主窗原规则或沉浸 48）。设置→应用界面提供指定主题/界面、所选语言真实字体预览、重置和复制独立快照。复制其他主窗/沉浸/悬浮主题保留当时字体和语言映射，不联动来源；统一使用 LyricFontRenderer 与既有字形回退，手动配置同值效果一致。只读旧默认设置不迁移或复写浮窗配置；版本、Android 源码、依赖未改。
- **诊断**：DiagnosticLogPanel 接入 AppLog.ReadFilteredLines，选择当前/历史日志、最低级别、关键词；限末尾 256 KiB/最近 250 条匹配，提示截断。AppLog.BuildRedactedLogExport 逐行处理原有秘密、URL、个人路径及中英文隐私字段，无法确认格式的旧记录遮蔽；预览、复制、保存使用同一快照，关键词变更时旧快照不可导出。对外分享前仍需用户检查，不保证识别所有私人信息。
- **验证**：Release 0 警告 0 错误；全量单测 **1946/1946**（Core 582、Infrastructure 1364，新增 5）；Android Debug x64 共享兼容编译 0 警告 0 错误，未安装。真实 WPF 隔离验证 **1557/1557** 布尔检查：batch8 29、diagnostics 102、language-fonts 208、responsive-layout 427、translations 145、localization 143、batch7 17、theme-collection 43、local-space 19、overlay-suite 424（含 GPU 折射）。第一轮发现复制下拉框显示内部 record、主题旧夹具没有真实暂停时间轴、隐藏窗口快捷键边界；改正后重新验证受影响套件全过。实际截图核对六主题沉浸窗口、字体设置、诊断结果。分发隐私 2 合法夹具＋80 私有文件用例全过。
- **未验证**：实际 Apple Music 用户播放、长时大库、混合显示器及真实受保护视频仍需目标环境体验；未安装 Android/未打包 Windows/未推送。下一步 Batch 9：多显示器悬浮、多播放器能力分层、队列共享快照、大库筛选索引缓存。


## 2026-12-25 · 桌面端 Batch 7：当前专辑预缓存、统一后台进度、精细筛选与单曲冷却

- **实施范围**：接续本地 Batch 6 8f640b0，保持版本 1.4.0，无新增依赖、数据库架构迁移、Android 源码变更或 Apple Music API 完整模式。PlaybackAlbumPrecache 以本机原生确认清单和保留版本标识的唯一专辑匹配确定成员，验证来源/当前录音/成员后复用 PrepareWorkspaceAsync（原词及已有来源译文，不导出 agent 任务）；保留手动、可靠绑定及已有译文、沿用 lease/限流/前台礼让和锁，不明身份不启动。暂未加入本机资料库的流式专辑不作猜测。
- **进度与筛选**：MainWindowBackgroundTasks 汇总原词、封面、译文、工作区、整专辑来源和离线机翻六类活动；单项显示实际已处理占比，多项显示条目与悬停明细，不混加分母。LibraryWorkspaceFilter 支持快速筛选和独立原词/中文/封面/冷却条件与搜索交集；精细筛选为可重置、显示条件数的弹出面板，保留隐藏选择及虚拟化。LyricsRepository.ResetLibraryRetry 事务中核验原生成员，只解除指定非 Cached/Manual 成员的 RetryUtc 与对应录音查询失败标记，保留绑定、偏移、译文和其他成员冷却；冷却截止时间纳入行评估缓存及界面定时刷新。
- **验证**：最终 Release 构建 0 警告/0 错误；全量单测 **1941/1941**（Core 582、Infrastructure 1359；新增 3 项）。真实 WPF 隔离验收 **898/898 布尔检查**：--verify-batch7 17、--verify-batch-lyrics 16、--verify-translation-jobs 115、--verify-library-layout 337、--verify-localization 143、--verify-album-sources 203、--verify-lyric-acquisition 67；均退出 0，无失败文件。新夹具检查通过播放页按钮缓存所选专辑、保护外部专辑、不导出任务、进度与按钮守卫、组合筛选及实际右键解除；六主题 640×520 控件与底部按钮边界通过，实际查看窄窗和弹窗截图。分发隐私脚本通过 2 项合法夹具、80 项私有文件用例。
- **未验证**：新功能在真实用户 Apple Music 播放/线上多源网络以及大型真实资料库下的长时性能；Android 未构建或实机测试，Windows 未打包，未推送。下一批为 Batch 8（独立沉浸歌词、单独主题字体、诊断搜索和逐行脱敏导出）。


## 2026-12-23 · 桌面端 Batch 6：悬浮歌词路线二 · 可选「真·液态光学折射」（`WDA_EXCLUDEFROMCAPTURE` + D3D11/DXGI + HLSL SDF 折射色散）

- **改动范围**（直接实施，未调用 Codex，零新增 NuGet 依赖，零 `unsafe` 代码块，未改 `src/LumaLyrics.Android/` 与 `Directory.Build.props`）：
  - **配置与策略（`LumaLyrics.Infrastructure`）**：
    - `SettingsStore.cs` 与 `OverlayAppearance.cs`：新增显式 opt-in 开关 `OverlayLiquidRefraction` / `LiquidRefraction`（默认 `false`），自动随 `OverlayThemeProfiles` 独立记忆。
    - `LiquidRefractionPolicy.cs`（新增）：定义 `LiquidRefractionFallbackReason`、`LiquidRefractionParameters`、`RegionLuminanceSummary`、`EvaluateEligibility`、`ComputeParameters` 与中心加权 `EvaluateRegionLuminance`。
  - **零 `unsafe` D3D11 + DXGI Desktop Duplication + DirectComposition 引擎（`LumaLyrics.App`）**：
    - `D3D11Native.cs`（新增）：封装 `D3D11CreateDevice`、`D3DCompile`、`SetWindowDisplayAffinity` / `GetWindowDisplayAffinity`、`MonitorFromWindow`、`[PreserveSig] ICompositorInterop` 及 `IDXGIDevice` / `IDXGIAdapter` / `IDXGIOutput1` / `IDXGIOutputDuplication` / `IDXGIFactory2` / `IDXGISwapChain` / `ID3D11Device` / `ID3D11DeviceContext` vtable 调用。
    - `LiquidRefractionEngine.cs`（新增）：静态编译缓存 `vs_4_0` 全屏三角形与 `ps_4_0` 液态折射着色器（圆角矩形 SDF 抗锯齿、沿 SDF 法线凸透镜边缘折射、RGB 边缘色散、双环 21 采样光学模糊、Rec.709 饱和度微提、Fresnel 边缘高光与随指针方向的暗弯月面），以及 `8×2` GPU 分区亮度下采样着色器（仅回读 64 字节）；仅在显存内通过 `CopySubresourceRegion` 复制悬浮窗外扩 32px 区域，不保存或上传任何桌面像素。
    - **实测关键修正**：首轮实机验证中发现 Windows DXGI 会对含 `WDA_EXCLUDEFROMCAPTURE` 窗口的帧置位 `ProtectedContentMaskedOut`，仅凭该标志会误触发回退；现细化为置位且 `8×2` GPU 下采样确认背景区域全黑（真实受保护视频/DRM 黑帧）时才触发 `DrmBlackFrame` 回退。
  - **合成宿主、设置面板与文档**：
    - `DesktopGlassHost.cs`、`NativeBackdrop.cs`、`OverlayWindow.xaml.cs`：通过 `CreateCompositionSurfaceForSwapChain` 复用同一 `SpriteVisual` 挂载折射表面；开启时对背景层和前景窗口设 `WDA_EXCLUDEFROMCAPTURE`，关闭或回退时立即恢复 `WDA_NONE` 并零闪烁切回路线一；路线二活跃时用 GPU 分区亮度替代 GDI `OverlayAmbientContrast` 采样；默认关闭时零 D3D11 设备创建、零 `SetWindowDisplayAffinity` 调用。
    - `AppearanceEditor.cs`：在「背景与布局」页签新增「液态光学折射（实验性）」开关与隐私边界说明（仅液态玻璃 + 系统模糊 + 非透明时启用）。
    - `overlay-controls.{zh-Hant,en,ja}.json`：检查无键冲突后补齐 5 条新文案；`docs/glass-materials.md` 新增路线二隐私边界与回退说明。
  - **测试与验证入口**：新增 `tests/LumaLyrics.Infrastructure.Tests/LiquidRefractionPolicyTests.cs`（4 项）；新增 `src/LumaLyrics.App/OverlayRefractionVerification.cs`（`--verify-overlay-refraction`）并纳入 `--verify-overlay-suite`。
- **实际验证结果**：
  - Release 构建：`dotnet build LumaLyrics.slnx -c Release --no-restore -p:NuGetAudit=false` **0 警告、0 错误**。
  - 全量单测：`dotnet test LumaLyrics.slnx -c Release --no-build -p:NuGetAudit=false` **1,938/1,938 通过**（Core **582/582**、Infrastructure **1,356/1,356**，0 失败、0 跳过）。
  - 真实 GPU `--verify-overlay-refraction`：退出码 `0`，**14/14 全部通过**（`shaderCompiled=true`、`live.active=true`、`live.affinityExcluded=true`、`live.error=null`、`capturedFrames=10`、`renderedFrames=12`；离屏 GPU 光学测量 `edgeDiff=94.38`、`maxRbDispersion=183`、`centerVarianceRatio=0.2827`、`gradientLeftLum=0.808` / `rightLum=0.21` / `spread=0.598`、`rimLum=201.2` vs `innerLum=154`；DRM/捕获不可用/关闭/frost/透明 5 项回退全过）。
  - 真实桌面 `--verify-overlay-suite`：退出码 `0`，**424/424 全部通过**（路线一 410 项 + 路线二 14 项，零回归）。
  - 真实桌面 `--verify-localization`：退出码 `0`，**143/143 全部通过**。
  - 截图自检：已人工核查 `refraction-comparison.png`、`refraction-checker.png` 与 `refraction-gradient.png`；升级双环 21 采样后中心无格点重影、边缘折射与色散清晰、圆角外全透明无黑边、左上 Fresnel 高光与右下暗弯月面自然。
- **未验证范围**：尚未在真实受保护视频（如 Netflix/Apple TV+ DRM 全屏窗口）与多显卡笔记本混合输出（iGPU + dGPU）下做长期功耗与兼容性实测；尚未在真实 Apple Music 播放视频/壁纸动态切换下做主观观感测试。

## 2026-12-23 · 桌面端 Batch 5：个人备份完整性与 Windows → Android 互通（5 张整专辑表可读 JSON 导出与冲突安全合并）

- **改动范围**（直接实施，未调用 Codex，零新增 NuGet 依赖，未改 `Directory.Build.props` 与 Android 版本号）：
  - **5 张整专辑表可读 JSON 导出与校验（`LumaLyrics.Infrastructure`）**：
    - `AlbumSourceBackup.cs`（新增）：参照 `TranslationJobBackup.cs`，以 `schemaVersion = 1` 结构化信封从一致快照导出 `album-state/<TableName>.json`（覆盖 `state/lyrics.db` 的 `AlbumAppliedBindings` 与 `state/translations.db` 的 `AlbumSourcePreferences`、`AlbumSourceKnownTracks`、`AlbumAppliedTranslations`、`AlbumSourceAttempts`，按稳定主键排序），排除 `album-apply-job.json` 与 `pending-individual-overrides.json` 等运行期队列文件；5 表均无行时不生成空文件；校验阶段核验信封字段、行内容与 SQLite `JsonElement.DeepEquals` 一致，并核验跨表引用完整性；未向 `manifest.Warnings` 追加条目。
    - `PersonalLibraryArchive.cs`：`ReadManifest` 保持 `Version is 1 or 2` 兼容旧备份并允许 `kind: "album-state"`；`ValidateFolder` 接入 `AlbumSourceBackup.Validate`；导出 `README.md` 补充 `album-state/` 说明。
    - `PersonalLibrarySnapshot.cs`：在双库快照与校验完成后调用 `AlbumSourceBackup.Export`。
    - `PersonalLibraryManifest.cs`：保持 `PersonalLibrarySummary` 与清单 JSON 字段不变，新增 `[JsonIgnore] AlbumStateFileCount`。
  - **Windows → Android 冲突安全合并**：
    - `AlbumSourcePreferenceStore.cs`：新增 `DesktopAlbumKnownTrack`、`DesktopAlbumAttempt` 与 `TranslationRepository.MergeDesktopAlbumPreference`；在 Android 目标库检测 `AlbumKey`、`AppleAlbumId`、专辑+艺人及 `KnownTracks` 指纹/时长兼容冲突，命中任一冲突则跳过以保留 Android 已有偏好；无冲突时生成独立 `PreferenceId` 与新代次，写入曲目目录并将桌面当前代次 `Attempts`（含单曲覆盖保护记录）重映射到新代次，**绝不写入 `AlbumAppliedBindings` 或 `AlbumAppliedTranslations`**，避免转移整专辑归属导致本机或导入歌词被后续批处理覆盖。
    - `DesktopLyricsImport.cs`：`DesktopImportResult` 新增 `{ get; init; }` 字段 `ImportedAlbumPreferences`、`SkippedAlbumPreferences`、`ImportedAlbumOverrides`（默认 `0` 保持既有 5 参比较兼容）；从含 `AlbumSourcePreferences` 的来源库读取偏好、目录及当前代次 `Attempts` 并合并，缺少专辑表的旧库静默跳过。
    - `src/LumaLyrics.Android/AndroidAppRuntime.cs`：导入完成提示在存在专辑偏好同步或保留记录时追加简洁摘要（均为空时文案不变）。
  - **测试**：新增 `tests/LumaLyrics.Infrastructure.Tests/AlbumBackupInteropTests.cs`（5 项：文件夹/ZIP 全 5 表往返与跨库一致性、篡改 JSON 且同步哈希仍被拦截、旧版无 `album-state/` v2 备份兼容、冲突安全合并与幂等及不转移归属、缺表旧库导入）；更新 `AlbumSourceApplyTests.cs` 的 `FullSnapshotKeepsPreferencesWhileMergeDoesNotTransferOwnership` 以断言偏好导入、覆盖保护保留且归属不转移。
- **实际验证结果**：
  - Release 构建：`dotnet build LumaLyrics.slnx -c Release --no-restore -p:NuGetAudit=false` **0 警告、0 错误**。
  - 全量单测：`dotnet test LumaLyrics.slnx -c Release --no-build -p:NuGetAudit=false` **1,934/1,934 通过**（Core **582/582**、Infrastructure **1,352/1,352**，0 失败、0 跳过；首轮新增夹具时长 `120–140s` 与 `8s` 样本歌词不匹配导致 `QualityOf` 拒绝，对齐至 `10000 ms` 后全过）。
  - 分发隐私校验：`scripts/test-distribution.ps1` 退出码 `0`（2 项合法夹具 + 80 项私有文件用例通过）。
  - 真实桌面 `--verify-album-sources`：退出码 `0`，**203/203 全部通过**，临时目录已清理。
  - Android 编译检查：`scripts/build-android.ps1 -Configuration Debug -Rid android-x64` 退出码 `0`，**0 警告、0 错误**。
- **未验证范围**：尚未在 Android 真机/模拟器安装运行验证「导入桌面备份」后的界面文案与实时播放行为；尚未在真实用户大库上做导出/恢复耗时压测。

## 2026-12-23 · 桌面端 Batch 4：整专辑与多源译文闭环（暂时失败重试、续跑提示、覆盖确认、并发守卫与完整双语预览）

- **改动范围**（直接实施，未调用 Codex，零新增 NuGet 依赖，未改 `src/LumaLyrics.Android/` 与 `Directory.Build.props`）：
  - **共享层（`LumaLyrics.Infrastructure`）**：
    - `AlbumSourceApplier.cs`：`ApplyAlbumBatchAsync` 中 `TransientError` 仅递增 `Failed`（不推进 `Completed` 也不计 `NotFound`），未保护的 `NotRequired` 仅递增 `Completed`（重试时已成功/已尝试曲目不误计为 `NotFound`），其余结果正常推进 `Completed`。
    - `AlbumOperationCoordinator.cs`：新增 `AlbumApplyJobInspectionStatus`（`None`/`Valid`/`Expired`/`Invalid`）、`AlbumApplyJobInspection` 与 `AlbumApplyJobStore.Inspect`，`ReadValid` 委托至 `Inspect` 保持兼容。
    - `TranslationPreviewBuilder.cs`（新增）：生成全曲完整双语对照行（`Translated`/`Missing`/`Context`）、时间戳格式化、覆盖率与缺译索引列表，中文/空行/署名行不计缺译。
  - **桌面运行器与协调器（`LumaLyrics.App`）**：
    - `DesktopAlbumSourceRunner.cs`：新增 `PendingAlbumResume`、`WasStopped`、`CanRetry`、`ActiveOrPendingAlbumName` 与钳位 `Fraction`；仅当 `Total > 0 && Failed == 0 && Completed == Total` 时删除 `album-apply-job.json`，有暂时失败时保留任务以便点击「重试失败」或重启提示续跑；将静默 `Resume()` 改为 `CheckPendingResume` / `ConfirmPendingResume` / `DiscardPendingResume` / `RetryFailed`。
    - `PlaybackAlbumSources.cs`：`ResumeAlbumIfEnabled` 改为仅检测不自动开跑；新增 `ConfirmPendingAlbumResumeAsync`、`DiscardPendingAlbumResume`、`RetryFailedAlbumApplyAsync` 与 `CaptureAlbumOriginalExpectation`。
  - **桌面端 UI 与四语本地化**：
    - `MainWindow.xaml` 与 `MainWindowTranslations.cs`：`AlbumApplyProgressBar` 新增 `AlbumApplyRetryAction` 并展示 `成功 / 受保护跳过 / 未找到 / 暂时失败` 明细与停止态；下方新增 `AlbumResumeBar` 显式提示 24h 内未完成任务（`继续`/`放弃`）与超 24h 过期任务（`关闭`）。
    - `TranslationSearchWindow.cs`：`AlbumSourceUi.Confirm` 在已有运行中/待续跑整专辑任务时显示提示并弹出 `LocalizedMessageBox` 二次覆盖确认；预览区保持窗口内 2 个 `ListBox` 与 1 个只读 `TextBox` 不变，升级为全曲完整双语对照并增加覆盖率、`仅看缺译` 与循环选中 `[缺译]` 的 `下一缺段` 定位。
    - `DialogWindows.cs`：`CandidateWindow` 捕获并传递 `AlbumOriginalExpectation` 至 `ApplyManualLyricsToAlbumAsync`，并将 `coordinator` 传入 `AlbumSourceUi.Confirm`。
    - `src/LumaLyrics.Core/Localization/album-sources.{zh-Hant,en,ja}.json`：检查无键冲突后补齐 26 个新键（复用既有 `关闭`）。
  - **单测与专项 UI 验证**：新增 `tests/LumaLyrics.Infrastructure.Tests/TranslationPreviewBuilderTests.cs`（3 项）；扩展 `AlbumSourceApplyTests.cs`（+3 项：暂时失败与重试计数、`Inspect` 四态、`expected` 并发守卫）；`UiThemeVerification.cs` 向 `VerifyAlbumSourcesAsync` 传入输出目录；扩展 `AlbumSourcesVerification.cs` 覆盖重试、24h 续跑/过期、覆盖确认、`CandidateWindow` 并发拦截、14 行含 2 行缺译的完整双语预览与 820px 窄宽布局及新本地化键。
- **实际验证结果**：
  - Release 构建：`dotnet build LumaLyrics.slnx -c Release --no-restore -p:NuGetAudit=false`（及修复测试夹具后增量构建 `LumaLyrics.App`）**0 警告、0 错误**。
  - 全量单测：`dotnet test LumaLyrics.slnx -c Release --no-build -p:NuGetAudit=false` **1,929/1,929 通过**（Core **582/582**、Infrastructure **1,347/1,347**，0 失败、0 跳过）。
  - 真实桌面 `--verify-album-sources`：退出码 `0`，无 `failure.txt`，**203/203 全部通过**（含 4 语 × 6 主题 × 3 宽度布局及新键零缺失、暂时失败保留与重试恢复、24h 续跑/放弃/过期、覆盖确认取消与确定、`CandidateWindow` 并发原词守卫、14 行完整双语预览/`仅看缺译`/`下一缺段`）。
  - 真实桌面 `--verify-localization`：退出码 `0`，**143/143 全部通过**，`missingKeys: []`。
  - 截图自检：已人工核查 `album-retry-bar.png`、`album-retry-bar-820.png`、`album-resume-bar.png`、`album-resume-bar-820.png`、`translation-preview-full.png` 与 `translation-preview-missing-only.png`，宽/窄窗下按钮、状态条、覆盖率、`仅看缺译` 开关、`下一缺段` 与 `[缺译]` 标注清晰无重叠无截断。
- **未验证范围**：尚未在真实桌面 Apple Music 播放与线上多源限流/断网场景下做人工回归；本批次未重跑完整 `--verify-ui` 与 `--verify-overlay-suite`。

## 2026-12-23 · 桌面端 Batch 3：悬浮歌词路线一 · B（高度圆角缓动、偏移微调面板与短暂器乐段隐藏）

- **改动范围**（直接实施，未调用 Codex，零新增 NuGet 依赖，未改 `src/LumaLyrics.Android/` 与 `Directory.Build.props`）：
  - **共享策略与单测**：新增 `src/LumaLyrics.Infrastructure/OverlayBlankHidePolicy.cs`（`Presets = [0, 5, 8, 10, 15, 30]`、`NormalizeSeconds`、`OverlayBlankHideTracker`）；更新 `SettingsStore.cs`（`OverlayBlankHideSeconds = 10` 及加载规范化）；新增 `tests/LumaLyrics.Infrastructure.Tests/OverlayBlankHideTests.cs`（14 项测试用例）。
  - **四语本地化**：新增 `src/LumaLyrics.Core/Localization/overlay-controls.{zh-Hant,en,ja}.json`（14 个新键，复用既有 `重置`）。
  - **短暂器乐段自动隐藏**：`OverlayWindow.xaml.cs` 新增 `SetBlankHidden` 与统一 `IsSuppressed`（外观编辑期自动覆盖隐藏以便预览，不改变纯音乐标记）；`MainWindow.xaml.cs` 的 `Tick()` 接入 `OverlayBlankHideTracker`；`SettingsWindow.cs` 常规页新增「短暂器乐段隐藏阈值」下拉并持久化。
  - **悬浮工具栏单曲偏移微调**：`OverlayWindow.xaml` 新增 `OffsetToggle`（`&#xE916;`）与默认折叠的 `OffsetPanel`（`-0.5s` / `-0.1s` / 当前读数 / `+0.1s` / `+0.5s` / `重置`）；`OverlayWindow.xaml.cs` 支持可选注入偏移回调并自动随工具栏收起折叠；`MainWindow.xaml.cs` 新增 `GetOverlayOffsetState` / `AdjustOverlayOffset` / `ResetOverlayOffset` 并在 `Update()` 刷新读数。
  - **底板尺寸与圆角连续缓动**：`OverlaySurface.xaml.cs` 在 `FlushText` 中仅测量可见 incoming `TextBlock`（`InvalidateMeasure` 还原脏标记，不干扰 `<Canvas>` 内 `Outgoing*`）并通过 `HeightTransitionRequested` 回调目标高度；`OverlayWindow.xaml.cs` 使用 16ms `DispatcherTimer`（不占用 `CompositionTarget.Rendering` 饿死 `ApplicationIdle`，不挂 WPF `Window.Height` 动画时钟）以三次缓出（`120–180 ms`）同步驱动高度、圆角、`SetWindowRgn`、`backdrop.Refresh()` 与工具栏定位，提供内部 `HeightEasingDisabled` 供纯溢出回归测试使用。
  - **验收与回归入口**：新增 `src/LumaLyrics.App/OverlayEnhancementsVerification.cs`（`--verify-overlay-enhancements`）；在 `UiThemeVerification.cs` 新增聚合全部 8 项悬浮套件的 `--verify-overlay-suite`；在 `OverlayCornerVerification.cs` 将 `CheckPaperContour` 拆分为平滑收缩检查（`shrinkingTransition-*` + `smoothShrinkConverges`）与纯溢出遮罩检查（`overflowSnap-*`，保留 `35c9d95` 原始不变式）。
- **实际验证结果**：
  - Release 构建：`dotnet build LumaLyrics.slnx -c Release --no-restore -p:NuGetAudit=false` **0 警告、0 错误**。
  - 全量单测：`dotnet test LumaLyrics.slnx -c Release --no-build -p:NuGetAudit=false` **1,923/1,923 通过**（Core **582/582**、Infrastructure **1,341/1,341**，0 失败、0 跳过）。
  - 真实桌面 `--verify-overlay-suite`：退出码 `0`，无 `failure.txt`，**410/410 全部通过**（`overlayCorners.` 82/82、`glassVisuals.` 4/4、`overlayMotion.` 16/16、`overlayIsolation.` 156/156、`overlayAdjustments.` 45/45、`overlayTransport.` 77/77、`backdrop.` 4/4、`outline.` 8/8、`overlayOffset.` 8/8、`overlayHeight.` 5/5、`overlayBlankHide.` 5/5）。
  - 真实桌面 `--verify-localization`：退出码 `0`，**143/143 全部通过**。
  - 截图自检：已人工核查 `overlay-toolbar-offset-820.png` 与 `overlay-toolbar-offset-360.png`，宽/窄窗下展开偏移面板布局清晰、无截断无重叠；`overlay-paper-shrinkingTransition-{1,2}.png` 核查圆角对称。
- **未验证范围**：早期两次尝试运行完整 `--verify-ui` 时分别在无关队列夹具（`AppleMusicQueueReader.cs:117` `VirtualizedItem`、`PlaybackSidebarVerification.cs:54` `NullReferenceException`）中断，因此本次未重跑完整 `--verify-ui`；尚未在真实 Apple Music 播放与壁纸切换场景下做人工听音与主观动效体验验证。

## 2026-12-22 · 桌面端 Batch 2：悬浮歌词路线一 · A（Composition 效果管线、字形对比描边与纯透明保护）

- **改动范围**（零新增 NuGet 依赖，未改 `src/LumaLyrics.Android/`、`Directory.Build.props`、`packages.lock.json` 与持久化结构）：
  - `src/LumaLyrics.Infrastructure/OverlayContrast.cs` 与 `tests/LumaLyrics.Infrastructure.Tests/OverlayContrastTests.cs`：保留原有 `UseDarkText`、`Paint` 签名与行为；新增 `RelativeLuminance`、`OverlayTextProtection` 与 `ResolveTextProtection`（覆盖液态玻璃浅/深字描边、自适应深字柔白晕、纯透明/零不透明度静态对比保护、小字次行缩放及其他材质不变）并补 10 项单测。
  - `src/LumaLyrics.App/CompositionBackdropEffects.cs`（新增）、`DesktopGlassHost.cs`、`NativeBackdrop.cs`、`OverlayWindow.xaml.cs`、`GlassMaterialSurface.cs`：零 `unsafe` 托管 CCW 实现 `IGraphicsEffectD2D1Interop` 两级效果链（`GaussianBlur` → `Saturation`），接入 `HostBackdropBrush` 并按材质与 `GlassIntensity` 增量更新参数，异常安全回退原画刷；透出诊断属性并强化 `"liquid"` 边缘高光、内倒角亮环与暗弯月面层次。
  - `src/LumaLyrics.App/ContrastOutlineEffect.cs`（新增）与 `OverlaySurface.xaml.cs`：运行时通过 `d3dcompiler_47.dll!D3DCompile` 编译缓存 `ps_3_0` 字形对比描边着色器（`c4` 物理像素步长、12 方向外圈、6 点内圈与 8 方向柔光晕，预乘 Alpha 合成），在液态玻璃与纯透明/零不透明度模式按每行实际字号、透明度、CJK 标识与 DPI 挂载并保留原有 8 个 `TextBlock` 布局，同步调整预览模糊半径。
  - `src/LumaLyrics.App/OverlayBackdropVerification.cs`（新增）与 `UiThemeVerification.cs`：注册 `--verify-overlay-backdrop` 离线验收并导出 5 张实景对比截图。
- **实际验证结果**：
  - Release 构建：`dotnet build LumaLyrics.slnx -c Release --no-restore -p:NuGetAudit=false` **0 警告、0 错误**。
  - 全量单测：`dotnet test LumaLyrics.slnx -c Release --no-build -p:NuGetAudit=false` **1,909/1,909 通过**（Core **582/582**、Infrastructure **1,327/1,327**，0 失败、0 跳过）。
  - 真实桌面 DWM `--verify-overlay-backdrop`：退出码 `0`，**12/12 全部通过**（`backdrop.foregroundOnlyCaptures=[]`，`effectError=null`，`outline.compileError=null`；Liquid `Blur=7.42` / `Saturation=1.34` / `varianceRatio=0.0475` / `cornerDelta=0`；Frost `Blur=21.36` / `Saturation=1.0624` / `varianceRatio=0.00039` / `cornerDelta=0`；纯透明 `transparentSampleDelta=0`、`transparentDarkEdgePixels=5310`；5 张截图均人工核查清晰无黑边/方角/裁切）。
  - 真实桌面完整 `--verify-ui`：退出码 `0`，无 `failure.txt`，**1,943/1,943 全部通过**（`overlayCorners.liquid` 31/31、`overlayCorners.frost` 31/31、`overlayAdjustments.*` 45/45、`glassVisuals.*` 4/4）。
- **未验证范围**：尚未在真实桌面 Apple Music 播放视频／网页／浅色与深色壁纸切换场景下做长时间功耗与高刷新率拖动主观观感实测；尚未打包安装器。

## 2026-12-22 · 桌面端 Batch 1：对齐 1.4.0 基线、拆分 Windows 文档、补齐分发隐私校验与解锁桌面 UI 回归

- **改动范围**：
  - `Directory.Build.props`：`<Version>` 由 `1.3.0` 对齐为 `1.4.0`（与本地已打标签的 `v1.4.0@87117a4` 一致，后续批次收尾时统一升 `1.5.0`）。
  - `README.Windows.md`（新增）与 `scripts/publish-ui.ps1`：保留根目录 `README.md` 给 Android 端，新增独立 Windows 说明（去除宣传标语，补充 1.4.0 之后已同步能力说明，并明确永久排除 Apple Music API 完整模式）；`publish-ui.ps1` 打包时将 `README.Windows.md` 复制为发行包内的 `README.md`，核对 36 条本地链接及脚本中 85 项 `docs/...` 路径全部存在。
  - `docs/release-notes.md`：顶部补回 `# 1.4.0 正式版 · 2026-12-07` 条目，与当前桌面版本基线对齐。
  - `scripts/verify-distribution.ps1` 与 `scripts/test-distribution.ps1`：`$privateName` 新增拦截 `pending-individual-overrides.json`、`album-apply-job.json` 及两者带 GUID 后缀的 `.tmp` / `.part` 文件，并补充 4 条测试用例。
- **实际验证结果**：
  - 分发隐私校验：`scripts/test-distribution.ps1` 退出码 `0`（2 项合法软件夹具 + 80 项私有文件用例通过）。
  - 构建与版本号：`dotnet restore --locked-mode` 与 `dotnet build -c Release --no-restore -p:NuGetAudit=false` **0 警告、0 错误**，`src/LumaLyrics.App/bin/Release/net10.0-windows10.0.19041.0/LumaLyrics.dll` 文件版本确认为 `1.4.0.0`。
  - 全量单测：`dotnet test -c Release --no-build -p:NuGetAudit=false` **1,899/1,899 通过**（Core **582/582**、Infrastructure **1,317/1,317**，0 失败、0 跳过）。
  - 解锁桌面完整 `--verify-ui`（隔离 `--data-dir`，无 `failure.txt`）：
    - 首轮（`16:07:06`）：退出码 `0`，**1,942/1,943** 通过，唯一失败 `overlayCorners.frost.doesNotActivate`（同期 `liquid`、`frost-roundtrip`、`frost.fadeDoesNotActivate` 均为 `True`）。
    - 复跑（`16:12:09`）：退出码 `0`，**1,938/1,943** 通过，首轮失败项已通过，本次失败为 4 项 `fontPreview.*` 与 `nativeSurface.excessiveSurfaceFailsClosed`；两次失败项零重叠、并集覆盖 **1,943/1,943**，确认 12 月 20 日锁屏环境下的 64 项异常已恢复，偶发失败源于交互式桌面焦点/悬停干扰（本批未修改任何 C# 应用逻辑）。
- **未验证范围**：未连接真实桌面 Apple Music 实时媒体会话与线上接口做人工听音回归，也未实际执行完整便携包/安装器打包。

## 2026-12-20 · 桌面端同步 Android 近期跨平台更新（v1.3.25 / v1.3.31–v1.3.36）

- **共享编排层（`src/LumaLyrics.Infrastructure/`）**：新增 `AnchoredAlbumLookup.cs`、`CommunityTranslationService.cs`（四阶段准备、AMLL/QQ/酷狗回退、平台机翻与 Argos 升级、仅 `previousLookup.Count > 0` 且无任何译文时允许替换自动原词、手动搜译文与成对切换守卫）、`AlbumOperationCoordinator.cs`（外层 `OperationGate` → 内层 `AlbumSourceApplier.Coordinator` 两层零重入锁序、三态持久待补偿队列 `pending-individual-overrides.json`、跨库备份互斥、24h TTL 与 `JobInstanceId` 防误删任务持久化）；扩展 `PairedLyricsCommit.cs`（`SaveManualPair` 校验 `expectedLibrary` 与 `string? expectedBindingId`）、`TranslationRepository.cs`（`SaveManualSelectionChecked`、`RequeueMachineTranslations`）、`TranslationWorkflow.cs`（`OriginalReplaced` 与预期绑定校验）、`TranslationPreparation.cs`（社区服务、专辑偏好与互斥注入）、`LibraryPrefetcher.cs`（`albumPreferenceLookup` 优先查询钩子）。未升级 SQLite 版本（`lyrics.db=5`、`translations.db=2`、`PolicyVersion=37`），未修改 `ResilientLyricsProvider` 默认构造参数（`preferNetEase: false, community: null`）与 `src/LumaLyrics.Android/`。
- **桌面端运行时接入（`src/LumaLyrics.App/`）**：新增 `DesktopAlbumSourceRunner.cs`（前台礼让与提交有效性分离、进度与停止、24h 续跑、退出保留任务）、`PlaybackAlbumSources.cs`（专辑种子提交、异步单飞偏好缓存、单曲覆盖保护与双锁备份）；更新 `PlaybackCoordinator.cs`（默认网易云优先 + 个人厂牌 + 锚点专辑 + QQ 自动原词兜底、幂等前台引用计数、缓存文件名按来源规范化、关闭联网取消后台网络任务、自有资源释放）、`PlaybackLibraryManualLyrics.cs`（`ResilientLyricsProvider` 四参分派与批量纯音乐单事务登记覆盖）、`PlaybackLibraryWorkspace.cs`（Pass 1 `PreferredProvider: null` 守卫、共享数据库锁、社区译文与原词替换后重读）、`PlaybackManualLyricTiming.cs`、`PlaybackTranslations.cs`（统一原词后自动译文调度、手动搜译文与成对切换 API）、`PlaybackTranslationJobs.cs`（批量修订号刷新与三项写入代理）、`TranslationJobListPanel.cs`（三项写入改走协调器并新增右键「手动搜译文…」）、`PersonalLibraryPanel.cs` 与 `SettingsWindow.cs`（双锁备份导出，保留 4 个导出/恢复按钮）。
- **桌面端 UI、四语本地化与专项验收**：修改 `MainWindow.xaml`、`MainWindow.xaml.cs`、`MainWindowTranslations.cs`（`LyricContent` 顶栏右侧新增「搜译文」，Row 1 新增默认折叠的 `AlbumPreferenceBar` 与 `AlbumApplyProgressBar`，原歌词区整体移至 Row 2，不改动 `PlaybackFooter`）；扩展 `DialogWindows.cs`（`CandidateWindow` 来源筛选 `ComboBox`、专辑偏好条与「应用到整张专辑…」，保留单 `ListBox` 与单只读 `TextBox`）；新增 `TranslationSearchWindow.cs`（双分区候选、双语预览、单曲保存与整专辑应用）；修改 `LibraryPanel.cs`（总览页新增「专辑来源偏好」卡片与超 20 条折叠 `Expander`，维持 4 个 Tab）；新增 `src/LumaLyrics.Core/Localization/album-sources.{zh-Hant,en,ja}.json`（各 56 项，占位符一致）；新增离线确定性验收 `AlbumSourcesVerification.cs`（注册 `--verify-album-sources`）并从 `LocalizationVerification.cs` 抽出共享 `LabelsFit`，`UiThemeVerification.cs` 保留原生抓屏异常记录并在末位抛 `AggregateException`。
- **单测、构建与 `--verify-ui` 实测结果**：
  - 构建：`./scripts/build.ps1`（`NuGetAudit=false`）**0 警告、0 错误**。
  - 全量单测：`./.tools/dotnet/dotnet.exe test LumaLyrics.slnx -c Release -p:NuGetAudit=false` **1,899/1,899 通过**（Core **582/582**、Infrastructure **1,317/1,317**，含新增 `DesktopSyncOrchestrationTests.cs` 20 项，0 失败、0 跳过）。
  - 独立 `--verify-ui` 专项（`dotnet exec`，各自隔离目录）：`--verify-album-sources` **185/185**（含 4 语 × 6 主题 × 3 宽度 = 72 组双状态栏布局、`LabelsFit`、`AuditButtonBounds` 与零缺失键）、`--verify-manual-lyrics` **42/42**、`--verify-library-manual-lyrics` **27/27**、`--verify-batch-lyrics` **16/16**、`--verify-translations` **145/145**、`--verify-localization` **143/143**、`--verify-lyric-timing` **40/40**、`--verify-lyric-acquisition` **67/67**，全部退出码 0 且无 `failure.txt`。
  - 默认完整 `--verify-ui`（02:55 无人值守/锁屏环境）：**1,868/1,932** 通过，64 项失败（`failure.txt` 记录 `OverlayCornerVerification.cs:28`、`GlassVisualVerification.cs:41` 的 `Graphics.CopyFromScreen` Win32 错误 6「句柄无效」；其余为控件动画 46、导航交互 7、当前歌词颜色 3、托盘注册恢复 3、悬浮歌词过渡 2 与原生歌曲操作就绪时序 1），均须在已解锁桌面会话下复测；另未在真实桌面 Apple Music 实时媒体会话与线上接口做人工听音回归。

## 2026-12-07 · 更新桌面端 README 并补充 Android 独立仓库入口

- 在 `README.md` 顶部导航与「下载与安装」后新增独立仓库 [jackie9449/LumaLyrics-Android](https://github.com/jackie9449/LumaLyrics-Android)（最新 `v1.3.16`）入口与桌面备份导入说明，同时修正 `1.2.0` 列表断行并清理文末重复的 Argos 离线翻译段落。
- 仅修改文档，无源码与分发二进制改动。

## 2026-12-07 · 发布 LumaLyrics 1.4.0 正式版

- 基于 `486296c`（自 `v1.3.0` 起共 42 个纯桌面端与共享核心提交），将桌面端产品版本升为 `1.4.0`（`Directory.Build.props`），同步更新 `README.md` 下载入口与 `docs/release-notes.md`，延续 Windows x64 安装版与便携版分发并保持个人资料目录独立。
- 在独立 `release-1.4.0` worktree 内使用仓库自带 `.NET 10.0.402` SDK 执行锁定还原、Release 构建与全量单元测试：`build -c Release --no-restore -p:NuGetAudit=false` 通过（0 警告、0 错误）；`test -c Release --no-build --no-restore -p:NuGetAudit=false` 通过 Core 493/493、Infrastructure 1,005/1,005，合计 1,498/1,498 全部通过（0 失败、0 跳过）。
- 随后在该已定稿源码树上执行 `scripts/publish.ps1`、`scripts/publish-installer.ps1` 与 `scripts/verify-release.ps1` 生成并校验便携版 ZIP 与安装程序；本轮发布准备未重复运行隔离 UI 专项与实机 Apple Music 同步。

## 2026-12-03 · 移除冷启动及常规读取路径的整文件 SHA-256 防御性校验

- **封面冷启动与读路径去全文件读盘与哈希**：在 `ImageDimensions` 新增仅读取 PNG 头尾块与 JPEG 标记头尾段的快速校验入口 `ReadHeader` 与 `ReadFileHeader`（不扫描整张图片数据，继续拦截截断、尾部破坏及非图片字节）；`ArtworkCache` 在 `ArtworkImages` 表新增 `FileLength` 列并兼容迁移旧库（`Save()` 继续写入 `Hash` 与 `FileLength` 供个人备份校验使用），`Read()` 改用长度匹配与 `ReadHeader` 校验并移除 `SHA256.HashData`；`MusicLibraryArtworkCatalog` 在只读打开旧库时按 `PRAGMA table_info(ArtworkImages)` 自适应读取 `FileLength`，`Verify()` 改用 `FileLength` 与 `ReadFileHeader` 流式头尾校验，不再执行 `File.ReadAllBytes` 与 `SHA256.HashData`；`VerifiedImageCache` 键中同步移除 `ExpectedHash`（短 URL/路径字符串生成 `ImageKey` 保留）。
- **资料库读取去整文件哈希**：`AppleMusicLibraryReader.Parse()` 与 `Read()` 移除对整个 `Library.musicdb` 字节数组的 `SHA256.HashData` 计算，改用文件长度及时间戳标识填充 `LibrarySnapshot.SourceHash`。
- **补充测试与验证**：在 `ArtworkTests` 与 `MusicLibraryArtworkTests` 补充 `ReadHeader`/`ReadFileHeader`（含 EXIF 段 JPEG、PNG、截断与尾部损坏）及旧版无 `FileLength` 列 `artwork.db` 只读浏览与可写迁移测试。
- **验证结果**：`./.tools/dotnet/dotnet.exe test LumaLyrics.slnx -c Release` 通过 Core 493/493、Infrastructure 1,005/1,005，共 1,498 项全部通过（0 失败、0 跳过；NuGet 漏洞数据源不可达产生 `NU1900` 警告）；Release 构建 0 警告、0 错误；通过 `.NET` 宿主与临时 `--data-dir` 运行隔离 `--verify-ui` 复测：`--verify-library-browser` 108/108、`--verify-runtime-performance` 62/62 全部通过。个人备份封面篡改校验、实机 Apple Music 同步及其余 UI 专项沿用上轮范围，本次未重复实测。

## 2026-12-01 · 全链路运行效率优化（三批：I/O 哈希缓存、后台轮询去重与稳态渲染减负）

- **P0（消除全库 SHA-256 重算与重复读盘）**：新增进程内有界 `VerifiedImageCache`（上限 4,096 条，按路径、大小、修改时间、预期哈希及尺寸键控），`MusicLibraryArtworkCatalog` 命中即跳过 `File.ReadAllBytes` 与 SHA-256 重算，`ArtworkCache.Read` 命中跳过尺寸解析与哈希重算，`ArtworkCache` 复用初始化标记与批量 `Sync` 预备命令；`AppleMusicLibraryReader.Read` 按路径/长度/修改时间复用最多 4 份 `Library.musicdb` 解析快照；`PlaybackQueueSidebar` 与 `MusicLibraryArtworkRefresh` 仅在总数/已缓存/高清数/运行态变化时触发刷新，忽略纯提示文案变化；`Track.Fingerprint` 按实例懒缓存并保留记录值相等与 `with` 语义；`PersonalLibrarySnapshot.Export` 改用指纹字典索引绑定匹配。
- **P1（后台监控移出 UI 线程与轮询/写入去重）**：`PlaybackCoordinator` 每 2 秒外部进度与数据库监控移至后台线程，先比对 JSON 与 SQLite 主库/WAL 文件戳及运行锁状态，仅在实质变化或 5 分钟扫描到期时调度 UI，并仅在可见状态变更时触发 `Updated`；`GsmtcPlaybackSource.Publish` 对重复媒体快照去重（保留 `Latest` 最新采样供原生确认使用，并适配 `PlaybackClockVerification`）；`PlaybackTranslations` 按当前 `LyricsDocument` 复用文档哈希与中文判定；`LyricsRepository.FindCore` 仅在缺失或时长差超过 `0.001ms` 时写盘，`SyncLibrary` 与 `TranslationRepository.Sync` 复用预备命令。
- **P2（30Hz 主循环减负、异步像素采样与渲染分配优化）**：`MainWindow.Tick` 仅在整秒或编辑/切窗时格式化 `vm.Time`，播放中按 `100ms` 步进阈值更新 `vm.Position`（主窗隐藏/最小化时跳过进度与状态文案更新，保持悬浮歌词与暂停淡出）；`OverlayWindow` 液态玻璃自适应对比度采样间隔从 `400ms` 调至 `1000ms` 并改用 `OverlayAmbientContrast.Brightness(Rectangle, ...)` 移至后台线程执行；`LyricFontRenderer` 缓存分段 `FontFamily` 并跳过空行排版，`OverlaySurface` 跳过空离场行字体更新，`GlassMaterialSurface` 预冻结非指针相关光学画刷/画笔，`ThemeBackdrop` 循环外复用 `Pen`。
- **验证结果**：仓库自带 SDK 运行 `build -c Release --no-restore` 0 警告、0 错误；`test -c Release --no-build` 通过 Core 493/493、Infrastructure 1,002/1,002，共 1,495 项全部通过（0 失败、0 跳过，含新增指纹值语义、封面篡改失效及只读查词不写库验证）。隔离 `--verify-ui` 专项结果：`--verify-runtime-performance` 62/62、`--verify-playback-clock` 15/15、`--verify-library-browser` 108/108、`--verify-overlay-motion` 16/16、`--verify-translations` 145/145 全部通过；`--verify-language-fonts` 207/208 通过（仅 `languageMenu.keyboardMovesFocus` 因非激活后台测试窗未获键盘焦点未通过）；`--verify-playback-sidebar` 182/183 通过（单跑复验相同，仅 `handoff.songMetadataDoesNotImplyActionIsReady` 因未改动的 UIA 共享计时器夹具时序门槛未通过）；`--verify-glass-materials` 在 `GlassVisualVerification` 调用 `Graphics.CopyFromScreen` 时因当前非交互式桌面会话返回 `Win32Exception (6): 句柄无效`。真实 Apple Music 播放现场 CPU/内存 Profiler 采样仍待后续实机观察。

## 2026-12-01 · 界面样式补齐、首句歌词过渡、主题动效节奏与矢量图标统一

- 补齐样式与主题缺口：在 `ThemeManager` 新增按主题深浅区分且不参与换色动画的 `ErrorBrush`（深色 `#FF8A80` / 浅色 `#B3261E`），将 `AppearanceEditor` 校验提示改绑 `ErrorBrush` 并为 20×20 选色块启用 `ThemeIdentity.SuppressChrome` 与 `5px` 反馈圆角；`MainWindowTheme` 中「雾白」主题歌词面板阴影色改为读取 `ThemeManager.Current.Muted`；`ApplicationStyles.xaml` 新增隐式 `Expander` 样式与 `ControlTemplate`，接入 `AppMotion` 状态层与可旋转矢量展开箭头。
- 修复主窗口首句歌词切入动画：重构 `MainWindow.StyleLyricLines` 增加 `boundaryTransition` 标记，`Tick()` 在 `-1 -> 0` 与 `0 -> -1` 边界切换时仅动画化受影响行并释放时钟，同时保留主题切换、封面换色与窗口尺寸变化时的全量重排样式刷新。
- 清理渲染与动画冗余：移除 `AppMotion.Feedback` 中恒为 0 的 `TranslateTransform` 与无操作平滑调用（无原始变换时直接挂载 `ScaleTransform`）；将 `OverlaySurface` 的 `BlurEffect` 与预览透明度计算收敛至 `UpdatePreviewBackdrop()`，仅在预览场景启用玻璃模糊时创建/复用效果，真实悬浮窗保持 `Effect=null`。
- 分化主题动效节奏并统一主应用矢量图标：在 `AppMotion.ProfileFor` 为 6 套应用主题配置区分化的反馈、按下与入场时长/位移（115–190ms / 55–85ms / 150–270ms）；新增 `VectorIconConverter`（`VectorIcons.cs`）与 4 套矢量模板，将主窗口标题栏、主/库/专辑/队列播控及 `ComboBox` 下拉箭头统一替换为矢量 `Path` 渲染（保留原有 `Content` 文本与 `PlayGlyph` 语义；悬浮歌词独立样式未改）。
- 同步补充 `RuntimePerformanceVerification` 首句边界过渡校验与 `ApplicationDesignVerification` 的 `ErrorBrush`、`ProfileFor` 及 `Expander` 检查，并将 `AlbumPlaybackVerification.Search` 改为等待 `IsFiltering` 结束以避免固定 200ms 延迟竞态。
- Release 构建 0 警告、0 错误；单元测试通过 Core 492/492、Infrastructure 999/999，共 1,491 项（0 失败、0 跳过）。隔离 `--verify-ui` 专项结果：`--verify-control-rendering` 328/328、`--verify-runtime-performance` 62/62（含 `firstLineBoundaryAnimatesAndSettles`）、`--verify-lyric-timing` 40/40、`--verify-overlay-transport` 101/101、`--verify-library-browser` 108/108；`--verify-application-design` 共 352 项布尔检查中 299 项通过（全部 `design.*`、`errorBrush`、`expander.*` 及 `motion.studio/bauhaus.distinctFromLiquid` 通过，其余 53 项为既有固定延迟 `AppMotion` 动画/焦点时序基线未通过）。目视抽查 `interaction-liquid.png`、`application-liquid.png`、`application-bauhaus.png`、`appearance-bauhaus-1040.png`、`timing-review-studio.png`、`music-library-liquid.png` 与 `albums-bauhaus.png` 渲染正常。真实 Apple Music 播放同步与实机窗口原生交互未在本次测试覆盖。

## 2026-12-01 · 歌曲列表批量标记纯音乐

- 歌曲列表用 Ctrl 点击增减选择，用 Shift 点击选择连续范围。右键已选行可用「将所选 N 首标记为纯音乐」处理选中且尚未标记的录音。右键未选行时只处理该行，原选择保留。当前播放的录音标记后立即清空歌词。
- 批量保存先核对全部资料库成员及其原词绑定，再在同一 SQLite 事务中为同一录音建立一个手动绑定，并清除对应的失败、重试时间和详情。任一成员或绑定已变化时整批拒绝。`PolicyVersion` 为 35。
- 使用仓库自带的 .NET SDK，在验证进程设置 `NuGetAudit=false`。`scripts/build.ps1` 的 Release 构建 0 警告、0 错误。`scripts/test.ps1` 通过 Core 492/492、Infrastructure 999/999，共 1,491 项，0 失败、0 跳过。
- 通过 .NET 宿主运行隔离 WPF，`--verify-library-manual-lyrics` 27/27、`--verify-lyric-acquisition` 67/67、`--verify-batch-lyrics` 16/16、`--verify-translations` 145/145。`--verify-localization` 在 zh-Hans、zh-Hant、en、ja 各通过 143/143，缺失键均为 0。8 次运行均退出 0，临时数据目录已清理。手动标记检查使用 WPF 路由事件验证左右键事件路由，并通过 Extended 键盘事件验证 Ctrl 增减和 Shift 范围选择。原生桌面鼠标输入和真实 Apple Music 播放同步未验证。改动留在工作树供审阅。

## 2026-12-01 · 核对纯音乐录音的部分艺人署名（策略 35）

- 离线审查覆盖 151 条唯一录音，其中 62 条有完整来源响应。确认 4 条录音受到同一署名判定限制，其余 147 条缺少可安全采用的证据、存在人声或版本冲突、时间轴不足，或已能通过原策略。逐曲证据保存在软件目录之外。
- 网易云仅列发行主艺人、Apple 多列一位艺人时，先完成常规及补充查词。新规则要求 Apple 美国和日本目录指向同一发行，网易云完整曲数、碟号曲序、曲名、录音版本及逐曲时长相符。至少三首时长可区分的曲目须重复呈现同一署名差异，目标曲目的时长差须在 1 毫秒内。目标曲目须有完整纯音乐声明，符合录音条件的人声候选仍会阻止采用。
- 先以合成数据复现策略 34 的拒绝。新增 19 个用例，涵盖三首合成目标曲目、缺失或冲突的目录证据、未收录、仅有来源标志，以及常规和补充查询发现人声文本。策略 34 的旧失败可重新排队，已保存手动绑定继续保留。
- Release 含 Probe 构建 0 警告、0 错误。Core 488/488、Infrastructure 994/994，均无失败或跳过。隔离 WPF 歌词获取 67/67、批量歌词 16/16、译文 145/145，均退出 0。验证构建使用进程级 `NuGetAudit=false`。
- 在 3,116 首录音的隔离副本上用 `--prefetch --drain` 联网复测，重新评估了 404 个排队项。`Cached` 从 2,270 增至 2,272，其中 `Synced` 从 1,607 增至 1,608（LRCLIB），`Instrumental` 从 663 增至 664（网易云，已核对发行证据）。按上游 ID 回查了两条新增绑定，均相符，误配 0 条。24 条 `Manual` 绑定及偏移均无变化。复测后 `StaticBound` 72、`Missing` 420、`Incomplete`（未绑定）328、`Errors` 0、`Pending` 0，仍有 8 条纯音乐部分艺人署名警告。实际 Apple Music 播放同步尚未验证。

## 2026-12-01 · 手动标记与自动确认纯音乐（策略 34）

- 批量歌词的歌曲右键菜单新增「标记为纯音乐」。保存前复核资料库成员和原词绑定，仅修改目标录音，保留当前多选。播放中的目标录音立即清空歌词。音乐库显示「纯音乐」，进度仍计入手动保留。
- 网易云以完整纯音乐声明或有效的 `nolyric: true` 确认纯音乐。常规查词结束后，明确的录音标题版本标记可作为补充证据，符合录音条件的人声候选会阻止采用。回读时核对证据，个人备份保留手动绑定和自动识别来源。
- Release 构建 0 警告、0 错误。Core 488/488、Infrastructure 974/974，均无失败或跳过。首次构建出现 8 条 NU1900，最终构建和测试仅在当前验证进程内设置 `NuGetAudit=false`，沿用锁定包，还原时未执行联网漏洞审计。
- 隔离 WPF 验证均退出 0。批量手动查词与纯音乐标记 18/18，歌词获取 67/67，批量歌词 16/16，译文 145/145，界面语言 zh-Hans、zh-Hant、en、ja 各 143/143，缺少的本地化键均为 0。隔离桌面通过 WPF 路由事件验证右键按下及菜单动作，原生鼠标输入和实际 Apple Music 同步留待确认。

## 2026-12-01 · 核对地区目录沿用的原发行专辑名（策略 33）

- Apple 地区目录采用本地专辑名时，网易云可按原发行专辑名查找同一发行。核对发行艺人、七天内的发行日期、至少五首且数量一致的完整曲目、碟号曲序、曲名和逐曲时长。回读缓存时分别核对原发行专辑名与地区目录专辑名。
- 合成用例覆盖原发行名匹配、日期不符、曲序颠倒、曲名不一致及缓存专辑名被篡改。策略 32 的旧失败仅重新排队一次，保留已有手动绑定。
- Release 构建退出码 0，5 条 NU1900 警告（无法访问 NuGet 漏洞数据源），0 错误。Core 433/433、Infrastructure 957/957，均无失败或跳过。隔离 WPF 歌词获取 66/66、批量查词 16/16、译文 145/145，均退出 0。实际 Apple Music 同步尚未验证。

## 2026-12-01 · 核对数字发行名称和同一录音的自翻唱标注（策略 32）

- 当另一目录在同名发行末尾加「配信盤」时，核对发行艺人、接近的发行日期、完整曲序、曲名和精确逐曲时长。完整曲目不一致时仍拒绝。自翻唱条目缺词时，仅在不同来源 ID 的文件摘要、大小、码率和精确时长均一致后，允许同艺人、同曲目的另一条目补词。
- 在实际 20 曲数字发行中，两目录曲序与曲名一致，逐曲时长差最大 1 毫秒。隔离副本重跑 17 首缺词录音，程序自动补回 8 首，逐首回查原文及时间标签一致。其中 1 首额外核对了数字发行与另一条目的音频文件证明。25 项手动绑定及偏移保持一致。
- Release 构建 0 警告、0 错误。Core 433/433、Infrastructure 952/952。隔离 WPF 歌词获取 66/66、批量查词 16/16、译文 145/145。审计与歌词均留在软件之外。

## 2026-12-01 · 区分同长人声版和伴奏版（策略 31）

- 当罗马字 EP 在日本目录采用不同 ID 和原文专辑名，且含有明确标记的同长人声和伴奏曲目时，通过同一发行艺人 ID 查找当地发行。只接受同日同曲数、完整编号、精确逐曲时长和相同伴奏标记的唯一发行。时长和伴奏标记均相同的多个候选仍拒绝。
- 隔离副本重跑整张六曲 EP，程序为三首有声录音找回动态原词，为三首明确伴奏录音确认纯音乐。独立回查六个来源，其中三首原文和时间标签相符，三首来源纯音乐标记相符。25 条手动绑定和偏移逐项核对一致。
- Release 构建 0 警告、0 错误。Core 433/433、Infrastructure 940/940。隔离 WPF 歌词获取 66/66、批量查词 16/16、译文 145/145。全库复查仍进行中，个人原词与日志均留在软件目录之外。

## 2026-12-01 · 核对组曲标题中的分段编号（策略 30）

- 同一张发行中，两边的艺人、主标题和每个分段名称一致，且时长差不超过 1 秒时，可对照有无 A/B 等连续编号的标题。顺序不同、分段缺漏或录音版本冲突仍拒绝采用。
- 在策略 29 的隔离副本上用实际批量查词入口复测。程序自动将一首静态原词升级为动态原词。按来源 ID 回查原文和 80 个时间标签均一致。原先查到的另一来源时间轴超出实际录音长度，继续被拒绝。
- Release 构建 0 警告、0 错误。Core 433/433、Infrastructure 931/931。隔离 WPF 歌词获取 66/66、批量查词 16/16、译文 145/145。全库复查仍在进行，正式个人资料库未写入。

## 2026-12-01 · 读取冒号分隔的 LRC 毫秒（策略 29）

- 已核实同一现场录音的来源使用 `[分:秒:三位毫秒]`。旧解析器将 56 条标签全判无效。新解析器按原数值读取三位毫秒，保留原始内容、偏移、空白时间段和同一时刻的分组。三段标签的最后一段仅两位时继续按不明确格式处理。
- 用程序的批量查词入口专项复测，原有静态歌词自动升级为动态。按实际来源 ID 回查确认原文相同，解析了全部 56 条时间标签并保留 55 个时间分组。Release 构建 0 警告、0 错误。Core 423/423、Infrastructure 930/930。隔离 WPF 歌词获取 66/66、批量查词 16/16、译文 145/145。

## 2026-12-01 · 核对音乐剧原声的演员团体署名（策略 28）

- 同一中文原声在两边显示不同的群星署名时，核对发行日期、完整碟号与曲序、每首曲名和时长，并用两首署名不同且各自匹配的具名演员录音确认阵容。只将与该制作名称相符的「演员团队」和「团队」作为可核对的团体写法，继续拒绝演员名单不齐或有出入的目标。
- 从策略 27 专项结果重跑同张原声的 11 首缺词曲目，程序新增 8 首网易云动态原词，另 3 首仍缺动态原词。按保存的来源 ID 逐首回查，8 首正文和时间标签相符。Release 构建 0 警告、0 错误。Core 422/422、Infrastructure 929/929。隔离 WPF 歌词获取 66/66、批量查词 16/16、译文 145/145。
- 第二批抽查完整核对 100 首。13 首找到对应录音的动态原词，46 首查到对应录音但仅静态或未提供原词，21 首有纯音乐证据，16 首候选为不同录音或身份待确认，4 首需继续核对正文或时间轴。两轮样本互不重叠。实测发现一处 LRC 毫秒分隔符问题和一处同音频不同文本版本标记问题，继续处理。真实记录和歌词只留在软件目录之外。

## 2026-12-01 · 核对分开显示的客席歌手署名（策略 27）

- 处理 Apple 在曲名写客席歌手、网易云只列客席歌手或同时列团体的发行。先核对整张发行的完整曲序、曲名、逐曲时长、主发行艺人和日期。只在目标曲目能核对客席署名与唯一位置时采用。另一地区沿用英文名时，优先核对可确认的日本发行，读取当地曲名和艺人署名。
- 隔离副本从策略 26 全库结果专项重跑两首，程序均取得动态原词。两首已按来源 ID 复核正文及全部时间标签。主资料库与个人歌词数据库散列相符。Release 构建 0 警告、0 错误。Core 422/422、Infrastructure 918/918。隔离 WPF 歌词获取 66/66、批量查词 16/16、译文 145/145。
- 已从策略 26 的 862 首未齐曲目中、排除首轮已抽查的录音，再分层抽取 100 首，覆盖 60 张专辑。两个来源的逐曲核对及最新批量复查继续进行。

## 2026-12-01 · 策略 23 与 26 全库复查结果

- 同一份 3,116 首 Apple Music 资料库成员快照，策略 23 与 26 分别完成 902 首和 886 首程序批量查词。复查后有 1,581 首自动动态、19 首手动动态、654 首已确认纯音乐、74 首仅静态和 788 首暂无可用原词。相对抽查前的基线自动动态增加 66 首。首轮抽查有可靠动态来源的 22 首中，14 首已在全库复查中自动取得，随后策略 27 专项再取得 2 首。
- 两轮全库复查相对现场专项新增的 31 首动态、9 首纯音乐和 4 首静态均按保存的来源 ID 回查，正文、时间标签或纯音乐标记相符。25 条手动绑定及其偏移逐项一致，正式个人歌词数据库散列与起点相符。已查来源返回对应录音却缺少原词的 181 首，继续保留缺词状态。

## 2026-12-01 · 用已核对的双语发行名查找当地版本（策略 26）

- 接受另一地区正式发行名中明确列出的原文和拉丁文字名称。地区 ID 不同时，核对 Apple 发行艺人 ID、日期、完整曲序和每首精确时长。存在同长曲目时，仍需至少五个不同的时长，并只查找可以独立确认的目标曲目。
- 来源仅列原文发行名时，核对正式表头和曲目记录中的名称、发行艺人、日期、完整曲序、曲名与逐曲时长，再选择歌词。缓存回读保留两地 Apple ID 和核对证据。测试覆盖错误别名、发行类别冲突、日期、曲序、不同曲名和缓存中的同长目标。
- 隔离副本重跑五首，程序补回两首，来源 ID、原文和时间标签都通过复查。其余三首仍待对应发行或录音确认。累计专项结果为 1,559 首自动动态、19 首手动动态、645 首纯音乐、72 首静态和 821 首暂无动态原词。25 条手动绑定及偏移逐项与基线一致，正式个人歌词数据库散列相符。全库联网复查仍在运行。
- Release 构建 0 警告、0 错误。Core 422/422、Infrastructure 908/908。隔离 WPF 歌词获取 66/66、批量查词 16/16、译文 145/145。真实曲目、来源响应和个人结果均存放在软件之外。

## 2026-12-01 · 按曲名区分时长接近的现场录音（策略 25）

- 核对通过的完整现场发行内，时长接近时补查两个目录中的曲名。目标曲名需在这组曲目的两边都可独立区分。仍核对完整曲序、发行日期、时长和具名卡司，回读还会验证同组曲名记录是否齐全。已有策略 23 证据继续有效。
- 在隔离副本重跑现场发行剩余 10 首，程序补回 6 首动态原词，逐首回查同一来源的正文和时间标签均相符。4 首剩余问题涉及目录曲名、无原词或时间标签与正文质量。合并专项结果为 1,557 首自动动态、19 首手动动态、645 首纯音乐、72 首静态和 823 首暂无动态原词，策略 23 发起的全库复查仍在运行。
- Release 构建 0 警告、0 错误。Core 422/422、Infrastructure 898/898。隔离 WPF 歌词获取 66/66、批量查词 16/16、译文 145/145。策略 24 已生成独立本地预览，通过分发边界检查，并用中文启动器通过批量查词 16/16 项。相关个人资料与来源响应均留在软件之外。

## 2026-12-01 · 用完整曲序核对地区曲名和 EP 后缀（策略 24）

- 从 938 首缺动态原词的当前库成员分层抽查 100 首，用 LRCLIB、网易云和可确认的发行资料逐首核对。22 首找到对应录音的动态原词，41 首找到对应录音但查询来源仅有静态文字或无原词，20 首有纯音乐证据，14 首的结果是其他录音或录音身份待确认，3 首的时间轴或正文尚待核实。抽样用于排查漏配，未将比例外推到全库。
- 支持核对一个目录显示 EP 后缀而另一个目录省略的发行，明确标记为 Single 的冲突仍拒绝。EP 的旧目录可能返回重复编号，改用有明确编号的目录。已确认同一 Apple 发行 ID、相同曲目位置和相同时长的另一地区曲名可参加跨文字比较，仍要求整张发行的曲序、时长和发行艺人。
- 在当前资料库副本重跑两首代表录音。程序把一首已有静态原词的歌升级为动态，按来源 ID 回查正文和 24 个时间标签皆一致。另一首仍保留静态。合并前轮现场卡司结果已核对 1,551 首自动动态、19 首手动动态、645 首纯音乐、75 首静态和 826 首暂无动态原词，仍在进行全库联网复查。
- Release 构建 0 警告、0 错误。Core 422/422、Infrastructure 895/895。隔离 WPF 歌词获取 66/66、批量查词 16/16、译文 145/145。真实曲目、逐项抽查结果和来源响应均存放在软件目录之外。

## 2026-12-01 · 核对完整现场录音的原版卡司署名（策略 23）

- 同一现场发行可能分别按演员和原版卡司署名。核对发行日期、完整碟号与曲序、逐曲时长和至少一项一致的具名演员署名。旧版来源目录有时给出专辑累计曲序，此路径读取提供碟内编号的目录。曲名冲突和不能确认唯一录音的位置继续待查。
- 在当前 3,116 首个人资料库的隔离副本上专项重跑 46 首。新增 35 首网易云动态原词，确认纯音乐 1 首，另 10 首仍缺动态原词。逐项回查 36 个来源 ID、发行位置、原文与时间标签均相符。核对后总计 1,550 首自动动态、19 首手动动态、645 首纯音乐、76 首静态、826 首暂无动态原词。已启动剩余 902 首的全库联网复查。
- Release 构建 0 警告、0 错误。Core 422/422、Infrastructure 892/892。隔离 WPF 歌词获取 66/66、批量查词 16/16、译文 145/145。原始 Apple Music 资料库散列与基线一致，逐首试听未覆盖。现场记录和来源原词均存放在软件之外的个人审计目录。

## 2026-11-30 · 用曲目记录中的当地发行名称继续查词（策略 22）

- 手动查到同一发行的动态原词。Apple 专辑表头保留罗马字，全部曲目记录使用相同的日文专辑名，主唱在 Apple 曲名中署名并由网易云列为曲目艺人。旧程序在初次找到的条目缺原词或发行目录未通过核验时结束查找。
- 当前路径可使用已确认的当地曲目目录一致提供的发行名补查，并在候选过多时用发行艺人缩小查询。采用前核对完整曲序、逐曲时长、发行日期和主发行艺人。移除 `with` 署名须核对实际唱者，已确认的多重候选仍留待确认。合成回归先复现了当地专辑名、提前结束、搜索过宽和初选发行无法核验四个漏配场景。
- 在策略 21 全库复查副本上专项重查 22 首，自动补回 5 首网易云动态原词，全部逐条核对来源 ID、原词和时间标签。另 17 首仍未能确认对应录音。合并前次全库结果有 1,516 首自动动态、19 首手动动态、643 首已确认纯音乐、79 首静态原词、852 首暂无可用原词。排除已确认纯音乐后，已验证自动获取率为 61.5%。未用本策略对全库重新联网，逐首试听未覆盖。
- Release 构建 0 警告、0 错误。Core 422/422、Infrastructure 879/879。隔离 WPF 歌词获取 66/66、批量查词 16/16、译文 145/145。手动绑定、偏移、正式资料库与正式歌词库散列经过核对。缺词清单、真实曲目及原词响应保存在软件目录之外。

## 2026-11-30 · 策略 21 全库原词覆盖复核

- 使用 `fedf7c0` 构建在隔离副本跑完 3,109 首。自动重新查询 965 首待查录音，并单独重试 1 首初次出现来源不可用的录音。最终待处理和来源异常均为 0。独立回读使用同一份 Apple Music 成员及录音元数据，SQLite 完整性检查通过。
- 最终自动动态原词 1,511 首（LRCLIB 1,224，网易云 287），手动动态原词 19 首，确认纯音乐 643 首，仅静态原词 79 首，暂无可用原词 857 首。自动覆盖占整库 48.6%，排除确认纯音乐后占 61.3%。相对同成员的策略 13 全库复测，自动动态新增 66 首，其中 7 首由静态升级。确认纯音乐新增 107 首。
- 暂无可用原词的 857 首中，646 首未能确认是同一录音，188 首找到对应录音但查询来源未提供原词，19 首涉及伴奏、人声或纯音乐标记冲突，4 首歌词正文或时间轴未通过检查。结果按本次查询的来源统计，未确认的录音保留待查。
- 本次全库复查新增的 29 首动态原词与两个来源按保存的 ID 逐条回查，正文和时间标签均一致。所有新增绑定均由程序自动选择并保存。正式资料库与歌词数据库的 SHA-256 与起始扫描一致；隔离库原有手动文档和歌词偏移逐条一致。逐首试听未覆盖。真实曲目、歌词和证据留在软件目录之外。

## 2026-11-30 · 核对不同地区 ID 的同一 Apple 发行（策略 21）

- 手动核对三组在美国与日本目录采用不同 ID 的发行。其中两组发行艺人 ID、专辑名、日期及逐首时长完全相符。程序优先按相同 ID 查找，缺少完整发行时核对另一地区的同名候选。要求同一艺人 ID、同日发行、至少五首、完整曲序、逐首时长完全一致且可区分，以及唯一的本地录音。网易云证据保存两侧的 Apple 发行与曲目 ID。
- 在同一隔离资料库中专项复测 28 首。程序新增 7 首动态原词，其中网易云 6 首、LRCLIB 1 首，来源正文逐条回读一致。网易云新增中 5 首也通过了相同音频文件证据。共 1,482 首自动动态、19 首手动动态、640 首已确认纯音乐、70 首静态、898 首暂无可用原词。排除已确认纯音乐，自动动态覆盖 60.0%。本轮为专项，仍有全库联网复查和逐首试听未完成。
- Release 构建 0 警告、0 错误，Core 422/422、Infrastructure 869/869。隔离 WPF 歌词获取 66/66、批量查词 16/16、译文 145/145。Apple Music 原始资料库与正式歌词库的 SHA-256 均与初次扫描一致。真实曲目与来源证据留在软件目录之外。

## 2026-11-30 · 核对乘号连接的联名发行署名（策略 20）

- 手动在发行方、Apple 和网易云目录查到同一联名发行。Apple 显示两位发行艺人，网易云仅在发行表头列首位艺人。13 首碟号和曲序一致，时长差最大 48 毫秒。程序在完整发行核验中识别 `×` 和 `✕`，继续核对正式专辑名、日期、主艺人、曲名和逐首时长。
- 隔离副本专项复测 13 首，旧策略仍缺原词，新策略自动补回 5 首动态原词，8 首暂无可用原词。5 首来源 ID 和保存正文与独立查询一致。资料库已有 1,475 首自动动态原词、19 首手动动态原词、640 首已确认纯音乐、70 首静态原词，905 首暂无可用原词。正式个人库未写入，逐首试听及全量联网复查未完成。
- Release 构建 0 警告、0 错误，Core 422/422、Infrastructure 860/860。隔离 WPF 歌词获取 66/66、批量查词 16/16、译文 145/145。真实逐曲资料和来源响应保存在软件目录之外。

## 2026-11-30 · 核对现场录音的场地和年份（策略 19）

- 合成测试复现了三个误匹配场景。两边都注明现场演出场地时，要求场地一致。两边也明确给出年份时，要求年份一致。普通查词和目录证据均执行相同检查，单边补充场地或年份时继续核对其他录音信息。
- Release 构建 0 警告、0 错误，Core 422/422、Infrastructure 858/858。隔离 WPF 歌词获取 66/66、批量查词 16/16、译文 145/145。
- 用新策略只读复核 3,109 首录音的已有绑定。1,470 首自动动态、19 首手动动态及其余分类均保持一致。已启动该策略的全库联网复查，仍待核对最终结果。正式个人库未写入。

## 2026-11-30 · 核实同一发行的合作署名与缺失曲序（策略 18）

- 手动搜索发现，两个目录会把嘉宾和制作人放在不同的署名栏。自动补查仅折叠明确的末尾嘉宾署名，核对主发行艺人、发行日期、完整显式曲序和至少五首录音的时长，逐首容差为 150 毫秒。双方明确的嘉宾署名冲突时拒绝采用。部分地区缺少同一 Apple 发行时，带明确合作署名的专辑可补查其他地区目录。
- 网易云旧版目录返回完整曲目但全部缺少曲序时，补查实际返回曲序的目录。来源已有显式曲序却出现矛盾时保留拒绝。测试覆盖旧版空曲序、曲序冲突、地区目录缺失、嵌套嘉宾署名、版本差异、艺人冲突、时长和回读证据。
- 同一份 3,109 首资料库的隔离副本中，专项联网复测 21 首。程序自动补回 17 首动态原词，其中合作署名类 7 首，另一发行因旧目录缺曲序漏掉 10 首。17 首的来源 ID 和保存正文与独立来源逐条一致。其他曲目归类保持一致。累计 1,470 首自动动态原词、19 首手动动态原词、640 首已确认纯音乐、70 首静态原词，910 首暂无可用原词。SQLite `user_version` 为 5，匹配策略为 18。全库联网复查与逐首试听未完成，正式个人库未写入。
- Release 构建 0 警告、0 错误，Core 416/416、Infrastructure 857/857。隔离 WPF 歌词获取 66/66、批量查词 16/16、译文 145/145。真实曲目、来源数据和歌词仅保存在软件目录之外。

## 2026-11-30 · 补查同一音频文件的其他发行（策略 17）

- 手动查词确认一首歌的已核对再版条目缺原词，原发行提供动态原词。网易云公开文件信息中的 MP3 摘要、码率、大小和完整时长均相同。程序补查可使用该条目。保存的证据包含已核对发行和两条来源文件信息，供离线回读再次核验。
- 合成测试验证摘要相同正例、不同摘要、缺摘要、试听片段、文件时长不同和篡改保存证据。补查维持完整录音匹配、歌词时间轴校验和来源不可用提示。Release 构建 0 警告、0 错误，Core 416/416、Infrastructure 846/846。隔离 WPF 歌词获取 66/66、批量查词 16/16、译文 145/145。
- 同一资料库隔离副本联网复测 27 首。1 首经文件摘要补查获得网易云动态原词，保存内容与手动来源一致，另 26 首仍缺原词。名单外曲目归类一致。SQLite `user_version` 为 5，策略为 17。真实元数据、音频摘要和歌词留在软件目录之外。此次是专项复测。

## 2026-11-30 · 依据同一专辑的完整曲序核对译名（策略 16）

- 手动核对同一发行的跨语种曲名和原词。13 首的碟号和曲序对应，12 首时长差在 150 毫秒内，另 1 首接近 5 秒。双方目录的发行名称、艺人和录音版本吻合。旧策略因曲名不相符拒绝采用。
- 译名补查采用相同发行名称和艺人、完整显式曲序、至少五首相符时长，以及目标曲目在两边目录的唯一对应。最多允许一个时长超差的邻近曲目，超差曲目本身仍不采用。版本说明、重叠时长、调换曲序与同文字的不同曲名均有负例。
- 同一资料库隔离副本联网复测 9 首。6 首由静态升级为网易云动态原词，来源 ID 和正文均与手动查词结果逐条相符。其余 3 首保留静态原词，其中包括时长明显不同的录音。名单外曲目归类一致。SQLite `user_version` 为 5，策略为 16。
- Release 构建 0 警告、0 错误。Core 416/416、Infrastructure 840/840。隔离 WPF 歌词获取 66/66、批量查词 16/16、译文 145/145。此次覆盖的是同一发行专项，尚未对全部资料库重跑。真实曲名、歌词和来源响应仅保存在软件目录之外。

## 2026-11-30 · 核对同一发行的连续录音区段（策略 15）

- 手动核对一张 102 曲目的发行。两边专辑身份和曲序一致，部分录音时长差超过 7 秒。策略 14 因这些差异拒绝整张专辑，包括其余逐曲符合的录音。
- 在明确且相近的发行日期、同名专辑、完整碟号曲序和全部曲目版本相符的前提下，确认至少三首连续录音的时长区段，逐曲最大时长差为 1 秒。时长相差较大的曲目和缺少相邻佐证的录音仍待确认。跨碟连续编号及发行日期较远的规则继续要求整张专辑通过。
- 测试先复现一个连续区段误拒绝。修复后合成正例和五条反例通过，验证了区段中的错版、变速、相邻佐证不足和日期不符。Release 构建 0 警告、0 错误，Core 416/416、Infrastructure 831/831。隔离 WPF 歌词获取 66/66、批量查词 16/16、译文 145/145。
- 在同一份资料库副本上专项联网复测 101 首。55 首取得网易云明确的纯音乐记录，逐曲回读的最大时长差为 827 毫秒。46 首仍缺原词，未出现新增动态绑定或来源错误。名单外曲目归类一致。SQLite `user_version` 为 5，匹配策略为 15。本轮仍为专项，真实逐曲明细和在线响应留在软件目录之外。

## 2026-11-30 · 跨地区目录漏匹配第一轮（策略 14）

- 手动查词找到同一录音的动态原词，以及同一发行内有明确纯音乐声明的曲目。Apple 与网易云目录的 58 首曲目逐首同名，最大时长差 46 毫秒。两边日期相差约两个月，且网易云新版目录用 `cd` 表示碟号，并将两碟曲目连续编为一碟。策略 13 拒绝了该目录。
- 新版和旧版网易云目录分别读取实际碟号字段。出现冲突字段、缺失编号、版本差异或多个候选发行时保留原有拒绝行为。跨碟连续编号或较远的地区日期要求完整目录核对，逐曲时长差不超过 1 秒。合成回归先复现了 3 个原有失败，再验证目录复用和负例。
- Release 构建 0 警告、0 错误。Core 416/416、Infrastructure 824/824。隔离 WPF 歌词获取 66/66、批量查词 16/16、译文 145/145。
- 在同一份 3,109 首资料库的隔离副本中，联网复测上述发行的 51 首缺词录音，新增 1 首网易云动态原词和 49 首经来源明确确认的纯音乐，1 首仍缺原词，51 首均处理完成。逐条离线回读通过，名单外曲目的归类保持一致。SQLite `user_version` 为 5，匹配策略为 14。本轮是发行专项实测，全量复测及逐首试听尚未完成。真实曲名、来源响应和详细报告保存在软件目录之外。

## 2026-11-27 · 歌词获取界面验证稳定性与便携预览包

- 歌词获取界面验证在全选前等待九条测试歌曲加载，提交后等待后台准备结束和六条预期结果出现在列表中。保留全部断言。卡司负例改用虚构署名，开发记录与两处验证示例去掉了本地副本目录标记。
- `scripts/build.ps1` 的 Release 构建为 0 警告、0 错误。`scripts/test.ps1` 通过 Core 416/416、Infrastructure 817/817，合计 1,233/1,233，0 失败、0 跳过。
- 使用全新隔离数据目录并在捕获后退出。`--verify-lyric-acquisition` 两次均为 66/66，`--verify-batch-lyrics` 为 16/16，`--verify-translations` 为 145/145，`--verify-diagnostics` 为 78/78，`--verify-runtime-performance` 为 61/61。
- 便携预览包通过 `Distribution privacy check passed`、ZIP 条目 CRC 和 `.sha256` 校验。包内 367 份文档与仓库文件逐字节一致，私有副本目录引用和数据库条目均为 0。个人数据库的 SHA-256 和 UTC 修改时间均保持不变。

## 2026-11-27 · 第三轮歌词覆盖改进（策略 13）

- 用既有 Release Probe 只读抽检了 12 条未完成录音。三个按元数据命名的筛选词在失败原因字段中未命中，改用隔离副本按元数据分组取样。结果确认了同专辑现场曲名的重复标注。卡司、舞台与部分署名样本缺少足够的录音佐证，沿用原有署名核对门槛。原始报告仅保存在仓库外。
- 现场曲名后缀只在双方均带现场标记、录音版本与专辑相符且时长差不超过 2 秒时忽略。发行版副标题按明确列表识别，要求录音版本一致、时长差不超过 2 秒，并有专辑或艺人佐证。手动及自动补查保留原查询，并可用去掉尾部 Live 标注的歌名补查。
- 原版卡司年份支持放在 Original 前后，继续核对地点、明确冲突年份和完整发行版。紧凑的伴奏和卡拉 OK 标注参与录音核对，存在此类标注的曲目拒绝有冲突的人声歌词。合成升级用例验证策略 12 的失败记录只重新排队一次，手动原词保留。
- 初轮歌词获取界面检查有一项在列表刷新前读到了旧状态，随后一次复测也读到了尚未更新的静态筛选结果。验证程序现在限时等待实际列表达到预期状态，再核对已确认动态歌词、已清除旧原因和只保留手动静态歌词的筛选结果。
- Release 构建 0 警告、0 错误。单元测试 Core 416/416、Infrastructure 817/817，合计 1,233/1,233，0 失败、0 跳过。最终四项合成隔离 UI 检查全部通过：`lyric-acquisition` 66/66、`batch-lyrics` 16/16、`translations` 145/145、`diagnostics` 78/78。隔离歌词库 `user_version = 5`，`NormalizeTrackKey` 与 HEAD 一致，`git diff --check` 通过。
- 在独立隔离副本中，对全部 3,109 首唯一录音运行 `--prefetch --retry --drain`，直至 `Pending = 0`、`Errors = 0`。`TimedBound` 由 1,441 增至 1,445，实际新增 5 首 LRCLIB 动态原词，同时策略 13 的卡拉 OK 和伴奏护栏自动清除 1 首伴奏录音此前误配的人声歌词，将其正确改为纯音乐绑定。`Instrumental` 由 526 增至 534（+8，其中 LRCLIB 6 首、网易云 2 首）。`Manual` 保持 24，`StaticBound` 由 69 增至 73（+4），`UnboundMissing` 保持 580，`UnboundIncomplete` 由 469 降至 453（−16），`UnboundError` 保持 0。
- 新增命中的 13/13 条绑定均已人工核对本地与来源元数据、时长差及起止行，发现 0 条误匹配。

## 2026-11-27 · 第二轮歌词覆盖改进（策略 12）

- 增加双语歌名半名核对、原文补查，以及「姓, 名」与「名 姓」单人署名核对。半名核对需要录音版本一致、时长差不超过 2 秒和专辑或艺人佐证。倒序署名还需要确认专辑。策略 11 的失败记录升级时一次性重新排队，手动绑定保留。
- Apple 美区有多个候选时，用唯一的原专辑名选定发行，再核对日本等本地化目录的发行 ID、艺人 ID、曲目 ID、碟号、曲序、时长和版本。网易云发行日期容差扩大至 7 天，保留逐曲核对和原证据格式。
- 网易云没有可用原词时，可用 Apple 核对过的本地化曲目补查 LRCLIB。保存录音证据后，资料库可离线复核。合成测试验证了专辑、歌手、曲名或时长被修改时的拒绝行为。
- Release 构建 0 警告、0 错误。单元测试通过 Core 361/361、Infrastructure 812/812，0 跳过。四项隔离 UI 验证通过 `lyric-acquisition` 66/66、`batch-lyrics` 16/16、`translations` 145/145、`diagnostics` 78/78。隔离数据库实测 `user_version = 5`、匹配策略 12。`git diff --check` 通过，`NormalizeTrackKey` 与 HEAD 一致。
- 在独立隔离副本中，对全部 3,109 首唯一录音运行 `--prefetch --retry --drain`，直至 `Pending = 0`、`Errors = 0`。`TimedBound` 由 1,430 增至 1,441（+11，其中 LRCLIB 7 首、网易云 4 首），`Instrumental` 由 504 增至 526（+22，其中 LRCLIB 15 首、网易云 7 首），`Manual` 保持 24，`StaticBound` 由 68 增至 69（+1），`UnboundMissing` 由 590 降至 580（−10），`UnboundIncomplete` 由 490 降至 469（−21），`UnboundError` 由 3 降至 0（−3）。
- 新增命中的全部 33/33 首录音均完成本地与来源元数据、时长差及歌词起止行核对，发现 0 首误匹配。

## 2026-11-26 · 第一轮歌词覆盖改进（策略 11）

- 匹配和搜索共用艺人署名拆分。支持紧凑的括号合作署名、紧接标记的汉字和假名，以及曲名与艺人栏重复署名。核对曲名时保留独立的录音版本标记。
- 网易云可为混合文字合作署名和纯假名艺人核对官方别名。自动补查取得的录音与别名证据供原词缓存复核和译文流程复用。录音分数门槛降至 0.80，另需专辑相符或时长差不超过 2 秒。部分署名的核心资格仍要求时长差不超过 1 秒，使用合成评分单独验证 0.80–0.88 的来源门槛。
- LRCLIB 按查询字段排除已用的曲名和艺人组合，补查时限延至 30 秒。后续请求超时或读取失败时保留早先候选和来源状态，重试也能返回这些候选。
- `tools/LumaLyrics.Probe/LyricsDiagnosisSnapshot.cs` 补齐 `Pending` 状态下已缓存有效纯音乐文档（`Instrumental=1, Plain=0`）的归类，采用与已缓存动态原词相同的统计口径，保证改动前后的基线可比。
- `scripts/build.ps1` 的 Release 构建为 0 警告、0 错误。`scripts/test.ps1` 通过 Core 330/330、Infrastructure 782/782，合计 1,112/1,112，0 跳过。测试使用汇总输出，避免将参数化用例的元数据写入 TRX。用策略 10 的合成失败记录验证了升级后一次性重试和手动绑定保留。
- 隔离数据目录的 UI 专项均使用 `--exit-after-capture`。`--verify-lyric-acquisition` 通过 66/66，`--verify-batch-lyrics` 通过 16/16，`--verify-translations` 通过 145/145，`--verify-diagnostics` 通过 78/78。数据库实测 `user_version = 5`，匹配策略为 11。
- 隔离个人库副本包含 3,109 条唯一有效录音。对全库运行 `--prefetch --retry --drain` 直至 `Pending = 0`。`TimedBound` 从 1,415 增至 1,430（+15），`Instrumental` 从 501 增至 504（+3），`Manual` 保持 24，`StaticBound` 从 69 降至 68（−1），`UnboundMissing` 从 593 降至 590（−3），`UnboundIncomplete` 从 495 降至 490（−5），`UnboundError` 从 12 降至 3（−9）。人工抽检复核覆盖全部 18/18 条新命中录音的元数据和起止行，发现 0 条误匹配。

## 2026-11-26 · 独立歌词库副本的缺词诊断

- Probe 新增 `--diagnose-missing`，按有效资料库成员行及标准化指纹与精确时长去重后的录音统计状态。私人 JSON 汇总缺词原因和前 40 个专辑，可按原因或状态筛选，再跨专辑轮流抽样，记录完整查询返回的来源、自动判定及评分最高的 8 个候选。
- 命令使用 SQLite 只读、不可变连接读取独立副本，遇到非空 WAL 或回滚日志时退出。报告在软件之外以同目录临时文件写入后替换；复用 `ProtectFromGit` 保护专用目录。标准输出只含数字和固定的统计字段。
- Probe Release 构建 0 警告、0 错误；`scripts/test.ps1` 通过 Core 315/315、Infrastructure 757/757。合成数据库的 14 行有效成员对应 13 个录音，专项核对了八类状态、绑定优先级、原因与专辑排序、两种参数顺序、跨专辑抽样及输出脱敏。核验数据库散列、修改时间与目录文件清单；带 WAL 的输入、数据库输出路径和软件目录输出均被拒绝。
- 用 52 个合成专辑验证报告的 40 项上限，用 11 个合成候选核对前 8 个、匹配评分与判定、来源部分不可用及仅网易云返回候选的情况。验证使用隔离副本与模拟来源，未读取个人资料或查询真实在线曲目。

## 2026-11-26 · 第三批「纸间」衬线字体回退与次级弹窗卡片化重构

- 将「纸间」主题简体中文标题与歌词回退链从 `Georgia, SimSun` 调整为 `Georgia, Source Han Serif SC, Noto Serif SC, STZhongsong, FangSong, SimSun`，并在 `UiTypography.Display` 为日语（`Source Han Serif / Noto Serif JP / Yu Mincho / MS PMincho`）和繁体中文（`Source Han Serif TC / Noto Serif TC / PMingLiU`）提供对应衬线链，保留主题字体辨识度验证要求。
- 在 `DialogUi` 新增主题化分组卡片（`Card` / `AddCardHeading`）与自动换行操作行（`ActionRow` / `ActionButton`），将 `DiagnosticsWindow`、`CandidateWindow` 和 `ImportWindow` 改造为清晰的功能分组卡片布局，并为 `DiagnosticsWindow` 状态和异常只读文本框配置等宽回退字体，同时保留嵌入式诊断页根 `ScrollViewer`、`最近错误与告警` 的 `LabeledBy` 无障碍关联及窄窗按钮边界约束。
- 在繁中、英语、日语本地化目录补齐 6 项新增弹窗卡片标题文案，并在 `UiTextTests` 新增四语言覆盖用例。
- `scripts/build.ps1` 的 Release 构建为 0 警告、0 错误；`scripts/test.ps1` 通过 Core 315/315、Infrastructure 757/757（共 1,072/1,072）。隔离数据目录专项验证通过：`--verify-diagnostics` 78/78、`--verify-theme-collection` 43/43、`--verify-control-rendering` 328/328、`--verify-localization` 143/143；`--verify-application-design` 中全部 220 项 `design.*`（含六主题 `ImportWindow` 共享窗框与按钮边界）全部通过；目视检查 `collection-playback-paper.png`、`embedded-diagnostics-liquid.png` 与 `embedded-diagnostics-paper.png` 排版正常。`--verify-library-manual-lyrics` 因当前 Windows 会话无法激活前台窗口句柄而在 `GetForegroundWindow` 轮询处超时，手动右键查词流待在已解锁桌面会话复核。

## 2026-11-26 · 第二批主歌词零重排动效、封面异步交叉淡入与悬浮译文过渡

- 重构主窗口歌词切句逻辑：行布局统一保持激活字号与字重，切换当前句仅通过 GPU `ScaleTransform`（1.0 / 0.76）、不透明度与画刷色彩渐变表现层次，消除换行与下方歌词跳动；同步动画化双语译文行；解除主窗口歌词动效对 `OverlayAnimations` 开关的误耦合；补充动画结束与重建时的时钟清理。
- 为主歌词滚动区 `LyricsScroll` 增加顶部与底部透明渐隐遮罩（`OpacityMask`），在 `LyricLines` 启用 `TextFormattingMode="Ideal"`；重构 `CenterLine` 按需触发布局并改用带版本号和完成释放的 360ms 四次方缓出滚动（尊重系统动画偏好）。
- 新增 `DecodedArtwork` 与 `PlaybackCoordinator.DecodedArtworkChanged`，将封面缩放到 1024px 内的解码及 `ArtworkPaletteSampler` 取色迁出 UI 线程，并在 `MainWindow` 新增 `ArtworkOutgoing` 图层实现 280ms 封面交叉淡入。
- 为悬浮窗 `OverlaySurface` 的 `CurrentChinese` / `NextChinese` 增加对等离场宿主与上下滑动交叉过渡，保持空行、纯音乐与校验所需的 `Visibility` 语义不变；为悬浮工具栏鼠标离开延时隐藏补充 120ms 淡出过渡并在重入、锁定、编辑、Escape 时立即取消清理。
- `scripts/build.ps1` 的 Release 构建为 0 警告、0 错误；`scripts/test.ps1` 通过 Core 311/311、Infrastructure 757/757（共 1,068/1,068）。隔离数据目录专项验证通过：`--verify-runtime-performance` 61/61（实测换行歌词切句后下游行位移 `< 0.5px`、关闭悬浮动画时主歌词仍平滑过渡并释放原词与译文时钟）、`--verify-translations` 145/145、`--verify-overlay-transport` 101/101、`--verify-overlay-motion` 16/16、`--verify-responsive-layout` 427/427、`--verify-theme-collection` 43/43、`--verify-playback-clock` 15/15；默认全套与 `--verify-overlay-corners` 因当前 Windows 会话无可用桌面屏幕句柄在 `Graphics.CopyFromScreen` 处中止，`--verify-playback-sidebar` 通过 182/183（未通过项为既有原生模拟计时 `handoff.songMetadataDoesNotImplyActionIsReady`）。真实桌面动态帧率与切歌跟手感待人工实机复核。

## 2026-11-26 · 第一批 UI 收口、DWM 窗口框架与暂停淡出过渡

- 修复「构成」主题透明图标按钮（窗口控制、上下曲及底部「重置」）残留偏移底板与底线的问题，统一为 `AppActionTemplate` 上的 `ThemeIdentity.SuppressChrome` 触发器。
- 将主窗口背景两个大半径 `BlurEffect` 光晕替换为保持 RGB 纯色的 `RadialGradientBrush`（`AmbientGlowBrush` / `AmbientSecondaryGlowBrush`），并扩展 `ThemeManager.ReplaceBrush` 支持封面切换时的径向渐变色平滑过渡与时钟释放。
- 在 Windows 11 上通过 `NativeWindow.ApplyFrameChrome` 同步设置无边框主窗口与工具窗体的深色模式、按主题区分的 DWM 圆角偏好，并隐藏系统默认外描边以保留主题 1px 边框。
- 统一主播放页「播放/暂停」、音乐库底栏及专辑/曲目卡片播放按钮为 `Segoe MDL2 Assets` 矢量图标，同步更新对应 UI 验证定位断言。
- 为悬浮歌词暂停 10 秒淡出补充 `OverlayWindow.SetPauseFade` 渐隐/恢复动画与动画时钟清理，并与 `DesktopGlassHost` 原生玻璃底板透明度实时同步；编辑外观或退出时清理时钟避免阻塞不透明度恢复。
- `scripts/build.ps1` 的 Release 构建为 0 警告、0 错误；`scripts/test.ps1` 通过 Core 311/311、Infrastructure 757/757（共 1,068/1,068）。隔离数据目录专项验证通过：`--verify-control-rendering` 328/328、`--verify-library-browser` 108/108、`--verify-localization` 143/143、`--verify-overlay-motion` 16/16（含暂停淡出、恢复、减少动画与玻璃同步）、`--verify-overlay-transport` 101/101、`--verify-playback-queue` 53/53、`--verify-theme-collection` 43/43；`--verify-application-design` 共 406 项检查中 351 项通过（含全部 6 主题径向光晕与构成主题底板抑制检查），其余 55 项为既有固定延迟 `AppMotion` 动画/焦点时序采样未通过（与 0.18.0/1.0.0 历史基线一致）。实机窗口原生圆角/阴影外观及真实桌面切歌帧率仍需人工观察确认。

## 2026-11-26 · 第二批中文录音匹配与 Apple 地区目录

- 中文曲名或专辑配拉丁字母艺人署名时，先搜索美国目录，再按台湾、香港、日本的顺序核对整张专辑。时长相符的网易云音乐中文专辑或艺人线索也可触发这条路线。本地假名和带长音标记的罗马字仍优先使用日本目录。中文路线的 Apple 请求总时限为 45 秒，日文路线为 25 秒。
- 合成 HTTP 用例分别覆盖美台同一歌曲与专辑 ID、仅台湾曲名与专辑命中、仅专辑搜索命中。核对碟号、曲序、时长与版本后保留搜索结果中的显示名称；同张专辑的后续曲目可用英文艺人和中文专辑名命中缓存。另测了香港搜索名、日本回退，以及拒绝错碟、不同版本和多重匹配。
- 网易云音乐曲名带半角或全角括号译名时，整张专辑核对与 `LibraryPrefetcher.QualityOf` 离线复核共用曲名规则。合成测试检查旧版来源 JSON 的八个字段名，包括 `Japanese`，并验证篡改专辑名后离线复核失败。
- `scripts/build.ps1` 的 Release 构建为 0 警告、0 错误；`scripts/test.ps1` 通过 Core 311/311、Infrastructure 757/757（共 1,068/1,068，0 失败、0 跳过），含从策略 9 升级的 `LyricsPolicyTests`。隔离数据目录专项验证通过：`--verify-lyric-acquisition` 66/66、`--verify-diagnostics` 78/78、`--verify-batch-lyrics` 16/16、`--verify-translations` 145/145，实测歌词库 `user_version = 5`、匹配策略为 10。地区目录与歌词来源使用合成响应，真实个人曲库补查与在线目录表现待实测。

## 2026-11-26 · 第一批中文繁简匹配与网易云音乐艺人别名核对

- Core 共用 OpenCC 1.7.0 的内置词典。匹配时按词组折叠繁体，并只移除拉丁字母的变音符号。合成用例检查了繁简双向匹配、日语浊音与半浊音，以及保留原始繁体字的曲目指纹。Windows 显示转换继续使用原有入口。
- 关键词和假名查询没有直接命中时，最多核对两张候选专辑。只采用专辑详情提供的艺人别名，逐一核对本地署名、录音版本、专辑、曲名和时长。合成 v0、v1 响应覆盖了专辑主艺人、多艺人和曲目艺人三处别名；同专辑第二首只请求歌词。单曲专辑也可复用别名缓存。
- 保存的来源记录保留原始署名、专辑和歌曲 ID。离线检查覆盖旧 JSON、有效别名、无别名的翻唱署名、近似名称，以及来源曲目、ID 或艺人证据不一致的情况。SQLite 实测 `user_version = 5`，`NormalizeTrackKey` 与原有实现逐行一致，`NetEaseReleaseEvidence` 沿用原 JSON 字段。
- 重新生成依赖锁文件，并将原有 `System.Formats.Cbor` 8.0.2 固定版本随 OpenCC 移到 Core。使用本机包缓存及空目录作为唯一包源的锁定还原成功。`scripts/build.ps1` Release 构建 0 警告、0 错误；`scripts/test.ps1` 通过 Core 311/311、Infrastructure 742/742，含原有专辑目录复用测试。
- 独立数据目录内，译文与简繁显示通过 145/145 项，原词获取通过 66/66 项。别名查验使用合成 HTTP 响应，线上目录表现待实测。

## 2026-11-26 · 第二批详细调试日志与脱敏诊断摘要

- `AppSettings.VerboseDiagnostics` 默认关闭，随配置保存并在启动与诊断页开关时同步 `AppLog.VerboseEnabled`。`AppLog.Sanitize` 与 `BuildSanitizedSummary` 脱敏数据目录、用户目录与临时目录路径及敏感字段，最多附加最近 20 条错误与告警。
- 启用详细调试后，查词与预缓存（`LRCLIB` / `NetEase` / `AppleCatalog` / `Prefetch`）、Apple Music 队列/切歌/跳转关键步骤以及离线翻译和打轴子进程生命周期输出 `[DEBUG]` 路线、耗时、评分与来源计数，不记录歌词正文、译文或原始 TTML/OCR 内容。关闭时跳过格式化且不写 `[DEBUG]` 记录。
- 诊断页新增「记录详细调试日志（排查问题时开启）」开关与「复制诊断摘要」按钮，提供内联状态与剪贴板失败提示，并完成简中、繁中、英语、日语四套文案校验。
- `scripts/build.ps1` 的 Release 构建为 0 警告、0 错误；`scripts/test.ps1` 通过 Core 308/308、Infrastructure 712/712（共 1,020/1,020，0 失败、0 跳过），SQLite `user_version` 保持 5。隔离验证通过 `--verify-diagnostics` 四语言各 78/78（含六个主题的开关切换、脱敏摘要复制、剪贴板失败分支及滚动边界）、`--verify-batch-lyrics` 16/16 与 `--verify-lyric-acquisition` 66/66。真实 Apple Music 同步与在线来源表现待现场实测。

## 2026-11-26 · 第一批结构化日志与诊断

- 主窗口、后台任务和崩溃处理共用个人数据目录下的日志。应用日志按 UTC 日期和大小轮换，仅在文件切换或首次写入时清理对应的应用与崩溃日志。诊断页可打开日志目录，按从新到旧的顺序显示本次运行最近的 50 条错误与告警。
- 查词、预缓存、Apple Music 操作、离线翻译和打轴记录失败阶段、状态码或计数。离线工作进程持续排空标准错误，从末尾 4 KiB 提取可识别的诊断标签。合成进程输出超过 700 KiB 后以状态码 37 退出，两条离线路径均记录了退出码，日志中未出现测试输入或译文。另以隔离进程验证了打轴超时、翻译取消、AppDomain 崩溃记录、启动早期的临时日志及未观察任务的异常处理。
- `scripts/build.ps1` 的 Release 构建为 0 警告、0 错误。`scripts/test.ps1` 通过 Core 305/305、Infrastructure 707/707，含并发写入、轮换与保留、异常格式、来源告警、四语言文案及占位符校验。隔离数据库实测 `PRAGMA user_version` 为 5。
- 六种主题的嵌入页面检查通过 48/48，含诊断页、日志刷新和滚动边界。资料库订阅检查等待 WPF 完成加载后读取实际订阅状态。完整播放侧栏验证通过 152/153，唯一失败项 `handoff.songMetadataDoesNotImplyActionIsReady` 在干净基线 `9880da6` 上也可复现。真实 Apple Music 同步、致命进程退出及模态崩溃提示未作现场验证。改动留在工作树供审阅。

## 2026-11-26 · 本地化发行目录查词第三批

- 网易云专辑详情继续优先使用 `api/album`。返回 `-462`，或成功响应的专辑标明有曲目却未提供曲目时，改用 `api/v1/album`。发行核对和同专辑目录复用均支持两种曲目字段。
- Apple 与网易云的专辑检索省略 EP 和 Single 后缀。核对专辑和曲目 ID、碟号、曲序及时长后，保留美国区搜索的显示名称。网易云初查超过 24 条时按艺人重查，重查仍超过 24 条时逐一核对返回页的可用候选。
- 匹配策略从 8 升到 9，SQLite `user_version` 为 5。合成数据库实测启动时重新排队旧失败和静态原词，保留现有绑定、手动偏移与有效动态缓存。旧缓存测试也改用合成曲目资料。
- `scripts/build.ps1` Release 构建 0 警告、0 错误。`scripts/test.ps1` 通过 Core 301/301、Infrastructure 684/684，含 13 项新增合成用例与 `LyricsPolicyTests`。隔离原词获取 66/66、批量查词 16/16。在线目录和实际 Apple Music 播放同步留待现场验证。改动留在工作树供审阅。

## 2026-11-26 · 网易云纯音乐与署名占位第二批

- 网易云忽略结构化署名和 LRC 元数据后核对明确的纯音乐声明。缓存用现有 `InstrumentalEvidence` 字段重新核对原始证据，沿用现有数据库架构。
- 仅含带负数时间后缀的结构化署名时，查词报告「已找到对应曲目，但来源未提供原词」。动态歌词解析跳过这些署名。合成反例验证了缺少结构化署名标签时的「歌词时间标签无效，需手动确认」提示。
- 使用随仓库提供的 SDK 和临时 PowerShell 7.6.10 运行 `scripts/build.ps1`、`scripts/test.ps1`。Release 构建 0 警告、0 错误。Core 301/301、Infrastructure 671/671，含 13 项新增合成用例，0 失败、0 跳过。隔离 `--verify-lyric-acquisition` 通过 66/66 项。在线来源和实际 Apple Music 播放同步留待现场验证。改动留在工作树供审阅。

## 2026-11-25 · 歌词匹配规则第一批

- 支持 `×`、`✕` 合作署名和曲名末尾的嘉宾署名。匹配时折叠拉丁字母的变音符，区分假名的浊音和半浊音。曲目指纹沿用原有算法，以兼容已保存的绑定、译文和封面索引。
- 匹配明确的重制和专辑发行后缀，分别核对现场、混音、不插电、伴奏和重录版本。两端明确标注的 EP 和 Single 冲突时，专辑不匹配。原版卡司按原始专辑名核对。摘录副标题须有专辑名佐证，或有相符专辑及不超过 2 秒的时长差。
- 使用随仓库提供的 SDK 执行 `scripts/build.ps1` 和 `scripts/test.ps1`。Release 构建 0 警告、0 错误。Core 298/298（含 61 项新增合成用例），Infrastructure 661/661，0 失败、0 跳过。隔离 `--verify-lyric-acquisition` 通过 66/66 项。实际 Apple Music 播放同步未验证。本次改动留在工作树供审阅。

## 2026-11-24 · 1.3.0 正式发布准备

- 基于 `31647e4` 的完整开发成果，将产品版本升为 `1.3.0`，更新 GitHub 下载入口、发布说明和接手文档。延续 Windows x64 安装版与便携版分发，保留之前的正式发布和个人资料路径。按本次请求同步 `main` 并发布 `v1.3.0`。
- 锁定还原、Release 构建通过（0 警告、0 错误），Core 237/237、Infrastructure 661/661。便携包七个隔离 WPF 专项共 369/369；歌曲行右键自动检查在 1.3.0 预检和 `31647e4` 基线均等待菜单超时，检查仍未通过。手动搜索窗口专项 42/42。
- 分发预检通过，ZIP 900 个文件逐一散列相符，主程序、中文启动器和安装器文件版本为 `1.3.0.0`；分发规则通过 2 个正常样例、76 个私人文件反例。同名开始菜单目录已存在，本轮不做安装／卸载模拟。线上歌词服务吞吐量及实际 Apple Music 同步未在隔离测试中验证。[完整验证记录](verification-v130/README.md)

## 2026-11-23 · 网易云多曲目录复用与按来源重试

- Batch 3 基于 main / `be2ac0b`。首次普通或假名查询确认录音时，网易云只记下专辑 ID。后续同专辑歌曲按需共用多曲目录，并发查词共用一次目录请求。目录缺曲、版本不符或普通读取失败时回退到关键词查询。采用和离线复查继续校验录音、歌词质量及来源证据。
- Apple 已核对发行目录缓存一小时，完整查询无匹配的结果缓存五分钟。自动发行核对为 Apple 和网易云分别提供 25 秒和 20 秒，网易云超时后可复用 Apple 结果。两个来源之间有一方暂不可用时，另一方完整查无结果的记录可在 30 分钟内供自动重试复用。播放页主动重查绕过该记录，清理查词缓存会同时清除会话记忆和目录缓存。
- 网易云在 HTTP 429 或 JSON 405/429 指定的限流期间快速返回。两个来源同时限流时，后台补查保留待处理项并结束本轮。新增状态覆盖四种界面语言。SQLite 版本保持 5，手动查询词规则沿用原有逻辑。
- 在仓库外的临时源码副本中，用随仓库提供的 SDK 运行 `scripts/build.ps1` 和 `scripts/test.ps1`。Release 构建 0 警告、0 错误。Core 237/237、Infrastructure 661/661，合计 898 项通过，0 失败、0 跳过。测试包含同专辑并发、加收曲目回退、错误时长和版本、目录超时与响应中断、离线复查、Apple 暂时错误与无匹配、分段超时、来源重试及双源限流。
- 通过 Microsoft .NET 宿主运行隔离 WPF 验证。`--verify-batch-lyrics` 和 `--verify-lyric-acquisition` 在四种界面语言中各通过 16/16 和 66/66 项，合计 328 项。重复运行时，简中和英语的原词验证偶发在状态原因刷新或静态歌词筛选断言处失败，两类失败均在 `be2ac0b` 基线复现。真实 Apple Music 播放同步与在线来源吞吐量仍待实测。改动留在工作树供独立审阅。

## 2026-11-23 · 批量查词按专辑归组、精确快查与跨来源并行

- Batch 2 基于 main / `88e88dd`。后台待处理队列保留策略重试、待处理、待补齐、网络重试的优先级，同级按歌手和专辑集中排列。所选歌曲按首次出现的专辑归组，保留专辑内的选择顺序和导出顺序。
- 后台先保存通过核对的精确动态原词。重复条目按标准化录音和精确时长共用查询，补查复用本轮取得的精确查询结果。LRCLIB 返回 429 时结束快查，其他来源仍可补查。补查最多同时处理三首录音，共用批次上限、暂停信号和连续失败计数，各来源保持原有请求间隔，播放查词优先。
- 所选歌曲在完成快查后并行补查原词与译文。整批共用原词锁和译文锁，串行访问 SQLite，共用连接在译文联网请求期间可供其他录音使用。保存前仍核对资料库成员、原词绑定和哈希。快查进度覆盖四种界面语言，SQLite 版本保持 5。
- 在仓库外的临时源码副本中，使用随仓库提供的 SDK 运行 `scripts/build.ps1` 和 `scripts/test.ps1`。Release 构建 0 警告、0 错误。Core 237/237、Infrastructure 621/621，0 失败、0 跳过。新增测试覆盖队列排序、重复合并、精确结果复用、限流、单槽与并发预算、跨来源重叠、在途暂停、连续失败阈值及译文保存前原词变更。改动留在工作树供审阅。
- 通过 Microsoft .NET 宿主运行隔离 WPF 验证。`--verify-batch-lyrics` 在四种界面语言中各通过 16/16 项，包含阻塞补查期间的请求顺序检查。`--verify-translation-jobs` 通过 109/115 项，四项准备检查全部通过，六项命令菜单键盘焦点检查在 `88e88dd` 基线复现。真实 Apple Music 播放同步与在线来源吞吐量仍待实测。

## 2026-11-23 · 批量查词去重、锁协同与数据库开销优化

- 基于 main / `af702a6`。批量准备等待本进程的原词预缓存释放锁，两轮原词查找共用一把锁，第二轮共用译文锁。锁被占用时显示本地化提示并保留已保存内容。批量结束后按当前设置恢复预缓存，临时让锁不创建用户暂停标记。
- LRCLIB 和网易云从请求开始计算最小间隔，保留限流退避。自动补查在首个通过检查的候选处提前结束。网易云在需要译文且外语原词未带译文时继续查找。后台使用只读绑定查询，按录音及精确时长复用同轮失败结果，中途进度间隔至少 500 毫秒。批量复用数据库连接，资料库按成员和元数据的 SHA-256 摘要跳过重复写入。旧版重写清单会使摘要失效，SQLite 版本仍为 5。
- 在临时源码副本中使用随仓库提供的 SDK 和本地 NuGet 缓存运行 `scripts/build.ps1`、`scripts/test.ps1`。Release 构建 0 警告、0 错误。Core 237/237、Infrastructure 612/612，0 失败、0 跳过。改动留在工作树供审阅。
- 隔离 WPF `--verify-batch-lyrics` 四种界面语言各通过 16/16 项，覆盖预缓存让锁、批量完成后恢复和两种锁占用提示。`--verify-translation-jobs` 通过 109/115 项，六项命令菜单键盘焦点检查在同环境的 `af702a6` 基线也失败。该次基线另有一项大列表隐藏选择检查失败。直接启动应用宿主超时，以上结果由 Microsoft .NET 宿主取得。真实 Apple Music 播放同步和在线来源表现待实测。

## 2026-11-23 · 音乐剧原版卡司署名

- 基于 main / 0fc678c。来源使用原版卡司集体署名时，核对曲名、完整发行版、卡司所在地和明确的年份，双方时长差须在 2 秒以内。通过核对的集体署名计 20 分。只有集体署名的纯音乐标记留待确认。策略升至 v8，重评旧失败。
- 联网重跑一条音乐剧录音。Apple Music 条目使用具名署名，LRCLIB 候选使用集体卡司署名。v7 因无共同姓名拒用。v8 采用该候选，匹配度 90%，时长差 1,307 毫秒。11 个时间组、动态与静态正文覆盖及隔离缓存回读通过。同版网易云条目的纯音乐标记留待确认。另一条录音的原有候选仍通过核对。实际播放的逐句同步待试听核对。
- Release 构建通过，Core 237/237、Infrastructure 592/592。四种界面语言的打包版原词检查 264/264，验证了歌曲列表清除旧拒用原因、缓存保留来源署名以及播放页载入动态原词。批量准备 10/10、手动查词 12/12。分发边界通过 2 个软件夹具与 76 个隐私反例。验证使用公开目录和隔离资料目录。

## 2026-11-23 · 合作曲目原词匹配

- 基于 main / 7804714。播放查词和资料库准备共用合作歌手权重。完整署名占 30 分。一方署名为另一方的子集时，需核对曲名、发行版和 1 秒以内的时长差，歌手项计 22 分。发行版及精确时长也用于确认 `and` 与 `&` 的等价写法。专辑名缩成剧名时，额外核对原版卡司和本地曲目的完整署名。候选窗口显示匹配情况及未采用原因，策略升至 v7 后重新评估旧失败。
- 联网重跑一条合作录音。旧版将两个正文和时间轴检查均通过的候选判为歌手不匹配。新版采用 LRCLIB 候选，匹配度 92%，目录时长差 107 毫秒，30 个时间组和隔离缓存回读通过。另一候选因发行版证据不足留待确认。实际播放的逐句同步待试听核对。
- Release 构建通过，Core 222/222、Infrastructure 591/591。打包版的四语原词检查 252/252、批量准备 10/10、手动查词 12/12。首轮批量检查在行布局完成前读取提示，截图已显示提示。验证器现在先完成行布局再检查。分发边界通过 2 个软件夹具与 76 个隐私反例。验证使用公开目录和隔离资料目录。

## 2026-11-20 · 日语、法语和德语自动打轴

- 基于 main / 6430ee0。法语和德语共用已有 W2V-BERT 权重。按所选语种编码重音、弯撇号、连字符与 ß。预检和推理共用编码，更新应用即可使用已安装的多语言组件。旧多语言模式和普通话 SOFA 均通过兼容性预检。
- 对比日语常见汉字、假名和罗马音。原 W2V-BERT 和假名替换在首组日语真唱样本上均未得出可靠时间。采用 NextFire 的日语歌声模型与 Sudachi 0.7.0 / Small 20261015，用词语读音编码汉字，保留源文字、行序和重复句。下载共 1,561,238,078 字节，模型卡随组件保存。模型文件同名的续传缓存按模型隔离，保留之前多语言组件的续传路径。[NextFire 日语模型](https://huggingface.co/NextFire/mms-300m-ForcedAligner-karaoke-ja-Latn)
- 经正式 WAV 读取和工作进程测试，三种语言各用五个带标注的唱段，包含重复句与 1–8 秒间隔，均得出 5/5 句首。句首与人工标注的最大绝对差法语 137 毫秒、德语 152 毫秒、日语 145 毫秒。部分句尾仍需修改，样本中的最大绝对差分别约 1.68、1.58、2.77 秒。日语错误原词对照 0/5 建议。[GTSinger 人声标注](https://huggingface.co/datasets/AaronZ345/GTSinger)
- 一条日语录音的 248.32 秒同版公开混音经过正式链路得到 23/23 行覆盖、22 行句首、13 行句尾。以来源的现有 LRC 句首为参考，22 个建议的绝对差中位数 90 毫秒，20 个在 500 毫秒内，最大差 1.56 秒。参考时间只用于事后对比。实际 Apple Music 回录及句尾仍需现场试听校对。
- Release 构建通过，Core 197/197、Infrastructure 590/590，打包版四语 WPF 145/145。校验日语组件安装、固定散列与权重续传，验证同名的多语言下载片段仍保留。UI 验证模型选择、音频前检查、取消、重复句、间奏和保存后的实际模型及语种。分发边界验证 2 个程序夹具与 76 个隐私反例。音频、真实原词、辞书和模型从软件包及 Git 排除，用户个人歌词绑定保留原样。

## 2026-11-20 · 打轴预检与普通话歌声模型

- 基于 main / 29c1529。「制作动态歌词」先用所选模型的实际编码规则检查原词，再选择 WAV 或开始 Apple Music 采样。覆盖不足时显示行数与行号，保留切换模型、编辑原词和手动打轴的入口。静态原词、重复行和间奏进入原有校对流程。用户确认保存时记录实际模型来源和版本，并复核原绑定。
- 按需准备 SOFA 普通话歌声 v1.0.1、v1.0.3 推理网络和 pypinyin。隔离目录实测安装 619,348,918 字节的固定资源，验证 PyTorch 分段下载、SOFA 权重续传、SHA-256 校验与安装后进程调用。已安装的 W2V-BERT 无需重装即可执行覆盖检查。[SOFA 发布包](https://github.com/qiuqiao/SOFA/releases/tag/v1.0.1)
- 只读检查一条普通话录音的 16 行原词，W2V-BERT 覆盖 4 行，SOFA 覆盖 16 行。用同版发行的 301.11 秒公开录音经正式 WAV 和进程链路推理，SOFA 保留 0 行建议。另测分离后的人声也保留 0 行。用中文曲名手动查词取得网易云动态候选，目录时长差 1 毫秒，22 个时间组（含署名）通过时间标签和结构检查。该候选的准确时间待试听确认，实测保留用户原绑定。
- 普通话清唱测试拼接了四行并插入 4、7、10 秒间隔，其中第一行重复一次。保留三行建议，两行起止与标注相差至多 44 毫秒，第三行句首差 101 毫秒、句尾提前约 2 秒，末行留待补标。另用自制三行语音和重复句走正式进程，三行均有起止时间，换成不对应的原词后三行均留空。[GTSinger 测试素材](https://huggingface.co/datasets/AaronZ345/GTSinger)
- Core 197/197、Infrastructure 590/590，Release App/Probe 打包通过。四种界面的隔离打轴验证 137/137，包含采样及 WAV 前预检、切换模型、取消、补标、间奏、重复行和选择模型的来源回读。分发检查的 2 个软件夹具与 76 个隐私反例通过。真实音频、原词、模型和诊断留在软件包及 Git 之外。全曲实测使用同版公开录音，Apple Music 现场回录留待实际播放确认。

## 2026-11-20 · 通用日语发行目录查词

- 基于 main / 405281b，把联网查词改为通用的 Apple Music 与网易云目录核对。常规查询遇到日语名称或署名差异时，在 Apple 美区和日区按同一曲目 ID 核对正式名称，再用发行艺人、专辑、曲目数、曲序、版本和时长检查网易云发行版。遇到常见专辑名时用发行艺人缩小搜索。歌词曲名中的合作署名可由来源艺人字段核实。
- 用完整曲序和相邻曲目核对发行。相邻曲目可容许 2 秒以内的目录时长差，实际采用的曲目仍须在 1 秒内。多曲发行可核对以主唱署名的曲目，单曲仍需歌手对应。目录按专辑短期复用，网络失败与取消保留已有手动候选。策略升至 v6，保存的目录证据随原词来源离线回读，上一版固定表仅用于既有记录兼容。
- 联网重跑同一艺人两张专辑的 18 首。两张专辑分别有 9/10 和 6/8 首取得通过检查的动态原词，其中 11 首使用通用目录证据。一首的关键词查询也返回抒情版，自动结果采用原专辑的网易云版本。三首未采用曲目存在无效时间标签。另一张专辑的两首录音在常规流程中优先匹配 LRCLIB，独立实测网易云时也各自通过目录核对，其中一首采用专辑版。两组隔离资料回读分别通过 17/17 和 2/2。逐句时间尚待试听核对。
- 锁定离线依赖恢复成功，Core 197/197、Infrastructure 590/590。打包版四语原词专项 236/236，批量准备 10/10，手动查词 12/12。预览包通过分发隐私和归档复核。真实响应和验证资料留在软件目录之外，开发提交保留在本地 Git。

## 2026-11-20 · 以发行曲目核实日语原词

- 基于 main / 2eff7fc。核对一张日语专辑的 Apple Music 美区和日区目录及网易云发行版。十首 Apple 曲目 ID 跨区一致，两平台按原名、曲序与时长逐首对应，目录时长相差 0–48 毫秒。旧网易云预筛在下载歌词前拒绝了罗马字与日文原名不同、来源只列主唱的曲目。
- 为这张专辑登记十首曲目的发行映射。先核对本地曲名、专辑、团体和时长，再核对来源曲目及专辑 ID、原名、署名和时长。播放、资料库准备、手动搜索和缓存复查共用校验，保留来源元数据。旧查词失败策略升至 v5。增加录音待确认、匹配曲目无原词及时间标签无效的原因。现有译文继续依原词哈希与逐行对齐检查。
- 只读提取当前资料库中的这十首录音，使用正式查询链请求真实来源。九首通过动态歌词检查，其中八首采用网易云，另一首优先采用 LRCLIB，其网易云候选也单独验证。一首的播放格式输入和手动查询命中同一个网易云候选。未命中的录音只有一条时间标签无效的署名，保持待补齐。九首动态歌词在独立库保存后回读均通过。逐句对时待试听，现有个人库未写入。
- 已锁定依赖恢复，Core 197/197、Infrastructure 576/576，Release App/Probe 打包通过。打包版四语原词检查 236/236、批量准备 10/10、手动查词 12/12；三种非简中语言的新状态文案共 12 项校验通过。真实来源结果、缓存及截图在软件目录之外。预览包通过分发隐私检查，提交保留在本地 Git。

## 2026-11-20 · 离线自动打轴与草稿校对

- 基于 main / 12da23f。对比同一录音与无时间标签的原词。34 秒/11 句的片段中，Qwen3-ForcedAligner（audio.cpp 0.9.5、Q8、CPU）得出 10 句合法时间，扣除各自整体中位偏移后的句首绝对差中位数为 460 ms；W2V-BERT 歌声模型（`1be9145`、CPU）为 11 句及 50 ms。片段选句使用了参考范围，模型输入不含时间。该 Qwen 运行时拒绝 160 秒的整首输入，不能视为官方模型的通用限制。
- Windows 按进程回录一条 159.58 秒的录音，核对歌曲、会话、进度和采样包。以样本帧数计时，避免推进时钟的整秒抖动，并保留可听见的前奏。整首 W2V-BERT 的原始对齐中位差 140 ms，有 3/46 句误差超过 1 秒。实际工作器过滤后保留完整建议 37/46 句，其余待补，句首绝对差中位数 130 ms，CPU 约 70 秒。对照使用现有同录音 LRC，未经人工重打。单曲结果的验证范围限于该录音。
- 保留现有「制作动态歌词…」入口和 Enter/G。可按需准备约 2.6 GB 的校验组件，选择 Apple Music 连续从头播放或同版 16 位 PCM WAV，后台生成逐行草稿。未确定的起止时间留空，可整体平移或逐行修正。全部有效且用户保存后才写入个人库；保存时复核原绑定和资料库成员。录音只在内存，模型工具留在本机软件包和个人备份之外。
- Core 197/197、Infrastructure 566/566。独立运行时从已验哈希的下载缓存完成安装，使用自制 WAV 经正式进程管道返回两句及中间间隔；完整录音走实际回录与正式对齐算法。已把验证过的运行时放到本机默认工具目录，无需再次下载。预览包隐私检查通过，四种界面语言的隔离打轴检查共 117/117，另检查窄窗的输入和主题。现场未验证其他播放器、其他 Apple Music 音频输出配置、其他语言或专辑批量自动化。未修改个人歌词，未同步 GitHub。

## 2026-11-19 · 静态歌词备用与歌曲筛选

- 基于 main / c086732。播放、所选歌曲批量准备和后台预缓存优先走原有动态原词检查。全链路无合格动态结果时，才选用符合录音且正文可读的静态来源，保留原文和来源数据。支持来源提供的独立纯文本字段及确实无时间标签的正文。占位、失配和损坏的时间轴不作为静态正文采用。
- 自动静态保存为可离线显示的普通文本，保留动态拒用原因和重试状态。事务内保护手动及可靠缓存，重复查找保留已有静态绑定，可靠动态可升级。策略升为 v4，旧缺词记录按正常调度重新评估。静态歌词不生成逐行翻译任务。新增「仅有静态歌词」筛选并允许打轴，含自动及手动静态曲目。个人快照导出新增静态 TXT 和 `Static` 状态，旧版备份可继续读取，含新状态的备份应使用新版恢复。
- Core 191/191、Infrastructure 566/566，Release App/Probe 构建通过。最终包在四种界面语言各通过 59 项原词检查，另通过批量准备 10/10、翻译任务 115/115、打轴 26/26、本地化 143/143，合计 530/530。检查使用隔离资料目录和原创歌词，包括部分来源不可用、离线恢复显示、筛选重查期间升级及手动绑定保留。目检窄窗筛选。真实 Apple Music 播放和个人资料库未参与验证。
- 分发隐私检查通过，最终预览 ZIP 内容及 SHA-256 已复验。只在本地提交与打包，既有交接文件保留。

## 2026-11-18 · 句尾先衔接，发现间奏后回溯留白

- 基于 main / 3c10b82。Enter 结束当前句并立即衔接下一句。随后按 G 会清除下一句刚写入的起点，保留上一句的句尾，界面显示进入间奏并标明其起点。下一次 Enter 结束间奏并从当时的位置开始下一句。撤销 G 恢复衔接；尾奏仍用最后一句句尾标记。四种界面语言同步更新。
- Core 189/189、Infrastructure 564/564，Release App/Probe 构建通过。最终包四语打轴 89/89、本地化 143/143。隔离播放在 12.5 秒切句、21.1 秒标记间奏、39 秒回到人声，回读歌词确认空白从 12.5 秒开始。目检间奏界面，六个应用主题通过窄窗检查。未用真实 Apple Music 播放验证。
- 两项桌面焦点相关回归残留。原生右键检查在获取焦点或弹出菜单时超时，窗口隐藏后的 Space 检查为 18/19。上一版预览包同一桌面复跑也出现相同超时及 Space 断言失败。本次打轴的路由键盘、菜单和保存检查通过。
- 分发隐私检查通过，最终预览 ZIP 内容和 SHA-256 已复核，仅本地开发提交。

## 2026-11-18 · 用 Enter 标记句尾和间奏后的开唱

- 基于 main / d407bc9。Enter 单独标记听到的句尾或开唱。句尾后进入等待状态，下一次 Enter 确定下一句起点，相隔时间保存为空白。保留 Shift+Enter 一键衔接连续歌词的操作。相邻两次标记可共用时间点，倒序仍拒绝；更新四语提示和用法。
- Core 189/189、Infrastructure 564/564，Release App/Probe 构建通过。预览包的四语打轴检查 81/81，右键手动查词 12/12、本地 Space 19/19、本地化 143/143。测试核对间奏、回到歌词、撤销和保存后的空白时间组，目检等待状态，六个应用主题均通过窄窗检查。验证使用隔离播放样例，未操作实际 Apple Music 播放。
- 用户指定的 10 个本机下载为分片 `.movpkg`，初始化记录的原始音轨格式均为 ALAC，加密方案均为 `cbcs`。FFmpeg 7.1 对每曲的首段普通解码均失败；无加密分片对照用同一方式解码通过。合成 ALAC 转 FLAC 后解码所得 PCM 的散列一致。只读检查下载，未生成个人音频副本。
- 分发隐私检查通过，最终预览 ZIP 的文件内容和 SHA-256 已复核。本地提交，既有交接文件保留。

## 2026-11-18 · 静态歌词手动打轴

- 基于 main / b15f6a4。在「资料库与歌词 → 歌曲」右键打开「制作动态歌词…」。载入手动静态原词，也可粘贴或打开 TXT。开唱按 Enter，连续歌词在句尾按 Enter，接间奏时按 G，等人声进入再按 Enter。明确标记的间奏和尾奏写入空时间组。可撤销、微调时间和预览，全部标记后保存为手动动态原词。
- 用原始播放位置打轴。读取时核对录音、播放会话和时钟新鲜度，写入事务内复核资料库成员及原词绑定。既有静态文档及旧译文留在个人资料，新时间轴使用自己的原词哈希。右键目标独立于批量选择。
- Core 188/188、Infrastructure 564/564，Release App/Probe 构建通过。最终包的打轴窗口与保存检查四语共 77/77，歌曲右键查词 12/12、翻译任务 115/115、本地 Space 19/19、本地化 143/143。实际渲染复核了窄窗的保存和微调区域，六个应用主题均通过窄窗检查。打轴验证使用隔离播放样例，Apple Music 连续实际打轴尚待现场验证。
- FFmpeg 7.1 只读检查。本机 6 个普通 FLAC 均完整解码，合成 AAC 样例转 FLAC 并回读通过。本机 31 个 Apple Music `.m4p` 缓存带加密音轨标记，普通解码均失败。未写入个人音频或 Apple Music 缓存，本次完成手动打轴和格式可行性验证。
- 分发隐私检查及 2 个软件、74 个私人文件案例通过。本地预览包校验 ZIP 内容与 SHA-256，既有交接文件保留。

## 2026-11-18 · 日语罗马字与假名查词

- 基于 main / 35c9d95。歌名、歌手、专辑新增日语假名读法比较，支持半角假名、平片假名、常见罗马字写法、长音、促音、拨音及常用外来音。保留本地和来源原始字段、录音绑定指纹及原词时间轴。读法用于确认歌名或歌手时，须同时有对得上的专辑和最多 2 秒的时长差，继续检查版本与正文时间轴。同分时优先字面匹配。网易云附加署名必须覆盖原歌手并满足原有的专辑及 1 秒时长要求。
- 在现有 LRCLIB 扩展搜索和网易云普通查询的候选不足时追加一次片假名关键词，对已有直接结果沿用原流程。手动搜索也可发现对应假名。补查仍去重并沿用来源限速；备选读法只用于查找及核对，来源字段保留在来源记录。译文仍与已绑定的原词按哈希和组对齐。策略由 v2 升到 v3，已有失败按原迁移机制重新排队。
- Core 182/182、Infrastructure 564/564。模拟来源覆盖罗马字无结果、假名补查命中、现场版/错误时长/歌手被拒、备用来源译文复用、合格缓存重读以及 LRCLIB 不重复精确查询。实现参考日本文化厅的常用罗马字及外来语表记。未用猜测的汉字读音或翻译名建立录音绑定，未采集个人曲目或实测在线资料库覆盖率。
- Release App/Probe 构建通过。最终预览包按隔离资料目录运行，四种界面语言的候选诊断各 52/52、批量准备各 10/10，另手动查词 42/42、翻译任务 115/115、本地化 143/143，合计 548/548。使用原创模拟响应，未操作真实 Apple Music 播放。
- 分发隐私检查及 2 个软件、74 个私人文件案例通过，校验 ZIP 内容及 SHA-256。本地提交与打包，原交接 ZIP 保留。

## 2026-11-18 · 悬浮歌词圆角轮廓修正

- 基于 main / 85834de。只读核对当前悬浮外观与附件，使用暖纸、820 DIP 宽度、100% 圆角及原创文字重现长句换短句后两侧变尖。旧 WPF 遮罩按绘制内容范围铺满，当旧多行文字在较矮的窗口里继续淡出时，绘制范围增大，遮罩被拉长后与底板相交，造成不对称轮廓。
- 将 WPF 遮罩的源区域及目标区域固定到面板实际 `RenderSize`，用原有短边比例计算半径，保留边缘抗锯齿。使用原有原生窗口区域和玻璃裁切。未写个人外观设置。
- 在 150% DPI 的实际分层窗口上捕获暗色合成背景。旧版长转短过渡的两侧最大对称误差为 15 像素。修正版连续三个仍有旧文字超出布局的帧，边缘与实际底板参考轮廓的最大差约 2.23 像素。空白、单行、换行、中文译文、回到空白及过渡结束均通过。检测使用实际布局尺寸与屏幕位置计算，允许分层窗口整数像素高度与 WPF 布局存在亚像素差。
- Core 161/161、Infrastructure 560/560，Release App/Probe 构建通过。最终预览包用软件外隔离数据运行，圆角及原生合成 74/74（经兼容标记重复一轮也通过）、真实玻璃场景 4/4、动效 8/8、调整 45/45、外观交互 25/25、外观隔离 156/156。液态与毛玻璃的透明四角、真实背景柔化、背景颜色、连续帧、淡出及锁定穿透通过。目检旧版与修正版截图。未覆盖其他实际显示器 DPI 或 Apple Music 播放。
- 分发隐私检查及 2 个软件、74 个私人文件案例通过，校验 ZIP 内容与 SHA-256。仅本地提交与打包，交接 ZIP 保留。

## 2026-11-18 · 歌曲列表右键手动查词

- 基于 main / cc35613，在「资料库与歌词 → 歌曲」为实际歌曲行添加主题一致的「手动查词…」菜单。菜单打开时捕获右键行，原有多选继续保留。使用同一候选窗口按行信息搜索，支持改关键词、预览信息匹配度和手动确认。查询结果、进度及取消归窗口处理，关闭会取消本次搜索。
- 保存时在同一事务复核当前原生成员和打开窗口时的原词绑定，拒绝过期目标。明确确认后建立手动锁定。列表立即刷新；只有当前播放录音也确认相符才即时应用到主界面。刚读取的原生成员可经正常资料库同步确认后再进入。
- Core 161/161、Infrastructure 560/560。Release App/Probe 构建通过。使用最终预览包和隔离资料目录，四语实际右键、编辑查询、目标绑定及取消检查各 12/12，旧播放页手动查词 42/42、原词获取 51/51、批量提速 10/10、翻译任务 115/115，合计 266/266。已目检菜单与候选窗口。搜索使用模拟来源，未操作真实 Apple Music 播放或个人库。
- 分发隐私检查及 2 个软件、74 个私人文件夹具通过。预览仅在本地打包，校验 ZIP 条目及 SHA-256。原交接文件留在工作区，未同步 GitHub。

## 2026-11-18 · 所选歌曲批量准备提速

- 基于 main / 093cd85，按批准的第一版方案改造歌曲页「准备所选原词与译文」。首轮以本地绑定和 LRCLIB 精确查询为主，合格原词先写入并显示。未命中在运行中显示「等待补查」，第二轮沿用常规搜索、备用来源和扩展查询，随后准备中文及任务。播放查词继续优先，沿用原有来源限速和自动采用规则。
- 相同录音的资料库行共用一次查询。精确查询的候选和无结果响应传入补查，避免重发相同请求。中文准备复用同一轮已成功取得的网易云候选，继续核对当前绑定和正文对齐。按原生来源及歌曲 ID 查询单首成员，原词写入在事务内再核对完整元数据，保留人工和在途已有可靠绑定。
- 合并进度更新。运行中通过已确认成员清单更新可见状态，避免在每次进度变化时重读原生库，保留搜索和选中项。固定夹具中，首批原词在阻塞的补查返回前已显示。四行、三个不同录音共 11 次请求，备用来源命中的原词及译文合用一次搜索和一次歌词请求，省去二次联网。最终三个资料库行有原词，未命中的行保留实际原因。另以 3,000 行内存 SQLite 夹具核对 200 次成员验证，读取量由 600,000 行降为 200 行，查询计划命中两个复合主键。夹具结果仅用于验证流程和开销，未测实际整库联网提速。
- Core 161/161、Infrastructure 559/559。Release App/Probe 构建通过。四语本地化在 Release 构建中各 143/143。使用最终预览包及隔离资料目录验证，四语批量界面各 10/10，原词获取 51/51、翻译任务 115/115、译文 145/145、搜索提示 84/84，共 435/435。目检首批界面截图。已有筛选检查改为等待实际筛选结果，避免固定延时引起的时序失败。个人资料与 Apple Music 实际播放未参与测试。
- 分发隐私检查及 2 个软件、74 个私人文件夹具通过。本地预览包复验内容与 SHA-256，保留原交接文件。变更针对所选歌曲批量准备，后台全库预缓存的调度仍沿用原流程。未同步 GitHub。

## 2026-11-17 · 长尾段判定、逐曲拒用诊断与相关失败重评

- 基于 main / 13ff1ac，先记录需求和执行计划。55% 尾段比例改作风险信号，长尾段例外要求来源全文与同步正文规范化后顺序一致、至少六组/80 字符/三种不同正文、时间展开至少一分钟；段落标记不充当有效正文。保留原有录音版本、歌手、时长、范围、格式及覆盖检查；不补造时间戳、不推定器乐或语义已审核。
- Core 共用 Decide/Select 及具体拒用原因。播放、后台与资料库准备保留逐首诊断；来源不可用单列，避免写成普通无结果或误记长期失败。工作区投影缓存包含原因修订，行内提示限定在列表范围，悬停/单选显示全文，准备结束强制刷新，成功不显示旧拒用原因。候选弹窗改称「歌曲信息匹配度」，独立显示自动检查结果，手动确认仍可用；新增四语文案。
- 匹配策略为 v2，保留旧两列失败表与 SQLite user_version=5，新增策略侧表与一次性重排标记；旧失败记忆不沿用，当前失败按相同到期戳验证，兼容旧进程后写。只读打开不迁移，保留人工/可靠缓存与重试偏好。自动保存事务内保护人工锁定并核对当前库成员；重评专用 onlyIfMissing 保护任何已有绑定。
- Core 161/161、Infrastructure 557/557，共 718/718。新增覆盖长尾全文/顺序/缺段/段落标记、元数据满分但正文拒用、旧负缓存失效及幂等、旧写入到期戳、迟到成员、手动/已有绑定偏移保护、来源错误与逐曲原因缓存刷新。Release App/Probe 构建成功，App 0 警告/0 错误。
- 最终 lyric-tail 预览包用自身 Microsoft host、软件外独立 --data-dir：四语新增获取 UI 各 51/51（实际准备按钮、失败后成功刷新、六主题宽窄列表与六主题候选弹窗），相关翻译任务 115/115、译文/简繁 145/145、搜索提示 84/84；同一实现的四语本地化各 143/143，合计 1,120/1,120。已查看中文列表与英文弹窗实际渲染截图；未操作真实播放或把 UI 检查当作 Apple Music 现场同步验证。
- 用户授权的个人库相关范围共 171 首，先保存一致 SQLite 快照，复用本地来源响应后查询剩余成员；一次性策略重排同为 171。结果为新保存 11、已有可靠缓存复核通过 24、保留待确认旧绑定 1、仍拒用 135，来源错误/陈旧成员/剩余均为 0。135 个新查询拒用中，61 仅静态、27 歌名不符、19 艺人不符，其余为版本、时间轴、格式、正文覆盖等检查；保留的待确认旧绑定也已记录具体矛盾原因。现有全部原词文档、绑定及偏移与快照一致；11 个新增绑定均通过新策略，指定示例的保存正文与来源逐字一致。未写译文库，未开启自动预缓存、改变暂停偏好或切换播放；私人范围/响应/快照/逐曲报告在软件外，未进入 Git 或包。
- 分发隐私检查通过，2 个软件夹具和 74 个私人文件反例通过。独立本地预览包含使用说明、计划和记录，最终文档更新仅重封装已测试二进制并核对 ZIP 全部条目及散列。未推送 GitHub；原交接 ZIP 保留。仍需用户在完全退出旧实例后启动新包体验现场播放；自动文字检查不保证听音或语义核对，未通过者继续手动确认。

## 2026-11-17 · 原词获取路径只读排查

- 基于 main / 219594e，按用户要求对比资料库准备、播放自动查词及手动候选链路；本次没有修改获取/缓存规则、当前个人数据库、歌词绑定或运行程序。
- 通过只读查询和现有 Core 函数重放来源响应，确认候选元数据 MatchRules.Score 与 AutomaticLyricsMatcher.Assess 是独立检查：界面“置信度”只显示前者，未显示后者的拒绝原因。现有两分钟以上歌曲最后非空时间戳不足 55% 的硬性门槛会在全文覆盖对照前直接拒绝，存在对长器乐尾段候选误拒的设计问题；去除时长输入的诊断对照可通过来源文本覆盖检查，此对照只在内存执行，不用于保存歌词。
- 批量与播放的网络候选选择共用同一检查器；播放额外读取当前已加载 Apple Music TTML、保留手动/缓存，手动搜索也不自动建立绑定。另核对来源不可用历史和六小时失败记忆机制，区分来源故障、匹配/完整性拒用和界面笼统状态。不能据一个案例将全库失败归为同一原因。
- 实际曲目、响应、评估结果和只读诊断报告只放在软件外个人诊断目录，不进 Git 或软件包。未切歌/操作原生窗口，未逐首重查全部缺失歌曲，未重跑无关 UI/单元或现场同步；此提交仅记录调查，不作为修复完成。

## 2026-11-17 · 搜索框光标与占位提示重叠

- 基于 main / 88f2dbc，定位资料库「歌曲与译文」搜索框仅按空文字控制占位提示，聚焦后仍显示，导致插入光标穿过提示；音乐浏览存在同样逻辑。
- 两处复用 SearchHint 本地事件处理：只在文字为空且没有键盘焦点时显示提示；获得焦点、输入和聚焦清空均隐藏，空框失焦恢复。保留 TextBox 实际文字、搜索 debounce/筛选、主题焦点样式和 Automation 名称；不改变命中区，不新增全局订阅。
- Release App/Probe 构建成功，App 0 警告/0 错误。新增隔离 --verify-search-hints，操作实际两处控件，覆盖空框/聚焦/输入/清空/失焦及无障碍/命中行为；全部六主题、四语各 84/84，共 336/336。最终 search-hint 包自身 Microsoft host 再验四语 336/336，翻译任务回归 115/115，同包合计 451/451；已查看实际聚焦截图确认光标周围无提示文字。
- 本次仅修改 UI 提示状态，未重复运行无关单元/真实播放/模型性能套件；不把 UI 检查当作 Apple Music 现场同步验收，未覆盖所有 DPI/输入法。分发隐私检查通过，补记录后仅重封装已测二进制并核对 ZIP 内容。原始报告只在软件外隔离目录；保留原交接 ZIP，仅本地提交，不推送 GitHub。

## 2026-11-17 · Argos 法德西日韩语适配

- 基于 main / 6870b2b，先记录多语言需求和执行计划，按用户要求继续实施。新增法、德、西班牙、日、韩语译中；官方当前可用路线为源语言→英语→中文，源记录明确写入中转，沿用英文直译与旧机翻身份，不将机器稿标成人工审核。
- 保持原 16 组件英文锁及 `RuntimePath` 散列 368c62a38216 不变，五个源模型单独按 SHA-256 原子安装到机器工具目录的 source-models；元数据/版本/原 README 已实查。新增模型合计 738.3 MB，全套约 856.5 MB；按语言准备，英文旧环境可直接继续使用，下载缓存复用，半装/坏模型不影响已好的英文。保留不同包的原许可/credits，不把德/日/韩未统一声明的来源泛称 CC BY；权重不随软件/Git/个人备份。
- 新增「原词语言」自动识别和六个指定项，四语文案、全部主题下拉菜单及动态下载量。选择立即保存，独立于界面语言；每首队列保存选择，旧 JSON 默认自动识别，续做沿用当时参数，明确重选可更新待办。强文字信号与本机 ELS 结合，未知/未支持语言拒绝；手动选择不能绕过明显脚本冲突。
- worker 保持单组输入/输出，经英语中转仍绑定原始组，不增加/借用时间戳、不持久化中间英语。仅保留英→中和当前源→英模型，换语言释放旧源模型，缓存按语言和原文区分。保留 CPU int8/两线程、网络入口禁用、超长/异常拒绝、取消/超时杀进程；结束退出后恢复按钮，语言切换/新任务屏蔽旧就绪和完成回调。
- 保留已有译文、在途人工/来源/agent、原词和库成员复核；六条精确白名单路径都可安全升级来源/agent，保留旧版和部分稿明确采用。新增日文々/汉字组及韩文分解字母处理，避免日文常见叠字符号被误拒或其他汉字行遗漏；不宣称解决纯汉字/单首多语语义歧义。
- Release App/Probe 构建成功，App 编译 0 警告/0 错误。Core 157/157、Infrastructure 550/550，共 707/707；比本次基线新增 60 项，涵盖六语路由、地区标签、未知/脚本冲突、精确来源身份、独立模型就绪/损坏、旧新队列和备份、语言保存、日韩分组，以及全部六条路径在 agent 先后两种创建顺序下的升级/历史/部分稿保护。
- 从官方取得并固定五个真实包后，逐个校验/解压并复用旧英文环境；真实六语工作流与 ELS 自动识别通过。原创两句加空白/重复的夹具，原词 SHA-256、组索引、重复和空白保持，五个中转来源正确；单工作进程切换后租约释放、取消释放通过。缓存条件下额外语言样例首切换约 0.34–0.89 秒；另一次含切换采样峰值约 474.4 MiB，不作为整库速度或语义质量保证。
- 最终 argos-multilingual 包使用自身 Microsoft host 和软件外隔离数据：四语各离线 UI 48/48、本地化 143/143，翻译任务 115/115、译文/简繁 145/145、资料库标签 289/289，合计 1,313/1,313。四语离线 UI 的实际「翻译当前歌曲」使用真实 Argos 法文中转并验证数据库/渲染/按钮恢复，批量与暂停使用可控夹具；六主题宽窄布局和实际下拉表面颜色检查通过，已查看中英文及不同主题截图。
- 复核中补齐完成任务释放进程后的独立控件刷新与语言切换版本号，修正过时完成回调可能覆盖新状态的竞态。初次新增 Windows 测试宿主还原等待后，仅终止该宿主还原进程，改用已构建 Windows 组件在现成宿主完成六语 ELS/真实工作流测试；没有将还原未完成当作测试通过。原始工具、下载和测试资料保留在忽略的 .tools 与软件外 LumaLyrics-ArgosChecks / LumaLyrics-ControlChecks，不入 Git 或分发。
- 分发验证通过 2 个软件样例和 74 类私人/模型拒绝案例，新增 source-models 目录边界；公开模型锁和许可指南可随软件。最后仅补公开文档与分发边界规则，重封装已测二进制并核对全部 ZIP 内容散列。未操作真实 Apple Music 或用户歌词；未覆盖全新机器、全部 CPU/DPI/弱网/单首混合语种，网络证据不冒充全机防火墙断网验收。仅本地提交，保留原交接 ZIP，不推送/发布 GitHub。

## 2026-11-17 · Argos 离线基础机翻

- 基于 main / 990b30f，先写并执行 `docs/superpowers/plans/2026-11-17-argos-offline-translation.md`。首版为没有 agent 的用户提供英文→中文基础兜底，现有来源/手工/AI 译文优先；不对概念专辑语义质量作保证，不做自动转译。
- 固定 Argos Translate 1.11.0 Package/tokenizer、CTranslate2 4.6.0 CPU int8 与 Python 3.12.10 embedded，16 个官方 HTTPS 组件约 118.2 MB，下载逐件校验字节数与 SHA-256、安全解压、临时目录完成后切换。显式准备可暂停/重试，也会强制校验重建并使用固定原创句子启动自检；工具/模型在机器工具目录，不安装 pip 或系统 Python。已有确切歌词分组，绕过高层 Stanza/Torch 自动分句依赖。完整 wheel 和模型原许可保留，补齐 OPUS-MT CC BY 4.0 作者署名。
- 新增逐组离线工作流：确切原词 SHA-256、绑定、录音/成员与修订复核；不改原词、空行、时间戳或偏移。已有任意有效译文不覆盖；在途手工/来源/AI 更新及原词/来源变化阻止迟到写入。队列在个人目录逐首原子保存，暂停/退出保留未完成歌曲，不在启动时擅自续做。个人备份含可读队列与译文快照，软件/Git 排除个人队列、wheel 和模型档案。
- 来源和新旧 agent 任务可升级非手工机翻并保留历史；部分 agent 稿需要明确采用。保留 Draft/Review 真实属性，机翻来源不误标 AI；复用共用中文开关，不擅自开启显示。
- 总览增加主题面板、组件准备、当前歌曲、继续/暂停、计数和有限错误说明；歌曲多选菜单增加基础机翻。四语文案完整，进度随页面加载订阅/卸载，后台任务随应用退出取消。覆盖统计和列表随机翻更新，合并半秒内的重读；进度按序投递，避免线程池回调倒序。按钮沿用主题、键盘焦点和布局范围。
- Release App/Probe 构建成功；Core 157/157、Infrastructure 490/490，共 647/647（新增离线专项 33 项）。测试覆盖空白/重复分组、哈希变化、取消忽略/迟到、已有及并发手工保护、语言门禁、无效组数、失败隔离/续做、source/agent 两种创建顺序的升级及历史/部分稿、备份还原、安全路径、下载散列和锁。
- 实际从干净工具目录下载并校验组件；最后固定 v2 环境重建及真实 CPU 工作流只用原创夹具，3 组约 2.41 秒、子进程峰值约 149.9 MiB、CPU 1.36 秒。原始空白/重复组保留，Python 网络入口阻止探针通过，取消和结束释放进程/租约。确认实际载入机器工具目录中的 MSVCP140：来自已校验 NumPy wheel 的微软签名、未修改本地副本；VCRUNTIME 来自 embedded Python，未安装系统运行库。
- 最终 argos-offline 包使用自身 Microsoft host、软件外隔离资料目录：四语各离线 UI 34/34、本地化 143/143；翻译任务 115/115、译文/简繁 145/145、资料库标签 289/289，合计 1,257/1,257。离线 UI 使用可取消固定引擎夹具，真实模型另外通过上述基础设施工作流；已查看中/英/日及不同主题的实际截图，统计确认为中文完整 4/4。分发检查通过 2 个软件样例与 73 类私人/模型档案拒绝案例。
- 保留前轮失败：首次模型运行发现 setuptools 新版移除 pkg_resources，固定 80.9.0 后通过；UI 夹具选到显示页/异步 Invoke 未等待启动的失败已修正。代码/截图复核另发现覆盖统计戳遗漏机翻进度，现已修正。既有英文翻译任务夹具含中文按钮硬编码，本轮相关旧专项以简体执行；新面板/四语实际页面本地化均通过。原始报告与下载仅在 软件外的隔离目录和忽略的工具缓存，不进入 Git/软件包。
- 限制：首版仅英文，短句/同形词识别有歧义，超长或异常输出整首不写入。没有操作真实 Apple Music、用户歌词或资料，也未覆盖全新机器、全部 CPU/DPI/显示器；网络证据为 worker 禁用入口探针，不冒充全机断网验收。最后仅补文档、整理测试源 EOF 和重封装已测二进制；核对 ZIP 文件集合/内容散列。仅本地提交，不同步/发布 GitHub，保留用户原开发交接 ZIP。

## 2026-11-17 · 主窗口与悬浮歌词共用中文译文开关

- 基于 main / 8945dd3，按用户最新要求统一译文开关。ShowChineseTranslation 为唯一状态和持久化字段，旧 OverlayShowChineseTranslation 仅作代码兼容别名且不序列化。旧设置两值冲突时主窗口优先；仅悬浮字段存在时采用其值。加载不覆盖原文件，正常保存后写单值，默认关闭。
- coordinator 改为单参数开关 API，主窗口、悬浮工具栏、设置及两处渲染均使用同一状态。设置移除独立双开关，改为一个“显示中文译文”，四语说明和提示同步；简繁按钮跟随共享状态，原词/译文内容、简繁选择、字体档案和主题独立性保留。同步最新仓库约定、README、中文译文指南、发布记录与计划，旧规则记录保留作为历史。
- 新增 6 项迁移/唯一值回归，更新原独立行为、界面语言及个人备份测试。Core 157/157、Infrastructure 457/457，共 614/614；Release App/Probe 构建成功，0 警告/0 错误。源码译文 145/145、交互 70/70、本地化 143/143 通过。
- 最终 shared-translation 包自带 host、软件外隔离目录：译文/简繁 145、交互 70、翻译任务 115，共 330；四语本地化各 143，共 572；同包合计 902/902。实际 ToggleButton/设置入口验证同步、立即保存、外语译文关闭后简繁隐藏、空白/纯音乐/偏移保留；已查看实际单开关设置截图。未操作真实播放或修改运行中的用户资料，未重跑完整 UI 和所有 DPI/多屏专项。
- 分发隐私检查通过；最后仅补注释/文档并重封装已测二进制，核对 ZIP 内容散列。仅本地提交，保留原开发交接 ZIP，不推送 GitHub。

## 2026-11-17 · 主窗口简繁按钮独立显示修正

- 基于 main / ca645b6，用户关闭主窗口译文后仍看到简繁按钮，核对原实现把独立悬浮译文开关也纳入主窗口条件。按此次反馈改为中文原词或主窗口译文开启时显示；悬浮开关不再传入可见性函数，保留独立译文开关与共享的简繁设置，不修改用户设置。
- 同步仓库约定、当前指南、发布说明与原实施计划的后续记录。更新 Core 规则测试并增加真实主窗口 ToggleButton 关闭、悬浮仍开时必须隐藏的 WPF 回归，避免只测两个开关同时关闭。
- Core 157/157；Release App/Probe 构建成功，0 警告/0 错误。最终 main-script-visibility 包自带 host、软件外隔离目录：交互/页脚 70/70、译文/简繁 145/145，合计 215/215；中文原词、静态词、隐藏后选择、主/悬浮独立与窄窗布局通过。本轮未重跑基础设施或六主题字体菜单专项，产品字体菜单未变，未操作真实播放。
- 分发隐私检查通过，最后补文档后重封装已测二进制并核对 ZIP 文件散列。仅本地提交，保留原交接文件，不同步 GitHub。

## 2026-11-17 · 简繁显示条件与添加语言菜单

- 基于 main / 48fdf8e，核对播放页现有“中文原词或任一中文译文开关开启时可见”规则，保留两处独立开关和隐藏时的已选简繁值。补齐静态中文识别，逐行排除元数据/署名，避免同时间组内署名遮蔽实际中文歌词；可检测日文/韩文不因汉字被误判。
- 添加语言字体原用默认系统 ContextMenu，现改为显式应用主题样式，绑定主应用 CardBrush、CardRadius、ControlRadius、文字、滚动条与交互色，语言名称和标签两栏显示，限制宽高并允许滚动。保留 MenuItem 原生点击、方向键/Enter、已添加项排除及字体编辑保存/取消/悬停语义，不改变独立悬浮外观。
- 新增 5 项 Core 回归，Core 157/157；Release App/Probe 构建成功，0 警告/0 错误。基础设施未改，本轮未重跑其测试。源码字体 208/208、交互/页脚 69/69 通过，含 6 主题菜单尺寸/样式与键盘添加、静态中文/外语元数据、隐藏选择保持。
- 最终 language-controls 包使用自带 Microsoft host、软件外隔离资料：简体字体/菜单 208、交互 69、译文/简繁 145，英文字体/菜单 208，合计 630/630。已查看 Liquid、Material、Paper 简体菜单与 Frost 英文菜单的真实截图；验证两种界面下的六应用主题。未改用户设置、未操作真实播放，未覆盖全部系统缩放/屏幕组合。
- 更新发布说明、中文译文指南与实施计划；分发隐私检查通过，最后补文档后重封装已测二进制并核对 ZIP 文件内容散列。仅保存本地 Git，保留原交接 ZIP，不推送 GitHub。

## 2026-11-17 · 运行性能优化

- 基于 main / 4564902，重点处理专辑翻译任务解析、封面像素缓冲与歌词行更新。任务列表/接收器在 SQLite 排除 AlbumContext 后读取；默认完整请求 API、源请求、身份哈希与导入校验保留。导出复用先筛同一绑定的待办，接收扫描先筛待办，避免为每首加载全部历史专辑内容。
- 主封面解码最长边限制为 1024，短边等比、小图不放大；不改原文件、高清计数和主题取色来源。缩略图增加总像素预算约 16 MiB，保留既有项数上限和刷新清理，淘汰后按需重载。普通歌词切换只更新前后两行；主题/布局/初始更新仍全量，完成时释放动画时钟并用 brush 身份防止旧回调打断新动画。
- 原创 40 首 × 20 组夹具，各三轮独立进程对比：导出平均 3.13 s → 1.54 s，累计分配约减少 79%；任务列表分配约 23.24 MB → 1.82 MB、保留托管堆约 5.46 MB → 0.32 MB，耗时约 92.8 ms → 81.8 ms。详见 [性能报告](runtime-performance-2026-11-17.md)，不将托管堆或像素预算当作整个进程改善比例。
- Infrastructure 451/451 通过（新增 2 项列表投影/原请求/校验/取消回归）；Release App/Probe 构建成功，0 警告/0 错误。Core、原生播放器控制及个人数据未改，本轮未重跑 Core 测试或操作真实播放。
- 首轮源码性能专项 58/58。随后传入未单列的 artwork-themes 参数，实际进入完整回归，结果 1,935/1,936；唯一失败为旧检查仍要求 1200 像素解码。更新为产品明确的 1024×1024、冻结图像与真实占位状态检查，未放宽误差；同时新增完成动画时钟释放检查。原始失败记录保留于软件外。
- 最终 performance 包自带 host、软件外隔离资料：性能 59/59（含实际动画完成释放）、播放时钟 15/15、任务交接 115/115、完整 UI 回归 1,936/1,936，同包合计 2,125/2,125。已查看最终 Frosted 封面/高亮截图。未对真实音乐库长期运行、所有多屏/DPI 给出未经测量的改善承诺，没有产品级强制 GC/工作集裁剪。常规开发保持本地提交，不同步 GitHub，保留用户交接 ZIP。
- 最后交替启动旧/新包各三轮，复用对应的 40 任务原创夹具，15 项只读模拟时钟检查各通过（共 90/90）。窗口句柄时间旧包 1433/1186/1186 ms、新包 1239/1132/1184 ms，差距不稳定，不声称显著启动提升；该检查期间采样私有峰值均值约低 6.9 MB，只代表此夹具。详细采样口径见性能报告。最后补文档、冻结二进制重新封装并核对 ZIP 内容散列。

## 2026-11-17 · 专辑语境与信达雅翻译提示词

- 基于 main / f876735，按用户要求将专辑作为翻译理解和风格单位。新增可选 AlbumContext 请求字段，携带同专辑确认成员的可用原词逐组快照、对应哈希的现有译文、来源与 AI/个人属性。使用既有保守专辑分组，原生资料不可用时按来源/专辑/艺人回退；缺词、纯音乐和未确认曲序明确说明，不联网补内容、不把参考成员升级为输出授权。
- 批次共用一个语境构建器，同专辑跨分块引用同一快照；单首也导出参考。任务复用比较语境，参考变化或旧任务无语境时生成新任务。旧请求可继续读取，结果协议/时间轴不变；单文件 8 MiB 上限在登记前检查，不截断原词或专辑语境。
- 更新复制入口、单首与批量模板：先统筹专辑人物/称谓/指代、术语、意象和语体，批量按专辑连续处理；专辑约定写 agent 自有进度，续做先复核。强化忠实、自然、诗性及双向复核，要求保留原意/歧义/力度，不猜剧情、性别或曲序；旧译文仅作参考，不复制错误。增加 Result 骨架解析/序列化流程、进度示例和回执状态解释。
- 新增 6 项专辑回归，覆盖单首带其他成员原词/已有个人译文但不创建额外任务、同名不同艺人/版本隔离、缺词/错哈希参考、跨块共享、语境变化后不复用旧请求、旧请求兼容。最终 Infrastructure 449/449；Release App/Probe 构建成功，0 警告/0 错误。Core 未改，本轮未重跑。
- 使用最终 album-translation 包自身 Microsoft host 与软件外隔离目录：翻译任务 115/115、译文/简繁 145/145，共 260/260。核对实际生成的 10 份夹具请求全部含专辑语境（成员数 6/7/10），已查看任务页 Liquid 截图。软件分发隐私检查通过，个人真实任务/译文未修改，未调用翻译模型或操作真实播放。
- 更新中文译文指南、发布说明与实施计划；旧 MD 不自动升级，需新生成任务，新旧任务不应同时交接。质量流程尚无真实跨模型语义评测，不承诺提示词能保证所有模型的文学质量。最后仅补文档并重新封装已测二进制，常规开发保持本地 Git，不同步 GitHub，保留用户交接 ZIP。

## 2026-11-16 · 中文翻译 agent 提示词分析

- 基于 main / 727a956，检查复制入口、批量/单首模板、动态 Result 骨架、格式校验、接收器和既有测试。记录三层交接结构、当前优点及提交前校验、不可变字段复制、翻译自检、用户附加要求、任务状态与大批量恢复方面的缺口，见 [分析报告](translation-agent-prompt-review-2026-11-16.md)。
- 区分模板问题与需要程序配合的取消回执/旧任务更新问题；指出结构校验不等于语义校验。仅静态阅读，未运行模型、测试或修改个人任务，未改产品代码；分析与本记录仅提交本地 Git。

## 2026-11-16 · 音乐库封面关联修复

- 基于 main / 19400fb，新增只读 MusicLibraryArtworkCatalog。按当前原生歌曲 ID 或 SourceKind=45 的确认专辑引用取得封面来源，再按原有缓存键找到图片；校验尺寸和 SHA-256，无可用缓存则使用经格式/尺寸检查的原生本地图片。原生索引暂缺时仍保留已有精确关联，不通过名称猜测。歌曲、专辑、歌单共用结果。
- 不修改个人关联数据库、不恢复下载或删除暂停标记。每次后台加载按唯一图片验证一次，取消时终止；沿用页面已有刷新、缩略图清理、陈旧结果丢弃与浏览上下文保持逻辑。
- 新增 8 项回归，覆盖 ID 更换、当前来源优先、损坏/缺失缓存、原生本地图片、确认专辑引用、索引暂缺及取消。Infrastructure 全部 443/443 通过；Release App、Probe 和临时只读探针构建成功，0 警告/0 错误。Core 未改，本轮未重跑其测试。
- 生产只读目录对当前个人资料的检查由 0 张带图专辑恢复为 289/289、歌曲 3,086/3,086。软件外复制一致的个人封面数据库与图片，关闭联网、后台预缓存、原生歌词读取、悬浮显示及全局快捷键，用最终包开启独立资料目录；Computer Use 查看实际页面，当前可见专辑均为真实封面。未向 Apple Music 发播放/切歌命令，没有替换用户正在运行的旧实例。
- 最终 artwork-rebind 包使用自带 Microsoft host 完成音乐库/专辑/封面 UI 专项 108/108，覆盖导入后刷新、上下文、PNG/JPEG .img 解码及同路径替换；分发隐私检查通过。现场计数与 UI 专项分别验证真实资料和原创夹具，不声称逐张人工查看全部专辑。个人测试副本仅在 软件外的隔离目录，未进入软件包或 Git。
- 最后补齐文档并封装冻结二进制；仅本地提交，保留原交接包，不同步 GitHub。历史问题调查见下条与诊断报告。

## 2026-11-16 · 音乐库专辑封面缺失诊断

- 基于 main / 181b4c3，按用户要求检查当前看不到专辑封面的原因。现场专辑页为 289 张专辑、3,086 首歌曲，可见卡片均为占位图；生产只读目录返回 0 首带封面路径的歌曲。
- 确认原生歌曲 ID 与历史封面数据库完全不匹配，来源路径一致。缓存 573 张图片全部存在且具有 JPEG 文件头，抽查两张通过页面同样的 WPF `.img` 路径解码。现行原生封面直接来源的 290 个唯一键中，有 277 个对应本地图片可供后续校验复用。
- 自动预缓存关闭且有暂停标记；页面刷新不执行封面索引同步。详见 [诊断报告](album-artwork-audit-2026-11-16.md)。本轮只读，不恢复下载或改个人数据、不操作播放；未实现修复，不把图片存在等同于全部图片散列/像素验证通过。
- 只读临时探针 Release 构建通过（0 警告/0 错误），未改产品代码，未重跑单元/UI 回归或生成分发包。仅提交匿名诊断与开发记录；保留用户交接包，不同步 GitHub。

## 2026-11-16 · 播放时钟修复

- 基于 main / 00154cb，按用户要求修复时钟。播放锚点改为快照的单调采集时刻，暂停冻结到采集时、恢复只计算已经观察到的播放区间与投递耗时；暂停前证据在后续轮询中继续受恢复边界限制。原词、译文、哈希、时间戳、手动绑定及单曲/全局偏移均未修改。
- 新的有效源位置直接校准，去掉 35% 历史加权，保证新证据到来后不同采样/投递历史的消费者收敛。保留估计来源整秒重复值的插值；可靠来源可明确报告原地停滞。倒序采集/过时时间轴不能撤销新 seek，速率变化独立生效，无穷/NaN 位置拒绝，证据时效同时计算来源年龄和投递耗时。
- 主播放刷新从 Background 改到 Render 优先级。保持 33 ms 播放刷新、500 ms 闲置刷新、原有 seek 编辑语义和共享原词/译文/悬浮时钟。
- 新增 18 个时钟回归用例，首轮扩展测试为 15/27，确认旧实现有 12 项失败；最终时钟相关 31 项随 Core 全部通过。最终单元测试 Core 152/152、Infrastructure 435/435，共 587/587；Release App/Probe 构建均 0 警告、0 错误。
- 新增 --verify-playback-clock，通过生产 coordinator 队列验证延迟投递、暂停/恢复、seek、进度条、原词/译文及偏移。新增显式只读 --verify-live-clock，关闭联网/原生原词/资料库任务，只启动媒体来源，不发任何播放、切歌、seek 或原生 UI 命令；原始记录用软件外 JSONL，沿用分发边界禁止规则。
- 首轮源码现场检查 199 个播放样本、21 个新位置，时钟对新源时间轴最大差约 0.0047 ms；界面最差落后 171.117 ms，150 ms 检查未通过。提升刷新优先级后再次采到 200 个播放样本、21 个新位置，最大时钟差约 0.0038 ms，界面最大差 93.4534 ms，通过原有阈值，未放宽检查。
- 最终产品逻辑的源码 UI 专项：时钟 15/15、译文/简繁 145/145、seek/滑条 124/124、现场 3/3。已查看原创双语时钟截图。之后仅把现场日志后缀改为 JSONL 并让截图等待已有过渡完成；打包后的验证结果追加在后面。
- 限制：上述毫秒差仅指程序与同一 GSMTC 新位置的投影计算，不代表声卡输出或歌声精度；本轮真实 Apple Music 仅连续播放只读采样，真实暂停/恢复/拖动未操作，对应路径使用单元与隔离 WPF 回归验证。原始现场报告在 软件外的隔离目录，未提交 Git，不同步 GitHub。
- 最终 clock-sync 独立预览包通过分发隐私检查，使用包内 Microsoft host、软件外独立资料目录验证：时钟 15/15、译文/简繁 145/145、seek/滑条 124/124、现场 3/3，共 287/287。现场 200 个播放样本、21 个新位置，最大新位置投影误差约 0.0043 ms、最大显示差约 62.7456 ms。该值是本次采样结果，不是所有设备/负载下的保证；未使用它声称音频级同步。最后仅补齐记录并重新封装，保留已测二进制。

- 最终包独立 Probe 再次只读采集 100 个播放样本、20 个新位置，新位置投影最大差约 0.0249 ms；未发播放控制命令。ZIP 的 892 个文件与分发目录逐项比对内容散列一致。

## 2026-11-16 · 播放时钟只读检查

- 按用户“先检查播放时钟”要求，从 main / 3a93ffc 检查源码、现有测试及正在运行的 ui-polish 预览包。只新增[诊断报告](playback-clock-audit-2026-11-16.md)，没有改应用、个人资料、歌词/译文、偏移或媒体控制状态。
- SDK 10.0.402 执行现有 ClockTests，13/13 通过。另用真实 PlaybackClock 和模拟时间运行 8 个诊断场景，5 个满足期望、3 个未满足：恢复播放旧时间轴的投递补偿遗漏（模拟落后 2 秒）、短暂停顿被纳入推进（模拟超前 1.8 秒）、重复位置时速率变更未应用。报告保留可复现步骤；未把失败诊断冒充通过的回归测试。
- 用户主动开始播放后，采集两轮各 100 个时钟样本及 92 条媒体事件；源位置均为整秒，同一匿名录音、Playing、速率 1。观察到约 1.021 秒内原始位置增加 2 秒，当前时钟向前校正约 934 ms。文件/单曲/全局偏移为 0。
- 只读主窗口 UI 进度的 5 个区间内样本约落后独立探针 268–585 ms；尚未分离调度、辅助功能采样和两实例插值差异。原生窗口未返回辅助功能树，没有激活/还原它。本次没有录音或实际暂停/恢复/seek 测试，不能认定已测得相对歌声的绝对误差。
- 现场轨迹、UI 进度摘录及模拟结果只保存在软件外的隔离目录，Git 仅包含匿名汇总和原创模拟步骤。无产品行为改动，未重跑整套 UI 回归、未构建分发包、未推送 GitHub。

## 2026-11-11 · 接手开发与切换本地记录

- 接手基线为 `main` 的 `571ba0e4f825ac5f953ff563ff5a14d06030a5c6`，应用源码基线为 `2a5524269abda90fb040569d4465e1e16cad0e96`，版本为 1.1.0。
- 外层 ZIP 的 SHA-256 与校验文件一致。归档清单所列 781 个文件的大小与散列全部通过校验。清单的提交和源码树与接手前的本地仓库一致，bundle 含完整 `main` 历史及 `v1.0.0`、`v1.1.0` 标签。
- 在临时目录验证了从原包离线恢复。恢复后的提交、源码树和版本标签与清单及 bundle 一致，`git fsck --full` 通过，仓库无远端配置。
- 更新协作规范、接手说明及文档入口，后续交付使用本地提交和本记录。当前开发仓库已移除 GitHub `origin`，原交接 ZIP 和校验文件保留用于离线恢复。
- 校验并安装了项目锁定的 Windows x64 .NET SDK 10.0.402。`scripts/common.ps1` 选择仓库内 `.tools/dotnet` 中的 SDK。
- 本机执行 `scripts/build.ps1`，锁定依赖恢复和 Release 构建通过，0 警告、0 错误。执行 `scripts/test.ps1`，469 项单元测试全部通过（Core 92、Infrastructure 377）。
- 本次提交仅涉及交接文档和开发记录。应用未启动，旧机的界面和 Apple Music 实测结果见[接手说明](../CODEX_HANDOFF.md#7-验证基线与在新机复核)。

## 2026-11-11 · 主窗口页面、计时与封面修复

- 设置、诊断、资料库快捷入口改为主窗口内嵌页面，兼容已有独立窗口验证入口。完成、页面切换和退出会清理编辑状态与订阅。
- 播放时钟补偿快照投递延迟，新增播放／暂停回归测试。队列封面支持时长缺失、唯一专辑及重复条目，保留冲突检查与严格的选歌验证。当前播放复用媒体会话封面，手动刷新重载封面索引。
- 新增只读计时探针；显式传入 --play 可短暂播放当前暂停曲目，采样后在同一曲目上恢复暂停。报告保存到个人目录。
- 实机采样 100 点，全为 Playing，GSMTC 整秒更新，插值平均超前最近整数位置约 657 ms。当前歌曲的文件、歌曲和全局偏移均为 0。该结果验证时钟路径，歌曲时间戳与人声对齐仍有音频对照验证边界。
- Release 构建通过，0 警告、0 错误；472 项单元测试通过。六主题内嵌设置、诊断、外观编辑、订阅清理及队列专项已执行，实际界面截图保存在本机隔离验证目录。
- 最终独立运行包 main-pages-timing-covers 的 135 项界面布尔检查全部通过，已查看内嵌设置和窄窗队列截图；分发隐私检查通过。

## 2026-11-11 · 合并悬浮工具栏

- 将功能按钮和播放控制合并为一个 Popup，按完整工具栏定位。播放三键固定置于中间，两侧功能区域等宽；360 宽度时两侧按钮换行。优先贴在歌词上方，顶部空间不足时整体移到下方。
- 修复两个独立弹出框各自避让屏幕边缘时分离的问题。保留锁定、纯音乐、外观编辑、拖动、键盘和单次播放命令行为。
- Release 构建零警告、零错误，473 项单元测试通过。源码与独立运行包均通过 69 项悬浮专项检查，含 360／820 宽度四角移动、播放键居中及相邻间距检查。现场缩放为 150%，已查看宽窄窗口截图。
- 预览包 unified-overlay-toolbar，分发隐私检查通过。多显示器间跨 DPI 的现场移动尚未验证。

## 2026-11-11 · 悬浮工具栏主题设计

- 工具栏改用紧凑图标布局，中央强调色播放按钮、等宽侧栏和中文提示。统一 32 像素功能按钮及 44 像素播放按钮，保持居中与窄窗口换行。
- 复用 GlassMaterialSurface 呈现八套悬浮主题，自定义底色、文字色、强调色、圆角、边框和玻璃强度参与绘制。底板不透明度随设置在 82%–100% 间变化，透明歌词主题保留可读底板。按钮及文字独立于底板透明度。
- 工具栏图标遵循系统字形，中文译文按钮和提示保留中文。悬停反光遵循减少动画设置。
- Release 构建零警告、零错误；473 项单元测试通过。源码和独立运行包均通过 101 项界面检查，含八套主题实际材质像素、自定义颜色／圆角／透明度、独立配色、四角贴合、居中、主题保存与取消恢复。已查看八主题总览及窄窗实图。
- 预览包 themed-overlay-toolbar，分发隐私检查通过。本机现场缩放为 150%，跨显示器 DPI 移动仍未现场验证。

## 2026-11-11 · 歌词简繁显示

- 主界面歌词右上角和「设置 → 资料库与歌词 → 显示」新增「按原文／简体中文／繁体中文」，默认保留原文。选择即时保存并在主窗口、悬浮歌词及设置预览间同步。
- 中文原词、当前／下一句和已有中文译文使用显示缓存转换，不在播放定时器中重复处理。保留原始文件、哈希、时间轴、偏移、手动绑定、译文来源及两个独立的译文开关；静态歌词可切换，空白间奏和纯音乐保持留白。
- 使用 OpenccNetLib 1.7.0 内嵌的离线字词词典，支持「头发／发展／后来／皇后」等词组区分，不依赖系统逐字映射。排除重复内容文件，锁定依赖并附带原始许可；System.Formats.Cbor 显式固定已修复安全公告的 8.0.2。词典初始化失败时回退原文。
- 检测整首原词的日文假名或韩文字母时保留外文原词，仍可转换中文译文；中点等标点不会禁用中文转换。仅由汉字组成的日文无法可靠判断，可使用「按原文」。
- 锁定依赖恢复和 Release 构建通过，0 警告、0 错误；478 项单元测试通过（Core 94、Infrastructure 384）。源码和独立运行包均通过 145 项译文／简繁界面布尔检查，覆盖六主题、1220／980／820 宽度、键盘、保存同步、原词与时间轴不变、日韩原词、词组、多语言、emoji／非 BMP／NUL 和空白保留。已查看主界面、设置和悬浮截图。
- 预览包 chinese-script，分发隐私检查通过。验证使用个人目录内的原创隔离样例，报告保存在本机隔离目录，内容为原创样例的验证结果。

## 2026-11-11 · 四种界面语言与页面简化

- 按确认范围移除主播放页和设置页顶部的宣传标题、小英文，保留软件标题栏。设置第一项「应用界面」增加界面语言，支持简体中文、繁體中文、English、日本語，自动保存并在退出后重新启动时应用；旧配置默认简体中文。
- 内嵌 1,137 条英文、日文与繁体文案，显式用于导航、设置、悬浮工具栏、音乐库、队列、任务、诊断、导入、校对、个人备份恢复及应用消息框。补齐格式参数、组合错误提示和历史状态的显示翻译；静态调用点审计 679 个键，无缺项。主界面和设置页支持较长文案换行，日文及繁体中文使用相应字体回退。
- 界面语言独立于歌词简繁显示。保留原始歌词、时间轴、哈希、歌曲元数据、路径、主题标识和译文来源。只有自动生成的未知专辑／艺人标签参与本地化；同名真实歌曲元数据保持原值。应用确认框的按钮随界面语言显示，Windows 文件选择器的系统按钮仍遵循 Windows 语言。
- Apple Music 原生歌曲入口、待播／记录、空队列、显示专辑、插播、音轨序号和重复模式兼容四种语言。名称依据本机 1.1792.39682.0 安装资源核对，保持原生控件标识、精确匹配和录音确认流程；未知名称或状态不当作成功。
- 锁定依赖恢复及 Release 构建通过，0 警告、0 错误。最终单元测试 527 项通过（Core 106、Infrastructure 421），包括四语设置持久化、格式参数／路径保留、组合搜索状态、资源占位符与原生匹配边界。
- 最终独立运行包的四种语言各通过 109 项界面布尔检查（合计 436）：六套主题，1220／980／820 宽度，八个设置页面，歌词与元数据保留，独立保存，消息框动作，音乐库／队列和四语 UIA 样例。已查看英文窄窗、日文主界面、繁体确认框及悬浮工具栏实图，各语言访问页面均无缺失键。
- 同一改动的回归检查通过：译文与简繁 145 项，悬浮工具栏与主题档案 101 项，应用主题 43 项，音乐库 108 项。截图与报告保存在本机隔离目录，不进入 Git 或软件包。
- 预览包 interface-languages 已生成，分发隐私检查通过。Apple Music 切换四种语言后的真实账户播放尚未逐一实测；UIA 隔离样例和资源名称核对不等于真实播放验证。使用方式与范围见[界面语言说明](interface-languages.md)。

## 2026-11-11 · 进度跳转、条件简繁选择与全局快捷键

- 修复原生进度跳转错误拒绝：QueueCurrent 已拆分艺人和专辑，旧逻辑却将艺人单独交给组合标签比较。现在精确比较三个已解析字段，保留时长、会话代次、录音变化检查及单次提交。实机复现修复前有能力但拒绝发送的结果；修复后播放状态下前跳 15 秒及回跳均获 GSMTC 新时间轴确认，该轮测试恢复了开始前的暂停状态。
- 暂停时本机 Apple Music 的原生进度／媒体时间轴存在延迟或回退，不能仅凭 RangeValue.SetValue 返回成功宣称跳转完成。继续显示未确认结果、跟随真实时间轴，不自动播放、重复提交或虚构进度。这一客户端限制仍保留在使用说明中。
- 主界面简繁选择移到底部校准按钮旁。当前中文原词或任一中文译文开关开启时显示；外文关闭译文后隐藏但保留选择。排除可识别的日韩原词与中文署名行；汉字日文仍受现有自动识别边界限制。宽度不足时底部动作分行，六套主题均保持边界内布局。
- 新增八项可自定义的系统全局快捷键：播放／暂停、上一曲、下一曲、歌词提前／延后各 0.1 秒、重置当前歌曲偏移、显示／隐藏和解锁。使用 Windows 注册与禁止重复标志，在后台及托盘中响应，退出时释放；录入组合时抑制其动作。旧的两项个人组合迁移保留，可清空停用。
- 设置新增快捷键页面，支持直接录入、重复／占用／格式提示、自动分配空闲组合、恢复默认及立即保存。冲突建议优先添加 Shift，再尝试 Ctrl+Alt+Shift+F1–F11，不抢占其他程序。完整注册失败时恢复旧组合，恢复失败另行标明；写入失败回滚设置及注册。文案同步到四种界面语言，资源合计 1,159 条，696 个静态调用键审计无缺项。
- Release 构建及独立发布通过，未产生警告或错误。558 项单元测试通过（Core 134、Infrastructure 424），覆盖解析后录音匹配、简繁显示条件、快捷键语法、迁移／停用持久化、重复和外部占用、自动分配、注册竞争及回滚失败。
- 源码回归：底部布局／显示条件／原生热键冲突 66 项，译文与简繁 145 项，滑条与动效 124 项均通过。通过 computer-use 向独立进度条窗口执行真实鼠标拖动和方向键输入，4 项检查通过，包括仅提交一次、五秒步进及捕获释放。
- 通过 computer-use 在文件资源管理器前台输入八个组合，最小化的隔离接收窗口全部收到 Windows 全局消息，10 项检查通过。现场旧版浮光占用显示／解锁组合，自动分配到 Ctrl+Alt+Shift+L/U 后接收成功。隔离接收器不改动用户音乐队列和歌曲偏移。
- 最终 playback-shortcuts 独立运行包：四语各 111 项界面检查（合计 444）及 66 项交互专项全部通过；已查看中文底部、冲突提示，以及英文／日文 820 宽度快捷键页面截图。分发隐私检查通过。报告、截图及私人录音探针仅保存于本机隔离目录，未进入软件包或 Git。

## 2026-11-11 · 软件内空格播放／暂停

- 主窗口新增无修饰空格播放／暂停，复用已有控制入口的新媒体快照读取与并发保护；只在窗口激活时响应，长按重复事件被消耗但不重复执行。全局组合及冲突配置保持独立。
- 输入框、快捷键录入、按钮、选择器、滑条、菜单、树项及链接保留原有空格行为，同时检查焦点和事件源的控件祖先，避免模板子元素绕过保护。播放按钮提示与快捷键设置说明适配四种语言；静态资源审计 698 个调用键，无缺项。
- 锁定依赖恢复与 Release 构建通过，0 警告、0 错误；558 项单元测试通过（Core 134、Infrastructure 424）。隔离窗口 22 项检查通过，其中 computer-use 真实输入验证两次空格各触发一次、文本输入空格和按钮自有空格动作；现场确认 Shift+Space 未额外触发。
- space-shortcut 独立预览包已生成，分发隐私检查通过，运行包 19 项键盘路由检查通过。测试复用实际局部按键处理器，以计数回调接收操作，未控制用户正在播放的音乐；本次未重复进行真实 Apple Music 播放切换和长按现场测试。报告仅保存在 本机隔离目录，不进入 Git 或软件包。

## 2026-11-11 · 换机交接准备

- 汇总从 571ba0e 接手到 441c37d 空格控制的全部用户请求、实现提交、实际测试和保留限制，新增 updates-2026-11-11.md，重写 CODEX_HANDOFF.md，保留完整历史发布记录和开发记录。
- 新增开发包导出、逐文件校验和本地恢复脚本：保存全部跟踪源码、完整分支／标签历史、当前已测软件、准确 SDK、原始 NuGet 包和语言审计辅助源码。恢复到全新目录并移除 origin，构建使用独立缓存与仅本地包源。个人资料沿用另行备份约定。
- 本提交记录交接准备；接下来的真实离线恢复、构建、测试和最终包检查结果将追加记录，不将尚未执行的检查标为通过。

## 2026-11-11 · 换机交接验证完成

- 从 4686bdd 预检包的本地 bundle 恢复到全新目录，提交、源码树、完整历史及 v1.0.0／v1.1.0 标签一致，bundle verify 和 fsck --full 通过；没有远端，构建后工作区干净。已有目标目录保护实测通过。
- 仅使用复制的 SDK 10.0.402、30 个包内原始 nupkg 和新建的独立 NuGet 缓存，7 个项目锁定恢复成功。核对 assets 只指向离线 feed／新缓存。Release 构建 0 警告、0 错误，558 项单元测试通过（134＋424，失败／跳过均为 0）。
- 用恢复仓库的 SDK 启动新构建 DLL，隔离空格 UI 检查 19 项通过。软件 ZIP 的原始 SHA-256 相符，解压后的分发边界检查通过。预检包 6,451 文件大小／散列通过；校验脚本拒绝内容篡改及额外文件。
- 最终包同时保留完整源码快照、bundle、逐次提交统计、全部开发／发布记录、更新索引、接手提示词、程序 ZIP、SDK、离线依赖和恢复脚本；补带语言审计工具锁文件。准确最终提交、文件集合和散列以 manifest 与外层 .sha256 为准，原交接包保留不覆盖。
- 详细换机模拟结果见 migration-validation.md；这次没有重新执行真实 Apple Music 播放和全部历史 UI 专项，不将本机隔离重建等同于另一台电脑的硬件／客户端验收。个人资料继续单独备份，未扫描或打包。

## 2026-11-11 · 1.2.0 正式发布准备与验证

- 用户明确要求把当前最新版本发布到 GitHub；基于已同步的 b0736aa，将中央版本、下载入口和正式资产名更新为 1.2.0。常规开发的本地 Git 规则保持，旧 v1.0.0／v1.1.0 标签和资产保留。
- 汇总四语界面、歌词简繁、内嵌设置与诊断、合并悬浮工具栏、宽歌词、计时与封面、进度和快捷键成果，更新使用与接手文档，并将当前语言、快捷键、更新索引和验证说明纳入软件包。
- SDK 10.0.402 锁定离线恢复，Release 构建 0 警告／0 错误，558 项单元测试通过（Core 134、Infrastructure 424）。离线恢复关闭该次在线 NuGet 审计，不代表最新漏洞审计。
- 发布复核发现旧完整回归仍向已清空的独立设置窗口取截图／原生句柄。验证改为核对真实内嵌宿主和主窗口归属；固定预览场景尺寸后继续严格比较外观参数、尺寸和像素，避免主题侧栏宽度变化造成误报。内嵌专项 162/162、外观交互 24/24 通过，产品正常行为未因此改变。
- 最终运行包完整回归 1,887/1,887；空格 19、交互 66、本地化 111、悬浮及档案 101、译文／简繁 145，同轮专项合计 442/442。保留首轮中断和后续 1,886/1,887 记录，不将不同轮结果冒充同轮通过。
- 安装器由签名有效的既有 Inno Setup 6.7.3 编译；实际安装、版本注册、中文快捷方式、880 个文件散列、重复安装、启动、安装后 UI 101/101、卸载及外部个人样例保留通过。文档补齐后只封装冻结二进制，并再次核对最终 ZIP／安装器、版本和散列。
- 分发检查通过 2 个软件样例与 69 类私人文件拒绝案例。开发交接 ZIP、SDK、依赖缓存、个人内容和原始报告未进入 Git 或 Release；原始 QA 保留在软件外个人目录。公开资产为便携 ZIP、安装 EXE、两个 sidecar 和 SHA256SUMS.txt，发布目标为新 v1.2.0 正式版本。
- 暂停跳转、真实四语 Apple Music、专辑／歌单／队列及多屏跨 DPI 的既有现场限制继续保留。本轮未重复控制真实 Apple Music，不把隔离 UI 通过作为现场验收。

## 2026-11-15 · 按语言设置悬浮歌词字体

- 基于本地 main / 879e52a，实现系统语言首行及可连续添加/移除的语言字体行；支持 30 种常用语言，拒绝重复，保留添加顺序。首行从 Windows 用户 UI 语言初始化，与软件界面语言独立。
- 每个浮动主题保存不可变、可按值比较的字体配置和行顺序；保留升级前字体，主题切换、保存、取消及悬停临时预览沿用原有事务语义。缺失或不适合的字体保留原设置并提示回退。
- 按字体原始字形覆盖分类，中文楷体等中日韩字体不进入英文/法文等西文字体列表；新增 8 个 Noto 字体文件（其中 TTC 提供 SC/TC/JP/KR），覆盖所列语言，包含 2 份完整 OFL 许可和固定提交 URL/散列清单。10 个字体/许可文件共 20,861,286 字节，大小与 SHA-256 全部相符。
- 使用 Windows 离线 ELS 识别共享字母的语言，输入长度/内存缓存有界，释放服务及结果缓冲区。按 Unicode 文字段显式设置原句/下一句/中文译文的字体，保留文本、哈希与时间轴。译文依据实际简繁文字选择；阿拉伯文/希伯来文支持 RTL。
- 实际 WPF GlyphRun 检查发现 composite map 单独使用时会把相邻假名/韩文继续交给 SC 字体。改用显式 Run 后，混排必须同时命中 Arial、CJK SC、JP、KR 的实际字形；未用声明的 font family 代替绘制证据。
- 字体切换触发原有屏幕坐标取整累积漂移。新增样式定位的小数像素余量，人工移动和边界限制会清除余量；12 轮悬停/移开、保存、取消均保留歌词物理锚点。
- SDK 10.0.402，Release 构建 0 警告/0 错误；569 项单元测试通过（Core 134、Infrastructure 435）。最终源码字体专项 182/182、外观交互 25/25；英文、日文、繁体中文界面的字体专项各 182/182，已查看实际宽窄窗口和多文字样张。
- 完整 UI 回归 1,888/1,888，悬浮/主题档案 101/101、内嵌外观 162/162、译文/简繁 145/145。完整回归在最后仅增加字体行顺序和大小写匹配之前通过；这些末尾改动另外通过了上述最终模型/四语字体/外观专项，未冒充重新跑过完整回归。
- 初轮追加的悬停检查因虚拟化行未进入视口而中断，修正为先滚入视口；后续实际字形检查 180/181 及位置保持 22/24 的失败记录均保留。最终相应检查全部通过。原始 QA 位于 本机隔离目录，未纳入源码或软件包。
- 识别限制：短句、同形词、纯汉字日文和多语言同句仍有歧义；不声称涵盖全部 Unicode 生僻字或所有操作系统/多屏 DPI。本任务未操作真实 Apple Music，也未改动歌词获取、个人资料库和 GitHub 1.2.0 Release。
- 最终本地独立预览包 language-fonts 已生成，通过软件分发隐私检查；使用包内 Microsoft host 启动，字体 182/182、外观交互 25/25、悬浮/主题档案 101/101，共 308 项通过。包内字体和许可逐项校验，文档补齐后仅重新封装，未重建已测二进制。只提交本地 Git，不推送、不更新 GitHub Release。

## 2026-11-15 · 控件渲染检查与页面宣传标题清理

- 基于本地 main / 4159e7f，检查全部 6 个应用主题的控件。复现外观页两个标签的右侧裁切：标签实际宽约 94.67 DIP，原生 TabPanel 给出的裁切宽约 88.67 DIP，正好丢失右侧 6 DIP 间距。改用正常计算间距的 WrapPanel，并复用资料库横向标签的完整状态层；窄窗口可换行，保留方向键/Home、焦点和选中页拉伸。
- 标签选中样式原先会把 SemiBold 和强调色继承给内容页。将其限制在 HeaderContent，恢复正文、字体选择框的正常字重；为开关外侧焦点框在布局内保留 3 DIP 空间。
- 全页按钮扫描另发现悬停放大/上移越过按钮边缘。主应用按钮改用平滑颜色层反馈、按下内缩，保留中断连续性、时钟释放、缩减动态效果及固定命中区；不改变悬浮歌词自身的独立外观。侧栏少量边界告警来自已经 Collapsed 的主题文字缓存，验证递归排除隐藏分支，仍比较未裁剪的可见元素绘制边界，不用扩大容差掩盖裁切。
- 清理音乐库、悬浮外观、译文显示、资料库概况、个人资料及校对页的宣传标题/装饰英文；未播放时使用等待状态。保留应用标题栏、功能名称、操作说明和歌词预览样句；修正专辑/歌单/队列视图原来按前两项文字切换可见性的逻辑，保证歌曲计数和队列标题仍可见。
- 新增 --verify-control-rendering：真实标签绘制边界、选中字重隔离、悬停/按下、键盘遍历、缩减动态效果，以及页面宣传语清理检查。扩展既有设计/本地化验证以扫描实际页面、导入和校对窗口的按钮；原始报告和截图只放在 本机隔离目录。
- SDK 10.0.402，Release 编译 0 警告/0 错误；单元测试 Core 134、Infrastructure 435，合计 569/569。最终字体/标签结构和文案版本的四种界面各通过 256 项控件及 143 项本地化检查（共 1,596）；资料库标签 289/289。之后的悬停修复另通过新增悬停/按下检查的控件专项 328/328、扩展应用设计 301/301。
- 保留失败证据：首轮复现含验证夹具未启用动画/键盘遍历模拟问题，修正夹具后没有把这些当作产品缺陷；选中字重检查先失败 36 项；扩展完整回归先为 1,913/1,936，揭示悬停越界与隐藏文字缓存测量问题。最终包的后续回归结果追加于本条下方。
- 已查看简体、繁体、英文和日文宽窄页面及不同主题的实际截图。本次不操作真实 Apple Music，不把隔离 UI 验证当作现场媒体同步验收；未覆盖所有显示器/DPI/系统字体组合。更新发布说明与仓库约定，仅作本地开发，不推送或修改 GitHub 1.2.0 Release。
- 使用最终 ui-polish 预览包自身的 runtime/dotnet.exe 完成完整 UI 回归 1,936/1,936；包含主应用、音乐库/播放列表、内嵌设置/诊断、导入、控件动效、字体悬停、主题档案、悬浮控制及回退检查。程序使用软件外的隔离资料目录，分发隐私检查通过。
- 最终包英文控件 328/328、本地化/实际页面按钮 143/143；连同包内完整回归共 2,407 项通过。悬停修复后未冒充重新执行四语整套检查：四语排版/文案结果保留于前轮，最终包额外复核英文长标签及全部 6 个主题。补齐记录后仅重新封装已测二进制，核验 ZIP 与目录文件集合、内容散列及字体/许可清单。保留用户原开发交接 ZIP，不加入本次提交或软件包。
