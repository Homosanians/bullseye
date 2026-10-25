# Hub-unit captures

The media core's own units for CameraSim's two sub streams, recorded by `tools/AiSpike --capture` (block 1d, Task 1) through the real RTSP
ingest (`RtspStreamReceiver`, `VideoAccessUnitBuilder`, the unified timeline). They are the contract fixtures of Task 8's decoder: frame by
frame, never a demuxed file. The content is synthetic (`testsrc2`), about 22 s each, 640 x 360.

| File | Stream | Units |
| --- | --- | --- |
| `cam1-sub.bhu` | `cam1/sub`, H.264, 25 fps, about 320 kbit/s (317 measured) | 538, 22 keyframes |
| `cam2-sub.bhu` | `cam2/sub`, H.265, 25 fps, about 330 kbit/s (327 measured) | 538, 22 keyframes |

Layout (little-endian, as `BinaryWriter` writes it): the bytes `BHU1`; the codec (1 byte: 0 H.264, 1 H.265); width and height (int32 each);
the length (int32) and bytes of the `CodecConfiguration.ConfigurationRecord` (avcC or hvcC); the unit count (int32); then per unit the
`MediaTime` ticks (int64, 90 kHz since the Unix epoch), flags (1 byte: 1 keyframe, 2 timeline broke), the length (int32) and the Annex-B bytes
(keyframes carry their parameter sets in-band). The reader is `UnitFile.Read` in `tools/AiSpike/Capture.cs`.

The owner's clips are never captured into this folder.
