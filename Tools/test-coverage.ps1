#Requires -Version 7.0
[CmdletBinding()]
param([switch]$IncludeDesktop)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'coverage/SourceCoverage.ps1')
$root = Split-Path -Parent $PSScriptRoot
$settings = Join-Path $root 'coverage.runsettings'
$run = Join-Path $root ("TestResults/coverage/{0}-{1}" -f (Get-Date -Format 'yyyyMMdd-HHmmss'), [guid]::NewGuid().ToString('N'))
$projects = @(
    'AniMeido.Plugin.Base.Core.Tests', 'AniMeido.PluginProtocol.Tests',
    'AniMeido.Updates.Tests', 'AniMeido.Plugin.Bangumi.Tests', 'AniMeido.Tests'
)
if ($IncludeDesktop) { $projects += 'AniMeido.Desktop.Tests' }
$modules = @(
    'AniMeido', 'AniMeido.App', 'AniMeido.Contracts', 'AniMeido.PluginHost', 'AniMeido.PluginProtocol',
    'AniMeido.Platform.Windows', 'AniMeido.Plugin.AI', 'AniMeido.Plugin.Base.Core.Tests',
    'AniMeido.Updates', 'AniMeido.UpdateSigner', 'AniMeido.Plugin.Base.Core', 'AniMeido.Plugin.Base',
    'AniMeido.Plugin.Bangumi.Tests', 'AniMeido.BangumiRelay'
)

try {
    Push-Location $root
    $tracked = git -c core.quotepath=false ls-files -- '*.cs'
    if ($LASTEXITCODE -ne 0 -or !$tracked) { throw 'Cannot list tracked C# sources.' }
    $sources = [SourceCoverage]::new($root, $tracked)

    foreach ($project in $projects) {
        $results = Join-Path $run $project
        $watch = [Diagnostics.Stopwatch]::StartNew()
        # Existing restored packages only: do not contact NuGet or install a collector/tool.
        & dotnet test "$project/$project.csproj" --no-restore --settings $settings --collect 'Code Coverage' --results-directory $results -v minimal
        if ($LASTEXITCODE -ne 0) { throw "Tests/coverage collection failed for $project (exit $LASTEXITCODE)." }

        $reports = @(Get-ChildItem -LiteralPath $results -Recurse -Filter '*.cobertura.xml')
        if ($reports.Count -ne 1) { throw "Expected one Cobertura report for $project; found $($reports.Count)." }
        [xml]$coverage = Get-Content -LiteralPath $reports[0].FullName -Raw
        if ($null -eq $coverage.coverage.packages) { throw "Invalid Cobertura report: $($reports[0].FullName)" }
        $sources.Add($coverage)
        $packages = @($coverage.coverage.packages.package)
        $rows = foreach ($module in $modules) {
            $matched = @($packages | Where-Object { $_.name -eq $module -or $_.name -eq "$module.dll" })
            if ($matched.Count -gt 1) { throw "Duplicate module $module in $project; do not merge silently." }
            if ($matched.Count -eq 0) {
                [pscustomobject]@{ Module = $module; 'Line %' = 'not collected'; 'Branch %' = 'not collected' }
                continue
            }
            $package = $matched[0]
            [pscustomobject]@{
                Module = $module
                'Line %' = '{0:F2}' -f (100 * [double]::Parse($package.'line-rate', [Globalization.CultureInfo]::InvariantCulture))
                'Branch %' = '{0:F2}' -f (100 * [double]::Parse($package.'branch-rate', [Globalization.CultureInfo]::InvariantCulture))
            }
        }
        Write-Host "`n$project — Cobertura line/branch coverage (separate project, no threshold), elapsed $($watch.Elapsed.TotalSeconds.ToString('F2')) s"
        $rows | Format-Table -AutoSize | Out-Host
        Write-Host "Report: $($reports[0].FullName)"
    }

    $summary = $sources.Summary()
    $lines = ($summary | Measure-Object Lines -Sum).Sum
    if (!$lines) { throw 'Coverage reports contain no tracked C# source lines.' }
    $covered = ($summary | Measure-Object Covered -Sum).Sum
    Write-Host 'Tracked = all non-test C# files; Reported = files with executable lines in these reports.'
    Write-Host 'Line % excludes files without line data. n/a means no reported lines, not 0% coverage.'
    $summary | Format-Table Area, Tracked, Reported, Covered, Lines, 'Line %' -AutoSize | Out-Host
    Write-Host ('Reported source lines: {0}/{1} ({2:F2}%), union by path and line; not a repository or branch total.' -f `
        $covered, $lines, (100 * $covered / $lines))
}
catch {
    Write-Error $_ -ErrorAction Continue
    exit 1
}
finally {
    Pop-Location
}
