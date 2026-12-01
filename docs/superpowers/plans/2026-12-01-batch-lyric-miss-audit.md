# 批量查词缺词复核实施计划

**目标** 从用户最近一轮批量查词后仍缺动态原词的录音抽查 100 首，辨别来源未提供、程序漏配和录音尚待确认的情况。修复有证据的漏配，再通过真实批量入口回读结果。

**范围** 以正式 SQLite 的一致性快照和当前 Apple Music 资料库成员为基线。个人元数据、查询响应、逐曲报告和复测数据库留在软件目录之外。已有手动绑定、原文、偏移和录音版本约束照常保护。仅在隔离副本由程序自动采纳歌词。

## 建立基线与查证

- [x] 用 SQLite 备份 API 读取实际歌词库，在副本用 `LyricsRepository.SyncLibrary` 对齐当前资料库成员。通过 `FindReadOnly`、`LibraryPrefetcher.QualityOf` 和 `LrcParser` 确认已有动态、静态、已确认纯音乐和缺词。
- [x] 首轮按缺词原因抽 100 首。记录抽样口径和实际组数。独立查阅 LRCLIB、网易云与发行目录，按来源 ID、艺人、发行、录音版本、时长和原词时间标签核对，逐曲保留证据与判断。搜索无果只说明已查来源的结果。

## 修复与真实验证

- [ ] 每类可重现的程序问题先在 `tests/LumaLyrics.Core.Tests` 或 `tests/LumaLyrics.Infrastructure.Tests` 写合成回归。用无关录音、不同版本、空源或错误时轴做反例。
- [ ] 在 `src/LumaLyrics.Core` 或 `src/LumaLyrics.Infrastructure` 的实际查词路径修复。改变缓存判定时同步策略版本及升级测试。先运行相关测试，再执行 `scripts/build.ps1` 和 `scripts/test.ps1`。
- [ ] 用隔离资料库专项联网验证受影响录音，再使用实际批量查词路径复测仍缺项。分别记录新取得的动态原词、确证的纯音乐、仍静态、来源无内容和仍不能核对的录音。逐条回读新增来源，复核正式资料散列及旧绑定。以隔离 `--data-dir` 运行查词相关 WPF 检查。
- [ ] 从新一轮结果继续排查仍缺项。记录每轮的证据、修复和复测范围。验证后更新 `docs/development-log.md` 和 `docs/release-notes.md`，提交到本地 Git。

## 现场全本的集体卡司署名

- [x] 在 `tests/LumaLyrics.Infrastructure.Tests/LiveCastReleaseTests.cs` 模拟同一现场全本用逐曲演员署名和集体卡司署名发行的情况。完整曲序与时长相符且至少有一首记录相同的具名演员时应通过。覆盖日期冲突、演出地冲突、缺具名演员、有时长变化及不相符的曲名。
- [x] 在 `NetEaseLocalizedRelease.cs` 调用新的 `NetEaseLiveCastReleaseEvidence`。只忽略与来源发行艺人精确一致的明确卡司括注，现场标记仍需吻合。所有曲序和时长必须相符，最多一首标签不一致且该首不采用。持久化独立发行与具名曲目证据，匹配策略升至 23。
- [x] 以当前资料库隔离副本走 `PlaybackCoordinator.PrepareWorkspaceAsync` 复测整张发行的缺词成员。核对自动新增歌词的来源 ID、时间标签和保存原文。按相同批量入口进行全库复测。
