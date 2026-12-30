# V1.1 业务与验收规格

## 目标

本机虚拟 GigE Vision 相机供 VisionPro、MVS、HALCON 与自研上位机进行原生发现、采集、触发、故障恢复及多工位联调。保留 Mono8、RGB8Packed、图片源及默认 CLI/HTTP 接口。

## 功能和行为

- 相机增删具有 ID、序列号、IP、MAC 唯一性，失败回滚仅处理由当前宿主实际创建的网络别名。
- 未采集且未锁定可调整 Width、Height、PixelFormat；采集期间仅允许不改变负载的切图，Next 对下一次实际取图有效。
- Off 模式自由运行；On + Software 仅允许软件触发；On + Line0 仅允许 CLI 模拟外部触发。每次采集会话唯一，旧请求不能进入新会话。
- SingleFrame 完成一帧，MultiFrame 受 AcquisitionFrameCount 限制，Continuous 持续运行。整帧 timeout 故障消耗采集额度而不增加成功发送次数。
- CCP 独占和普通控制按实际端点区分，Monitor 读权限符合控制模式，心跳超时释放控制与流目标。不扩展复杂抢占。
- GevSCPD 可读写；连续模式默认 15000 ticks，RGB8 SingleFrame 未显式配置时默认 100000 ticks，显式 SDK 设置优先。
- 正常 stop 优先有界完成正在发送的帧。disconnect 使旧采集失效，clear 不自动重启。
- CLI 启停记录实例身份与二进制摘要。force 仅信号到身份核实的宿主，若硬杀无法确认网络资源归属则报告待核对，不自动删除。

## 验收

- .NET 10 Release 构建、自动化单元/UDP 集成测试和 GenApi 1.1 XSD 验证。
- 本地 WSL 相机增删、IP 别名回滚，100 次并发调度增删和 100 次采集启停。
- 60 次 Line0 触发、1000 次规定节拍软件触发、有限帧及故障取消。
- 三家 SDK 实际 Mono8/RGB8 取图、触发及关闭重连按支持能力记录。
- 独立双相机持续取图 30 分钟，记录完整帧率、SDK 丢弃帧和重传、CPU 及工作集。性能对比需使用相同条件。
- 发布二进制与源码提交对应，两个技能安装副本的脚本、源码和二进制逐项哈希核验。未验证项和已有依赖风险在 PROGRESS.md 中列明。

## 边界

不操作真实相机、现场 PLC 或生产网络。不扩展 PTP、Bayer、ChunkData、复杂抢占及 GUI。不自动清理历史运行目录，不远程推送。
