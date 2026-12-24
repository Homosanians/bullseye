---
title: Sound
---

Bullseye can play a camera's sound in live view and in playback, record it, and let you talk back through the camera's speaker. Sound is off until you ask for it, in each of these three places.

## Listening

- **Sound is muted by default.** Nothing plays until you press the speaker button.
- **The speaker button** is on each camera tile and on the one-camera bar, in Live and in Playback. On a desktop, hovering over it shows a volume slider.
- **One tile plays at a time.** Turning one tile's sound on turns the previous one off.
- **A camera with no audio input shows no speaker button.** Some cameras have a microphone that is switched off. The Streams tab of the camera then offers **Turn on audio**.

## What Bullseye does with the camera's sound

| The camera sends | What you get |
| --- | --- |
| AAC | Plays in every browser, as it is. |
| G.711 (A-law or µ-law) | Plays as it is where the browser can, which is iOS. In other browsers Bullseye converts it to Opus, once per stream, however many people listen. |
| G.726 | Bullseye converts it. |
| Anything else | Not played. The picture is not affected. |

The conversion costs the server some processor time and adds a little delay. Cameras that offer AAC avoid both.

**AAC is the format to choose.** It plays everywhere, needs no work from Bullseye, and is what the recordings keep. Where a camera can send AAC, switch it:

- **In the camera's Streams tab,** the audio encoder card shows **Encoding**, **Sample rate** and **Bitrate**. **Switch to AAC** changes the camera's encoder, and **Turn on audio** switches the audio on.
- **Automatically:** list AAC in **Audio codecs** under **Wanted camera settings** (`camera.prefer.audio_codecs`, in Settings › Cameras and in a camera's Streams tab). The list is ordered, most wanted first. Drag a codec by its handle to move it, or focus the handle, press Space, move it with the arrow keys and press Space again. When a camera is added, and each time its streams are refreshed, each stream whose audio is on is set to the first listed codec the camera offers. It never turns audio on. **Video codecs** (`camera.prefer.video_codecs`) does the same for H.265 and H.264. A video codec you set by hand on a stream wins over the list: from then on the list leaves that stream alone, and the camera's other stream still follows it. Both lists are empty to begin with, and an empty list leaves the camera as it is. They are global settings with a per-camera override. Each stream's card says what its list comes to: **Applied: AAC**, **This camera offers none of these**, or **Leaves the camera as it is**.

If the camera refuses the change, the card says so and the stream stays as it was.

## Recording sound

**`recording.audio` (Record audio)** is off by default, for every camera. It is a global setting with a per-camera override.

- With it on, the camera's sound is written as a second track of the same segment file, as the camera sent it. The recorder does not convert it.
- A segment opened while it was off has no audio track, and stays without one.
- Playback gives the picture alone unless you press the speaker button.

> **Check the law before switching it on.** Many places restrict recording conversations, with or without the people's knowledge, and some require a sign. Video alone is often treated differently from sound. This is your decision and your responsibility.

### Keeping sound for less time than the picture

`recording.audio_retention_days` arrives with the audio retention change; until it is released, sound is kept as long as its picture.

When set, a segment loses its sound once the whole segment is older than that many days. Its picture stays until the normal [retention](./recording/index.md#how-old-footage-is-removed) removes it.

- The sound is erased in place, so the file keeps its size and its picture, and still plays.
- A segment that straddles the limit keeps its sound until its end passes it.
- Unset means the sound goes with the picture.
- It erases the segment's audio samples. It does not touch copies you exported or downloaded earlier, nor a share link's file.

### No audio recorded

Footage recorded without sound, and footage whose sound has expired, plays its picture with a silent track. The speaker button says **No audio recorded**. Nothing is wrong with the camera.

## Talking through a camera

On the one-camera live view, **Hold to talk** sends your voice to the camera's speaker. The button is shown only for a camera where Bullseye found talk support: the ONVIF audio backchannel, or Dahua's audio API. The camera's panel says which one it found.

- **Permission:** you need **Talk through the camera**. Admins and editors have it by default. For another user, it is a permission of its own (see [Users and access](./users.md)), and it needs Live.
- **Hold to talk:** press and hold the button, or hold the space key, and speak. The voice is sent while you hold. Letting go ends it.
- **One talker at a time.** If someone else is talking through that camera, your button is refused until they let go.
- **The microphone prompt:** the first time, the browser asks to use your microphone. If you say no, talking does not work until you allow it in the browser's site settings.
- **The https address is required.** Browsers allow the microphone only on a secure page. Open Bullseye at its `https://` address. On plain `http://` the button says why it cannot work.
- **The 60 second limit:** a camera's own audio API may end one talk after a minute. Release and hold again to carry on.
- **Each talk is audited.** The audit log keeps one entry for each talk, and one for each refusal. The voice itself is not recorded.
- **Talk volume:** `audio.talk_volume` (**Talk volume**, under Recording) sets how loud your voice reaches the speaker, 1 to 100 percent of what the browser captured. The default is 100, the voice as captured. The browser already evens out quiet and loud microphones, so this setting is about the camera's speaker: lower it for one that is too loud. It is a global setting with a per-camera override, and applies from the next talk (a press within five seconds of the last one still belongs to it).

### Your microphone and how your voice sounds

**Talk settings**, the sliders button next to **Hold to talk** (in the **⋯** tray on a phone), and the **Talk** card in **Preferences › This device**, hold the same settings. They are **kept in this browser only**: your phone, laptop and desktop each keep their own, because each has its own microphone.

- **Microphone:** which one to use. **Browser default** follows the device's own choice. The names appear once the browser has been allowed the microphone.
- **Noise suppression, Echo cancellation, Automatic gain:** the browser's own processing, on by default. Noise suppression can take quiet syllables out with the noise; if words lose their ends, try it off with the noise gate on.
- **AI noise removal:** off by default. When on, a small neural network ([GTCRN](https://github.com/Xiaobin-Rong/gtcrn), trained on the DNS Challenge data) cleans your voice in this browser, before the gate and the loudness. It removes steady and changing noise (fans, traffic, keyboards) and keeps quiet syllables better than the browser's noise suppression usually does, so **turn the browser's Noise suppression off** when you use it; the panel reminds you. Your voice reaches the camera about 30 ms later than without it (16 to 32 ms of framing plus 1 to 2 ms of work on a desktop). The first time, the browser downloads about 15 MB from Bullseye; the first talk after the page opens loads it (under half a second on a desktop), and later talks are cleaned from their first word. Until that is loaded, and on a browser that cannot run it, the voice is sent without it rather than cut, and the test says so. With it on, the noise gate can usually be set lower or left off, since little noise is left between words. **Strength**, shown while it is on, sets how far it may turn any noise down: **Full** (the default) takes out all it can, for a loud place; lower settings (up to 6 to 27 dB) leave a little of the room in, which sounds more natural where it is quiet. A change is heard at once.
- **Loudness:** **Automatic** (the default) brings your voice to one loud level that stays clear of distortion, whatever the microphone: quiet speech comes up, shouting comes down, and the noise between words is left as it is. **Manual** lets you set it yourself with **Boost** and the **Compressor** below.
- **Boost** (Manual): raises your whole voice, up to 24 dB.
- **Noise gate:** turns the microphone down between words, so room noise is not sent. **Gate opens above** sets how loud a sound must be to pass. It stays open a moment after each word.
- **Compressor** (Manual): brings quiet and loud speech closer together, so quiet syllables reach the camera. **Compress above** and **Ratio** set how much it squeezes, and **Compressor gain** how much it then raises the voice. Boost comes before it. In Manual it starts on, gently (−30 dB, 3:1, +10 dB). A processor's own sliders show only while it is on.
- **Test:** **Test microphone** shows two level bars, what the microphone gives and what would be sent (with the gate's threshold and state), while you speak. Changes are heard at once. With AI noise removal on, a line under the bars says whether it is loading, running (and how many milliseconds of work it takes for every 16 ms of voice, so you can see how a phone keeps up), or could not start. **Play as the camera hears it** appears once something was recorded and plays the last seconds back cut to the camera's quality (8 kHz G.711), without the camera's own speaker. **Reset to defaults** puts everything back.

The `audio.talk_volume` setting still sets the level at the camera's side.

### Which format the voice is sent in

Over the ONVIF backchannel, the camera lists the formats it accepts, and Bullseye picks one it can send: G.711 (A-law, then µ-law) at 8 kHz first, because nearly every camera plays it, then G.711 at another rate, then 16-bit linear PCM (L16). Nothing above 48 kHz. Each packet carries the number the camera gave that format, so the camera decodes it as what it is. The Bullseye log says which was chosen when a talk starts: `the backchannel plays, PCMA at 8000 Hz`.

A camera that offers only formats Bullseye cannot send (AAC, G.726, Opus) shows **Talk: not supported**.

### When the voice comes out garbled

Garbled or mumbling sound with the right volume usually means the camera is decoding the voice as a different format than it was sent in. To tell a camera fault from a Bullseye one, play a clean test phrase straight to the camera with the talk probe, from a PC on the camera's network:

```bash
python tools/talk-probe/dahua_talk_probe.py <camera address> --backchannel --delay 30
```

It lists the formats the camera's backchannel accepts, then, after 30 seconds to walk to the camera, plays "Test nine, one, two, three…" in PCMA, then the same in L16 in both byte orders (tests 10 and 11), each followed by a beep. The password is asked for on the console and kept nowhere.

- **A test is clear but talking through Bullseye is not:** the camera works; Bullseye is sending something else. Look at the format in the Bullseye log and compare.
- **No test is clear:** the camera's speaker or its settings are the limit.

Without `--backchannel` the probe tries the Dahua HTTP audio API instead, in eight formats. **On some Dahua cameras that API restarts the camera** (see [Camera notes](./cameras/camera-notes.md#talk)).

## When the sound does not play

Open the debug window of a tile. Its **Audio** group shows what the tab receives, whether the sound is passed through or converted, and how far the sound is from the picture. The usual causes are:

- the speaker is still muted, or another tile has the sound;
- the camera's audio is off (see **Turn on audio** above);
- the camera sends a format Bullseye cannot play;
- the server is short of processor time and the sound fell behind. The debug window says so plainly.
