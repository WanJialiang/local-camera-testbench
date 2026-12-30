# local-camera-testbench 工程约定

- 保持 .NET 10、WSL2 Alpine、Windows PowerShell 5.1 和 GenICam 1.1。保留现有 CLI、HTTP 路由和配置模板。
- 修改源文件前核对实际目录、Git 工作树、原有修改及测试范围。构建产物和临时验收证据不直接修改，原始样图和现场配置只读。
- 测试仅使用本机回环 UDP 和 vcam-alpine 虚拟相机，不打开任意发现的真实物理相机。仅删除当前实例拥有且可核实的 IP 别名。
- 采集状态和控制权由各相机实例管理。业务锁内不得等待采集任务退出；普通停流优先完成已开始的帧，断连须失效旧会话。
- Release 构建：`dotnet build scripts/host/src/VirtualCameraHost.csproj -c Release`
- 自动化测试：`dotnet test scripts/host/tests/VirtualCameraHost.Tests.csproj -c Release`
- XML 校验：`dotnet run --project scripts/host/src/VirtualCameraHost.csproj -c Release -- --validate-xml <XSD路径>`
- WSL2 发布使用 README 中的 linux-musl-x64、self-contained、PublishSingleFile 参数。发布前核对源码提交与 SHA-256，验证候选后再备份并同步安装副本。
- 受管临时任务位于 .agent-tmp/runs/，保留失败证据，按照宿主工作区清理规则管理。
- 需求、架构和验证记录分别见 docs/PRD.md、docs/ARCHITECTURE.md、docs/PROGRESS.md。

- V1.2 可选单相机 SDK 回归命令为 `powershell.exe -NoProfile -STA -File scripts/host/tests/Test-SdkCapture.ps1 -Sdk MVS -RunId <本次CLI启动返回的runId>`，可选 HALCON 或 VisionPro。仅用于已核实的本机默认虚拟相机。
- 依赖检查使用 `dotnet list scripts/host/src/VirtualCameraHost.csproj package --vulnerable --include-transitive`。同一 WSL 发行版内的宿主集成测试依次运行。
- 满载停机回归使用 `powershell.exe -NoProfile -File scripts/host/tests/Test-AdminShutdown.ps1`。该入口在专用发行版启动临时实例，完成后停止。
