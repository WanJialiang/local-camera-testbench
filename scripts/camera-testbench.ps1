[CmdletBinding()]
param(
    [Parameter(Mandatory, Position = 0)]
    [ValidateSet('setup', 'start', 'status', 'load', 'trigger', 'config', 'fault', 'camera', 'log', 'stop')]
    [string]$Action,

    [ValidateRange(1, 65535)]
    [int]$AdminPort = 13956,
    [string]$Config,
    [string]$Camera = 'cam1',

    # Quick-start / load options
    [string]$Image,
    [string]$Path,
    [string[]]$Paths,
    [string]$Folder,
    [string]$Next,
    [switch]$Pattern,
    [string]$Filter = '*.bmp;*.png;*.jpg;*.jpeg;*.tif;*.tiff',
    [ValidateSet('natural', 'name')]
    [string]$Order = 'natural',
    [switch]$Loop,
    [switch]$Once,
    [ValidateSet('auto', 'fit', 'stretch', 'crop')]
    [string]$ResizeMode = 'auto',

    # Camera parameters
    [int]$Width,
    [int]$Height,
    [ValidateSet('Mono8', 'RGB8Packed')]
    [string]$PixelFormat,
    [double]$Fps,
    [ValidateSet('Off', 'On')]
    [string]$TriggerMode,
    [ValidateSet('Software', 'Line0')]
    [string]$TriggerSource,
    [double]$ExposureUs,
    [int]$Gain,

    # Trigger / fault / log / camera mgmt
    [int]$Count = 1,
    [int]$IntervalMs = 200,
    [ValidateSet('timeout', 'disconnect', 'drop-packet', 'delay', 'clear')]
    [string]$Fault,
    [int]$Ms = 0,
    [ValidateSet('add', 'remove', 'list')]
    [string]$Op = 'list',
    [string]$Id,
    [string]$UserDefinedName,
    [string]$SerialNumber,
    [string]$ModelName = 'VGC-AreaScan-Sim',
    [ValidateRange(1, 1000)]
    [int]$Lines = 30
)

$ErrorActionPreference = 'Stop'
$DistroName = 'vcam-alpine'
$HostBinaryWin = Join-Path $PSScriptRoot 'host/VirtualCameraHost'
$WslBinDir = '/usr/local/lib/local-camera-testbench'
$WslBinPath = "$WslBinDir/VirtualCameraHost"
$BaseUrl = "http://127.0.0.1:$AdminPort"

function ConvertTo-WslPath {
    param(
        [Parameter(Mandatory)][string]$InputPath,
        [ValidateSet('file', 'dir', 'any')][string]$Kind = 'any'
    )
    if ($InputPath.StartsWith('/')) {
        return $InputPath
    }
    if (-not (Test-Path -LiteralPath $InputPath)) {
        throw "Path not found: $InputPath"
    }
    $resolved = (Resolve-Path -LiteralPath $InputPath).ProviderPath
    if ($Kind -eq 'file' -and -not (Test-Path -LiteralPath $resolved -PathType Leaf)) {
        throw "Expected a file path, got directory: $resolved"
    }
    if ($Kind -eq 'dir' -and -not (Test-Path -LiteralPath $resolved -PathType Container)) {
        throw "Expected a directory path, got file: $resolved"
    }
    if ($resolved -match '^([A-Za-z]):\\(.*)$') {
        $drive = $Matches[1].ToLowerInvariant()
        $rest = $Matches[2] -replace '\\', '/'
        return "/mnt/$drive/$rest"
    }
    throw "Unsupported path format for WSL mapping: $resolved"
}

function Invoke-AdminApi {
    param(
        [Parameter(Mandatory)][string]$Method,
        [Parameter(Mandatory)][string]$Route,
        [object]$Body = $null,
        [int]$TimeoutSec = 10
    )
    $uri = "$BaseUrl$Route"
    $params = @{
        Method      = $Method
        Uri         = $uri
        TimeoutSec  = $TimeoutSec
        ErrorAction = 'Stop'
    }
    if ($null -ne $Body) {
        $json = $Body | ConvertTo-Json -Depth 10 -Compress
        $params.Body = [Text.Encoding]::UTF8.GetBytes($json)
        $params.ContentType = 'application/json; charset=utf-8'
    }
    try {
        return Invoke-RestMethod @params
    } catch {
        $detail = $_.ErrorDetails.Message
        if ($detail) {
            throw "Admin API $Method $Route failed: $detail"
        }
        throw "Admin API $Method $Route failed: $($_.Exception.Message)"
    }
}

function Test-HostAlive {
    try {
        $null = Invoke-RestMethod -Method GET -Uri "$BaseUrl/status" -TimeoutSec 2 -ErrorAction Stop
        return $true
    } catch {
        return $false
    }
}

function Write-JsonOut {
    param([object]$Value)
    $Value | ConvertTo-Json -Depth 12
}

if ($Action -eq 'setup') {
    $prevEnc = [Console]::OutputEncoding
    [Console]::OutputEncoding = [Text.Encoding]::Unicode
    try {
        $verOut = (& wsl.exe --version 2>&1) -join "`n"
        $verExit = $LASTEXITCODE
        $listOut = (& wsl.exe -l -q 2>&1) -join "`n"
    } finally {
        [Console]::OutputEncoding = $prevEnc
    }
    if ($verExit -ne 0) {
        throw "WSL2 is not installed or unavailable. Run wsl.exe --install first. Detail: $verOut"
    }

    $distros = ($listOut -split "`r?`n") | ForEach-Object { $_.Trim() } | Where-Object { $_ }
    $hasAlpine = $distros -contains $DistroName
    $importedNow = $false
    if (-not $hasAlpine) {
        $wslRoot = Join-Path $env:LOCALAPPDATA 'LocalCameraTestbench/wsl'
        $tarPath = Join-Path $wslRoot 'alpine-minirootfs.tar.gz'
        $distroDir = Join-Path $wslRoot $DistroName
        if (-not (Test-Path -LiteralPath $tarPath -PathType Leaf)) {
            throw "Missing cached Alpine minirootfs: $tarPath"
        }
        [void][IO.Directory]::CreateDirectory($distroDir)
        & wsl.exe --import $DistroName $distroDir $tarPath --version 2 | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Failed to import WSL2 distro $DistroName." }
        & wsl.exe -d $DistroName -u root -- sh -c 'apk add --no-cache libstdc++ libgcc iproute2' | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Failed to install Alpine runtime dependencies." }
        $importedNow = $true
        $hasAlpine = $true
    }

    $ethInfo = (& wsl.exe -d $DistroName -u root -- sh -c 'ip -4 -o addr show eth0; ip link show eth0 | head -n 2' 2>&1) -join "`n"
    $bindings = @()
    try {
        $bindings = Get-NetAdapterBinding -Name 'vEthernet*' -ErrorAction SilentlyContinue |
            Where-Object { $_.ComponentID -match 'PT_eb|HKR_neu|MVTec' } |
            ForEach-Object {
                [ordered]@{
                    adapter     = $_.Name
                    displayName = $_.DisplayName
                    componentId = $_.ComponentID
                    enabled     = [bool]$_.Enabled
                }
            }
    } catch { }

    Write-JsonOut ([ordered]@{
        ok          = $true
        distro      = $DistroName
        importedNow = $importedNow
        eth0        = $ethInfo
        ndisBindings = $bindings
    })
    exit 0
}

if ($Action -eq 'start') {
    if (-not (Test-Path -LiteralPath $HostBinaryWin -PathType Leaf)) {
        throw "Missing Linux camera host binary: $HostBinaryWin"
    }
    if (Test-HostAlive) {
        $cur = Invoke-AdminApi -Method GET -Route '/status'
        throw "VirtualCameraHost is already running on admin port $AdminPort (pid=$($cur.pid)). Use status or stop first."
    }

    $runId = "vcam-$AdminPort-$([Guid]::NewGuid().ToString('N').Substring(0, 8))"
    $runDir = Join-Path $env:LOCALAPPDATA "LocalCameraTestbench/runs/$runId"
    [void][IO.Directory]::CreateDirectory($runDir)
    $logPathWin = Join-Path $runDir 'events.jsonl'
    $logPathWsl = ConvertTo-WslPath -InputPath $runDir -Kind 'dir'
    $logFileWsl = "$logPathWsl/events.jsonl"

    if ($Config) {
        $cfgPathWin = (Resolve-Path -LiteralPath $Config).ProviderPath
        $cfgObj = Get-Content -LiteralPath $cfgPathWin -Raw -Encoding UTF8 | ConvertFrom-Json
        # 规范化配置内所有 Windows 图片/目录路径
        foreach ($c in $cfgObj.cameras) {
            if ($c.source) {
                if ($c.source.path) { $c.source.path = ConvertTo-WslPath -InputPath $c.source.path -Kind 'file' }
                if ($c.source.folder) { $c.source.folder = ConvertTo-WslPath -InputPath $c.source.folder -Kind 'dir' }
                if ($c.source.paths) {
                    $c.source.paths = @($c.source.paths | ForEach-Object { ConvertTo-WslPath -InputPath $_ -Kind 'file' })
                }
            }
        }
        $cfgObj | Add-Member -NotePropertyName 'adminPort' -NotePropertyValue $AdminPort -Force
        $effectiveCfgWin = Join-Path $runDir 'config.json'
        $cfgObj | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $effectiveCfgWin -Encoding UTF8
    } elseif ($Image -or $Path -or $Folder -or $Paths) {
        $src = [ordered]@{ type = 'pattern'; resizeMode = $ResizeMode; loop = (-not $Once) }
        if ($Image -or $Path) {
            $pick = if ($Image) { $Image } else { $Path }
            $src.type = 'file'
            $src.path = ConvertTo-WslPath -InputPath $pick -Kind 'file'
        } elseif ($Folder) {
            $src.type = 'folder'
            $src.folder = ConvertTo-WslPath -InputPath $Folder -Kind 'dir'
            $src.filter = $Filter
            $src.order = $Order
        } elseif ($Paths) {
            $src.type = 'files'
            $src.paths = @($Paths | ForEach-Object { ConvertTo-WslPath -InputPath $_ -Kind 'file' })
        }

        $camCfg = [ordered]@{
            id              = $Camera
            userDefinedName = if ($UserDefinedName) { $UserDefinedName } else { 'SimCam01' }
            vendorName      = 'VirtualCam'
            modelName       = $ModelName
            serialNumber    = if ($SerialNumber) { $SerialNumber } else { 'VGC00000001' }
            ip              = 'auto'
            width           = if ($PSBoundParameters.ContainsKey('Width')) { $Width } else { 640 }
            height          = if ($PSBoundParameters.ContainsKey('Height')) { $Height } else { 480 }
            pixelFormat     = if ($PSBoundParameters.ContainsKey('PixelFormat')) { $PixelFormat } else { 'Mono8' }
            fps             = if ($PSBoundParameters.ContainsKey('Fps')) { $Fps } else { 10 }
            triggerMode     = if ($PSBoundParameters.ContainsKey('TriggerMode')) { $TriggerMode } else { 'Off' }
            triggerSource   = if ($PSBoundParameters.ContainsKey('TriggerSource')) { $TriggerSource } else { 'Software' }
            exposureUs      = if ($PSBoundParameters.ContainsKey('ExposureUs')) { $ExposureUs } else { 10000 }
            gain            = if ($PSBoundParameters.ContainsKey('Gain')) { $Gain } else { 0 }
            source          = $src
        }
        $effectiveCfgWin = Join-Path $runDir 'config.json'
        ([ordered]@{ adminPort = $AdminPort; cameras = @($camCfg) }) | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $effectiveCfgWin -Encoding UTF8
    } else {
        $defaultCfg = Join-Path (Split-Path -Parent $PSScriptRoot) 'assets/cam-mono-default.json'
        $cfgObj = Get-Content -LiteralPath $defaultCfg -Raw -Encoding UTF8 | ConvertFrom-Json
        $cfgObj | Add-Member -NotePropertyName 'adminPort' -NotePropertyValue $AdminPort -Force
        $cam0 = $cfgObj.cameras[0]
        if ($PSBoundParameters.ContainsKey('Camera')) { $cam0 | Add-Member -NotePropertyName 'id' -NotePropertyValue $Camera -Force }
        if ($PSBoundParameters.ContainsKey('UserDefinedName')) { $cam0 | Add-Member -NotePropertyName 'userDefinedName' -NotePropertyValue $UserDefinedName -Force }
        if ($PSBoundParameters.ContainsKey('SerialNumber')) { $cam0 | Add-Member -NotePropertyName 'serialNumber' -NotePropertyValue $SerialNumber -Force }
        if ($PSBoundParameters.ContainsKey('ModelName')) { $cam0 | Add-Member -NotePropertyName 'modelName' -NotePropertyValue $ModelName -Force }
        if ($PSBoundParameters.ContainsKey('Width')) { $cam0 | Add-Member -NotePropertyName 'width' -NotePropertyValue $Width -Force }
        if ($PSBoundParameters.ContainsKey('Height')) { $cam0 | Add-Member -NotePropertyName 'height' -NotePropertyValue $Height -Force }
        if ($PSBoundParameters.ContainsKey('PixelFormat')) { $cam0 | Add-Member -NotePropertyName 'pixelFormat' -NotePropertyValue $PixelFormat -Force }
        if ($PSBoundParameters.ContainsKey('Fps')) { $cam0 | Add-Member -NotePropertyName 'fps' -NotePropertyValue $Fps -Force }
        if ($PSBoundParameters.ContainsKey('TriggerMode')) { $cam0 | Add-Member -NotePropertyName 'triggerMode' -NotePropertyValue $TriggerMode -Force }
        if ($PSBoundParameters.ContainsKey('TriggerSource')) { $cam0 | Add-Member -NotePropertyName 'triggerSource' -NotePropertyValue $TriggerSource -Force }
        if ($PSBoundParameters.ContainsKey('ExposureUs')) { $cam0 | Add-Member -NotePropertyName 'exposureUs' -NotePropertyValue $ExposureUs -Force }
        if ($PSBoundParameters.ContainsKey('Gain')) { $cam0 | Add-Member -NotePropertyName 'gain' -NotePropertyValue $Gain -Force }
        if ($PSBoundParameters.ContainsKey('ResizeMode') -and $cam0.source) { $cam0.source | Add-Member -NotePropertyName 'resizeMode' -NotePropertyValue $ResizeMode -Force }
        $effectiveCfgWin = Join-Path $runDir 'config.json'
        $cfgObj | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $effectiveCfgWin -Encoding UTF8
    }

    $hostBinWsl = ConvertTo-WslPath -InputPath $HostBinaryWin -Kind 'file'
    $cfgFileWsl = ConvertTo-WslPath -InputPath $effectiveCfgWin -Kind 'file'
    $hostSha = (Get-FileHash -LiteralPath $HostBinaryWin -Algorithm SHA256).Hash.ToLowerInvariant()
    # 直接调用 Linux 命令并校验 SHA-256，避免 sh -c 引号注入及等长重编译漏更新
    & wsl.exe -d $DistroName -u root -- mkdir -p $WslBinDir
    if ($LASTEXITCODE -ne 0) {
        throw "Failed to create $WslBinDir in WSL2 $DistroName."
    }
    $curShaLine = (& wsl.exe -d $DistroName -u root -- sha256sum $WslBinPath 2>$null) -join ''
    $curSha = if ($curShaLine -match '^([0-9a-fA-F]{64})\b') { $Matches[1].ToLowerInvariant() } else { '' }
    if ($curSha -ne $hostSha) {
        & wsl.exe -d $DistroName -u root -- cp $hostBinWsl $WslBinPath
        if ($LASTEXITCODE -ne 0) {
            throw "Failed to copy VirtualCameraHost into WSL2 $DistroName."
        }
        & wsl.exe -d $DistroName -u root -- chmod +x $WslBinPath
        if ($LASTEXITCODE -ne 0) {
            throw "Failed to chmod VirtualCameraHost in WSL2 $DistroName."
        }
    }

    # 用隐藏的 wsl.exe 前台会话承载宿主进程，避免 WSL2 空闲自动关机并保持管理端口常驻
    $stdoutWin = Join-Path $runDir 'stdout.log'
    $stderrWin = Join-Path $runDir 'stderr.log'
    $wslArgs = @('-d', $DistroName, '-u', 'root', '--', $WslBinPath, 'serve', '--config', $cfgFileWsl, '--log', $logFileWsl, '--admin-port', "$AdminPort")
    $proc = Start-Process -FilePath 'wsl.exe' -ArgumentList $wslArgs -WindowStyle Hidden -PassThru -RedirectStandardOutput $stdoutWin -RedirectStandardError $stderrWin

    $deadline = (Get-Date).AddSeconds(12)
    $ready = $false
    while ((Get-Date) -lt $deadline) {
        if (Test-HostAlive) { $ready = $true; break }
        if ($proc.HasExited) { break }
        Start-Sleep -Milliseconds 150
    }
    if (-not $ready) {
        $errDetail = (Get-Content -LiteralPath $stderrWin -Raw -ErrorAction SilentlyContinue) + "`n" + (Get-Content -LiteralPath $stdoutWin -Raw -ErrorAction SilentlyContinue)
        if (-not $proc.HasExited) { Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue }
        throw "VirtualCameraHost failed to start on port $AdminPort. Detail: $($errDetail.Trim())"
    }

    $status = Invoke-AdminApi -Method GET -Route '/status'
    $status | Add-Member -NotePropertyName 'windowsWslPid' -NotePropertyValue $proc.Id -Force
    $status | Add-Member -NotePropertyName 'windowsLogPath' -NotePropertyValue $logPathWin -Force
    $status | Add-Member -NotePropertyName 'windowsConfigPath' -NotePropertyValue $effectiveCfgWin -Force
    Write-JsonOut $status
    exit 0
}

if ($Action -eq 'status') {
    Write-JsonOut (Invoke-AdminApi -Method GET -Route '/status')
    exit 0
}

if ($Action -eq 'load') {
    $body = [ordered]@{ resizeMode = $ResizeMode; loop = (-not $Once) }
    if ($Next) {
        $body.next = ConvertTo-WslPath -InputPath $Next -Kind 'file'
        if (-not ($Path -or $Image -or $Paths -or $Folder -or $Pattern)) {
            $body.type = 'next'
        }
    }
    if ($Pattern) {
        $body.type = 'pattern'
    } elseif ($Path -or $Image) {
        $pick = if ($Path) { $Path } else { $Image }
        $body.type = 'file'
        $body.path = ConvertTo-WslPath -InputPath $pick -Kind 'file'
    } elseif ($Paths) {
        $body.type = 'files'
        $body.paths = @($Paths | ForEach-Object { ConvertTo-WslPath -InputPath $_ -Kind 'file' })
    } elseif ($Folder) {
        $body.type = 'folder'
        $body.folder = ConvertTo-WslPath -InputPath $Folder -Kind 'dir'
        $body.filter = $Filter
        $body.order = $Order
    } elseif (-not $Next) {
        throw 'Provide -Path, -Paths, -Folder, -Next, or -Pattern for load.'
    }

    Write-JsonOut (Invoke-AdminApi -Method POST -Route "/cameras/$Camera/load" -Body $body)
    exit 0
}

if ($Action -eq 'trigger') {
    $trigTimeout = [Math]::Max(15, [int][Math]::Ceiling(($Count * [Math]::Max($IntervalMs, 100)) / 1000.0) + 15)
    Write-JsonOut (Invoke-AdminApi -Method POST -Route "/cameras/$Camera/trigger" -Body ([ordered]@{ count = $Count; intervalMs = $IntervalMs }) -TimeoutSec $trigTimeout)
    exit 0
}

if ($Action -eq 'config') {
    $body = [ordered]@{}
    if ($PSBoundParameters.ContainsKey('Width')) { $body.width = $Width }
    if ($PSBoundParameters.ContainsKey('Height')) { $body.height = $Height }
    if ($PSBoundParameters.ContainsKey('PixelFormat')) { $body.pixelFormat = $PixelFormat }
    if ($PSBoundParameters.ContainsKey('Fps')) { $body.fps = $Fps }
    if ($PSBoundParameters.ContainsKey('TriggerMode')) { $body.triggerMode = $TriggerMode }
    if ($PSBoundParameters.ContainsKey('TriggerSource')) { $body.triggerSource = $TriggerSource }
    if ($PSBoundParameters.ContainsKey('ExposureUs')) { $body.exposureUs = $ExposureUs }
    if ($PSBoundParameters.ContainsKey('Gain')) { $body.gain = $Gain }
    if ($body.Count -eq 0) {
        throw 'Provide at least one parameter to update in config.'
    }
    Write-JsonOut (Invoke-AdminApi -Method POST -Route "/cameras/$Camera/config" -Body $body)
    exit 0
}

if ($Action -eq 'fault') {
    if (-not $Fault) { throw 'Provide -Fault timeout|disconnect|drop-packet|delay|clear.' }
    $body = [ordered]@{ fault = $Fault.ToLowerInvariant(); count = $Count; ms = $Ms }
    Write-JsonOut (Invoke-AdminApi -Method POST -Route "/cameras/$Camera/fault" -Body $body)
    exit 0
}

if ($Action -eq 'camera') {
    switch ($Op) {
        'list' {
            Write-JsonOut (Invoke-AdminApi -Method GET -Route '/cameras')
        }
        'add' {
            if (-not $Id) { throw 'Provide -Id for camera -Op add.' }
            $camCfg = [ordered]@{
                id              = $Id
                userDefinedName = if ($UserDefinedName) { $UserDefinedName } else { $Id }
                vendorName      = 'VirtualCam'
                modelName       = $ModelName
                serialNumber    = if ($SerialNumber) { $SerialNumber } else { "VGC-$Id" }
                ip              = 'auto'
                width           = if ($PSBoundParameters.ContainsKey('Width')) { $Width } else { 640 }
                height          = if ($PSBoundParameters.ContainsKey('Height')) { $Height } else { 480 }
                pixelFormat     = if ($PSBoundParameters.ContainsKey('PixelFormat')) { $PixelFormat } else { 'Mono8' }
                fps             = if ($PSBoundParameters.ContainsKey('Fps')) { $Fps } else { 10 }
                triggerMode     = if ($PSBoundParameters.ContainsKey('TriggerMode')) { $TriggerMode } else { 'Off' }
                triggerSource   = if ($PSBoundParameters.ContainsKey('TriggerSource')) { $TriggerSource } else { 'Software' }
                source          = [ordered]@{ type = 'pattern'; resizeMode = $ResizeMode; loop = $true }
            }
            Write-JsonOut (Invoke-AdminApi -Method POST -Route '/cameras' -Body $camCfg)
        }
        'remove' {
            $targetId = if ($Id) { $Id } else { $Camera }
            Write-JsonOut (Invoke-AdminApi -Method DELETE -Route "/cameras/$targetId")
        }
    }
    exit 0
}

if ($Action -eq 'log') {
    $q = "/log?lines=$Lines"
    if ($PSBoundParameters.ContainsKey('Camera') -and $Camera) {
        $q += "&camera=$([Uri]::EscapeDataString($Camera))"
    }
    Write-JsonOut (Invoke-AdminApi -Method GET -Route $q)
    exit 0
}

if ($Action -eq 'stop') {
    if (-not (Test-HostAlive)) {
        Write-JsonOut ([ordered]@{ ok = $true; alreadyStopped = $true; adminPort = $AdminPort })
        exit 0
    }
    $reply = Invoke-AdminApi -Method POST -Route '/stop'
    $deadline = (Get-Date).AddSeconds(6)
    while ((Get-Date) -lt $deadline) {
        if (-not (Test-HostAlive)) { break }
        Start-Sleep -Milliseconds 150
    }
    if (Test-HostAlive) {
        throw "VirtualCameraHost on admin port $AdminPort did not exit after /stop."
    }
    Write-JsonOut $reply
    exit 0
}
