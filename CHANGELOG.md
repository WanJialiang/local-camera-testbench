# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### V1.1
- Transactional camera resource allocation and atomic image configuration.
- Bounded acquisition sessions, cancellation, ownership and heartbeat handling.
- SingleFrame and MultiFrame, GevSCPD, XML versioning and resend consistency.
- Verified instance identity, staged host deployment, explicit schema selection and targeted force stop.
- Pattern buffer reuse and regression tests. Final candidate passed 23 automated tests, three SDK basic image and trigger validation, and 30-minute independent dual-camera capture with zero discarded frames. Installed files match; direct installed-script smoke was blocked by runtime policy. See docs/PROGRESS.md for evidence and remaining constraints.


### Fixed
- Prevented MAC address collisions during dynamic camera `add` / `remove` cycles by tracking a monotonic nonce against active MACs, with IP alias rollback if camera initialization fails (`CameraManager`).
- Fixed `fault disconnect` race condition by locking CCP/controller/lock reset under `_handleLock` and stopping active GVSP acquisition immediately (`GvcpCameraInstance`).
- Made `trigger` HTTP handling asynchronous (`TriggerAsync`) with dynamic CLI request timeouts so multi-pulse triggers no longer hit the 10-second timeout or block the HTTP thread (`AdminApiServer`, `GvcpCameraInstance`, `camera-testbench.ps1`).
- Fixed `camera-testbench.ps1` edge cases: safe `Add-Member` for `-Config` JSONs missing `adminPort`, full CLI parameter overrides on default `start`, and safe positional-argument SHA-256 verification when staging `VirtualCameraHost` into WSL2.

### Performance
- Eliminated per-packet GVSP heap allocations by reusing a single send buffer (`_sendBuf`) and reconstructing `PACKETRESEND_CMD` frames directly from the last frame buffer; serialized UDP sending under `_txSync` and made injected delay waits cancellable on stop (`GvspStreamer`).

## [1.0.0] - 2026-12-29

### Added
- Minimal WSL2 Alpine (`vcam-alpine`) GigE Vision 1.2 (GVCP / GVSP / GenICam XML 1.1) virtual area-scan camera host (`VirtualCameraHost`, .NET 10 `linux-musl-x64`).
- Native discovery and image acquisition verified against Cognex VisionPro 9.0 CR2 (`Generic GigEVision (Mono)` / `Generic GigEVision (RGB8)`), Hikrobot MVS SDK (`MV_GIGE_DEVICE`), and MVTec HALCON 25.11 (`GenICamTL` via `MvProducerGEV.cti`).
- Windows PowerShell CLI controller (`scripts/camera-testbench.ps1`) supporting `setup`, `start`, `status`, `load`, `config`, `trigger`, `fault`, `camera`, `log`, and `stop` with JSON output and persistent WSL2 session handling.
- Runtime hot-swappable image sources (`-Path`, `-Paths`, `-Folder`, `-Next` single-frame injection, `-Pattern`) with Windows-to-WSL path mapping and `auto` / `fit` / `stretch` / `crop` resize modes.
- Continuous acquisition, software trigger, and CLI external hardware trigger (`Line0`) simulation.
- Fault injection (`timeout`, `disconnect`, `drop-packet`, `delay`, `clear`).
- Multi-camera concurrent templates (`assets/cam-mono-default.json`, `assets/cam-dual-station.json`) and dynamic `camera add / remove` with automatic IP alias cleanup on stop.
- Structured JSONL event logging and complete documentation (`SKILL.md`, `references/gige-vision.md`, `references/usage-guide.md`, `README.md`).
