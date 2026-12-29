#Requires -Version 7.0
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'SourceCoverage.ps1')

$coverage = [SourceCoverage]::new($PSScriptRoot, @(
    'Plugins/Base/First.cs', 'Plugins/Base/Second.cs', 'App/Page.xaml.cs', 'App/Declarations.cs',
    'App.Tests/PageTests.cs', 'TestSupport/Fixture.cs', 'Shared/Paths.cs', 'Tools/Relay/Program.cs', 'NotLoaded/Unused.cs'
))

# 一行可以同时属于多个类、程序集、测试项目。只要命中过一次，后续未命中就不能把它清掉。
$first = [xml]@'
<coverage><packages><package name="App"><classes>
  <class filename="Plugins\Base\First.cs"><lines>
    <line number="8" hits="0"/><line number="9" hits="1"/>
  </lines></class>
  <class filename="Plugins/Base/First.cs"><lines><line number="9" hits="0"/></lines></class>
  <class filename="Plugins/Base/Second.cs"><lines><line number="8" hits="0"/></lines></class>
  <class filename="Shared/Paths.cs"><lines><line number="1" hits="0"/></lines></class>
  <class filename="App/Page.xaml.cs"><lines><line number="5" hits="0"/></lines></class>
  <class filename="App/Declarations.cs"><lines/></class>
  <class filename="App/obj/Page.g.cs"><lines><line number="2" hits="42"/></lines></class>
  <class filename="App.Tests/PageTests.cs"><lines><line number="3" hits="1"/></lines></class>
  <class filename="TestSupport/Fixture.cs"><lines><line number="1" hits="1"/></lines></class>
  <class filename="../App/Page.xaml.cs"><lines><line number="4" hits="1"/></lines></class>
</classes></package></packages></coverage>
'@
$second = [xml]@'
<coverage><packages><package name="Relay"><classes>
  <class filename="Plugins/Base/First.cs"><lines><line number="8" hits="3"/></lines></class>
  <class filename="Shared/Paths.cs"><lines><line number="1" hits="1"/></lines></class>
  <class filename="Tools/Relay/Program.cs"><lines><line number="1" hits="2"/></lines></class>
</classes></package></packages></coverage>
'@
$second.SelectSingleNode('//class').SetAttribute('filename', (Join-Path $PSScriptRoot 'Plugins/Base/First.cs'))
$coverage.Add($first)
$coverage.Add($second)
$coverage.Add($first)

$rows = $coverage.Summary()
$actual = ($rows | ForEach-Object {
    '{0}:{1}/{2}:{3}/{4}' -f $_.Area, $_.Reported, $_.Tracked, $_.Covered, $_.Lines
}) -join ','
$expected = 'App:1/2:0/1,NotLoaded:0/1:0/0,Plugins/Base:2/2:2/3,Shared:1/1:1/1,Tools/Relay:1/1:1/1'
if ($actual -cne $expected) { throw "Expected $expected; got $actual" }
if (($rows | Where-Object Area -eq 'NotLoaded').'Line %' -ne 'n/a') { throw 'No reported lines must not be shown as zero coverage.' }
if (($rows | Where-Object Area -eq 'App').'Line %' -ne ('{0:F2}' -f 0)) { throw 'An uncovered executable line must count.' }

# 有的产品代码由测试程序集链接编译，有的由测试进程直接加载；两者都要采集，但不把测试辅助代码算进去。
[xml]$settings = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '../../coverage.runsettings')
$modules = $settings.SelectNodes('//ModulePaths/Include/ModulePath').InnerText
$excluded = $settings.SelectNodes('//Sources/Exclude/Source').InnerText
foreach ($module in 'AniMeido', 'AniMeido.App', 'AniMeido.PluginHost', 'AniMeido.Plugin.Bangumi.Tests', 'AniMeido.Plugin.Base.Core.Tests') {
    if (!($modules | Where-Object { "bin/$module.dll" -match $_ })) { throw "$module is missing from module coverage." }
}
foreach ($path in 'AniMeido.Plugin.Base.Core.Tests/MobileLibraryTests.cs', 'AniMeido.Plugin.Bangumi.Tests/TransferTests.cs', 'TestSupport/ServiceTestTime.cs') {
    if (!($excluded | Where-Object { "src/$path" -match $_ })) { throw "Test code is not excluded: $path." }
}
foreach ($path in 'AniMeido.Mobile/MobileLibrary.cs', 'Plugins/AniMeido.Plugin.Bangumi/TransferService.cs') {
    if ($excluded | Where-Object { "src/$path" -match $_ }) { throw "Linked production code was excluded: $path." }
}
Write-Host 'Source coverage checks passed.'
