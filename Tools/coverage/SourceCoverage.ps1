#Requires -Version 7.0
# 用仓库路径而不是程序集统计。链接进多个程序集的 Shared 源码只占一个分母。
class SourceCoverage {
    hidden [string] $Root
    hidden [hashtable] $Sources = @{}

    SourceCoverage([string] $root, [string[]] $trackedPaths) {
        $this.Root = $root
        foreach ($path in $trackedPaths) {
            $relative = $path.Replace('\', '/')
            if ($relative -notlike '*.cs' -or $relative -like 'TestSupport/*' -or
                $relative -match '(?:^|/)[^/]+\.Tests/') { continue }
            $parts = $relative.Split('/')
            $area = if ($parts[0] -in 'Plugins', 'Tools') { "$($parts[0])/$($parts[1])" } else { $parts[0] }
            $this.Sources[[IO.Path]::GetFullPath($relative, $root)] = @{
                Area = $area
                Lines = [Collections.Generic.Dictionary[int, bool]]::new()
            }
        }
    }

    [void] Add([xml] $report) {
        foreach ($class in $report.SelectNodes('/coverage/packages/package/classes/class')) {
            $filename = $class.GetAttribute('filename').Replace('\', '/')
            if (!$filename) { continue }
            $source = $this.Sources[[IO.Path]::GetFullPath($filename, $this.Root)]
            if ($null -eq $source) { continue }

            foreach ($line in $class.SelectNodes('lines/line')) {
                $number = [int]::Parse($line.GetAttribute('number'))
                $hit = [long]::Parse($line.GetAttribute('hits')) -gt 0
                $source.Lines[$number] = $hit -or $source.Lines[$number]
            }
        }
    }

    [object[]] Summary() {
        $rows = @{}
        foreach ($source in $this.Sources.Values) {
            $area = $source.Area
            if (!$rows.ContainsKey($area)) {
                $rows[$area] = [pscustomobject]@{
                    Area = $area; Tracked = 0; Reported = 0; Covered = 0; Lines = 0; 'Line %' = 'n/a'
                }
            }
            $row = $rows[$area]
            $row.Tracked++
            if ($source.Lines.Count -eq 0) { continue }
            $row.Reported++
            $row.Lines += $source.Lines.Count
            foreach ($hit in $source.Lines.Values) {
                if ($hit) { $row.Covered++ }
            }
        }
        foreach ($row in $rows.Values) {
            if ($row.Lines -gt 0) { $row.'Line %' = '{0:F2}' -f (100 * $row.Covered / $row.Lines) }
        }
        return @($rows.Values | Sort-Object Area)
    }
}
