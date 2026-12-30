---
name: local-camera-testbench
description: 用本机 WSL2 Alpine 端点运行标准 GigE Vision (GVCP + GVSP + GenICam XML 1.1) 虚拟面阵相机测试台，供 Cognex VisionPro、海康 MVS、HALCON 及任意 C#/OpenCV 上位机原生发现与取图；支持 Mono8/RGB8Packed、指定单图/多图/目录/单帧插队加载、连续/软触发/CLI 硬触发模拟、超时/掉线/丢包/延迟故障注入及多相机并发。
---

# 本机虚拟相机测试台

使用随包提供的 [控制脚本](scripts/camera-testbench.ps1) 在极简 WSL2 Alpine 发行版（`vcam-alpine`）内运行标准 GigE Vision 虚拟相机，通过 Hyper-V `vEthernet (WSL)` 二层虚拟交换机真实送帧，确保 **Cognex VisionPro（原生 `CogAcqFifoTool`）**、**海康 MVS（`MV_GIGE_DEVICE`）**、**HALCON（`GenICamTL` / `MvProducerGEV.cti`）** 零改代码直接发现并取图。完整命令与配置说明见 [GigE Vision 操作手册](references/gige-vision.md)。

- 从技能的实际安装路径调用 `scripts/camera-testbench.ps1`。首次使用或不确定环境是否就绪时先运行 `setup`，核对 `vcam-alpine`、`eth0` 与 `vEthernet (WSL*)` 的三家 NDIS6 驱动绑定（`PT_ebUniversalPro`、`HKR_neuGEVFilter`、`MVTec_Hgevstrm`）。
- 默认启动使用 `assets/cam-mono-default.json`（单相机 `cam1`、`Mono8`、`640×480`、`10 fps`）；双工位测试可使用 `assets/cam-dual-station.json`（`Mono8` + `RGB8Packed`）。管理接口默认监听 `127.0.0.1:13956`。
- 通过 `load` 支持运行时热切换图像源，Windows 绝对路径会自动映射为 WSL `/mnt/<盘符>/...` 并校验存在性：
  - 单张指定图片：`-Path "F:\...\sample.png"`
  - 指定图片列表：`-Paths @("F:\...\1.bmp","F:\...\2.png")`
  - 样图目录轮播：`-Folder "F:\...\samples" -Order natural -Loop`
  - 单帧精准插队：`-Next "F:\...\defect.png"`（仅下一帧生效，随后自动恢复原队列）
  - 动态测试图：`-Pattern`
- 切图时默认 `-ResizeMode auto`：未锁定时自动对齐图片尺寸（Width 4 对齐、Height 2 对齐）；采集锁定期间尺寸不一致则自动 `fit` 填充并在日志中记录 `WARN`。
- 触发模式：上位机连续采集（`TriggerMode=Off`）、软触发（`TriggerMode=On` + `Software`），或通过 `trigger -Camera cam1` 模拟外部硬触发脉冲（`Line0`），可直接配合 `local-plc-testbench` 联调“PLC 触发 → 相机出图 → 算法判定 → 回写结果”。
- 故障注入：`fault -Fault timeout|disconnect|drop-packet|delay|clear`，用于测试上位机超时恢复、掉线重连与残帧兜底。
- 联调期间保持实例运行，收尾或临时自测结束后执行 `stop`（会自动清理 WSL2 内新增的临时 IP 别名）。汇报时明确列出实际验证通过的 SDK/上位机端、图像源、帧尺寸与仍待现场确认的项目。

- V1.1 采集会话严格区分自由运行、Software 与 Line0；停止后必须重新启动采集。虚拟相机管理接口提供实例标识和状态。仅在已核实实例身份且正常停止失败时使用 stop -Force。

- WSL2 兼容性：RGB8Packed SingleFrame 在未显式设置 GevSCPD 时默认使用 100000 ticks（100 μs），连续采集保持 15000 ticks。上位机可以通过标准节点覆盖该值。

- V1.2 同一 vcam-alpine 使用一个宿主，多台相机通过配置或 camera add 管理。检查批量触发的 fired、requested、completed、reason。强停后用 state.json 和 events.jsonl 的 ALIAS 事件核验所属地址及接口状态。

- V1.3 配置可选 resendFrameCount（1 或 2）和 frameLogInterval（正整数），默认均为 1。stop -Force 会尝试让已核实的暂停宿主自行退出。检查 aliasCleanupPending 与 resourceLog，未确认归属的资源仅核验。
