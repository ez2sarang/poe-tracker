[CmdletBinding()]
param(
    [string]$PoERoot,
    [string]$MakeNsis,
    [switch]$SkipTrayBuild
)

$ErrorActionPreference = 'Stop'
$project = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$out = Join-Path $project 'out'
if (!$MakeNsis) {
    $portable = Join-Path $out 'tooling/nsis-3.13/makensis.exe'
    if (Test-Path -LiteralPath $portable -PathType Leaf) { $MakeNsis = $portable }
    else {
        $registered = Get-Command makensis.exe -ErrorAction SilentlyContinue
        if ($registered) { $MakeNsis = $registered.Source }
        else { throw 'NSIS 3.x is required. Pass the path to makensis.exe with -MakeNsis.' }
    }
}
$MakeNsis = (Resolve-Path -LiteralPath $MakeNsis).Path
if (!$SkipTrayBuild) { & (Join-Path $project 'build.ps1') -Action Test }
$worker = Join-Path $out 'payload/worker'
& (Join-Path $PSScriptRoot 'worker/build-worker.ps1') -PoERoot $PoERoot -Destination $worker

$worker = (Resolve-Path -LiteralPath $worker).Path
$buildManifest = Join-Path $worker 'poe-worker-build.json'
if (!(Test-Path -LiteralPath $buildManifest -PathType Leaf)) { throw 'Worker payload manifest is missing.' }

# Delete only shipped files. Settings and operator logs may share the install folder.
$delete = foreach ($file in Get-ChildItem -LiteralPath $worker -File -Recurse) {
    $name = $file.FullName.Substring($worker.Length + 1).Replace('$', '$$')
    '    Delete "$INSTDIR\worker\' + $name + '"'
}
$directories = Get-ChildItem -LiteralPath $worker -Directory -Recurse |
    Sort-Object { $_.FullName.Length } -Descending
$remove = foreach ($dir in $directories) {
    $name = $dir.FullName.Substring($worker.Length + 1).Replace('$', '$$')
    '    RMDir "$INSTDIR\worker\' + $name + '"'
}
[IO.File]::WriteAllLines((Join-Path $out 'delete-worker.nsh'), [string[]]($delete + $remove + '    RMDir "$INSTDIR\worker"'))

& $MakeNsis /INPUTCHARSET UTF8 /V2 (Join-Path $PSScriptRoot 'PoEHelper.nsi')
if ($LASTEXITCODE -ne 0) { throw "NSIS packaging failed with exit code $LASTEXITCODE." }
Get-Item -LiteralPath (Join-Path $out 'PoE-Cursor-Flask-Setup.exe') | Select-Object FullName, Length
