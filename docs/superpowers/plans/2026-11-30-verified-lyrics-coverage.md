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

## 第二轮 · 同一发行的连续录音区段

涉及 `NetEaseTranslationProvider.ConfirmAlbum` 和 `LocalizedReleaseLookupTests`。当前对比已确认完整曲序、曲名和版本一致，但同一发行的部分录音时长有明显差异。

- [x] 用合成发行测试前段时长吻合、中间曲目时长不同、随后两首又吻合的情况。前段可用。时长不同的录音和不足三首的尾段保持待确认。另测前段中间插入时长差、标题版本变化和发行日期过远。

```csharp
[InlineData("", 0, true, 0)]
[InlineData("section-break", 0, false, 0)]
[InlineData("off-vocal", 0, false, 0)]
[InlineData("", 8, false, 0)]
[InlineData("", 3, false, 3)]
[InlineData("", 1, false, 4)]
public async Task AnExactRecordingSectionSurvivesOtherEdits(
    string change, int issueShift, bool accepted, int index)
{
    var fixture = new Fixture(change, primaryAlbumCode: -462, issueShift: issueShift, sectionDurations: true);
    using var provider = fixture.Provider();
    var result = await provider.LookupAsync(SectionPublished[index], default);
    Assert.Equal(accepted, AutomaticLyricsMatcher.Select(SectionPublished[index], result) is not null);
}
```

- [x] 在改实现前运行新增测试，复现同一录音被整张发行挡住的情况。
- [x] 保留完整曲序、曲名、版本和已知时长验证。普通整张验证未通过时，只对有明确且相近发行日期、相同专辑名称和原生曲序逐项一致的发行启用区段验证。

```csharp
for (int end = 0, start = 0; end <= durations.Length; end++)
{
    if (end < durations.Length && durations[end] <= 1000)
        continue;
    if (end - start >= 3)
        Array.Fill(confirmed, true, start, end - start);
    start = end + 1;
}
```

- [x] 仅使用通过确认的曲目生成原证据格式。策略升至 15，验证从 14 升级后会重新评估相关失败。
- [x] 构建并运行单测及隔离的歌词获取、批量查词和译文专项。复查整张发行的 101 首缺词录音，核对实际采用证据，记录并提交。

## 第三轮 · 同一专辑的不同语言曲名

涉及 `NetEaseReleaseEvidence`、`NetEaseTranslationProvider.ConfirmAlbum` 和 `TranslatedTitleReleaseTests`。用已确认的 Apple 双地区目录锚定原专辑。保留网易云的原始曲名及来源证据。

- [x] 合成同名同艺人的六首发行。Apple 曲名使用拉丁字母，网易云曲名使用汉字。五首录音时长差在 150 毫秒内，第六首相差约 5 秒。验证有充分佐证的曲目可以采用，第六首、重复时长、错位、第二处时长差及同文字的不同歌名不能凭位置采用。

```csharp
[InlineData("", 0, true)]
[InlineData("", 5, false)]
[InlineData("ambiguous-duration", 0, false)]
[InlineData("second-edit", 0, false)]
[InlineData("reordered", 0, false)]
[InlineData("same-script-mismatch", 0, false)]
public async Task TranslatedTitleRequiresTheWholeRelease(string variant, int index, bool accepted)
{
    var fixture = new Fixture(variant);
    using var provider = fixture.Provider();
    var result = await provider.LookupAsync(fixture.Tracks[index], default);
    Assert.Equal(accepted, AutomaticLyricsMatcher.Select(fixture.Tracks[index], result) is not null);
}
```

- [x] 仅在发行名称与艺人相符、完整碟号与曲序逐项一致、且候选曲名确实跨文字时启用。整张发行至少有五首可核对的录音。允许一个时长不同的曲目留在目录中，目标录音的时长差不得超过 150 毫秒，而且其时长指向双方目录各一条录音。冲突的录音版本仍拒绝。
- [x] 将两边的逐曲时长和采用位置保留在可选的 `TranslatedTitle` 证据字段中。离线重读时验证曲名文字、时长、位置和唯一性。没有使用此路线的记录仍使用原字段。
- [x] 匹配策略升至 16。联网复测曲目译名与时长不同的约束，在隔离副本比较新增原词和拒绝原因。验证既有本地原词和手动绑定。

## 第四轮 · 同一音频文件的不同目录条目

涉及 `NetEaseTranslationProvider.ReadLyricsAsync`、`NetEaseOriginal` 和 `LibraryPrefetcher.QualityOf`。已有发行核验的曲目缺原词时，可查同源的其他发行。只有曲名、艺人、版本与音频文件摘要一致，才使用另一条目已有的动态原词。

- [x] 模拟已验证的专辑收录条目没有歌词，另一个目录条目有动态原词。两者返回完整 MP3 的同一摘要、时长、大小和码率。验证一致值可补查，摘要不同、缺少摘要、试听片段或文件时长不同都会拒绝。

```csharp
[InlineData("", true)]
[InlineData("hash", false)]
[InlineData("trial", false)]
[InlineData("duration", false)]
[InlineData("absent", false)]
public async Task VerifiedReleaseCanUseAnIdenticalAudioFile(string difference, bool accepted)
{
    using var provider = CreateIdenticalAudioFixture(difference);
    var result = await provider.LookupAsync(Published[0], default);
    Assert.Equal(accepted, AutomaticLyricsMatcher.Select(Published[0], result) is not null);
}
```

- [x] 使用同一来源的公开响应读取摘要、完整时长、格式、大小和码率。只有原发行核验已确认、仍缺有效动态原词且无明确纯音乐声明时发起补查。将目标录音证据与双方文件摘要随原词保存。
- [x] 离线复查原发行、源记录 ID、音频文件和原词内容，保留旧记录兼容。策略升级至 17，包含相关单测、隔离 WPF 专项和真实来源复测。

## 第五轮 · 同一发行的合作署名写法

涉及网易云发行查询、`NetEaseReleaseEvidence` 和资料库回读。两个目录的曲目顺序及录音时长一致时，核对曲名末尾明确的嘉宾署名和专辑主发行艺人。

- [x] 以六首合成曲目模拟 Apple 在专辑和曲名末尾附有 `feat.` 嘉宾、艺人栏用 `Vs.` 列多个创作者，而网易云用主发行艺人和实际演唱者署名的情形。先跑失败的正例，再验证错版、不同主发行艺人、改动邻近曲目时长及不同曲名。

```csharp
[InlineData("", true)]
[InlineData("wrong-version", false)]
[InlineData("different-album-artist", false)]
[InlineData("different-recording-length", false)]
public async Task DisplayCreditsRequireTheVerifiedRelease(string variant, bool accepted)
{
    var fixture = new Fixture(variant, creditedTitles: true);
    using var provider = fixture.Provider();
    var result = await provider.LookupAsync(fixture.Tracks[0], default);
    Assert.Equal(accepted, AutomaticLyricsMatcher.Select(fixture.Tracks[0], result) is not null);
}
```

- [x] 保留原始专辑查询。未命中时使用去掉末尾嘉宾署名的专辑名补查。候选需相同正式专辑名称、已知且相近的日期、主发行艺人相符和完整显式曲序。至少五首录音的完整时长差均不超过 150 毫秒。
- [x] 旧版专辑接口整张缺失曲序时，自动查询带明确曲序的新版接口。测试部分编号互相矛盾及整张无编号两种情况。带明确嘉宾署名的发行可在 Apple 的其余地区目录核对同一发行 ID。
- [x] 通过核验的曲目保留原始歌名、来源 ID 和独立发行证据。策略升至 18。验证旧绑定、合成闸门、本地 WPF 专项和手动查到的真实发行。真实来源只用于核验，程序自行选择并写入隔离副本。

## 第六轮 · 现场录音的场地和年份

- [x] 用合成现场发行复现不同场地或明确演出年份被当作同一录音。覆盖普通匹配和带目录证据的候选，并验证只有一方补充场地或年份时原有行为保持有效。
- [x] 在跳过现场版后缀前比较双方明确给出的场地与年份。保留通用现场版标记。用隔离资料库只读对比已有绑定，保留手动绑定和原词偏移。

## 第七轮 · 联名发行的乘号署名

- [x] 以合成发行复现带 `×` 的联名发行只在另一目录标注主发行艺人。用同日期和同曲序的整张专辑时长验证，禁止仅凭艺人名字的一部分选词。
- [x] 对手动查到的真实发行联网专项回读。13 首中 5 首因署名差异漏配，新策略自动采用，其他 8 首在同发行的歌词来源仍无可用原词。

## 第八轮 · 同一 Apple 发行的地区目录 ID

- [x] 用合成目录复现两个地区对同一次发行分配不同 ID。先沿用相同 ID 验证。目标地区缺少完整发行时尝试整张发行核对。
- [x] 需要同一 Apple 发行艺人 ID、同名专辑、确切同日发行、至少五首、完整显式曲序和完全相同的逐首时长。核对曲目版本及唯一的本地录音。用异名、异艺人、异日期、改序、时长差和多重候选负例验证。
- [x] 保存网易云证据实际使用的两侧发行与曲目 ID。仍采用来源端正常歌词和录音质量检查。隔离复测三组发行的 28 首，其中两组共新增 7 首动态原词。

## 第九轮 · 地区曲目记录中的专辑名称

- [x] 用合成发行复现 Apple 专辑表头保留罗马字、同一份已核对的曲目目录一致使用当地曲名和专辑名。补查原条目没有原词、候选过多或无法核对发行的情形。
- [x] 用已知日期、完整曲序和逐曲时长确认同一发行。`with` 署名必须与来源曲目的实际主唱相符。测试专辑名称不一致、不同主唱、明确的发行类型差异和时长超差。
- [x] 在全库复查的隔离副本中专项重跑 22 首遗漏录音，自动补回 5 首。逐条复核来源原词和已有手动绑定，并核对正式资料库散列。

## 后续迭代和验收

1. 优先复查高频缺词专辑和已经手动找到原词的其他样本，包括译名、合唱署名和重发版。按每一类能证明的录音关系补一条正例和一条相邻的错误版本负例。
2. 对有明确来源的新增动态原词核对来源标识、起止时间、保存内容和重新打开资料库后的绑定。实际纯音乐需要明确来源证据。只有官方全文的曲目继续使用静态候选。
3. 在与策略 13 同成员的资料库副本跑全量补查，核对本地已有、联网新增、失败原因的变化和个人原库文件的散列。报告全库和已排除纯音乐两种覆盖率，标注没有逐首试听的部分。

策略 21 已完成同成员的全量补查及一次暂时失败的单首复查。覆盖率、逐曲失败归类口径与正式库散列比对见 [本地开发记录](../../development-log.md)。
