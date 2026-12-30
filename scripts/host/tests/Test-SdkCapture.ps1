[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateSet('MVS','HALCON','VisionPro')]
    [string]$Sdk,
    [Parameter(Mandatory)]
    [string]$RunId,
    [ValidateRange(1,65535)]
    [int]$AdminPort = 13956
)

$ErrorActionPreference = 'Stop'
$url = "http://127.0.0.1:$AdminPort/status"
$status = Invoke-RestMethod -Uri $url -TimeoutSec 3
$camera = $status.cameras[0]
# 限定为 CLI 启动的单台默认虚拟相机，禁止按枚举索引打开设备。
if ($status.runId -ne $RunId -or $RunId -notmatch "^vcam-$AdminPort-[0-9a-f]{8}$" -or
    $status.cameras.Count -ne 1 -or $camera.ip -ne $status.primaryIp -or
    $camera.modelName -ne 'VGC-AreaScan-Sim' -or $camera.serialNumber -ne 'VGC00000001' -or
    $camera.isAcquiring -or $camera.controllerIp -or $camera.triggerMode -ne 'Off') {
    throw 'Expected an idle, single VirtualCam matching the supplied CLI run ID.'
}
$addresses = & wsl.exe -d vcam-alpine -u root -- ip -o -4 addr show eth0
if ($LASTEXITCODE -ne 0 -or ($addresses -join ' ') -notmatch ("inet " + [regex]::Escape($camera.ip) + "/")) {
    throw 'Virtual camera address does not belong to vcam-alpine eth0.'
}
$rgb = $camera.pixelFormat -eq 'RGB8Packed'
$width = 0
$height = 0

switch ($Sdk) {
    'MVS' {
        $dll = 'C:/Program Files (x86)/MVS/Development/DotNet/win64/net40/MvCameraControl.Net.dll'
        [void][Reflection.Assembly]::LoadFrom($dll)
        $list = New-Object 'MvCamCtrl.NET.MyCamera+MV_CC_DEVICE_INFO_LIST'
        if ([MvCamCtrl.NET.MyCamera]::MV_CC_EnumDevices_NET(1, [ref]$list) -ne 0) { throw 'Enumeration failed.' }
        $expected = [Net.IPAddress]::Parse($camera.ip).GetAddressBytes()
        [Array]::Reverse($expected)
        $ip = [BitConverter]::ToUInt32($expected, 0)
        $device = $null
        for ($i = 0; $i -lt $list.nDeviceNum; $i++) {
            $entry = [Runtime.InteropServices.Marshal]::PtrToStructure(
                $list.pDeviceInfo[$i], [type]'MvCamCtrl.NET.MyCamera+MV_CC_DEVICE_INFO')
            $handle = [Runtime.InteropServices.GCHandle]::Alloc(
                $entry.SpecialInfo.stGigEInfo, [Runtime.InteropServices.GCHandleType]::Pinned)
            try {
                $info = [Runtime.InteropServices.Marshal]::PtrToStructure(
                    $handle.AddrOfPinnedObject(), [type]'MvCamCtrl.NET.MyCamera+MV_GIGE_DEVICE_INFO')
                if ($info.nCurrentIp -eq $ip) { $device = $entry; break }
            } finally { $handle.Free() }
        }
        if (!$device) { throw 'Virtual camera IP missing from MVS discovery.' }
        $client = New-Object MvCamCtrl.NET.MyCamera
        if ($client.MV_CC_CreateDevice_NET([ref]$device) -ne 0) { throw 'CreateDevice failed.' }
        try {
            if ($client.MV_CC_OpenDevice_NET() -ne 0) { throw 'OpenDevice failed.' }
            try {
                $length = $camera.width * $camera.height
                if ($rgb) { $length *= 3 }
                $buffer = [Runtime.InteropServices.Marshal]::AllocHGlobal($length)
                try {
                    if ($client.MV_CC_StartGrabbing_NET() -ne 0) { throw 'StartGrabbing failed.' }
                    $frame = New-Object 'MvCamCtrl.NET.MyCamera+MV_FRAME_OUT_INFO_EX'
                    $code = $client.MV_CC_GetOneFrameTimeout_NET($buffer, $length, [ref]$frame, 5000)
                    if ($code -ne 0 -or $frame.nFrameLen -ne $length) { throw "Invalid MVS frame ($code)." }
                    $width = $frame.nWidth
                    $height = $frame.nHeight
                } finally {
                    [void]$client.MV_CC_StopGrabbing_NET()
                    [Runtime.InteropServices.Marshal]::FreeHGlobal($buffer)
                }
            } finally { [void]$client.MV_CC_CloseDevice_NET() }
        } finally { [void]$client.MV_CC_DestroyDevice_NET() }
    }
    'HALCON' {
        $bin = 'C:/Program Files/MVTec/HALCON-25.11-Progress/bin'
        $env:PATH = "$bin/x64-win64;$env:PATH"
        [void][Reflection.Assembly]::LoadFrom("$bin/dotnet35/halcondotnet.dll")
        $name = 'VirtualCam VGC-AreaScan-Sim (VGC00000001)'
        $grabber = New-Object HalconDotNet.HFramegrabber -ArgumentList @(
            'GenICamTL',0,0,0,0,0,0,'default',-1,'default',-1.0,'false','default',$name,0,-1)
        try {
            $image = $grabber.GrabImage()
            try { $image.GetImageSize([ref]$width, [ref]$height) }
            finally { $image.Dispose() }
        } finally {
            $grabber.CloseFramegrabber()
            $grabber.Dispose()
        }
    }
    'VisionPro' {
        $dir = 'C:/Program Files/Cognex/VisionPro/ReferencedAssemblies'
        [void][Reflection.Assembly]::LoadFrom("$dir/Cognex.VisionPro.Core.dll")
        $devices = New-Object Cognex.VisionPro.CogFrameGrabbers
        $matchesByName = @($devices | Where-Object Name -eq 'GigE Vision: VirtualCam: VGC-AreaScan-Sim')
        if ($matchesByName.Count -ne 1) { throw 'Expected exactly one VirtualCam in VisionPro.' }
        $grabber = $matchesByName[0]
        try {
            $format = if ($rgb) { 'RGB8' } else { 'Mono' }
            $pixels = if ($rgb) { 'Format3Plane' } else { 'Format8Grey' }
            $fifo = $grabber.CreateAcqFifo("Generic GigEVision ($format)",
                [Cognex.VisionPro.CogAcqFifoPixelFormatConstants]$pixels, 0, $true)
            $ticket = 0
            $image = $fifo.Acquire([ref]$ticket)
            $width = $image.Width
            $height = $image.Height
        } finally { $grabber.Disconnect($true) }
    }
}
$after = Invoke-RestMethod -Uri $url -TimeoutSec 3
if ($width -ne $camera.width -or $height -ne $camera.height -or $after.runId -ne $RunId -or
    $after.cameras[0].framesSent -le $camera.framesSent) { throw 'Frame geometry or virtual host counters mismatch.' }
"$Sdk $($camera.pixelFormat) ${width}x${height} OK"
