# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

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
