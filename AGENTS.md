# local-camera-testbench

- .NET 10, WSL2 Alpine, Windows PowerShell 5.1. Production hardware is outside the test scope.
- Build: dotnet build scripts/host/src/VirtualCameraHost.csproj -c Release
- Test: dotnet test scripts/host/tests/VirtualCameraHost.Tests.csproj -c Release
- Use loopback UDP for automated tests. WSL tests must preserve addresses and instances they do not own.
- Retain original images and configuration. Do not delete historical runs or replace installed skills until candidate verification.
- See docs/ARCHITECTURE.md and docs/PROGRESS.md.
