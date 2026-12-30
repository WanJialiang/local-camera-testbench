# GigE Vision 虚拟相机操作手册

在 PowerShell 中将 `$cam` 指向已安装技能的 `scripts/camera-testbench.ps1`（Antigravity 或 Codex 全局路径）。所有子命令均返回 JSON。

## 常用命令

```powershell
$cam = Join-Path $env:USERPROFILE '.gemini/config/skills/local-camera-testbench/scripts/camera-testbench.ps1'

# 1. 环境检查（WSL2 vcam-alpine + NDIS6 绑定）
& $cam setup

# 2. 启动（默认单相机 Mono8 640x480 动态测试图）
& $cam start

# 快速指定单图或目录启动
& $cam start -Image 'F:\Samples\ok_01.png' -PixelFormat Mono8
& $cam start -Folder 'F:\Samples' -PixelFormat RGB8Packed -ResizeMode fit

# 使用多相机模板启动（双工位：cam1 Mono8 + cam2 RGB8Packed）
$dual = Join-Path (Split-Path -Parent (Split-Path -Parent $cam)) 'assets/cam-dual-station.json'
& $cam start -Config $dual

# 3. 运行时热切换图像源（无需重启相机）
& $cam load -Camera cam1 -Path 'F:\Samples\ng_01.bmp'
& $cam load -Camera cam1 -Paths @('F:\Samples\a.bmp','F:\Samples\b.png') -Loop
& $cam load -Camera cam1 -Folder 'F:\Samples' -Filter '*.bmp;*.png;*.jpg;*.tif' -Order natural -Loop
& $cam load -Camera cam1 -Next 'F:\Samples\defect_03.png'   # 仅下一帧插队
& $cam load -Camera cam1 -Pattern                           # 切回动态测试图

# 4. 改参数与触发模拟
& $cam config -Camera cam1 -PixelFormat RGB8Packed -Width 640 -Height 480 -Fps 10
& $cam config -Camera cam1 -TriggerMode On -TriggerSource Line0
& $cam trigger -Camera cam1 -Count 1 -IntervalMs 200

# 5. 故障注入与恢复
& $cam fault -Camera cam1 -Fault timeout -Count 1
& $cam fault -Camera cam1 -Fault delay -Ms 800 -Count 1
& $cam fault -Camera cam1 -Fault drop-packet -Count 2
& $cam fault -Camera cam1 -Fault disconnect
& $cam fault -Camera cam1 -Fault clear

# 6. 多相机动态增删、状态、日志与停止
& $cam camera -Op list
& $cam camera -Op add -Id cam3 -UserDefinedName CAM_BTM -SerialNumber VGC00000003 -PixelFormat Mono8
& $cam camera -Op remove -Id cam3
& $cam status
& $cam log -Camera cam1 -Lines 30
& $cam stop
```

## 图像源与尺寸适配说明

- 支持格式：BMP、PNG、JPG/JPEG、TIFF（由 `SixLabors.ImageSharp 2.1.8` 纯托管解码并缓存）。
- `-ResizeMode`：
  - `auto`（默认）：未锁定时（`TLParamsLocked == 0` 且未在取流）自动调整相机宽高以匹配图片（Width 按 4 对齐、Height 按 2 对齐）；采集锁定中若尺寸不一致则自动回退 `fit` 并记录 `WARN` 日志。
  - `fit`：等比居中黑边填充到相机当前 `Width × Height`。
  - `stretch`：拉伸到相机当前 `Width × Height`。
  - `crop`：居中裁剪到相机当前 `Width × Height`。
- 动态测试图角标：
  - `Mono8`：`p(0,0) = blockId & 0xFF`，`p(1,0) = (blockId >> 8) & 0xFF`，带水平渐变、移动亮带和十字准星。
  - `RGB8Packed`：`p(0,0) = (blockId & 0xFF, (frameNo * 17) & 0xFF, 200)`。

## 上位机接入说明

- **Cognex VisionPro 9.0 CR2**：
  - `CogFrameGrabbers` 直接识别为 `GigE Vision: VirtualCam: <ModelName>`。
  - `Mono8` 使用视频格式 `Generic GigEVision (Mono)`（`Format8Grey`）。
  - `RGB8Packed` 使用视频格式 `Generic GigEVision (RGB8)`（`Format3Plane`，输出 `CogImage24PlanarColor`）。
- **海康 MVS SDK**：
  - 枚举 `MV_GIGE_DEVICE`，直接可见所有虚拟相机，支持标准 GenICam 参数与取流。
- **MVTec HALCON 25.11**：
  - `InfoFramegrabber("GenICamTL", "device", ...)` 通过系统 `MvProducerGEV.cti` 自动发现并 `OpenFramegrabber` 取图。

## 与虚拟 PLC 联调

1. 启动 `local-plc-testbench`（如 `127.0.0.1:1502`）和 `local-camera-testbench`（设 `TriggerMode=On`、`TriggerSource=Line0`）。
2. PLC 置位触发线圈后，由测试脚本调用 `camera-testbench.ps1 trigger -Camera cam1`（配合 `load -Next` 精准注入 OK/NG 样图），验证上位机取图判定及回写 PLC 结果全链路。

## 配置文件结构（JSON）

见 `assets/cam-mono-default.json` 与 `assets/cam-dual-station.json`。多相机时 `ip: "auto"` 会让第 1 台相机使用 `vcam-alpine` `eth0` 主 IP，后续相机自动挂载同网段空闲别名 IP 并分配唯一本地管理 MAC；`stop` 时自动移除全部临时别名。

## 常见问题排查

- **Cognex 报 `Performance driver not installed`**：运行 `setup`，确认 `vEthernet (WSL*)` 上 `PT_ebUniversalPro`、`HKR_neuGEVFilter`、`MVTec_Hgevstrm` 均为 `enabled: true`。
- **路径报错**：确认图片位于 Windows 本地盘符（如 `C:\`、`F:\`）且文件存在；WSL 自动挂载路径为 `/mnt/<小写盘符>/...`。
- **日志位置**：每次 `start` 在 `%LOCALAPPDATA%\LocalCameraTestbench\runs\<runId>\events.jsonl` 持久化完整 JSONL 日志。

## 重新发布宿主

源码位于 `scripts/host/src/`，使用 .NET 10 SDK 执行：

```powershell
dotnet publish scripts/host/src/VirtualCameraHost.csproj -c Release -r linux-musl-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:InvariantGlobalization=true -p:DebugType=None -o scripts/host
```

## V1.1 协议行为

采集支持 SingleFrame、MultiFrame（AcquisitionFrameCount）与 Continuous。控制权支持独占与普通控制，心跳超时释放采集及流目标。GevSCPD 连续采集默认 15000 ticks（1 GHz 时间戳频率），RGB8 单帧默认 100000 ticks（本机 VisionPro 兼容测试结果），SDK 显式写入优先，实际 SDK XML 读取需要支持最多 536 字节数据。

## V1.2 批量写入与软触发

批量 WRITEREG 按顺序校验。先配置 Width、Height、PixelFormat 和模式，再锁定负载并启动采集。停止后等待 Idle 再启动。Width 按 4 对齐，Height 按 2 对齐，范围均为 64 至 4096。帧率范围为 0.2 至 120 Hz。

软件触发寄存器 ACK 表示命令写入响应。触发准入失败会记录原因。客户端可能复用 RequestID，短时间内重复的单条软件触发会记录诊断信息并继续按当前会话规则处理。确认实际采集结果应核对接收帧和计数器。

## V1.3 重传与诊断

每台相机可设置 resendFrameCount 为 1 或 2。重传按传输代次和 BlockID 查找完整帧，复用原时间戳、像素格式和分包大小。每帧独立保留模拟丢包范围。软件触发编号诊断采用同一采集会话内 500 ms 的观察窗口，重复计数不代表丢帧。
