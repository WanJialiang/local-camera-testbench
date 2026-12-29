# Architecture

CameraManager owns camera resources and serializes add/remove/dispose. GvcpCameraInstance owns register and configuration updates. ImageSourceProvider prepares sources independently and commits under the camera control lock. GvspStreamer owns UDP streaming. Tests live in scripts/host/tests.

AcquisitionSession owns the cancellable per-camera worker and bounded trigger channel. Normal frames are sent serially; a bounded control-packet worker handles test packets/resend without blocking GVCP. Shutdown waits for workers before socket disposal.

GVCP control ownership is endpoint-bound. Heartbeats are checked centrally. READMEM accepts up to 536 data bytes for the verified SDK compatibility path. The completed-frame cache owns pattern data until the next successful frame publishes under the transmission lock.
