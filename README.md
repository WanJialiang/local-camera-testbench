# local-camera-testbench

本机 GigE Vision（GVCP / GVSP / GenICam XML 1.1）虚拟面阵相机测试台技能。宿主运行在极简 WSL2 Alpine Linux（`vcam-alpine`）中，通过 Hyper-V `vEthernet (WSL*)` 二层虚拟交换机发送真实 GVSP 数据帧，使工业视觉上位机**零改代码**原生发现并取图。

## 支持的上位机 / SDK

- **Cognex VisionPro 9.0 CR2**：原生 `CogFrameGrabbers` / `CogAcqFifoTool`（`Generic GigEVision (Mono)`、`Generic GigEVision (RGB8)`）
- **海康 MVS SDK**：`MV_GIGE_DEVICE` 发现与取流
- **MVTec HALCON 25.11**：`GenICamTL`（经 `MvProducerGEV.cti`）
- 任意遵循标准 GigE Vision / GenICam 的 C# / OpenCV 上位机

## 核心能力

- 面阵相机模拟：`Mono8` 与 `RGB8Packed`
- 运行时热切图像源（支持 BMP/PNG/JPG/TIFF，无需重启相机）：
  - 指定单图 `-Path`、多图列表 `-Paths`、目录轮播 `-Folder`、单帧精准插队 `-Next`、动态测试图 `-Pattern`
- 尺寸适配模式：`-ResizeMode auto | fit | stretch | crop`
- 触发模式：连续采集、软触发、CLI 外部硬触发模拟（`Line0`）
- 故障注入：`timeout` / `disconnect` / `drop-packet` / `delay` / `clear`
- 多相机并发与动态 `camera add / remove`（自动分配子网别名 IP 与唯一 MAC，停机自动回收）
- 持久化 JSONL 事件日志（`%LOCALAPPDATA%\LocalCameraTestbench\runs\<runId>\events.jsonl`）

## 架构概览

Windows 同机 UDP 环回会被协议栈短路而不生成二层 RX 帧，导致 `PT_ebUniversalPro`、`HKR_neuGEVFilter`、`MVTec_Hgevstrm` 等 NDIS6 核态取流驱动收不到 GVSP 包。本项目将 GigE 服务端运行于极简 WSL2 Alpine 端点，跨 Hyper-V 二层虚拟交换机送帧，完整打通三家原生取流链路。

## 安装与部署

1. 将本仓库复制或克隆到技能目录：
   - Antigravity：`%USERPROFILE%\.gemini\config\skills\local-camera-testbench\`
   - Codex：`F:\Codex\.codex\skills\local-camera-testbench\`（或你的 Codex 全局 `skills` 目录）
2. 获取 WSL2 单文件宿主 `scripts/host/VirtualCameraHost`（二选一）：
   - **方式 A（推荐）**：从 GitHub Releases（`v1.0.0`）下载 `VirtualCameraHost` 与 `VirtualCameraHost.sha256`，校验 SHA-256 后放入 `scripts/host/VirtualCameraHost`。
   - **方式 B（源码构建）**：安装 .NET 10 SDK 后执行：
     ```powershell
     dotnet publish scripts/host/src/VirtualCameraHost.csproj -c Release -r linux-musl-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:InvariantGlobalization=true -p:DebugType=None -o scripts/host
     ```
3. 确保本机已安装 WSL2 并导入极简 Alpine 发行版 `vcam-alpine`（含 `libstdc++`、`libgcc`、`iproute2`）。

## 快速开始

```powershell
$cam = Join-Path $env:USERPROFILE '.gemini\config\skills\local-camera-testbench\scripts\camera-testbench.ps1'

# 环境自检与默认启动（单相机 Mono8 640x480 10fps）
& $cam setup
& $cam start

# 运行时热切图像源与触发模拟
& $cam load -Camera cam1 -Path 'F:\Samples\ok.png'
& $cam load -Camera cam1 -Next 'F:\Samples\ng.bmp'
& $cam config -Camera cam1 -TriggerMode On -TriggerSource Line0
& $cam trigger -Camera cam1 -Count 1

# 故障注入与停止
& $cam fault -Camera cam1 -Fault timeout -Count 1
& $cam fault -Camera cam1 -Fault clear
& $cam stop
```

## 文档导航

- 技能入口与触发说明：[SKILL.md](SKILL.md)
- 完整使用文档（命令参考、三端接入代码、PLC 联调与排错）：[references/usage-guide.md](references/usage-guide.md)
- GigE Vision 操作手册与协议要点：[references/gige-vision.md](references/gige-vision.md)
- 变更日志：[CHANGELOG.md](CHANGELOG.md)

## 注意事项

本测试台仅用于离线协议、逻辑、触发与异常恢复测试，**不能替代现场真机验收**（仍需在现场核对物理网卡巨帧、带宽、硬触发电平与曝光时序）。

V1.1 supports explicit XSD validation, per-run identity, state tracking and verified stop -Force. A forced termination reports possible remaining owned aliases for manual verification.

V1.1 本地交付的构建版本、SHA-256、SDK 实测及验收缺口见 [docs/PROGRESS.md](docs/PROGRESS.md)，未发布到远程 Release。
