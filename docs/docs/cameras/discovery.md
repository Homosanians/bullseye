---
title: ONVIF discovery and the probe
---

# ONVIF discovery and the probe

Bullseye has an ONVIF client and a discovery client of its own. Today they are used by one command-line tool, the camera probe. The recorder does not use them yet: it takes stream addresses from its configuration file, and you can use the probe's findings to choose what to put there.

The adoption wizard in the web app finds cameras, logs in and reads their stream addresses for you; the probe stays as a tool for looking at a camera closely.

## What discovery does

Discovery uses WS-Discovery: one multicast probe on each network interface, then a wait for the cameras' replies.

Multicast does not cross routers. A camera on another subnet is not found, and has to be named by its address.

## Finding a camera in the wizard

**Discovery** lists the cameras that answer the multicast probe. Multicast does not cross Docker's bridge network or Docker Desktop's virtual machine, so Bullseye in a container finds nothing unless it runs with `network_mode: host` on Linux. The wizard then says so and offers a scan of the network.

**Add by address** takes an IP address or a host name, with a port if you know it, in the port field or as `192.0.2.10:8899`. Without a port the wizard tries the usual ONVIF ports in this order, a few at a time, and takes the first that answers as an ONVIF device service (a SOAP answer to a clock request, not just an open port): 80, 8080, 8000, 8899, 2020, 5000, 6688, 10080, then HTTPS on 443 and 8443. When none answers it says what each port did, for example "Nothing answered on 80, 8080 and 8000 (3 ports)" or "Port 80 answers, but not as ONVIF (a web page)". HTTPS is taken only with a certificate Bullseye trusts; a camera's self-signed certificate shows as "a certificate Bullseye does not trust".

**Scan this camera's ports** is offered when no usual port answers. It tries a TCP connection to every port of that one camera, 1 to 65535, many at once with a short wait each, then asks only the open ports whether they are ONVIF. It takes up to about 2 minutes and can be cancelled. HTTPS that Bullseye does not trust is named as such.

**Scan my network** asks every address of one private network: a WS-Discovery probe sent to each address by unicast, then the usual ONVIF ports of the addresses that did not reply, for cameras that ignore unicast probes. The network the server is on is offered with its real prefix length (a /16 stays a /16); you may also give a comma-separated list of ranges, each up to a /16 and together up to 65536 addresses. A scan of more than one /24 first shows what it covers and how long it takes, and lets you edit the ranges (the server's own /24 and the /24s of cameras already found or adopted are offered); it can be cancelled at any time. A container on the host's network sees the LAN and is offered it. A container on Docker's bridge cannot: give the network yourself, or set `BULLSEYE_CERT_ADDRESSES` to the host's LAN address and the wizard offers its /24. What a scan finds joins the list of discovered cameras for half an hour, once per host and port.

Only private addresses (10/8, 172.16/12, 192.168/16, fc00::/7) are asked, and Bullseye runs one scan at a time.

## A login in a stream link

A stream link typed for "Camera without ONVIF" or for "Replace login" may have the login in it:

- **Before the host**, as `rtsp://user:password@192.0.2.10:554/main`: the login is taken out of the link and handled as if you had typed it into the login fields. An `@` or a `:` in the password may stay as typed; a `/`, `?` or `#` in it must be percent-encoded (`%2F`, `%3F`, `%23`). An `@` after the host is refused, so such a password is never misread.
- **In the query**, as `?user=…&password=…`, `?username=…&pwd=…` or a user name alone: the values give way to `{username}` and `{password}` in the stored link, the login is kept like a typed one, and the recorder puts it back only when it connects. A placeholder anywhere else in a link (another parameter, part of a value) is refused.
- **In the path**, as cheap cameras of the Xiongmai kind write it: `rtsp://192.0.2.10:554/user=admin_password=abc123_channel=1_stream=0.sdp?real_stream`. The tokens `user=`, `username=`, `usr=` and `password=`, `pwd=`, `pass=` are taken out, whether they are separated by `_`, `&` or `;`, and the same placeholders stand in their place. The values are read as written (an `@`, a `%` or a `_` in the password stays as typed). A value ends at a `/`, or at a `_`, `&` or `;` that is followed by a known key and an `=`: `user`, `password` and their other spellings, `channel`, `stream`, `subtype`, `unicast`, `proto`, `profile`, `type` and a few like them. Any other `name=` after a `_`, `&` or `;` is part of the password, so `password=a_b=c_channel=1` has the password `a_b=c` and nothing of it is left in the stored address. A `authbasic=` holding Base64 of `user:password` (some Dahua firmware) is a login too: it is stored as `authbasic={authbasic}` and refilled when the recorder connects; the flag form `authbasic=64` is left as it is and put back as written when the recorder connects. A user name alone in the path is not taken.

A camera found over ONVIF may hand out stream addresses with a login in them too. It is taken out the same way: when it is the ONVIF login nothing more is kept; when it differs it is kept, sealed, as the streams' own login. When the streams of one camera carry different logins, the most common is kept and the streams with another are not offered (the camera keeps one stream login); the log names them.

Either way the login is stored encrypted, and never logged, shown or sent back by the API. A login anywhere else in the link (after a `#`, or a secret-named parameter that is no user or password name) is refused.

## When a camera cannot be read

When a camera answers ONVIF and still cannot be added, the window says why, and the log (`bash deploy/lan.sh logs`) names the check that failed: for example "the path of the stream address has a password parameter `secret`", "profile X reports the video codec JPEG", "GetStreamUri of profile X answered Fault ter:…". An address is only ever shown by its shape, `rtsp://<camera>:554/cam/realmonitor?channel=…&subtype=…`: the scheme, the port, the path and the names of the query parameters, never a value, a login or a host. A camera with at least one usable stream is offered with that one; when none is usable the window has a "Details" disclosure that lists each stream and its check, safe to send to us.

## What the ONVIF client reads

For one camera, the client:

1. Reads the camera's clock, which needs no login, and remembers how far it is from the computer's clock. Later requests are signed with the camera's time, because a camera rejects a login whose timestamp is too far from its own clock.
2. Logs in and reads the manufacturer and model.
3. Reads the media profiles and the stream address of each profile.
4. Reads what each profile's encoder can be set to: codecs, resolutions, frame rates, keyframe interval range and bitrate range. It asks the newer ONVIF media service first, because only that one reports H.265.
5. Can ask the camera for a keyframe.

The client changes no setting on the camera.

## The camera probe

The probe finds cameras, logs in to each, watches every stream for a short time and prints what it found as two tables.

### What it needs

- The .NET SDK, to run it from source.
- One ONVIF user name and password. The same login is used for every camera in a run, for ONVIF and for the streams.

The probe needs no other program. It reads the streams with the RTSP driver the recorder uses, and it starts no process.

### Running it

```bash
dotnet run --project tools/CameraProbe
```

Without an address, the probe looks for cameras on the local network for 5 seconds. To skip discovery, name the cameras:

```bash
dotnet run --project tools/CameraProbe -- 192.0.2.10 192.0.2.11
```

| Argument | Meaning |
| --- | --- |
| `address` | A camera's IP address, or the full address of its ONVIF device service, without a login in it. Any number of them. Skips discovery. |
| `--verbose` | Log at Information instead of Warning. |
| `--show-hosts` | Print, once at the start, which host each camera index stands for. |
| `--debug-camera CAMERA` | Log everything about one camera at Debug, which includes what the camera and the libraries said in their own words. `CAMERA` is the camera's index in the list the probe prints, or its host. Can be given more than once. |
| `--help` | Print the usage line. |

### How cameras are named

The probe numbers the cameras of a run from 1: in the order you named them, or in the order of their hosts when it found them itself. Every line it prints calls a camera by that index, `camera 3`, and adds the manufacturer and model once the camera has reported them.

An index is a position in one run, not a name that lasts. When a camera joins the network or stops answering discovery, the cameras after it get other indices in the next run.

Two cameras on one host, on different ports, get an index each.

To see which host an index stands for, add `--show-hosts`. The probe then prints one line per camera before it speaks to any of them:

```text
Hosts, shown because --show-hosts was given; keep these lines to yourself:
  camera 1 = 192.0.2.10
  camera 2 = 192.0.2.11
```

### The login

The probe asks for the user name and the password at the prompt. The password is not shown as you type. An empty user name is taken as `admin`. To run it without a prompt, set the two environment variables `BULLSEYE_CAMERA_USER` and `BULLSEYE_CAMERA_PASSWORD`.

The login stays in the probe's memory. It is not printed, not logged, not written to a file, and not put into an address or a command line, so other users of the computer cannot read it from the process list.

For the same reason the probe refuses an address that has a login in it, such as `http://user:password@192.0.2.10/`, or a parameter named like a password or a token, such as `?password=...`: what you type on a command line can be read by other users too. It names the address by its position and prints none of it.

The probe asks for the login before it lists the cameras, because the list holds what each camera calls itself, and that is cleaned with the login known.

### What it prints

On standard output, two Markdown tables:

1. **What each stream carries:** video codec and profile, resolution, frame rate, keyframe interval, whether there are B-frames, and the audio codec.
2. **What each encoder offers:** codecs, resolutions, frame rates, keyframe interval range, bitrate range, and whether a keyframe arrived when the probe asked for one.

The tables name each camera by the manufacturer and model it reports. They hold no address, user name or password.

On standard error, progress lines and log lines. They name each camera by its index. They hold no host, no address, no user name and no password.

The only lines the probe writes a host into are the ones `--show-hosts` adds.

### What a camera says is not trusted

A camera supplies text: the name it announces, its manufacturer and model, the names of its profiles, what its encoder offers, its fault messages. A camera can put anything there, and so can a device that answers in a camera's place. The probe treats all of it, and everything a library says about a camera, as untrusted:

- **A failure is reported in the probe's own words**, with at most a code or a number: `the camera refused the request (fault NotAuthorized)`, `the camera answered HTTP 503`, `the camera could not be reached (ConnectionError)`. The camera's own message is not printed. A fault code is the camera's text too, so it is printed only when it is one of the codes the SOAP and ONVIF standards name, and then by the probe's own spelling of its name; any other code shows as `its fault code is not shown`.
- **A camera's or a library's own words appear only with `--debug-camera`**, on Debug lines, and cleaned by the rule below. That includes the RTSP driver's warnings about a discarded frame, about a session that ended, and about video time drifting from the clock: they carry text, so without `--debug-camera` you do not see them. The probe reports a stream that failed in its own words either way.
- **Every piece of such text is cleaned before it is put into a line.** One rule covers all of it:
  1. Characters that only look different are made plain, and characters that do not show are removed.
  2. The login is masked as `***`: the user name in any case, the password as typed, and both in the encodings a device could echo them in. Any `Basic` or `Digest` credential is masked whatever it holds.
  3. A host of this run becomes its camera's index. The host of any address, any IP address, and any name shaped like a host name (a dotted name that ends in a common top-level domain or in an ending private networks use, such as `.lan`, `.local`, `.home`, `.box`, `.office`, `.corp` or `.internal`) become `(address)`.
  4. Everything that is not printable ASCII becomes `?`, and so does `|`. A camera cannot send an escape sequence to your terminal, start a line that looks like one of the probe's, or add a column to a table.
     A control character placed inside an address or inside the login does not hide it: steps 2 and 3 are also done with those characters taken out. Where it cannot be told whether such a character stands inside a host name or beside it, the whole word shows as `***`.
  5. The text is cut at 64 characters for a field and 160 for a sentence, and the cut is marked with `...`.
- **Every finished line is checked once more**: control characters are removed, and hosts, IP addresses and credentials are replaced as above. A line longer than 64 KiB is cut and marked.

A stream address is logged only at Debug, so only with `--debug-camera`. It is logged without its login, with secret parameters masked, with the camera's index in place of the host, and with its path cleaned like any other text of the camera.

What this guarantees, and what it does not:

- **Without `--show-hosts` and without `--debug-camera`**, the output holds the probe's own words, numbers, and cleaned fields of the cameras. A host or a login can appear only if a camera put it into one of its own fields in a form the rule does not recognise, for example a host name without a dot, or an address spelled out in words. Read the tables once before you publish them.
- **With `--debug-camera`**, the same holds for the Debug lines, which carry much more of the camera's text. Treat that output as private unless you have read it.
- **A dotted number of four parts is taken for an IP address** wherever it stands, so a version such as `1.2.3.4` in a camera's text shows as `(address)`.
- **A field that equals the login is masked.** If the password is `main` and a profile is called `main`, the table shows `***` for that profile, which tells a reader something about the password. Use a login that is not a word a camera would use.
- **The probe's own words are never compared with the login**, so a user name such as `camera` changes nothing in them.

Each stream takes about 25 seconds, and up to one keyframe interval more. With `--help` the probe prints only its usage line. An error the probe did not expect is reported as `cameraprobe stopped on an unexpected` and the type of the error, without its message. The exit code is 0 when every camera was read, 1 when something failed or no camera answered, and 2 when the command line cannot be used.

### Where the stream facts come from

The probe opens each stream once with the built-in RTSP driver. It watches for 15 seconds from the first frame, asks the camera for a keyframe, and watches for 7 seconds more.

The request does not go out at the 15-second mark exactly. The probe waits, for less than one keyframe interval, until two fifths of an interval have passed since the last keyframe. A keyframe that then arrives early is clearly an answer to the request; one asked for just before the next keyframe was due could not be told from it.

| Fact | Source |
| --- | --- |
| Video codec | The stream description the camera sends. |
| Profile and resolution | The sequence parameter set of the first keyframe. |
| Frame rate | Counted: the frames received over the time they span. It is the rate the camera sent, not the rate it announces. |
| Keyframe interval | Counted in frames from one keyframe to the next, over the 15 seconds before the keyframe request. |
| B-frames | `yes` when a frame is to be shown before one that arrived ahead of it, which is how B-frames arrive. |
| Audio codec and sample rate | The stream description. |
| Keyframe on request | A keyframe after the request that came where none was due: it ends an interval shorter than four fifths of the usual one, or, for a camera whose intervals were all of one length, it is more than a frame or two off the camera's rhythm. |

Earlier versions of the probe read these facts with `ffprobe`. Two things are lost with it:

- **Audio the driver does not read.** The driver reads G.711 and AAC. A stream with another audio codec shows `none the driver reads`, where `ffprobe` named the codec.
- **Video the driver does not read.** The driver reads H.264 and H.265. Any other video stream shows `could not probe: the built-in driver cannot read this stream`. Bullseye could not record such a stream either.

Three facts are still reported but are worked out differently:

- **Frame rate** is counted from the frames received. `ffprobe` reported the rate the stream announces.
- **B-frames** shows `yes` only when frames did arrive out of display order during the watch. A stream that allows B-frames and sends none shows `none`.
- **Profile** names are the common ones. A rare variant of an H.264 profile is shown under the name of its base profile.

A fact that could not be worked out shows as `not read` or `not measured`. The last column shows `cannot tell` when the answer to the keyframe request could not be judged: because the usual interval is shorter than 20 frames, or because fewer than two keyframes arrived before the request, so the interval is not known.

### Things to know

- **HTTPS certificates are not checked.** Cameras that offer ONVIF over HTTPS use self-signed certificates, and the probe accepts any certificate. Use it only on a network you trust.
- **The probe asks each stream for one keyframe.** That is its only request that is not a read.
- **A JPEG snapshot profile is listed and not opened.** Some cameras list one next to their video profiles.
- **A stream is opened at the camera's own host.** Some cameras put another host into the stream address they report; the probe keeps the path and the port and uses the host it already reached.
- **After one rejected stream login the camera's other streams are not opened.** Cameras lock an account that is tried too often.
- **What a camera offers is not always what it does.** See [Camera notes](./camera-notes.md).
