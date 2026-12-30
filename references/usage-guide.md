# `local-camera-testbench` 使用文档

本机 GigE Vision 虚拟相机测试台运行在极简 WSL2 Alpine 发行版（`vcam-alpine`）内，通过 Hyper-V `vEthernet (WSL*)` 二层虚拟交换机发送标准 GVCP / GVSP / GenICam XML 1.1 报文，使 **Cognex VisionPro 9.0 CR2**、**海康 MVS SDK**、**MVTec HALCON 25.11** 及任意 C# / OpenCV 上位机**零改代码**原生发现并取图。

---

## 1. 环境要求与安装路径

### 前置条件
- Windows 10/11，已启用 WSL2 且存在 `vcam-alpine` 发行版（`%LOCALAPPDATA%\LocalCameraTestbench\wsl\vcam-alpine`）。
- Hyper-V 虚拟网卡 `vEthernet (WSL*)` 上需启用对应 SDK 的 NDIS6 取流过滤驱动：
  - Cognex VisionPro：`PT_ebUniversalPro`
  - 海康 MVS：`HKR_neuGEVFilter`
  - MVTec HALCON：`MVTec_Hgevstrm`
- 管理接口默认监听本机 `http://127.0.0.1:13956`（仅回环访问）。

### 双宿主全局安装路径（完全一致）

| 宿主 | 技能目录 | 控制脚本 |
| :--- | :--- | :--- |
| **Antigravity** | `%USERPROFILE%\.gemini\config\skills\local-camera-testbench\` | `scripts\camera-testbench.ps1` |
| **Codex** | `F:\Codex\.codex\skills\local-camera-testbench\` | `scripts\camera-testbench.ps1` |

---

## 2. 三步快速上手

```powershell
# 指向控制脚本（Antigravity 或 Codex 全局路径任选其一）
$cam = Join-Path $env:USERPROFILE '.gemini\config\skills\local-camera-testbench\scripts\camera-testbench.ps1'

# 第 1 步：环境自检（核对 WSL2 vcam-alpine 与三家 NDIS6 驱动绑定）
& $cam setup

# 第 2 步：启动默认单相机（cam1，Mono8，640×480，10 fps，动态测试图）
& $cam start

# 第 3 步：上位机搜索 GigE 相机取图，测试完成后干净停机
& $cam stop
```

> 首次在某个会话中启动后，实例会保持运行（由隐藏 `wsl.exe` 会话保活，防止 WSL2 空闲回收）。联调完毕务必执行 `& $cam stop`，以释放进程并清理临时 IP 别名。

---

## 3. 全量 CLI 命令参考

所有子命令均输出 JSON，便于脚本或 Agent 直接解析。

| 命令 | 作用 | 常用参数示例 |
| :--- | :--- | :--- |
| `setup` | 检查 WSL2 `vcam-alpine`、`eth0` 与 NDIS6 驱动状态 | `& $cam setup` |
| `start` | 启动虚拟相机宿主 | `-Config <json>` / `-Image <file>` / `-Folder <dir>` / `-PixelFormat Mono8\|RGB8Packed` / `-ResizeMode auto\|fit\|stretch\|crop` / `-AdminPort 13956` |
| `status` | 查看宿主、所有相机状态、帧计数、故障计数器 | `& $cam status` |
| `load` | 运行时热切图像源（无需重启相机） | `-Camera cam1` 搭配 `-Path` / `-Paths` / `-Folder` / `-Next` / `-Pattern`、`-Order natural\|name`、`-Filter`、`-Loop` / `-Once`、`-ResizeMode` |
| `config` | 运行时更新相机参数 | `-Camera cam1 -Width 640 -Height 480 -PixelFormat Mono8\|RGB8Packed -Fps 15 -TriggerMode Off\|On -TriggerSource Software\|Line0 -ExposureUs 15000 -Gain 6` |
| `trigger` | 向处于 `TriggerMode=On` + `Line0` 的相机发送硬触发脉冲 | `-Camera cam1 -Count 1 -IntervalMs 200` |
| `fault` | 注入或清除故障 | `-Camera cam1 -Fault timeout\|disconnect\|drop-packet\|delay\|clear -Count 1 -Ms 800` |
| `camera` | 多相机动态列表 / 增加 / 移除 | `-Op list` / `-Op add -Id cam2 -UserDefinedName CAM_SIDE -SerialNumber VGC00000002 -PixelFormat RGB8Packed -Width 640 -Height 480` / `-Op remove -Id cam2` |
| `log` | 查看指定相机或全局最近 JSONL 事件日志 | `-Camera cam1 -Lines 30` |
| `stop` | 优雅退出宿主并自动回收全部临时 IP 别名 | `& $cam stop` |

---

## 4. 图像源管理与尺寸适配

支持格式：**BMP、PNG、JPG/JPEG、TIFF**（纯托管解码并缓存）。Windows 绝对路径（如 `F:\Samples\ok.png`）会被脚本自动校验存在性并映射为 WSL 路径 `/mnt/f/Samples/ok.png`。

### 常用加载方式

```powershell
# 1. 指定单张图片（循环输出同一张图）
& $cam load -Camera cam1 -Path 'F:\Samples\ok_01.png'

# 2. 指定多张图片列表（按顺序轮播）
& $cam load -Camera cam1 -Paths @('F:\Samples\ok_01.png', 'F:\Samples\ng_01.bmp') -Loop

# 3. 样图目录轮播（自然排序，支持通配符过滤）
& $cam load -Camera cam1 -Folder 'F:\Samples' -Filter '*.bmp;*.png;*.jpg;*.tif' -Order natural -Loop

# 4. 单帧精准插队（仅下一帧返回该图，随后自动恢复原队列）
& $cam load -Camera cam1 -Next 'F:\Samples\defect_03.png'

# 5. 切回动态测试图
& $cam load -Camera cam1 -Pattern
```

### `-ResizeMode` 尺寸适配行为对照

| 模式 | 行为说明 | 适用场景 |
| :--- | :--- | :--- |
| `auto`（默认） | 未锁定时（`TLParamsLocked == 0` 且未在取流）自动将相机 `Width × Height` 对齐为图片尺寸（Width 按 4 对齐、Height 按 2 对齐）；采集锁定期间尺寸不一致则自动回退 `fit` 并记录 `WARN` 日志 | 日常热切不同尺寸样图 |
| `fit` | 等比缩放并居中黑边填充至当前相机 `Width × Height` | 保留原图长宽比、避免变形 |
| `stretch` | 直接拉伸填满当前相机 `Width × Height` | 快速全图铺满 |
| `crop` | 按中心区域裁剪至当前相机 `Width × Height` | 仅取中心视野 |

### 动态测试图角标规则（方便自动化校验帧递增）
- `Mono8`：`p(0,0) = blockId & 0xFF`，`p(1,0) = (blockId >> 8) & 0xFF`，带水平渐变、移动亮带和十字准星。
- `RGB8Packed`：`p(0,0) = (blockId & 0xFF, (frameNo * 17) & 0xFF, 200)`。

---

## 5. 三大上位机 / SDK 接入示例

### 5.1 Cognex VisionPro 9.0 CR2

**QuickBuild 图形化步骤**：
1. 启动虚拟相机：`& $cam start`（或指定 `-Image` / `-Config`）。
2. 打开 QuickBuild → 添加 `CogAcqFifoTool` → 在相机列表中选择 `GigE Vision: VirtualCam: <ModelName>`。
3. 视频格式选择：
   - 黑白 `Mono8`：`Generic GigEVision (Mono)`（`Format8Grey`）
   - 彩色 `RGB8Packed`：`Generic GigEVision (RGB8)`（`Format3Plane`，输出 `CogImage24PlanarColor`）
4. 点击运行取图。

**C# 代码片段（Mono8 / RGB8 / 外部硬触发 `Auto` 模式）**：

```csharp
// 1. 发现相机（按序列号查找）
var grabbers = new CogFrameGrabbers();
ICogFrameGrabber fg = grabbers.Cast<ICogFrameGrabber>()
    .First(g => string.Equals(g.SerialNumber, "VGC00000001", StringComparison.OrdinalIgnoreCase));

// 2. 创建 Mono8 FIFO 并同步取图
var fifo = fg.CreateAcqFifo("Generic GigEVision (Mono)", CogAcqFifoPixelFormatConstants.Format8Grey, 0, true);
fifo.Timeout = 5000;
fifo.TimeoutEnabled = true;
int trigNum;
var monoImg = (CogImage8Grey)fifo.Acquire(out trigNum);

// 如需 RGB8Packed：
// var rgbFifo = fg.CreateAcqFifo("Generic GigEVision (RGB8)", CogAcqFifoPixelFormatConstants.Format3Plane, 0, true);
// var colorImg = (CogImage24PlanarColor)rgbFifo.Acquire(out trigNum);

// 3. 外部硬触发（先通过 CLI 设 TriggerMode=On + TriggerSource=Line0）
//    注意：VisionPro 的 Acquire() 仅适用于 Manual 模式；Auto 模式请监听 Complete 事件。
fifo.Complete += (s, e) =>
{
    fifo.GetFifoState(out int numPending, out int numReady, out bool busy);
    if (numReady > 0)
    {
        var info = new CogAcqInfo();
        var frame = fifo.CompleteAcquireEx(info) as CogImage8Grey;
        // 处理 frame ...
    }
};
fifo.OwnedTriggerParams.TriggerModel = CogAcqTriggerModelConstants.Auto;
fifo.OwnedTriggerParams.TriggerEnabled = true;
// 此时执行：& $cam trigger -Camera cam1
```

> **超时恢复提示**：捕获 `CogAcqTimeoutException` 后，先调用 `fifo.Flush()` 再进行下一次 `Acquire()`。

### 5.2 海康 MVS SDK

- 打开 MVS 客户端或调用 `MyCamera.MV_CC_EnumDevices_NET(MyCamera.MV_GIGE_DEVICE, ref stDeviceList)`，即可直接看到 `VirtualCam` 设备。
- 支持标准 `AcquisitionMode`（`SingleFrame=0 / MultiFrame=1 / Continuous=2`）、`ExposureTime`、`Gain`、`TriggerMode`、`TriggerSource`、`TriggerSoftware` 与主动取流。
- 注意确认 `vEthernet (WSL*)` 网卡未被防火墙拦截或过滤。

### 5.3 MVTec HALCON 25.11

通过系统已配置的 `GENICAM_GENTL64_PATH`（`MvProducerGEV.cti`）走 `GenICamTL` 接口原生发现：

```hdevelop
* 枚举可用 GigE 设备
info_framegrabber ('GenICamTL', 'device', Information, ValueList)

* 打开虚拟相机并抓取一帧
open_framegrabber ('GenICamTL', 0, 0, 0, 0, 0, 0, 'progressive', -1, 'default', -1, 'false', 'default', '<设备名>', 0, -1, AcqHandle)
grab_image (Image, AcqHandle)
close_framegrabber (AcqHandle)
```

C# 调用 `HOperatorSet.InfoFramegrabber("GenICamTL", "device", ...)` 与 `HOperatorSet.OpenFramegrabber(...)` 方式一致（项目需引用 `halcondotnet.dll` 并确保运行目录可加载）。

---

## 6. 与 `local-plc-testbench` 端到端联调

推荐闭环调试步骤：
1. 同时启动虚拟 PLC（如 `127.0.0.1:1502`）和虚拟相机（设硬触发模式）：
   ```powershell
   & $cam start -Folder 'F:\Samples\ok_set' -Loop
   & $cam config -Camera cam1 -TriggerMode On -TriggerSource Line0
   ```
2. 启动上位机，连接虚拟 PLC 并打开虚拟相机进入等待触发状态。
3. 在模拟 PLC 置位拍照触发信号后，由测试脚本按需插队 NG 图并发脉冲：
   ```powershell
   & $cam load -Camera cam1 -Next 'F:\Samples\ng_case.bmp'
   & $cam trigger -Camera cam1 -Count 1
   ```
4. 验证上位机完整闭环：**收到触发 → 采集到指定帧 → 算法判定 OK/NG → 回写 PLC 结果**。

---

## 7. 多相机并发与配置模板

技能 `assets/` 目录内置两份模板：
- `cam-mono-default.json`：单相机 `cam1`（`Mono8`、`640×480`、`10 fps`）。
- `cam-dual-station.json`：双工位（`cam1 Mono8` + `cam2 RGB8Packed`）。

启动双工位模板：

```powershell
$dual = Join-Path (Split-Path -Parent (Split-Path -Parent $cam)) 'assets\cam-dual-station.json'
& $cam start -Config $dual
```

当配置中 `"ip": "auto"` 时：
- 第 1 台相机绑定 `vcam-alpine` 的 `eth0` 主 IP（如 `172.20.68.60`）。
- 后续相机（以及 `camera -Op add` 新增相机）自动在同一子网挂载空闲 IP 别名（如 `172.20.64.201`）并分配唯一本地管理 MAC。
- 执行 `stop` 或 `camera -Op remove` 时自动清理对应的临时 IP 别名。

---

## 8. 故障注入测试矩阵

| 场景 | 命令 | 预期上位机表现 |
| :--- | :--- | :--- |
| 单帧取图超时 | `& $cam fault -Camera cam1 -Fault timeout -Count 1` | 触发超时异常（如 `CogAcqTimeoutException`）；执行 `Flush()`/重试后自动恢复出帧 |
| 模拟网络抖动延迟 | `& $cam fault -Camera cam1 -Fault delay -Ms 800 -Count 1` | 取帧耗时明显增加，用于验证超时阈值余量 |
| 模拟丢包 | `& $cam fault -Camera cam1 -Fault drop-packet -Count 2` | `status` 中 `dropPacketCount` 置位，用于残帧/重传逻辑测试 |
| 模拟相机掉线 | `& $cam fault -Camera cam1 -Fault disconnect` | 停止应答发现/控制请求，`CogFrameGrabbers` 枚举数量减少 |
| 清除故障恢复 | `& $cam fault -Camera cam1 -Fault clear` | 计数器归零，相机重新可被发现并正常取图 |

---

## 9. 常见问题排查

1. **VisionPro 报 `Performance driver not installed` 或枚举不到相机**：
   运行 `& $cam setup`，检查 `vEthernet (WSL*)` 上 `PT_ebUniversalPro`、`HKR_neuGEVFilter`、`MVTec_Hgevstrm` 是否均为 `enabled: true`。
2. **`load` 报错找不到路径**：
   确认文件位于 Windows 本地盘符且路径正确；若为目录请用 `-Folder`，单图用 `-Path`，多图用 `-Paths @(...)`。
3. **查看详细通信与取帧日志**：
   使用 `& $cam log -Camera cam1 -Lines 50`，或直接打开持久化日志目录：`%LOCALAPPDATA%\LocalCameraTestbench\runs\<runId>\events.jsonl`。
4. **重新发布 WSL2 宿主（仅修改源码后需要）**：
   ```powershell
   dotnet publish scripts\host\src\VirtualCameraHost.csproj -c Release -r linux-musl-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:InvariantGlobalization=true -p:DebugType=None -o scripts\host
   ```
   发布后需同步更新 Antigravity 与 Codex 两个全局技能目录并核对 SHA-256。

> **离线验证边界**：本测试台仅用于离线协议、逻辑、触发与异常恢复验证，**不能替代现场真机验收**（仍需在现场核对物理千兆/万兆网卡巨帧、带宽、真实硬触发电平和曝光时序）。

## V1.1 实例管理

start 存储实例身份和哈希，status 区分无响应和已停止。正常 stop 优先；仅在可核实实例身份时使用 stop -Force。强制终止可能需要核对该测试实例的别名。

## V1.2 运行限制与诊断

- vcam-alpine 内的宿主独占运行。多相机使用双工位模板或 camera add。普通退出后检查 events.jsonl 的 ALIAS 事件，adding、created、released 分别对应准备创建、创建成功和释放成功。pending、超时或记录不全时，结合 state.json、boot ID、进程代次和 eth0 实际地址核对归属。强杀后还需核对 MTU。
- 批量 trigger 的 fired 是成功发送次数。completed 表示全部请求均已成功发帧。reason 可为 completed、inactive、wrong_source、queue_full、exhausted、stopping、host_stopping、acquisition_stopped 或 frame_failed。停止后需重新启动采集。
- JSON 请求体最大 1 MiB，过大返回 413，处理名额已满返回 503。单张图片最多 67,108,864 像素，每台相机的转换结果缓存最多 128 MiB。

## V1.3 可选设置

自定义 JSON 的每个 cameras 元素可设置 `"resendFrameCount": 2` 和 `"frameLogInterval": 10`，分别保留最近两个完整帧及每 10 个成功帧记录一次。默认均为 1。两帧模式额外保留最多一张图，4K RGB8 时约 48 MiB。单文件最大 512 MiB。

状态字段 repeatedSoftwareRequests 和 rejectedSoftwareRequests 分别统计短时间编号重复及准入失败。收到重复请求仍按当前采集规则判断。stop 返回 forced 表示是否发送 KILL。aliasCleanupPending 为 true 时，按 resourceLog 查阅 MTU、ALIAS 和 CLEANUP 事件，核对原接口及运行标识。旧版日志缺少 CLEANUP 时同样保留提示。
