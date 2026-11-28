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

$installDir = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'PoEPlasmaTrail'
$installed = Join-Path $installDir $application
$running = @(Get-Process -Name 'PoEPlasmaTrail' -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -eq $installed })
if ($running) {
    $recoveryIds = @(Get-CimInstance Win32_Process -Filter "Name = '$application'" |
        Where-Object { $_.ExecutablePath -eq $installed -and $_.CommandLine -match '\s--watch-cursor\s' } |
        Select-Object -ExpandProperty ProcessId)
    $recoveryProcesses = @($running | Where-Object { $_.Id -in $recoveryIds })
    foreach ($recovery in $recoveryProcesses) {
        # Keep the process handle so its exit code remains available after recovery.
        $null = $recovery.Handle
    }
    foreach ($oldProcess in $running | Where-Object { $_.Id -notin $recoveryIds }) {
        $oldProcess | Stop-Process
        if (-not $oldProcess.WaitForExit(5000)) { throw '이전 잔상 프로세스가 종료되지 않았습니다.' }
    }
    foreach ($recovery in $recoveryProcesses) {
        if (-not $recovery.WaitForExit(5000)) { throw '기본 커서 복구가 끝나지 않았습니다.' }
        if ($recovery.ExitCode -ne 0) { throw "기본 커서 복구에 실패했습니다 ($($recovery.ExitCode))." }
    }
}
New-Item -Path $installDir -ItemType Directory -Force | Out-Null
Copy-Item -LiteralPath $exe -Destination $installed -Force

$programs = [Environment]::GetFolderPath('Programs')
$shortcutPath = Join-Path $programs 'PoE Plasma Trail.lnk'
$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut($shortcutPath)
$shortcut.TargetPath = $installed
$shortcut.WorkingDirectory = $installDir
$shortcut.Description = '패스 오브 엑자일 플라즈마 커서 잔상'
$shortcut.Save()

$process = Start-Process -FilePath $installed -PassThru -WindowStyle Hidden
if ($process.WaitForExit(1500)) {
    throw "설치한 앱이 실행 직후 종료됐습니다 ($($process.ExitCode))."
}
[pscustomobject]@{ Executable = $installed; Shortcut = $shortcutPath; ProcessId = $process.Id }
