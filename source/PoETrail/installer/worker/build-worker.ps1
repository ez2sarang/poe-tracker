param(
    [string]$PoERoot,
    [string]$Destination
)

$ErrorActionPreference = 'Stop'
$projectRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
if (!$PoERoot) { $PoERoot = Join-Path $projectRoot '../../../path-of-exile-work' }
if (!$Destination) { $Destination = Join-Path $projectRoot 'out/payload/worker' }
$PoERoot = (Resolve-Path -LiteralPath $PoERoot).Path
$python = Join-Path $PoERoot '.venv/Scripts/python.exe'
if (!(Test-Path -LiteralPath $python -PathType Leaf)) {
    throw 'PoE 작업 폴더의 .venv에 Windows x64 Python과 물약 의존성이 필요합니다.'
}

& $python -B -X utf8 (Join-Path $PSScriptRoot 'stage-worker.py') `
    --source $PoERoot --destination $Destination --cache (Join-Path $projectRoot 'out/worker-cache')
if ($LASTEXITCODE -ne 0) { throw "물약 작업자 패키징 실패 (종료 코드 $LASTEXITCODE)" }
