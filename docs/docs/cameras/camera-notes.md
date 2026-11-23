---
title: Camera notes
---

# Camera notes

These are facts read from seven real cameras with the [camera probe](./discovery.md): ONVIF discovery, login, the profiles and their stream addresses, then a short look at each stream with ffprobe, which the probe used at the time.

:::note What this list is and is not

It shows what cameras of these kinds send and offer. It is **not** a list of cameras the recorder has been tested with over long runs, and it is not a compatibility list. A tested-camera list is planned for later.

:::

Cameras are named by vendor and class only.

## What the streams carry

| Camera | Main stream | Sub stream | Audio |
| --- | --- | --- | --- |
| Unbranded 1440p camera A | H.264 Main, 2560x1440, 25 fps, keyframe every 1.9 s | H.264 Main, 800x448, 25 fps, keyframe every 1.9 s | G.711 A-law, 8 kHz |
| Unbranded 1440p camera B | H.265 Main, 2560x1440, 25 fps, keyframe every 1 s | H.265 Main, 800x448, 25 fps, keyframe every 0.5 s | G.711 A-law, 8 kHz |
| Unbranded 1440p camera C | H.265 Main, 2560x1440, 25 fps, keyframe every 1.6 s | H.265 Main, 800x448, 25 fps, keyframe every 0.5 s | G.711 A-law, 8 kHz |
| Hikvision 1080p model (two units) | H.265 Main, 1920x1080, 25 fps, keyframe every 4 s | H.265 Main, 640x360, 6 fps on one unit and 10 fps on the other, keyframe every 8.3 s and 5 s | none |
| Hikvision 1440p model | H.265 Main, 2560x1440, 20 fps, keyframe every 4 s | H.265 Main, 640x480, 20 fps, keyframe every 2.5 s | G.711 µ-law, 8 kHz |
| Dahua 1080p model | H.265 Main, 1920x1080, 25 fps, keyframe every 3.6 s | H.265 Main, 704x576, 25 fps, keyframe every 2 s | AAC, 16 kHz |

No camera sent B-frames.

## What the encoders offer

| Camera | Codecs offered | Frame rates offered | Keyframe interval range (frames) | Bitrate range (kbit/s), main / sub |
| --- | --- | --- | --- | --- |
| Unbranded 1440p cameras A and B | H.264, H.265 | 1 to 25, every whole number | 1 to 300 | 32 to 10240 / 32 to 8192 |
| Unbranded 1440p camera C | H.264, H.265 | main 1 to 21, sub 1 to 24 | 1 to 300 | 32 to 10240 / 32 to 8192 |
| Hikvision 1080p model (both units) | H.264, H.265; JPEG on the sub stream | 17 steps from 25 down to 0.0625 | 1 to 400 | 32 to 8192 / 32 to 8192 |
| Hikvision 1440p model | H.264, H.265; JPEG on the sub stream | the same steps; main up to 20, sub up to 25 | 1 to 400 | 32 to 8192 / 32 to 8192 |
| Dahua 1080p model | H.264, H.265; JPEG on the sub stream | 1 to 25, every whole number | 1 to 150 | 512 to 5632 / 188 to 1536 |

## What the cameras show

### Codecs

- **H.265 is the norm, on sub streams as well as main.** Six of the seven cameras sent H.265 on both streams.
- **Every camera offers both H.264 and H.265 on both streams.** The codec is a setting you can change on all of them.

### Keyframes and frame rates

- **Keyframe intervals ran from 0.5 s to more than 8 s.** A long interval makes a stream slow to start, because recording and viewing both begin at a keyframe.
- **Sub streams are not always light or regular.** Two cameras sent their sub stream at 6 and 10 fps with a keyframe only every 5 to 8 seconds.
- **Frame rates are offered as lists, not ranges.** One vendor's list goes below one frame per second.
- **The recorder's default silence timeout is 20 seconds** for this reason. A stream with a longer keyframe interval needs `silenceSeconds` raised: see [Recorder configuration](../configuration/index.md#camerasstreams).

### Audio

- Four cameras sent G.711 (A-law or µ-law), one sent AAC at 16 kHz, and two sent no audio.

### Talk

Read later from a Dahua PTZ camera with a speaker (DH-IPC-PT1239HP-PV), with the [talk probe](../sound.md#when-the-voice-comes-out-garbled):

- **Its backchannel offers 25 formats on one line**, L16/8000 first, then L16, PCMA, PCMU, G.726-40 and AAC at 8 to 64 kHz, on the stream address that ends in `unicast=true&proto=Onvif`. The same address without `proto=Onvif` offers PCMA/8000 alone.
- **It plays what each packet's number says.** PCMA and L16 in network order played clearly; L16 in the other byte order played as gibberish.
- **Its HTTP audio API (`/cgi-bin/audio.cgi?action=postAudio`) restarted the camera on every request**, in every format tried. Bullseye talks to it over the backchannel.

### Identity

- **The unbranded cameras do not report a real manufacturer.** They reported the text "H264" as their manufacturer. Only the model string identifies them.
- **The same model can be configured differently.** Unbranded cameras A and B report the same model string and sent different codecs. Stream facts belong to a camera, not to a model.
- **Some cameras list a third profile that is a JPEG snapshot,** not a video stream.

### ONVIF

- **One camera offers its ONVIF service only over HTTPS, with a self-signed certificate.** A client that insists on a trusted certificate cannot talk to it.
- **Every camera reported its encoder options through the newer ONVIF media service,** H.265 included.
- **What a camera offers is not an exact description of what it does.** One camera streamed its sub stream at a size its own list did not offer. Another streamed at 25 fps while offering at most 21. After changing a setting, look at the stream itself.

### Asking for a keyframe

ONVIF lets a client ask a camera for a keyframe now.

- On main streams it worked on every camera.
- On sub streams it worked on three cameras and did not show on two. On two more it could not be judged, because their keyframes are already very frequent.
- Two units of the same model gave different results on the sub stream. One trial per camera is not enough to rely on.
