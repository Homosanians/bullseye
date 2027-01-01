---
title: Measuring faces on your cameras
---

[Face recognition](../faces.md) has a gate: a list of things that must hold on real cameras before it is called ready. Two scripts under `tools/gate/` measure them:

- `check-1h.sh` runs every gate line that needs no camera on your own machine, and says PASS or FAIL for each.
- `measure-1h.sh` reads the figures from your server: face sizes, how people were named, the cost of a face job, the queue's delay, and the false-name rate.

Every command on this page only reads from your server, except [the timed rows](#5-the-timed-rows-changes-a-setting). That step switches a setting off and puts it back, and asks before it starts.

## What the scripts never print

The scripts print camera ids, counts, sizes and times. They never print:

- a person's name or id;
- a face picture, box, landmark or vector;
- a plate;
- a camera's name or address;
- your user name or password.

Everything they print or save also passes through a scrub that replaces RTSP URLs, `user:password@`, IP addresses, your server's host name and your admin's name and password. You can paste the results anywhere.

The logs database names people in its events, so the `day` step streams it out of the container into Python's memory on your machine and reads it there. It is never written to a file. Its queries read single keys and counts. While it reads, it takes about twice the database's size in memory on your machine.

Results are saved in a folder of your checkout that git ignores, one per run and step; the script prints where. Set `BULLSEYE_GATE_OUT` to save them elsewhere.

## What you need

- A checkout of this repository, and a shell with `bash` and `curl`. On Windows, use Git Bash.
- Python 3.11 or later, for the `day` step.
- The .NET SDK, for the dry check and the bench.
- An admin account on your server. The `quality` step needs a user who manages faces; admins do.
- A way to reach the server's Docker from your machine, for `day` and `rows`. This can be `docker` itself, or `ssh` to the server.
- Face recognition running on your server. The faces module is no longer marked `comingLater`, so it can be switched on. Its face model files must be downloaded first from the catalogue in **Settings › Intelligence › Model library** (no upload is needed; body re-ID stays an upload and is optional); until then Bullseye reports it as **Needs models** once switched on, and runs no face job.

Set these in the shell first. The address and names are examples.

```bash
export BULLSEYE_URL=https://192.0.2.10
export BULLSEYE_USER=admin
read -rs BULLSEYE_PASSWORD && export BULLSEYE_PASSWORD   # typed, never on a command line
export BULLSEYE_CACERT=$HOME/bullseye-ca.pem
export BULLSEYE_DOCKER="ssh admin@192.0.2.10 docker"     # or just "docker" on the server itself
```

The scripts check your server's certificate. Open `https://192.0.2.10/api/v1/network/ca.pem` in a browser, save `bullseye-ca.pem` in your home folder, and [compare its fingerprint](../api.md#when-the-certificate-is-refused). Nobody has to be signed in.

`BULLSEYE_CONTAINER` names the container if it is not `bullseye`. `BULLSEYE_LOGS_DB` names the logs database in it if it is not `/data/logs.sqlite`.

## The steps

Run them from the repository root. Steps 1 and 4 need no server. Steps 2 and 3 only read. Step 5 changes a setting and asks first.

### 1. The dry check

```bash
bash tools/gate/check-1h.sh
```

It builds the unit tests once, then runs each gate line's tests against the fake face family. The fake family is the real face pipeline with a fake detector, embedder and body re-ID model, so no real face is involved. It prints a table you can paste. The last line says `OWNER` until the faces manifest holds your measured budget (step 3).

### 2. Match quality

```bash
bash tools/gate/measure-1h.sh quality
```

The labelled set is the matches you marked right or wrong on the Faces screen. This step prints:

- how many matches you reviewed and how many you marked wrong;
- the false-name rate, with its one-sided 95 % upper bound;
- how many of the 30 reviews a calibrated threshold needs;
- whether the threshold is calibrated, and the threshold now and proposed.

With few reviews the upper bound is wide. For example, 0 wrong out of 40 still allows up to 7.2 %. Review more matches to narrow it.

### 3. A day of faces

Leave face recognition on for at least a day, as you normally run it. Then run:

```bash
bash tools/gate/measure-1h.sh day            # the last day
bash tools/gate/measure-1h.sh day --days 7   # the last week, for a quiet camera
```

It prints:

| Section | What it shows |
| --- | --- |
| The module's day | CPU and accelerator seconds a minute, memory while the models are loaded, job times, face jobs in the day, CPU seconds per job, and the face jobs waiting now. Always the last 24 hours. |
| Face sizes by camera | Face heights in main-stream pixels: p10, p50 and p90, the share in each band (under 32, 32 to 39, 40 to 59, 60 to 79, 80 and more), and the share at or above the camera's minimum face size. |
| Outcomes by camera | Tracks with a face: named by face or by face crops + body, called high or likely, suggested, unknown. |
| Face jobs by camera | The tier-2 seconds per face job, the share of crops checked by body and how many linked, and the same split into hours with and without the middle tier. |
| Time to the first face | From a track's start to its first face stored, p50 and p95. This includes the wait for the track's best moments and the queue. |

The face jobs table divides each camera hour's tier-2 seconds by the jobs that stored a face. A job that found no face adds seconds but no job, so read these figures as upper bounds. They are wall and accelerator seconds: Bullseye counts CPU time for the whole module, not per job, so CPU seconds per job is one figure for all cameras. Memory is the module's too, all its models together. The split with and without the middle tier needs a camera of each kind. With `faces.middle_tier` at auto, the default, the middle tier is on for cameras whose main stream is 4 MP or less, when the body re-ID model is installed.

The step also writes `budget.json`, the faces module's budget with `measured: true`. Copy it over the `budget` block of `src/Bullseye.Control.Host/Modules/manifests/faces.json` in a pull request.

### 4. The gallery bench

```bash
bash tools/gate/measure-1h.sh bench
```

This runs on your machine, not on the server. It times how long Bullseye takes to read the gallery of enrolled people again after a change, and to match one face against it, at 100, 500 and 1,000 people with five samples each. The figures are your machine's; the CPU is printed beside them.

### 5. The timed rows (changes a setting)

This step is optional. It measures what face recognition costs each process, by turning it off on some cameras for a while:

```bash
bash tools/gate/measure-1h.sh rows --cameras <id>,<id>
```

- **as set** times the three processes with face recognition as you set it.
- **off** switches face recognition off on those of the named cameras where it is on, times them again, then puts it back.

Each row runs 3 times for 10 minutes, after a 3-minute wait. Change this with `--runs`, `--seconds` and `--settle`. Camera ids are the first column of the `day` tables, or in `GET /api/v1/devices`.

What it changes, and what it never does:

- It only changes `analysis.face_recognition` on the cameras you name, and only switches it off. It never switches face recognition on, because that would start storing faces.
- It shows the cameras it will switch and asks you to type `yes`. With no terminal to ask, it refuses unless you add `--yes`. `--rows as-set` alone changes nothing, so it asks nothing.
- It refuses `--cameras all`, and a camera whose setting comes from a mode.
- It changes nothing while Bullseye says face recognition is not available (its models are missing, or a build marks it coming later), because Bullseye would then refuse to switch it back on.
- Switched off, a camera keeps the faces it stored. The face retentions do not depend on the switch.
- Switching face recognition off drops the face jobs waiting in the queue. So it refuses to start while any are waiting, unless you add `--drop-backlog`.
- It puts the setting back at the end of the off row, on an error, and on Ctrl+C. A value the camera held is written back; one it inherited is inherited again. If a setting cannot be put back, the script names it, keeps the list in its results folder, and exits with code 3. Set those settings by hand.

## The gate lines and how each is measured

| Gate line | How it is measured |
| --- | --- |
| An enrolled person is named on your eye-level camera, with the method and the confidence shown | Dry check line 1. On your cameras: enrol yourself, walk past the eye-level camera, and check that the Faces screen names you with "face" and a confidence word. `day` counts it under that camera in Outcomes. |
| On a 2 or 4 MP camera the middle tier names or suggests, with its method shown | Dry check line 2. On your cameras: walk past a 2 or 4 MP camera. `day` counts names and suggestions by face crops + body under it, and Face jobs shows its crops checked by body. |
| A newly adopted camera takes face recognition from the global setting: off unless it is on for all cameras | Dry check line 3. On your server: adopt a camera, then open its detection settings. |
| Deleting a person removes all their data, and the audit log shows it | Dry check line 4. On your server: enrol a test person, delete them, and check the audit log. This deletes data, so no script does it for you. |
| Memory and CPU per feature recorded | `day` (the module's figures and `budget.json`), `rows` (each process with faces as set and off), `bench` (the gallery). Dry check line 5 passes once `budget.json` is in `faces.json`. |
