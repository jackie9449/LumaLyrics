param([ValidateSet('win-x64')][string]$Runtime='win-x64',[switch]$Release,[ValidatePattern('^[a-z0-9]+(?:-[a-z0-9]+)*$')][ValidateLength(1,40)][string]$PreviewLabel)
. "$PSScriptRoot/common.ps1"
if($Release -and $PreviewLabel){throw 'PreviewLabel is only available for preview packages.'}
$releaseVersion = ([xml](Get-Content -LiteralPath (Join-Path $projectRoot 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version
$packageName = if($Release){"LumaLyrics-$releaseVersion-portable-$Runtime"}else{"LumaLyrics-$releaseVersion-ui-preview-$Runtime"}
if($PreviewLabel){$packageName="LumaLyrics-$releaseVersion-ui-preview-$PreviewLabel-$Runtime"}
$destination = Join-Path $projectRoot "artifacts/$packageName"
Invoke-Dotnet publish src/LumaLyrics.App -c Release -r $Runtime --self-contained true '-p:PublishSingleFile=false' '-p:PublishTrimmed=false' --no-restore -o $destination
$probeDestination=Join-Path $projectRoot ".tools/publish-probe-$releaseVersion"
Invoke-Dotnet publish tools/LumaLyrics.Probe -c Release -r $Runtime --self-contained true --no-restore -o $probeDestination
Get-ChildItem -LiteralPath $probeDestination -Filter 'LumaLyrics.Probe.*' -File | Copy-Item -Destination $destination -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Probe.cmd') -Destination $destination -Force
# Keep the existing app-local Microsoft host entry point for machines where apphost launch stalls.
$dotnetRoot = Split-Path -Parent $script:Dotnet
$fxr = Get-ChildItem -LiteralPath (Join-Path $dotnetRoot 'host/fxr') -Directory | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
$hostDirectory = Join-Path $destination 'runtime'
$fxrDirectory = Join-Path $hostDirectory "host/fxr/$($fxr.Name)"
New-Item -ItemType Directory -Force -Path $fxrDirectory | Out-Null
Copy-Item -LiteralPath $script:Dotnet -Destination (Join-Path $hostDirectory 'dotnet.exe') -Force
Copy-Item -LiteralPath (Join-Path $fxr.FullName 'hostfxr.dll') -Destination $fxrDirectory -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Launch.vbs') -Destination $destination -Force
Copy-Item -LiteralPath (Join-Path $projectRoot 'src/LumaLyrics.App/Assets/luma.ico') -Destination $destination -Force
$frameworkReference=Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319'
$sdkVersion=(& $script:Dotnet --version).Trim()
$launcherCompiler=Join-Path $dotnetRoot "sdk/$sdkVersion/Roslyn/bincore/csc.dll"
$launcherVersion=Join-Path $projectRoot '.tools/launcher-version.cs'
"[assembly:System.Reflection.AssemblyVersion(`"$releaseVersion.0`")]`n[assembly:System.Reflection.AssemblyFileVersion(`"$releaseVersion.0`")]`n[assembly:System.Reflection.AssemblyProduct(`"浮光歌词 LumaLyrics`")]" | Set-Content -LiteralPath $launcherVersion -Encoding utf8
Invoke-Dotnet $launcherCompiler /nologo /nostdlib /target:winexe /platform:x64 /optimize+ /deterministic+ /codepage:65001 "/win32icon:$projectRoot/src/LumaLyrics.App/Assets/luma.ico" "/out:$destination/浮光歌词.exe" "/reference:$frameworkReference/mscorlib.dll" "/reference:$frameworkReference/System.dll" "/reference:$frameworkReference/System.Windows.Forms.dll" (Join-Path $projectRoot 'launcher/Program.cs') $launcherVersion
Copy-Item -LiteralPath README.Windows.md -Destination (Join-Path $destination 'README.md') -Force
Copy-Item -LiteralPath THIRD-PARTY-NOTICES.md -Destination $destination -Force
Copy-Item -LiteralPath licenses -Destination $destination -Recurse -Force
$guide = Join-Path $destination 'docs'
New-Item -ItemType Directory -Force -Path $guide | Out-Null
Copy-Item -LiteralPath docs/ui-themes.md -Destination $guide -Force
Copy-Item -LiteralPath docs/library-assets.md -Destination $guide -Force
Copy-Item -LiteralPath docs/personal-library.md -Destination $guide -Force
Copy-Item -LiteralPath docs/glass-materials.md -Destination $guide -Force
Copy-Item -LiteralPath docs/theme-memory.md -Destination $guide -Force
Copy-Item -LiteralPath docs/music-library.md -Destination $guide -Force
Copy-Item -LiteralPath docs/playback-controls.md -Destination $guide -Force
Copy-Item -LiteralPath docs/keyboard-shortcuts.md -Destination $guide -Force
Copy-Item -LiteralPath docs/language-fonts.md,docs/interface-languages.md,docs/updates-2026-11-11.md,docs/development-log.md -Destination $guide -Force
Copy-Item -LiteralPath docs/verification-seek-motion -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/chinese-translations.md -Destination $guide -Force
Copy-Item -LiteralPath docs/offline-translation.md -Destination $guide -Force
Copy-Item -LiteralPath docs/lyric-acquisition.md -Destination $guide -Force
foreach($agentDocKind in @('specs','plans')){
    $agentDocTarget=Join-Path $guide "superpowers/$agentDocKind"
    New-Item -ItemType Directory -Force -Path $agentDocTarget | Out-Null
    Copy-Item -LiteralPath (Join-Path $projectRoot "docs/superpowers/$agentDocKind/2026-11-03-local-agent-chinese-translations.md") -Destination $agentDocTarget -Force
    Copy-Item -LiteralPath (Join-Path $projectRoot "docs/superpowers/$agentDocKind/2026-11-03-library-lyrics-workspace.md") -Destination $agentDocTarget -Force
}
Copy-Item -LiteralPath docs/superpowers/plans/2026-11-17-argos-offline-translation.md -Destination (Join-Path $guide 'superpowers/plans') -Force
Copy-Item -LiteralPath docs/superpowers/plans/2026-11-17-argos-multilingual.md -Destination (Join-Path $guide 'superpowers/plans') -Force
Copy-Item -LiteralPath docs/superpowers/specs/2026-11-17-argos-multilingual.md -Destination (Join-Path $guide 'superpowers/specs') -Force
Copy-Item -LiteralPath docs/superpowers/plans/2026-11-17-lyric-tail-reassessment.md -Destination (Join-Path $guide 'superpowers/plans') -Force
Copy-Item -LiteralPath docs/superpowers/specs/2026-11-17-lyric-tail-reassessment.md -Destination (Join-Path $guide 'superpowers/specs') -Force
Copy-Item -LiteralPath docs/superpowers/plans/2026-11-07-library-sync-responsiveness.md -Destination (Join-Path $guide "superpowers/plans") -Force
Copy-Item -LiteralPath docs/superpowers/plans/2026-11-07-library-workspace-design.md -Destination (Join-Path $guide "superpowers/plans") -Force
Copy-Item -LiteralPath docs/superpowers/plans/2026-11-07-library-tab-clipping.md -Destination (Join-Path $guide "superpowers/plans") -Force
Copy-Item -LiteralPath docs/verification-library-tabs -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/superpowers/plans/2026-11-07-library-content-width.md -Destination (Join-Path $guide "superpowers/plans") -Force
Copy-Item -LiteralPath docs/verification-library-layout -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/verification-library-workspace-design -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/verification-library-sync -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/verification-library-workspace -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/lyrics-review.md -Destination $guide -Force
Copy-Item -LiteralPath docs/apple-original-lyrics.md -Destination $guide -Force
Copy-Item -LiteralPath docs/release-notes.md,docs/kugou-original-evaluation.md -Destination $guide -Force
Copy-Item -LiteralPath docs/interface-languages.md -Destination $guide -Force
Copy-Item -LiteralPath docs/screenshots-ui-v041 -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/screenshots-ui-v050 -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/screenshots-ui-v051 -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/screenshots-ui-v060 -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/screenshots-ui-v061 -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/screenshots-ui-v070 -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/screenshots-ui-v071 -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/screenshots-ui-v080 -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/screenshots-ui-v090 -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/screenshots-ui-v091 -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/screenshots-ui-v0100 -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/screenshots-ui-v0101 -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/screenshots-ui-v0110 -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/screenshots-ui-v0120 -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/screenshots-ui-v0130 -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/screenshots-ui-v0140 -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/screenshots-ui-v0150 -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/screenshots-ui-v0160 -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/screenshots-ui-v0161 -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/screenshots-ui-v0162 -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/screenshots-ui-v0164 -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/screenshots-ui-v0165 -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/screenshots-ui-v0166 -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/screenshots-ui-v0167 -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/verification-v0163 -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/verification-v0164 -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/verification-v0165 -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/verification-v0166 -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/verification-v0167 -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/screenshots-ui-v0170 -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/verification-v0170 -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/verification-v0171 -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/screenshots-ui-v0180 -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/verification-v0180 -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/verification-v100 -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/verification-v110 -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/verification-v120 -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/verification-v130 -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/verification-wide-lyrics -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/verification-existing-chinese -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/verification-overlay-native-update -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/superpowers/plans/2026-11-09-existing-chinese-filter.md -Destination (Join-Path $guide "superpowers/plans") -Force
Copy-Item -LiteralPath docs/superpowers/plans/2026-11-08-wide-lyrics.md -Destination (Join-Path $guide "superpowers/plans") -Force
Copy-Item -LiteralPath docs/superpowers/plans/2026-11-08-release-1.1.0.md -Destination (Join-Path $guide "superpowers/plans") -Force
Copy-Item -LiteralPath docs/superpowers/plans/2026-11-11-release-1.2.0.md -Destination (Join-Path $guide "superpowers/plans") -Force
Copy-Item -LiteralPath docs/verification-playlists -Destination $guide -Recurse -Force
Copy-Item -LiteralPath docs/verification-playlist-continuation -Destination $guide -Recurse -Force
& "$PSScriptRoot/verify-distribution.ps1" -PackageDirectory $destination
$archive = Join-Path $projectRoot "artifacts/$packageName.zip"
Compress-Archive -Path "$destination/*" -DestinationPath $archive -Force
$hash = Get-FileHash -LiteralPath $archive -Algorithm SHA256
"$($hash.Hash.ToLower())  $([IO.Path]::GetFileName($archive))" | Set-Content -LiteralPath "$archive.sha256" -Encoding ascii
Write-Output "Ready: $archive"
