[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][ValidateNotNullOrEmpty()][string]$InstallerPath,
    [Parameter(Mandatory = $true)][ValidateNotNullOrEmpty()][string]$Version,
    [string]$ChannelDirectory
)

$ErrorActionPreference = 'Stop'
$maximumSize = 256MB
$utf8 = [Text.UTF8Encoding]::new($false, $true)

function ConvertTo-ReleaseVersion($value) {
    if ($value -isnot [string] -or $value -cnotmatch '\A(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\z') {
        throw '버전은 앞에 0을 붙이지 않은 N.N.N 형식이어야 합니다.'
    }
    $parsed = [version]$value
    if ($parsed.Major -gt 65535 -or $parsed.Minor -gt 65535 -or $parsed.Build -gt 65535) {
        throw '버전의 각 숫자는 65535 이하여야 합니다.'
    }
    return $parsed
}

function Read-LatestRelease($path) {
    if (![IO.File]::Exists($path)) { return }
    if (([IO.FileInfo]::new($path)).Length -gt 16KB) {
        throw '기존 업데이트 목록의 크기가 올바르지 않습니다.'
    }
    $manifest = ConvertFrom-Json -InputObject ([IO.File]::ReadAllText($path, $utf8))
    $current = ConvertTo-ReleaseVersion $manifest.version
    if ($manifest.file -cne "PoE-Cursor-Flask-Setup-$current.exe" -or
        ($manifest.size -isnot [int] -and $manifest.size -isnot [long]) -or
        $manifest.size -lt 1 -or $manifest.size -gt $maximumSize -or
        $manifest.sha256 -cnotmatch '\A[0-9a-f]{64}\z') {
        throw '기존 업데이트 목록의 파일명, 크기 또는 해시가 올바르지 않습니다.'
    }
    return $manifest
}

function Open-PublishLock($path) {
    $timeout = [Diagnostics.Stopwatch]::StartNew()
    while ($true) {
        try {
            return [IO.File]::Open($path, [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
        }
        catch [IO.IOException] {
            if ($timeout.Elapsed.TotalSeconds -ge 15) { throw }
            Start-Sleep -Milliseconds 200
        }
    }
}

$releaseVersion = ConvertTo-ReleaseVersion $Version
$source = Get-Item -LiteralPath $InstallerPath
if ($source -isnot [IO.FileInfo] -or $source.Extension -ine '.exe') {
    throw '업데이트용 설치 실행 파일(.exe)을 지정하세요.'
}
if (!$ChannelDirectory) {
    $ChannelDirectory = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'PoE-Helper-Updates'
}
$channelPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ChannelDirectory)
$channel = [IO.Directory]::CreateDirectory($channelPath).FullName
$manifestPath = Join-Path $channel 'latest.json'
$installerName = "PoE-Cursor-Flask-Setup-$Version.exe"
$installerTarget = Join-Path $channel $installerName
$unique = [Guid]::NewGuid().ToString('N')
$installerTemp = Join-Path $channel ".publish-$unique.exe"
$manifestTemp = Join-Path $channel ".publish-$unique.json"
$lock = Open-PublishLock (Join-Path $channel '.publish.lock')
$installerMoved = $false
$manifestMoved = $false
try {
    $latest = Read-LatestRelease $manifestPath
    if ($null -ne $latest -and [version]$latest.version -gt $releaseVersion) {
        Write-Warning "현재 업데이트 버전 $($latest.version)을 유지했습니다."
        return
    }

    $inputStream = [IO.File]::Open($source.FullName, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    try {
        $length = $inputStream.Length
        if ($length -lt 1 -or $length -gt $maximumSize) {
            throw '업데이트 설치 파일의 크기는 1바이트에서 256 MiB 사이여야 합니다.'
        }
        $outputStream = [IO.File]::Open($installerTemp, [IO.FileMode]::CreateNew)
        try {
            $inputStream.CopyTo($outputStream)
            $outputStream.Flush($true)
        }
        finally { $outputStream.Dispose() }
        $inputStream.Position = 0
        $hash = (Get-FileHash -InputStream $inputStream -Algorithm SHA256).Hash.ToLowerInvariant()
    }
    finally { $inputStream.Dispose() }

    $stagedFile = Get-Item -LiteralPath $installerTemp
    if ($stagedFile.Length -ne $length -or (Get-FileHash -LiteralPath $installerTemp -Algorithm SHA256).Hash -ine $hash) {
        throw '복사한 설치 파일의 크기 또는 SHA-256이 원본과 일치하지 않습니다.'
    }
    $info = $stagedFile.VersionInfo
    if ($info.ProductVersion -cnotin @($Version, "$Version.0") -or
        $info.ProductMajorPart -ne $releaseVersion.Major -or $info.ProductMinorPart -ne $releaseVersion.Minor -or
        $info.ProductBuildPart -ne $releaseVersion.Build -or $info.ProductPrivatePart -ne 0) {
        throw "설치 파일에 기록된 버전 '$($info.ProductVersion)'이 게시 버전 '$Version'과 일치하지 않습니다."
    }

    $alreadyPublished = $null -ne $latest -and $latest.version -ceq $Version
    if ($alreadyPublished -and ($latest.size -ne $length -or $latest.sha256 -cne $hash)) {
        Write-Warning "$Version 버전은 다른 설치 파일로 이미 게시되어 있습니다. 새 빌드를 게시하려면 버전을 올려 주세요."
        return
    }
    if ([IO.File]::Exists($installerTarget)) {
        if ((Get-Item -LiteralPath $installerTarget).Length -ne $length -or
            (Get-FileHash -LiteralPath $installerTarget -Algorithm SHA256).Hash -ine $hash) {
            throw "게시된 $Version 설치 파일의 내용이 다릅니다. 기존 파일을 보존했습니다."
        }
    }
    else {
        [IO.File]::Move($installerTemp, $installerTarget)
        $installerMoved = $true
    }

    if (!$alreadyPublished) {
        $release = [ordered]@{ version = $Version; file = $installerName; size = $length; sha256 = $hash }
        [IO.File]::WriteAllText($manifestTemp, (($release | ConvertTo-Json -Compress) + "`n"), $utf8)
        if ($null -ne $latest) { [IO.File]::Replace($manifestTemp, $manifestPath, [NullString]::Value) }
        else { [IO.File]::Move($manifestTemp, $manifestPath) }
    }
    $manifestMoved = $true
    [pscustomobject]@{ Version = $Version; Manifest = $manifestPath; Installer = $installerTarget }
}
finally {
    try {
        [IO.File]::Delete($installerTemp)
        [IO.File]::Delete($manifestTemp)
        if ($installerMoved -and !$manifestMoved) { [IO.File]::Delete($installerTarget) }
    }
    finally { $lock.Dispose() }
}
