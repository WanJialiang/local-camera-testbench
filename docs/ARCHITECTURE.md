# V1.3 架构

## 模块与数据流

- Program：配置读取、宿主版本与运行标识、XML 校验、优雅退出。
- CameraManager：相机集合、资源分配与回滚、动态增删、统一心跳扫描。增删与关闭串行，字典短锁保护查询快照。
- GvcpCameraInstance：管理控制会话、GVCP 报文、寄存器、图像源提交以及采集准入。控制权按 IP 和端口比较；重传允许当前控制主机或流接收主机的独立端口，但只向已配置的流目标重发。
- AcquisitionSession：每相机一个采集会话，单消费者、有界 Channel（最多一个等待触发），独立 Stop/Abort 令牌，有限帧触发额度前置预留。
- GvspStreamer：每相机 UDP Socket，串行帧发送、有界测试包与重传队列、帧参数快照、单包发送缓冲及完整上一帧快照。正在发送的大帧不会阻塞 GVCP 接收；发送通道空闲时测试包保持原 ACK 顺序。
- ImageSourceProvider：路径和图片源预处理在控制锁外，提交时重新判断自动尺寸。Pattern 支持由发送者管理的工作缓冲。
- FaultController：故障注入及计数。JsonLogger：环形日志与文件 IO。
- GenICamXmlBuilder：节点及寄存器地址、XML 版本标识。
- AdminApiServer：持有 HTTP 请求生命周期与调用结果。PowerShell CLI 提供配置、触发、日志、部署及实例状态。

## 状态与锁顺序

采集状态为 Idle、FreeRunning、Armed、Stopping、Faulted。重复 Start 不创建新任务；Stop 拒绝新触发并取消待处理项，已开始的正常帧在等待预算内结束；断连或控制权释放立即使传输代次失效。

Manager 字典锁仅维护集合和快照，释放后调用实例。实例控制锁可以进入短时间的会话、故障、图像源状态操作；禁止持锁等待发送任务退出。发送锁保护 Socket、包缓冲和重传快照，禁止反向获取控制锁。资源释放发生在使用任务退出之后。

## 协议及兼容细节

- MVS、VisionPro 与 HALCON 请求 XML 段读取时实测存在 536 字节数据长度，因此 READMEM 采用该兼容上限，超限拒绝。
- AcquisitionFrameCount 地址为 0x00010070；GevSCPD 使用 1 GHz 时间戳频率换算。
- XML ProductGuid 保持稳定，VersionGuid/文件名随节点版本更新。流目标变化增加传输代次，历史重传快照不向新目标发送。BlockID 保持 1 到 65535 的循环序列。
- Pattern 当前生成与历史重传双缓冲由发送者管理；完整帧发送后持发送锁交换，失败帧不会污染历史帧。灰度计算保持原算法。
- 常规包节流 15 μs；未显式设置 GevSCPD 的 RGB8 SingleFrame 默认 100 μs。该兼容默认根据本机 VisionPro 实测选定，持续取流速率不受影响。

## 部署与恢复

CLI 按实际二进制 SHA-256 使用 WSL 内容寻址路径，校验文件内容和执行权限后启动。记录 runId、管理端口、Windows WSL PID、Linux PID、启动代次及 boot ID。相同管理端口的 start/stop 互斥。Force 检查 Linux 可执行文件、启动代次和 runId 后发信号；硬杀后可能残留别名，需按实例归属核实。

测试项目位于 scripts/host/tests/，按 Phase1 至 Phase5、Integration、Performance 分类，使用真实本地 UDP 并引用正式宿主。

## V1.2 实现细节

- GVCP 在实例控制锁内顺序预检批量写入。单条软件触发记录最近一次会话、请求编号和单调时间，同会话 500 ms 内编号重复只记录日志，控制权释放即清空。
- 启动时将同一额度分别交给触发准入和单消费者。停止和自然结束通过异步完成通知唤醒 HTTP 批次。通知续体在锁外调度，调用方不持有会话 CTS。
- HTTP 监听循环独占请求清单，普通请求上限 32，并为状态和停止保留名额，总上限 36。关闭监听后等待清单完成，5 秒后记录仍在退出的请求并继续等待，再释放 Manager 和日志。
- Linux 宿主在创建 Manager 前独占 /run/local-camera-testbench.lock。仅在 vcam-alpine 的 eth0 调整低于 1500 的 MTU，正常退出时仅当值仍为 1500 才尝试恢复。ALIAS 事件与同目录 state.json 共同提供归属核验信息。
- 缓存采用条目数及像素数组实际长度双重限制。解码前在同一文件句柄核对输入像素数。缓存上限不含解码、发送、动态图和上一帧重传缓冲。
- scripts/host/tests/Test-SdkCapture.ps1 是可选 Windows PowerShell 5.1 实测入口，依赖本机安装的厂商 SDK，使用独立进程按运行标识核验默认单相机。

## V1.3 传输和退出

- 发送锁保护一至两个完整帧快照，包含图像、BlockID、传输代次、包长、像素格式、时间戳和模拟丢包数量。仅在 Trailer 发完后轮换，动态图仅复用已淘汰的缓冲。启用两帧时多保留至多一张当前格式的图像，4096×4096 RGB8 约 48 MiB。
- 节流使用单调时钟截止时间，保留原等待阈值和 SDK 默认间隔。采样时跳过普通发送日志的格式化与序列化，计数器仍按实际帧数累加。
- MTU 调整前记录原值，收尾时记录 CLEANUP 事件。CLI 仅核验对应 runId 的末条清理结果。信号确认包括路径、启动代次、boot ID、runId。暂停状态 T 才追加 CONT。进程意外消失、网络操作结果不明或日志不完整时保留待核验提示。
