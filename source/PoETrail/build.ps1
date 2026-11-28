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
if (-not (Test-Path -LiteralPath $compiler -PathType Leaf)) {
    throw '.NET Framework 4.x 64비트 C# 컴파일러를 찾을 수 없습니다.'
}

New-Item -Path $buildDir -ItemType Directory -Force | Out-Null
$compileFlags = @(
    '/nologo', '/target:winexe', '/platform:x64', '/optimize+', '/codepage:65001'
    '/reference:System.Windows.Forms.dll', '/reference:System.Drawing.dll'
    '/reference:System.Management.dll', '/reference:System.Web.Extensions.dll'
    ('/win32icon:' + (Join-Path $PSScriptRoot 'branding/poe-helper.ico'))
    "/out:$exe"
)
& $compiler @compileFlags @legacyCursors @sources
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

& (Join-Path $PSScriptRoot 'installer/build-installer.ps1') -SkipTrayBuild
& (Join-Path $buildDir 'PoE-Cursor-Flask-Setup.exe')
