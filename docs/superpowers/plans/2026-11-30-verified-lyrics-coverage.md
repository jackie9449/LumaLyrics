# 动态原词覆盖改进实施计划

## 目标

在同一份资料库中重复进行手动查词、修复可证实的漏匹配和全量复测，提高可自动获取且通过录音与时间轴检查的动态原词覆盖率。

## 做法

用独立资料库副本保留每轮的失败原因和来源。手动核对曲名、艺人、专辑、版本和时长，使用合成数据把能复现的漏匹配写成测试。所有私有曲名、在线响应和实际歌词留在软件目录之外。本地提交只包含代码、合成测试和汇总验证记录。

适用约束见 [AGENTS.md](../../../AGENTS.md)。保留手动绑定和准确的已缓存原词。歌词正文和时间轴检查沿用现有规则。来源缺词、只提供静态词、明确标记为纯音乐、录音身份不明与服务暂不可用分别记录。

## 第一轮 · 网易云碟号、曲序与地区发行日期

涉及 `NetEaseTranslationProvider.ParseSongs`、`NetEaseTranslationProvider.ConfirmAlbum` 和 `LocalizedReleaseLookupTests`。保留已有 `NetEaseReleaseEvidence` 字段。

- [x] 将现有 v1 测试响应的碟字段改为 `cd = "01"`。新增三首曲目合成发行，Apple 目录的坐标为 `(1, 1), (1, 2), (2, 1)`，网易云目录按 `(1, 1), (1, 2), (1, 3)` 编号，故意颠倒响应数组。正例使用相隔两个月的发行日期。负例分别改变曲序、相邻曲目时长、版本与碟字段。

```csharp
[InlineData("", true)]
[InlineData("positions", false)]
[InlineData("reference-duration", false)]
[InlineData("off-vocal", false)]
[InlineData("disc-conflict", false)]
public async Task FlattenedV1ReleaseNeedsAnExactNumberedSequence(string change, bool expected)
{
    var fixture = new Fixture(change, primaryAlbumCode: -462, issueShift: 60, multiDisc: true);
    using var provider = fixture.Provider();
    var track = MultiPublished[^1];
    var result = await provider.LookupAsync(track, default);
    Assert.Equal(expected, AutomaticLyricsMatcher.Select(track, result) is not null);
}
```

- [x] 用旧实现运行 `dotnet test -c Release --filter FullyQualifiedName~LocalizedReleaseLookupTests` 的对应专项，确认新正例失败。Win x64 SDK 通过 `scripts/common.ps1` 选取。
- [x] 读取新版碟字段。双方字段均提供且冲突时，跨目录核对将碟号视为不明确。

```csharp
int disc = Integer(song, "disc"), cd = Integer(song, "cd");
int sourceDisc = disc > 0 && cd > 0 && disc != cd ? 0 : Math.Max(disc, cd);
```

- [x] 完整的显式碟号、曲序、曲名与版本仍参与核验。网易云若将 Apple 多碟录音按同一张碟连续编号，验证源目录的曲序为 1 至总曲数，验证 Apple 每碟曲序连续，再按双方各自的显式编号逐首对齐。曲序形式不同或发行日期差超过七天时，使用更严格的相邻曲目时长差上限。

```csharp
bool closeDates = ReleaseDatesClose(apple.Localized, album);
bool exactPositions = ordered.Zip(apple.Localized.Songs)
    .All(pair => pair.First.Disc == pair.Second.Disc && pair.First.Number == pair.Second.Number);
if (!exactPositions && !HasFlattenedPositions(ordered, apple.Localized.Songs))
    return [];
int durationTolerance = exactPositions && closeDates ? 2000 : 1000;
```

- [x] 超出七天的候选需要至少三首曲目，完整的歌名、版本、位置和时长证据才能确认。拒绝多个同样符合条件的来源发行。
- [x] 匹配策略从 13 升至 14，在 `LyricsPolicyTests.UpgradeInvalidatesOldFailuresOnceAndPreservesManualData` 补策略 13 的升级用例。
- [x] 运行 Release 构建、两组单测及隔离的 `--verify-lyric-acquisition` 与 `--verify-batch-lyrics`。用本地私有证据重跑已定位的同版动态、同版纯音乐和不同版负例。将真实核验结果写入开发记录，随行为变更一起提交。

## 后续迭代和验收

1. 优先复查高频缺词专辑和已经手动找到原词的其他样本，包括译名、合唱署名和重发版。按每一类能证明的录音关系补一条正例和一条相邻的错误版本负例。
2. 对有明确来源的新增动态原词核对来源标识、起止时间、保存内容和重新打开资料库后的绑定。实际纯音乐需要明确来源证据。只有官方全文的曲目继续使用静态候选。
3. 在与策略 13 同成员的资料库副本跑全量补查，核对本地已有、联网新增、失败原因的变化和个人原库文件的散列。报告全库和已排除纯音乐两种覆盖率，标注没有逐首试听的部分。
