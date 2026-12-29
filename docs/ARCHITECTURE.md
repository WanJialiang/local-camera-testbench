# Architecture

CameraManager owns camera resources and serializes add/remove/dispose. GvcpCameraInstance owns register and configuration updates. ImageSourceProvider prepares sources independently and commits under the camera control lock. GvspStreamer owns UDP streaming. Tests live in scripts/host/tests.
