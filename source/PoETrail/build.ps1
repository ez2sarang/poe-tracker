[CmdletBinding()]
param(
    [ValidateSet('Build', 'Test', 'Install')]
    [string]$Action = 'Build'
)

$ErrorActionPreference = 'Stop'
$buildDir = Join-Path $PSScriptRoot 'out'
$application = 'PoEPlasmaTrail.exe'
$exe = Join-Path $buildDir $application
$compiler = Join-Path ([Environment]::GetFolderPath('Windows')) 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$legacyCursors = 0..39 | ForEach-Object {
    $cursorFile = Join-Path $PSScriptRoot "../../bin/Cursors/Default/$_.cur"
    "/resource:$cursorFile,LegacyCursor$_"
}
$sources = @(Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' -File |
    Select-Object -ExpandProperty FullName)
$stashModules = 'stash-atlas.mjs', 'stash-atlas-browser.mjs', 'stash-atlas-data.mjs', 'stash-official.mjs', 'stash-official-page.mjs', 'stash-hosted.mjs', 'stash-ego.mjs' | ForEach-Object {
    '/resource:{0},{1}' -f (Join-Path $PSScriptRoot $_), $_
}
if (-not (Test-Path -LiteralPath $compiler -PathType Leaf)) {
    throw '.NET Framework 4.x 64비트 C# 컴파일러를 찾을 수 없습니다.'
}

New-Item -Path $buildDir -ItemType Directory -Force | Out-Null
$version = (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'version.txt') -Raw).Trim()
if ($version -notmatch '^(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})$' -or
    @($version.Split('.') | Where-Object { [int]$_ -ge 65535 }).Count -gt 0) {
    throw 'version.txt must contain a three-part Windows assembly version.'
}
$versionSource = Join-Path $buildDir 'AssemblyVersion.cs'
$attributes = @(
    ('[assembly: System.Reflection.AssemblyVersion("{0}.0")]' -f $version)
    ('[assembly: System.Reflection.AssemblyFileVersion("{0}.0")]' -f $version)
)
[IO.File]::WriteAllLines($versionSource, $attributes)
$compileFlags = @(
    '/nologo', '/target:winexe', '/platform:x64', '/optimize+', '/codepage:65001'
    '/reference:System.Windows.Forms.dll', '/reference:System.Drawing.dll'
    '/reference:System.Management.dll', '/reference:System.Web.Extensions.dll'
    ('/win32icon:' + (Join-Path $PSScriptRoot 'branding/poe-helper.ico'))
    "/out:$exe"
)
& $compiler @compileFlags @legacyCursors @stashModules @sources $versionSource
if ($LASTEXITCODE -ne 0) { throw "컴파일 실패 ($LASTEXITCODE)" }

if ($Action -in @('Test','Install')) {
    $report = Join-Path $buildDir ('smoke-' + [Guid]::NewGuid().ToString('N') + '.txt')
    $testArgs = @('--self-test', ('"{0}"' -f $report))
    $test = Start-Process -FilePath $exe -ArgumentList $testArgs -PassThru -WindowStyle Hidden
    if (-not $test.WaitForExit(20000)) {
        Stop-Process -Id $test.Id
        throw '렌더링 점검이 20초 안에 끝나지 않았습니다.'
    }
    if (Test-Path -LiteralPath $report) { Get-Content -LiteralPath $report -Encoding UTF8 }
    if ($test.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $report)) {
        throw "렌더링 점검 실패 ($($test.ExitCode))"
    }
    "미리보기: $([IO.Path]::ChangeExtension($report, '.png'))"
}
if ($Action -ne 'Install') { return }

& (Join-Path $PSScriptRoot 'installer/build-installer.ps1') -SkipTrayBuild -NoPublish
& (Join-Path $buildDir 'PoE-Cursor-Flask-Setup.exe')
