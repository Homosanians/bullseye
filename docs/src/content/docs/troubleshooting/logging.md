---
title: Logging
---

The recorder's log is the first place to look when something is wrong. This page says where the log goes, how to read a line, how to get more detail about one component or one camera, and what is kept out of the log.

## Where the log goes

Each process writes its log to standard output, as plain text, one line per message: that is the container's log.

On the server (the image, or any process started with `--serve`), each process also writes the same lines, chosen by the same [log rules](#log-rules), to its own file in the `logs` folder of the data folder (`/data/logs` in the image):

| File | Written by |
| --- | --- |
| `control.jsonl` | The control plane. |
| `media.jsonl` | The media core. |
| `ai.jsonl` | The AI host, while it runs. |
| `supervisor.jsonl` | The supervisor that starts the three: its own lines, and each start and each end of a process, with the exit code and what it means. |

The recorder started on its own with a configuration file writes no file. To keep its log, redirect the output or let whatever runs the recorder collect it.

Configuration problems found at start are different: they are printed to standard error, and the process exits with code 2.

### A line in the file

Each line of a file is one JSON object:

```json
{"t":"2026-12-09T13:05:09.412Z","l":"INFO","c":"Bullseye.Media.Ingest.Rtsp","e":600417045,"mt":"First keyframe after {Milliseconds} ms","m":"First keyframe after 380 ms","p":{"Milliseconds":380,"Camera":"gate","Stream":"main"}}
```

| Key | Meaning |
| --- | --- |
| `t` | The date and time in UTC, to the millisecond. |
| `l` | The level, with the labels of the table below. |
| `c` | The category: the component that wrote the line. |
| `e` | The event id of the message. Left out when it has none. |
| `mt` | The message before the values were put in. Left out when there is none. Lines with the same `mt` are the same message. |
| `m` | The message, as on standard output. |
| `p` | The values of the message by name, and the camera and the stream the line is about. Numbers and true or false are JSON numbers and booleans; everything else is text. |
| `x` | The exception, on a line that has one: `type`, and `text` with its stack. |

The supervisor's lines have `t`, `l`, `c` (`Bullseye.Supervisor`), `m` and `p`. When it starts a process, `p` holds `Host` (`control`, `media` or `ai`), `Event` (`start`) and `Pid`. When a process ends, `p` holds `Host`, `Event` (`end`), `ExitCode` and `Meaning`, what the exit code means. Its other lines have an empty `p`.

A process that ends on an exception nothing caught writes one last Critical line with the exception, and waits up to a second for it to reach the file.

A process never waits for its file. When writing falls behind by 8,192 lines, the newest are dropped, and a line written after them says `Dropped N log lines`. While the disk refuses to write, the lines wait and are tried again.

### How long the files are kept

- **Each process's file** is moved aside at 10 MB: `control.jsonl` becomes `control.1.jsonl`, the older ones move up one number, and at most five files are kept per process, `control.jsonl` to `control.4.jsonl`, 50 MB in all. Then the oldest goes.
- **The supervisor's file** is moved to `supervisor.1.jsonl` at 10 MB, which replaces the one before. So it keeps two.
- **Once an hour** the control plane deletes the moved-aside files (`control.1.jsonl` and the like, `supervisor.1.jsonl` too) last written longer ago than **Server log days** (`logs.host_days`; 7 days by default, 1 to 30), under **Settings › System › Logs**.
- **The file being written** (`control.jsonl` and the like) is never deleted, whatever its age. It is only moved aside.
- **Nothing else** in the `logs` folder is touched, nor any folder in it but `crash`.

### Crash reports

When a process crashes in the runtime itself, the runtime writes two files to `logs/crash` before the process ends: a crash report (`….crash.json`, the threads' stacks and the exception) and a small dump (`….dmp`, the stacks without the memory). Both are named after the program, the process id and the time. The supervisor then starts the process again.

The control plane keeps only the newest dump; the others are deleted at the next hourly run. Crash reports are deleted like the moved-aside files, after **Server log days**.

### Where the files go

The files stay on the server. Bullseye sends them nowhere; they leave the server only when an admin takes them off it. What the log keeps out (below) is kept out of the files too. Read a file before you share it: it shows your cameras' names and addresses.

## Reading a line

```text
13:05:09.412 INFO Bullseye.Media.Ingest.Rtsp: First keyframe after 380 ms {Camera=gate, Stream=main}
```

| Part | Meaning |
| --- | --- |
| `13:05:09.412` | The time of day, in UTC. There is no date. |
| `INFO` | The level. See the table below. |
| `Bullseye.Media.Ingest.Rtsp` | The category: the component that wrote the line. |
| The text after the colon | The message. |
| `{Camera=gate, Stream=main}` | The camera and the stream the line is about, on lines written while receiving a stream. |

| Label | Level |
| --- | --- |
| `TRCE` | Trace |
| `DBUG` | Debug |
| `INFO` | Information |
| `WARN` | Warning |
| `FAIL` | Error |
| `CRIT` | Critical |

The recorder's own categories:

| Category | Component |
| --- | --- |
| `Bullseye.Media.Host` | The recorder process: start, stop, the status lines, the writing thread. |
| `Bullseye.Media.Ingest.Rtsp` | Connecting to cameras and receiving their streams. |
| `Bullseye.Media.Recording` | Cutting streams into segments and storing them. |

Categories that start with `Microsoft` come from the .NET hosting library.

## The status line

When it starts, then once a minute, and once more when it stops, the recorder writes one Information line per stream:

```text
13:06:00.004 INFO Bullseye.Media.Host: gate/main: Receiving; 1500 frames received, 1475 written, 0 dropped, 1 segments completed, 0 storage failures, 0 reconnects; process working set 86 MB
```

| Field | Meaning |
| --- | --- |
| State | `Connecting`, `Receiving`, `Reconnecting` or `Stopped`. |
| Frames received | Video frames taken in since the recorder started, counted from the first keyframe of each connection. Frames that arrive before that keyframe are dropped earlier and are in neither this count nor the dropped count. |
| Frames written | Frames that are in a file. |
| Frames dropped | Received frames that are in no file: after a break until the next keyframe, when the disk was too slow, or when storing failed. |
| Segments completed | Segment files finished. |
| Storage failures | Times that writing to the disk failed. |
| Reconnects | Connections to the camera after the first one. |
| Working set | The memory of the whole recorder process, the same figure on every line. |

Frames written lags behind frames received by up to one group of pictures, because a group is written when the next keyframe arrives. A steadily growing "dropped" count is the thing to look into.

## Log rules

The `logging` section of the [configuration](../configuration/index.md#logging) sets how much is logged. There are three kinds of rule.

```json
"logging": {
  "default": "Information",
  "categories": {
    "Microsoft": "Warning",
    "Bullseye.Media.Ingest": "Debug"
  },
  "cameras": {
    "gate": "Trace"
  }
}
```

| Rule | Applies to |
| --- | --- |
| `default` | Every line that no other rule covers. `Information` when left out. |
| `categories` | Lines whose category starts with the given text. `Bullseye.Media.Ingest` covers `Bullseye.Media.Ingest.Rtsp`. |
| `cameras` | Lines about the camera with that id, from any component. |

A line is written when its level is at or above the minimum that applies to it. The level names are `Trace`, `Debug`, `Information`, `Warning`, `Error`, `Critical` and `None`; `None` silences the lines it covers.

When several rules match a line, the most specific one wins:

1. A camera rule beats a category rule.
2. Between two category rules, the longer prefix wins.
3. The default applies only when nothing else matches.

With the example above:

| Line | Minimum level | Why |
| --- | --- | --- |
| An ingest line about camera `gate` | Trace | The camera rule beats the category rule. |
| An ingest line about another camera | Debug | The category rule. |
| A recorder line about another camera | Information | The default. |
| A line from the .NET hosting library | Warning | The `Microsoft` category rule. |

A camera rule can also make one camera quieter: `"gate": "Error"` hides that camera's warnings while the others keep theirs.

The rules are read when the recorder starts. To change them, edit the file and restart the recorder.

## What is kept out of the log

Camera logins must not end up in a log. Three things work together.

**Logins are not in the configuration.** The file names environment variables, and an address that carries a login is refused at start. So a password is not in the address the recorder logs. See [Credentials](../configuration/index.md#credentials).

**The log shows only whether a login is used.** For each stream the recorder logs `login none` or `login given`, never the user name or the password. Messages about a bad configuration never repeat an address.

**Addresses are redacted before they are logged.** This matters for addresses that come from elsewhere, such as from a camera's own reply:

- The user name and password in front of the host are removed.
- The value of a parameter that is named like a secret is replaced with `***`, in the path, the query and the fragment. This covers names such as `password`, `passwd`, `pwd`, `pass`, `secret`, `token`, `key`, `auth` and `apikey`, in any letter case, and names that contain them as a word, such as `user_password` or `accessToken`.
- When a secret was masked, the value of `user`, `username` or `usr` in the same text is masked too.

:::caution[Redaction is best effort]

The redactor guesses where a secret's value ends, and it cannot know every name a camera might use. It leans toward masking too much. Do not treat it as a guarantee: read a log before you post it publicly, and remember that it shows the addresses of your cameras.

:::

## Messages you may see

| Message begins | Level | What it means | What to do |
| --- | --- | --- | --- |
| `Camera ... has no login` | Error | The user variable named by `credentialsEnv` is not set. The streams are tried without a login. | Set the variable and restart. |
| `The camera rejected the login` | Warning | Wrong user name or password, or the camera asks for a login and none is configured. | Fix the login and restart. The stream is not tried again until then. |
| `... stopped for good and is not recorded until the media core is restarted` | Error | The stream ended in a way that retrying would not fix. The line gives the reason. | Fix the cause and restart. |
| `Session ended: Timeout` | Warning | Either the camera did not answer the connection attempt within 10 seconds, or the stream played and no video arrived for `silenceSeconds`. The rest of the line says which. The recorder reconnects. | No answer to the connection: check the address and the network; `silenceSeconds` does not help. No video on a stream with rare keyframes: raise `silenceSeconds`. |
| `Session ended: Refused` | Warning | The camera could not be reached, or answered with an error. The recorder reconnects. | Check the address and the network. |
| `Session ended: ClosedByCamera` | Warning | The camera closed the connection or said goodbye, or a request could not be sent because the connection was gone. The recorder reconnects. | If it repeats, look at the camera and the network between it and the recorder. |
| `Session ended: Unusable` | Warning | The camera's answer could not be used: for example no H.264 or H.265 track, or an `rtsps://` address. | Check the address and the stream's codec. |
| `The session ended with no keyframe` | Warning | The stream connected and never sent a keyframe in time. | Raise `silenceSeconds`, or shorten the keyframe interval on the camera. |
| `What the session that got no keyframe threw away` | Warning | Follows the line above: the frames thrown away by reason, and the packets dropped. When frames were thrown away, the keyframes may have come and been lost on the way. | The reason names what to look at: a fragment without a start, a unit that holds a start code, unknown parameter sets. A camera sending no keyframe shows "no frame thrown away". Fragments without a start also give the header bytes of the first one and of the packet before it, which tell how the camera split its units. An H.265 camera that sends the beginning of a long unit as a single packet and the rest as fragments with no start is read as it is: those fragments carry the unit on and are not thrown away. So do later fragments that give their type one bit up, as a unit header has it (header bytes such as `62 01 26` after `62 01 93`): some H.265 cameras write it so. |
| `The disk is too slow for` | Warning | The write queues are full and this stream gives way: its frames are dropped until a keyframe fits. One line when the drop begins, one with the number of frames when it ends; at most one drop per stream per minute is logged. | See [When the disk is slow](../recording/index.md#when-the-disk-is-slow). |
| `is larger than the write-queue budget` | Error | The write-queue budget is set too small for this stream's frames. | Raise `storage.write_queue_budget_bytes` to at least the figure in the line. |
| `Storing a segment ... failed` | Error | A write failed: disk full, read-only volume or another error. | Check the disk. Recording resumes by itself. |
| `The recording of ... breaks here` | Warning | A break in the stream's time. The file ends and a new one starts at the next keyframe. | Occasional breaks are normal. Frequent ones point at the camera or the network. |
| `Start: ... in ... ms` | Information | How long one step of the media core's start took: building the host, opening the segment index, making the core from the saved configuration. | A step of seconds on every start: report it with the line. |
| `Start: listening and recording` | Information | The media core listens and records; the time since the process began, and how much of it the runtime took before the program ran. | Nothing. Tens of seconds point at the runtime or a slow disk; compare with the steps above. |
| `Looked for partial files across the volume` | Information | After the start, beside the recording, the whole recordings location was listed for partial files a crash left. Its time grows with the archive. | Nothing. |
| `Recovered the volume` | Information | Partial files from a crash were renamed or removed, beside the recording, just after the start. | Nothing. |
| `The partial file ... could not be recovered` | Warning | A partial file was left as it is. | Look at the file by hand. |

For more detail about one camera, give it a camera rule at `Debug`. At that level the ingest component logs each answer from the camera, the login scheme it chose, the keep-alives it sent and the packets it dropped.
