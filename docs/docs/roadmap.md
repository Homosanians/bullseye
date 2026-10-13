---
title: Roadmap
---

# Roadmap

The order is smallest useful first: the first deliverable is a small recorder, and every other feature follows it. Each phase is closed by a test that can be run on real cameras.

There are no dates. Bullseye is pre-release, and [Introduction](./index.md) says what works today.

| Phase | What it delivers | It is done when |
| --- | --- | --- |
| 0. Media path | Receiving the main and sub stream over RTSP, the cache of recent video, the segment writer, first live video to a browser. The camera simulator, the gap checker and the pull-request checks. | Switching a view from sub to main shows no black frame and no backward jump; 24 hours are recorded without gaps while the cameras are reachable; the recorder's peak memory over those 24 hours is measured. |
| 1. The small recorder | One container image. A wizard to add cameras, with a manual fallback. Continuous recording of both streams, a live grid, timeline playback with previews. Retention in days under a space limit. Settings per camera that apply without a restart. HTTPS on the local network, one admin user. | Every test camera is added through the wizard or the manual fallback; it runs a home unattended for 30 days on a 4 GB machine; the space limit is never exceeded. |
| 2. Camera events and alerts | The cameras' own ONVIF events, event retention, locked clips, recording on events only. Alerts through browser push, webhooks, MQTT, Telegram, ntfy and email. Search by time, camera and event. Clip export. Camera settings written through ONVIF, manual PTZ, two-way talk, a log viewer. | A counted camera event protects its footage and sends an alert; plain motion shows on the timeline and does neither. |
| 3. Modes and rules | Modes with a weekly schedule and a manual switch. A rules engine, with actions such as moving a PTZ camera. A map, a storage screen, cases. | A rule from an event on one camera to a preset on another works end to end; a manual mode switch holds until the next scheduled change. |
| 4. Transcoding | A separate process converts a stream for a device that cannot play the camera's codec. It has the lowest priority, below recording and detection. | An H.265 camera plays on a device without H.265; recording shows no gap while transcoding is at its limit. |
| 5. Access control | Users, roles, per-camera permissions, API tokens with an explicit role, an audit log, optional single sign-on. | The access decision is tested for every combination of role, permission and action. |
| 6. Analysis | Motion and object detection on the server, face recognition (off by default, switched on per camera), licence plates, attributes. Needs the [Analysis tier](./hardware.md). | Detection and recording run together without a recording gap; every match shows what it is based on and how confident it is. |
| 7. Search | Search across cameras by similarity, by photo and by free text. Needs the [Search tier](./hardware.md). | Every result comes with its reason and its score; accuracy is measured and published before it is promised. |
| 8. Remote access and public beta | Remote access without port forwarding, push to the phone, a mobile app. A public beta, lists of tested cameras and hardware, an installer. | People outside the project run it without help. |

## Later, in no fixed order

- Event retention per kind of event.
- Several recording locations, with cameras assigned to them.
- A layout with several containers or several machines.
- Filling a gap from the camera's own storage after an outage.
- A bare-metal install and an appliance.
- A plugin marketplace, last.

## What does not change along the way

- **Recording comes first.** Under load, live view and transcoding give way first, then detection. Recording is protected.
- **Recording never decodes video.** That is what keeps the recorder small.
- **Recordings stay standard MP4 files** that any player opens.
- **The camera's codec is your choice.** Bullseye is planned to work with what the camera sends and never to make a codec a condition for adding a camera.
