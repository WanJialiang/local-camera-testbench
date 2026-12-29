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

## Final validation before destination compatibility correction

- 30 minutes MVS dual-camera alternating capture: 18054 frames each; five RGB sequence gaps and none in Mono8, no SDK abort. Workset stabilized near 96 MB; CPU about 15% of one core.
- Independent 5-minute MVS receivers: Mono8 3004 and RGB8 3007 frames, zero sequence gaps and zero thrown frames. MVS reported retransmission requests/received 2/2 and 6/6. Alternating read pattern and independent producer rates likely explain the sequence gaps, but the long test did not gather SDK net-loss counters.
- Baseline 30s alternating MVS: 301 frames each; optimized first 30s: 302 each.
- 21 tests passed, MVS software MultiFrame delivered ten frames, HALCON software trigger delivered one, CLI Line0 delivered all 60 at 200ms.
- RGB SDK sequential testing confirmed VisionPro uses a separate resend socket. Further repetitions showed BlockID reset did not remove intermittent failures; continuous per-camera BlockID restored. Destination generation prevents old-target resend. 15/30 us RGB single-frame pacing intermittently failed. 100 us passed four repeated VisionPro RGB acquisitions, with MVS and HALCON also passing. Default 100 us is now limited to RGB SingleFrame if SDK has not explicitly set GevSCPD, preserving continuous 15 us.
- Final correction preserves steady-state continuous streaming; repeat targeted tests and smoke before deployment.

RGB-specific default candidate: 100 us applied only during SingleFrame when no SDK override. All three SDK RGB checks passed; VisionPro passed four consecutive open/grab/close attempts in this candidate. Continuous modes retain 15 us; explicit GevSCPD value is preserved across mode changes.
