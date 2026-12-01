# Fails when an MSBuild task runs Restore together with another target in one call. In one call the later target
# reuses the evaluation made before the restore, so on a cold package cache it misses the props the restore
# generates (the .NET Framework reference assemblies, Pkg* paths such as PkgWinSCP). Restore in its own call.
$ErrorActionPreference = 'Stop'
$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$found = @()
$files = Get-ChildItem -LiteralPath $repository -Recurse -File -Include *.csproj, *.wixproj, *.targets, *.props |
    Where-Object { $_.FullName -notmatch '[\\/](bin|obj|artifacts|node_modules)[\\/]' }
foreach ($file in $files) {
    [xml]$xml = Get-Content -LiteralPath $file.FullName -Raw
    foreach ($task in $xml.SelectNodes("//*[local-name()='MSBuild']")) {
        $targets = @($task.GetAttribute('Targets') -split ';' | ForEach-Object Trim | Where-Object { $_ })
        if ($targets -contains 'Restore' -and $targets.Count -gt 1) {
            $found += "$([IO.Path]::GetRelativePath($repository, $file.FullName)): Targets=""$($task.GetAttribute('Targets'))"""
        }
    }
}
if ($found) { $found; throw "$($found.Count) MSBuild call(s) run Restore with another target. Split Restore into its own call." }
"PASS: $($files.Count) project files; no MSBuild call runs Restore with another target."
