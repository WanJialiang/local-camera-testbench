# V1.1 progress

## P01 — foundation

- Release build and XML schema passed.
- Nine offline regression tests passed.
- WSL candidate: 100 sequential and 100 concurrently scheduled camera add/remove cycles passed. Duplicate/invalid MAC and invalid image creation rejected.
- Default and dual camera templates started. eth0 address list returned to baseline after shutdown.
- MVS, HALCON and VisionPro each acquired 640x480 Mono8 from the local candidate. VisionPro disconnect succeeded after retry.
- Pre-existing alias preserved; MVS RGB8Packed 640x480 payload 921600 verified. Load/start race verified. SDK protocol and trigger checks continue in P02/P03.
- Existing ImageSharp 2.1.8 vulnerability warnings remain.

## P02 — acquisition
- Four acquisition regression tests passed: 100 start/stop, old session isolation, delay cancellation, 60 UDP frames with exact payload, bounded queue, 1000 software sends and independent streams.
- Candidate WSL smoke: all three SDKs acquired Mono8 and closed successfully.
- Remaining extended SDK trigger, large-frame stop and resend timing verification.
- P03: CCP ownership, heartbeat, finite-frame, packet-delay and XML candidate. Initial SDK open regression traced to 536-byte XML read requests; restored native 536-byte data compatibility and all three SDK smoke checks passed. Final address checks, three protocol tests, XML schema and subsequent three SDK smoke checks passed. Remaining extended timing and SDK trigger/monitor regression. ## P04 – CLI and deployment
- Release build, PS5.1 syntax, startup with spaces/Chinese/apostrophe, status, list, normal and repeated stop passed.
- Explicit XSD passed; absent XSD returned exit code 2.
- Dedicated paused test host reported Unresponsive and verified force stop terminated it; eth0 retained baseline primary address.
- Content-addressed deployment avoids replacing running binary. PID reuse and concurrent startup further regression pending.
- ## P05 – performance candidate
- Pattern double buffer and bounded log error reporting implemented.
- 30-frame direct Pattern generation benchmark, baseline vs two-buffer bytes/frame:
  - 640x480 Mono8: 307555 vs 20814
  - 1920x1080 Mono8: 2073844 vs 138463
  - 1920x1080 RGB8Packed: 6221060 vs 414959
  - 3840x2160 RGB8Packed: 24883460 vs 1659119
- Buffer benchmark includes two initial allocations, does not measure actual network throughput.
- All 18 automated tests passed. Final candidate SDK smoke, deployment and endurance pending.
