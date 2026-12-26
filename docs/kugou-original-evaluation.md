# 酷狗单语原词接入评估（2026-12-25，Batch 10）

## 结论

**Windows 1.5.0 暂不启用酷狗单语原词，也不加入原词手动搜索来源。** 目前无法同时确认录音唯一性、原词完整时间轴、实际接口稳定性及独立原词的访问/展示/缓存/备份授权。现有双语 KRC 与中文译文功能按原有逻辑保留，不扩展其调用范围，不改变现有数据及来源排序。无运行时代码改动。

2026-12-17 项目历史探针的九首样本只取得酷狗目录及歌词候选列表，记录明确注明未验证正文；不能据此宣称酷狗已能提供九首可靠单语动态歌词，更不能推断全词库实际覆盖率。来源评估见 [原规划](superpowers/plans/2026-12-17-apple-regional-lyrics.md) 的 B、C 段及 [开发日志](development-log.md)。

## 代码核对

| 维度 | 现有双语路径的事实 | 单语原词仍缺的证据 |
| --- | --- | --- |
| 录音身份与唯一性 | [CommunityTranslationLookup.Tencent.cs](../src/LumaLyrics.Infrastructure/CommunityTranslationLookup.Tencent.cs) 读取平台录音哈希及歌曲/艺人/专辑/秒精度时长，校验格式、匹配评分、歌词候选时长、响应歌词 ID；核对响应中出现的歌曲/歌手字段。 | 匹配多个不同哈希后仍可分别取候选，且取前四个，不保证目录唯一性；响应中的歌曲/歌手字段可缺失，响应歌词 ID 也不等于独立录音 ID。现有 [CatalogMatches](../src/LumaLyrics.Infrastructure/CommunityTranslationLookup.cs) 的评分和最长 2 秒容差面向双语对齐用途，而非单语自动采纳的严格版次确认。 |
| 动态时间轴 | KRC 解码有内容上限、UTF-8、行时间及偏移上下界检查；先按物理行对应译文，再筛空行/署名，避免译文整体错位。原词格式转换后回读校验。 | 该入口要求一个 type=1 译文轨及非空译文；无语言元数据、只有注音、译文全空都会被拒绝。即使未来分离原词读取，当前尚无实际单语 KRC 与音轨匹配、时间轴完整性/长尾、纯署名、缺段以及跨语言样本可用于验收。本次不擅自放宽闸门。 |
| 自动及手动来源 | [ResilientLyricsProvider.cs](../src/LumaLyrics.Infrastructure/ResilientLyricsProvider.cs) 的无可靠自动原词补查仅使用既有 QQ 兜底；手动原词搜索仅接现有网易云、LRCLIB、QQ、AMLL。 | 单语酷狗不进入任一路径，不把双语来源的对齐证据当单语自动原词证据。 |
| 覆盖与本地数据 | [PairedLyricsCommit.cs](../src/LumaLyrics.Infrastructure/PairedLyricsCommit.cs) 的 CommunityOriginal.Matches 在非手动时明确仅承认有合格证据的 QQ；非网易云自动成对替换明确拒绝。既有双语手动绑定仍需校验原词哈希/录音/时间轴及版本，临时鉴权信息不保留。 | 新单语源不能通过伪造 Automatic=true、哈希字段或手动记录自动升级的方式绕过持久化校验；不改数据库版本、不迁移现存原词/译文、偏移或手动绑定。 |
| 接口可靠性 | 代码有取消、15 秒查询预算、失败分类、429 冷却及响应大小限制。 | 本次没有调用酷狗实际歌词接口；未知当前调用许可、鉴权方式、长期稳定性、配额及地域覆盖。合成 HTTP 响应不证明在线服务可用或授权。 |

## 官方访问与授权资料

核对日期：2026-12-25，仅打开官方协议、开放平台产品介绍及其索引，不请求歌曲、歌词正文、音频、会员资源，也不测试私有接口或绕开认证。

- [酷狗用户服务协议](https://m.kugou.com/html/agreement.html) 第 5.1.5 条列出在法律允许或取得平台书面许可之外的限制，包括对客户端/服务交互数据衍生使用及未获授权的第三方软件接入；第 9.2 条限制未获书面同意的知识产权利用，第 11.3 条说明服务可能变化、中止。该网页已实际打开并核对条款。它不能代替独立的开发者许可。
- [酷狗曲库开放计划](https://www.kugou.com/musiclibrary_openplan/?from=pcweb) 的产品页将公开合作方案描述为客户端 SDK 在线播放、按量收费及界面署名。该网页已实际打开并核对使用说明。未发现它有授予 Windows 第三方应用独立获取、保存、离线复用或备份歌词正文的明确条款。
- [开放平台](https://open.kugou.com/) 亦有公开入口，但打开后的页面内容需前端加载；未获得独立歌词 API 的开发者契约或许可。未将页面缺失误判为不存在其他接口或服务。

所以现阶段不能确认已有歌词请求路径是可扩展、长期受支持且许可覆盖独立原词的开发者服务。并非断言酷狗没有任何可合作方案，也不是法律意见；发布条件需要实际取得相应许可和接口文档，本次没有联系平台、申请授权或订购服务。

## 合成回归与可复现入口

仅使用测试程序构造的原创文本、模拟 KRC 响应及临时测试库，不读取用户歌词库。已增加：

- CommunityTranslationLookupTests.MonolingualKugouIsNotAnAlbumOriginalCandidate：六种组合（无语言元数据、仅注音、译文全空 × 仅原词/原词加译文），确认完整的合成原词响应到达解析，但没有可保存候选。
- QqOriginalLyricsTests.EmptyOriginalChainDoesNotProbeUnqualifiedKugou：原词来源全部无命中、主动指定酷狗原词检索均不扩展酷狗；既有 HTTP 替身拒绝非预期主机。
- PairedLyricsCommitTests.KugouAutomaticEvidenceCannotPromoteOrReplaceManualBinding：即使设置自动标志和合成哈希，也不能成为可靠自动原词或替换用户手选绑定。

原有双语正反例仍保留，覆盖翻译物理行数、歌曲/艺人字段、偏移、鉴权参数不落库、合格双语手动凭证及自动译文查找。

在项目本地 SDK 下执行：

    & '.\.tools\dotnet\dotnet.exe' test tests/LumaLyrics.Infrastructure.Tests/LumaLyrics.Infrastructure.Tests.csproj -c Release --no-restore -p:NuGetAudit=false --filter "FullyQualifiedName~CommunityTranslationLookupTests|FullyQualifiedName~QqOriginalLyricsTests|FullyQualifiedName~PairedLyricsCommitTests|FullyQualifiedName~AlbumSourceApplyTests"

这部分的实际测试结果汇总于 Batch 10 开发日志（含全量回归）。测试只说明程序当前的保守行为，未做真实接口、录音或授权验收。

## 后续接入门槛

如果未来获得官方明确授权，应先核对可调用接口、访问认证、配额、地区、原词展示、缓存、备份、署名及分发边界；仅用自行创作、明确获得授权或公版可复现样本验证。在测试中区分不同录音哈希、专辑/版本、独立时长、响应 ID、实际原词完整性及时间轴质量；任何歧义、未授权或不稳定状态保持不采纳。通过这些门槛后再决定是否增加单语读取和严格原词凭证；不降低已启用来源的要求、不改已有 Android 或 Windows 匹配策略。