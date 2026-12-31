---
title: Installation
---

Bullseye ships as one container image, `ghcr.io/homosanians/bullseye`, for x86-64 and 64-bit ARM
Linux. Each release's ARM image is checked to start on an ARM machine, but not tested on ARM servers yet. You
need Docker with Compose, and a disk for the recordings.

## Install with the script

On a Linux server with Docker and Compose, one script does the steps under [Start it](#start-it)
for you.

```bash
curl -fsSL https://github.com/Homosanians/bullseye/releases/latest/download/install.sh | sudo bash
```

`releases/latest` is the newest **stable** release. A [staging build](./updating.md#channels-and-tags) is
never `latest`: take the script from that build's own release, and name the build. The [Releases page](https://github.com/Homosanians/bullseye/releases) lists the newest
ten; put its version in place of `X.Y.Z-staging.N`:

```bash
curl -fsSL https://github.com/Homosanians/bullseye/releases/download/vX.Y.Z-staging.N/install.sh | sudo bash -s -- --version X.Y.Z-staging.N
```

If you would rather read a script before you run it, download it, check it, then run it. The
`cosign` line checks that `SHA256SUMS` was signed by this repository's release workflow. Every
release from 0.1.0 (the first public one) on is signed, so for those a missing or failing signature
means: do not install it.

```bash
curl -fsSLO https://github.com/Homosanians/bullseye/releases/latest/download/install.sh
curl -fsSLO https://github.com/Homosanians/bullseye/releases/latest/download/SHA256SUMS
curl -fsSLO https://github.com/Homosanians/bullseye/releases/latest/download/SHA256SUMS.sigstore.json
cosign verify-blob --bundle SHA256SUMS.sigstore.json \
  --certificate-oidc-issuer https://token.actions.githubusercontent.com \
  --certificate-identity-regexp '^https://github\.com/Homosanians/bullseye/\.github/workflows/publish\.yml@refs/tags/v' \
  SHA256SUMS
sha256sum --check --ignore-missing SHA256SUMS
less install.sh
sudo bash install.sh
```

What it does, in order:

1. It checks the server: Linux on x86-64 or 64-bit ARM, Docker reachable, Compose 2.17 or newer.
   It runs as root (through `sudo`) or as a user in the `docker` group, and refuses anyone else.
2. It stops, changing nothing, if Bullseye is already on the server: a `.env` in the folder, or
   Bullseye's volumes or containers from an install in another folder. With a `.env` in the folder
   it says how to update instead and exits without an error, so running it twice is safe.
3. It picks the release: the newest stable one unless you name one. `.env` always gets the exact
   version, such as `0.1.0`, never `latest`, so the release changes only when you change it.
   A staging build is never `latest`: install one by its name, `--version X.Y.Z-staging.N`.
   `--channel staging` with a stable version is refused.
4. It downloads the release's `SHA256SUMS` and its signature `SHA256SUMS.sigstore.json`.
   - **0.1.0 and every later release**, prereleases such as `0.1.0-rc.1` included, must be signed: `cosign verify-blob` checks that this
     repository's release workflow (`publish.yml` on a version tag) signed `SHA256SUMS`, before
     any other file is read. It needs `cosign` on the server; without it the script stops and
     says to install it. A missing signature, one that could not be downloaded, or one that does
     not verify stops the install: removing the signature never makes a signed release pass as
     an unsigned one.
   - **A release before 0.1.0** (published while the repository was private) has no signature.
     Only when GitHub answers that it is not there (404) does the script say the release is not
     signed and go on with the checksums alone; any other failure stops it.
5. It downloads `docker-compose.yml`, `env.example` and `release.json` and checks each against
   `SHA256SUMS`. It also checks that they name the release you asked for and compose contract 1
   (see [The compose contract](./updating.md#the-compose-contract)). Any mismatch stops it before
   it writes anything.
6. For a signed release, `cosign verify` then checks the image's signature, by the digest
   `release.json` names; a failure stops the install. It then pulls the image and checks that it
   is that digest.
7. It writes the folder (`/opt/bullseye` unless you pass `--dir`): the compose file as released,
   and `.env` from the release's template, readable by its owner alone (mode 600). It fills in:
   - `BULLSEYE_VERSION`;
   - `TZ`, the server's time zone;
   - `BULLSEYE_CERT_ADDRESSES`, the server's private address on its default route, which it asks
     you to confirm. It leaves the address out when it finds no private one.

   It sets no admin password, so the first page asks for the [setup code](#the-setup-code).
8. It asks whether to turn on the updater, which installs new releases for you. The updater
   holds the Docker socket, which gives it full control of Docker on the server, so the default
   is no. It asks only for a release that has the updater, and then pulls the updater's image too,
   checked as the image is. [Updating](./updating.md#the-updater) says what the updater does.
9. On an x86-64 server with a GPU, it offers the release's GPU image (chosen before the image is
   pulled): the `-cuda` image for an NVIDIA GPU when Docker has the NVIDIA Container Toolkit, the
   `-openvino` image for an Intel GPU. It then writes `BULLSEYE_VARIANT` into `.env` and turns on
   the GPU's block in the compose file (for Intel, with the render node's group). Without the
   toolkit, with another GPU, or with a release that has no image for it, it says why and installs
   the CPU image. [Hardware](./hardware.md#gpu-images) has the details.
10. It starts Bullseye with `docker compose up --detach` and prints the address to open and the
    command that shows the setup code.

What each check proves:
- **`SHA256SUMS`** shows that each downloaded file is the file the release's `SHA256SUMS` lists.
  On its own it proves nothing about who made them: anyone able to change the release's files
  could change `SHA256SUMS` too. A release before 0.1.0 has this check alone.
- **The signature of `SHA256SUMS`** (cosign, keyless, recorded in Sigstore's public log) shows that
  this repository's release workflow made that `SHA256SUMS`, so the files it lists are the
  release's. Every release from 0.1.0 on carries it.
- **The image's signature and digest** show that the image that runs is the one the release
  workflow built and that `release.json` names.

**`--skip-signature-check` turns tamper protection off.** With it, neither the release's files nor
its image are verified as this repository's own: anyone able to change the release could have
changed `SHA256SUMS`, the files and the image together, and the script would install them. Use it
only on a server where you cannot install cosign. The script prints a warning saying so.

| Option | What it does |
| --- | --- |
| `--dir <folder>` | The install folder, `/opt/bullseye` unless set: an absolute path without `.` or `..` parts. It must be empty or not exist yet |
| `--version <X.Y.Z>` | The release to install. `latest`, the default, is the newest stable release. A staging build is installed only by its name, `--version X.Y.Z-staging.N` |
| `--updater yes` or `no` | Answers the updater question |
| `--gpu auto`, `intel`, `nvidia` or `none` | Which GPU image to install. `auto`, the default, offers the one for the GPU it finds; `intel` or `nvidia` insists, and stops before writing anything when that GPU, its toolkit or its image is missing; `none` installs the CPU image. With `--yes` and `auto`, the GPU image is taken without asking (the NVIDIA one is about 3 GB larger) |
| `--address <IPv4>` | The server's address for its certificate, in place of the one it finds |
| `--skip-signature-check` | Turns tamper protection off: neither the files nor the image are verified. Only for a server where cosign cannot be installed |
| `--yes` | Asks nothing and takes the defaults. Needed where the script has no terminal to ask on |

Installed through `sudo`, `.env` belongs to root, and every `docker compose` command reads it, so
run them in the install folder with `sudo` too. The commands the script prints say so.

The script reads its answers from the terminal, never from what is piped into it. To pass
options through the one-liner, put them after `bash -s --`, for example
`... | sudo bash -s -- --yes --dir /srv/bullseye`; `... | bash -s -- --help` prints its help. Its exit code is 0 once installed or when
Bullseye was already there, 1 when a check failed, and 2 for an option or a machine it does not
support.

## Start it

1. Make a directory and put two files into it: `docker-compose.yml`, and the settings template
   saved as `.env`.
   - From a release's page on GitHub, they are `docker-compose.yml` and `env.example`, and the
     template already names that release (see [Release files](./updating.md#release-files)).
   - From the repository's `deploy/` folder, they are `docker-compose.yml` and `.env.example`. In
     `.env`, set `BULLSEYE_VERSION` to the release you want to run, such as `0.1.0`.

   `BULLSEYE_VERSION` is the release that runs, and it changes only when you change it. Without it,
   `docker compose` stops and says so.
2. In `.env`, set `BULLSEYE_ADMIN_PASSWORD` to a password of at least ten characters
   (`BULLSEYE_ADMIN_USER` is `admin` unless you change it).
   - If you leave the password empty, the web page asks for the first account and for a
     **setup code**, so that only someone who can read the server's log can make it. See
     [The setup code](#the-setup-code).
   - The variables are read on the first start only. **Remove `BULLSEYE_ADMIN_PASSWORD` from
     `.env` once the server has started**: kept there, it is your password in clear beside the
     installation, and changing it later changes nothing.
   - A password that is set but too short, or set without a user name, stops the start (exit code 2)
     rather than leaving the first-run screen open to anybody.
3. Run `docker compose up --detach`. `docker compose ps` shows the container as `healthy` once the
   web page answers.
4. Open `https://<address of the machine>/`. The browser warns about the certificate: the server made
   it itself. See [HTTPS and the certificate](#https-and-the-certificate) to trust it. Then sign in.

### The setup code

While the server has no account, it makes a one-time setup code at each start and prints it to its
log. The first-run page asks for it with the first account.

- Find it with `docker compose logs bullseye` in the directory of the compose file, or
  `docker logs <container>` with the name `docker compose ps` shows, in the line
  `First-run setup code: ABCD-EFGH-JKMN`. Case, spaces and dashes do not matter when you type it.
- A restart makes a new code; the old one stops working. Once the first account exists there is no
  code any more, and the page signs in instead.
- Wrong codes slow down further attempts from the same address, as wrong passwords do. Behind a proxy
  that is not declared in proxy mode, or a NAT shared with others, every client is that one address,
  so someone else's wrong tries can make you wait too. A restart of the server clears the wait (and
  makes a new code), or make the first account with the two admin variables instead.
- **Automation** that sets up a fresh server (tests, scripts) may set `BULLSEYE_SETUP_CODE` in `.env`
  to a code of its own. The log then says a preset code is in use and does not print it, and warns
  when it is shorter than 12 letters and digits. Leave it unset on a real installation.

Then add your cameras under **Devices › Add camera**.

## Where things are kept

| Volume | What | Notes |
| --- | --- | --- |
| `data` (`/data`) | The control plane's database, the settings, the event and audit logs (`logs.sqlite`), the keys, and the configuration the recorder last ran | Small. Back it up whole |
| `recordings` (`/recordings`) | The footage, as standard fragmented MP4 files, and their index | Put it on a big disk |

**The keys** are in `/data/keys`, which both processes in the container use:

- `control.key` seals the camera logins in the database. Without it, every camera login has to be
  entered again; the cameras without one keep recording with the login they last had.
- `media.key` seals `media-config.bin` (in `/data`), the configuration the recorder runs, so that
  after a restart it records before the control plane has connected. **The two belong together**:
  restore them together or not at all. A `media-config.bin` without its key cannot be opened, and
  the recorder waits for the control plane to send its configuration again, which costs a short
  wait and no footage.
- `media-ticket.key` signs the short-lived tickets the control plane hands the recorder for video.
- `interprocess.pfx` is the identity of the link between the two processes.
- `tls.pfx` is the server's own HTTPS certificate. The server makes a new one when it is lost.
- `local-ca.pfx` is the server's own certificate authority, which issues `tls.pfx` and which phones
  install to trust the server. **Losing it means every phone has to install the new CA again.**
- `push-vapid.key` signs the server's push notices. **Losing it signs out every push device**: each
  user has to turn push on again on each device.
- `share-link.key` signs the share links of cases. **Losing it breaks every share link**; new links
  work again.
- `plain-http.key` seals the cookies of browsers signed in over
  [plain HTTP](#plain-http-on-the-local-network), and is there only once that was used. Losing it
  signs those browsers out.
- `event-cursor.key` seals the marks that say how far a [program](./api.md#the-cursor) has read the
  events, and is there only once a program did. Losing it makes every such mark useless: each
  answers 410, and the programs read the list of events again.

`logs.sqlite` in `/data` holds the [event log and the audit log](./logs.md), and the faces Bullseye
has seen. Losing it breaks no feature: the server makes a new, empty one. The event history, the
audit log and those faces are lost, and footage that was kept longer for its events goes back to the
ordinary ages. One that is there and cannot be used (a newer release wrote it, or it is damaged) is
never replaced: it is kept as it is, and the logs are off until it is fixed (see
[the event log](./logs.md#how-long-they-are-kept)).

A `media.key`, `media-ticket.key` or `event-cursor.key` that is not a key any more (a bad restore, a
hand edit, a disk that filled up) is moved aside as `media.key.unusable-<milliseconds>` (the others
by their own names) and a new one is made; the log says so. Nothing is deleted.

**The recordings volume.** In `docker-compose.yml`, replace `recordings` under `volumes:` with a
host path such as `/mnt/video`, owned by user id 1654 (`sudo chown 1654:1654 /mnt/video`): the
container runs as that user, never as root. Keep other data off that volume. A host path for
`data` needs the same owner (`sudo chown 1654:1654 /srv/bullseye-data`). The layout of the
files is under [Recording and storage](./recording/index.md#where-files-go).

## Disk space

- Old footage is removed by age (30 days unless you change it), and the recordings never use more
  than the space limit (90 % of the volume unless you change it). Both are under **Settings**.
- **The volume is the filesystem that holds `/recordings`.** In the container (and on Linux) a
  folder or a bind mount of its own works as you expect. A recorder run from source on Windows
  judges the whole drive, and misses a volume mounted into a folder of it.
- **A reserve is always left free**: 1 GiB or 1 % of the volume, whichever is larger, for the index
  and anything else there.
- **If something else fills the volume completely**, the recorder's index may not open: the
  recorder exits with code 3, and retention cannot free space without the index. The supervisor
  starts it again every 30 seconds, to no avail. The way out: move the oldest day directories
  (`/recordings/<camera>/<stream>/<yyyy-MM-dd>`) off the volume, and the next start succeeds; the
  index notices the missing files by itself. See
  [When the disk fails or fills up](./recording/index.md#when-the-disk-fails-or-fills-up).

## Memory

The two processes are .NET programs and size themselves by the memory they are given. In a
container with a memory limit (`mem_limit`, `deploy.resources.limits.memory`), .NET sees 75 % of
that limit.

- **The recorder's write queues** (the frames waiting for the disk) share a budget of 1/16 of what
  .NET sees, and never less than 64 MiB. In a 256 MiB container that floor is about a third of the
  heap. Set `storage.write_queue_budget_bytes` under **Settings** to choose it yourself.
- **Live view** holds at most 256 MiB for the viewers together; a viewer that falls behind is ended
  first.
- The server is meant for a 4 GB machine; see [Hardware](./hardware.md).

## HTTPS and the certificate

Bullseye serves HTTPS on container port 8443 and redirects plain HTTP from 8080 to it, unless you
turn on [plain HTTP](#plain-http-on-the-local-network). The one exception is the address cameras
send their events to by Basic Notification, which the server answers over plain HTTP; see [Camera events](./camera-events.md#how-events-reach-the-server).

- **Ports.** The compose file maps 443 to 8443 and 80 to 8080. To publish other ports, set
  `BULLSEYE_HTTPS_PUBLISH` and `BULLSEYE_HTTP_PUBLISH` in `.env`; the compose file passes the HTTPS
  one on as `BULLSEYE_PUBLIC_HTTPS_PORT`, the port the redirect names. Run without this compose
  file, set `BULLSEYE_PUBLIC_HTTPS_PORT` yourself whenever HTTPS is not on 443.
- **The certificate.** On first start the server makes its own certificate authority (CA),
  `keys/local-ca.pfx`, and issues its HTTPS certificate, `keys/tls.pfx`, from it. The CA may issue
  only for private addresses and local names (ending in `.local`, `.lan`, `.home.arpa` or
  `.internal`, and `localhost`). The certificate names `localhost`, the names in
  `BULLSEYE_HOSTNAMES`, the addresses in `BULLSEYE_CERT_ADDRESSES`, and the server's own host name
  and IPv4 addresses, each when the CA may issue for it. In a container those own addresses are the
  container's, not the machine's (with `network_mode: host`, they are the machine's). A public name
  or address in either variable is left out, and the log warns: use a reverse proxy for it.
- **Trusting it** works only when the server is opened by a name or an address that is in it: list
  the local name in `BULLSEYE_HOSTNAMES`, or the machine's private LAN address in
  `BULLSEYE_CERT_ADDRESSES`. Opened any other way, the browser keeps warning. Install the CA once
  per device: open `/api/v1/network/ca.crt` on it and check the fingerprint, as
  [Notifications](./notifications.md#the-servers-own-certificate-authority) describes. A program
  that calls the API takes the same certificate as text, from `/api/v1/network/ca.pem`: see
  [When the certificate is refused](./api.md#when-the-certificate-is-refused).
- **A new name or address** in either variable makes a new certificate at the next start. The CA
  issues it, so a device that has the CA keeps trusting the server.
- **Renewal.** The certificate is valid 825 days and renewed only at a start, when fewer than 30
  days remain. A server that runs 795 days without a restart serves an expired certificate. To make
  a new certificate now, stop the server, delete `keys/tls.pfx` from the `data` volume, and start
  it. The CA is valid 10 years and never renewed by itself: **back up `keys/local-ca.pfx`**. A
  `tls.pfx` from a version before the CA is replaced at the first start, once.
- **Your own certificate.** Put it in a directory beside `docker-compose.yml`, say `certs/`, and
  uncomment the volume line `- ./certs:/certs:ro` in `docker-compose.yml`. Then set, in `.env`,
  `BULLSEYE_TLS_CERT=/certs/fullchain.pem` (the certificate first, then its chain) and
  `BULLSEYE_TLS_KEY=/certs/privkey.pem` (or put the key in the first file). The paths are inside
  the container, and the files must be readable by user id 1654. They are read at start: restart
  the server after renewing them. The log warns within 30 days of the end.
- With its own certificate the server sends no HSTS header. With yours (`BULLSEYE_TLS_CERT`) it does,
  so a browser that opened it by HTTPS once uses nothing else for a year, unless plain HTTP is on.
- `BULLSEYE_HTTPS_PORT` and `BULLSEYE_HTTP_PORT` (in `.env`) move the container's own ports;
  change the right-hand side of `ports:` in `docker-compose.yml` with them. A port that is taken
  stops the start with exit code 2, and the message says which.
- Every setting on this page goes in `.env`, and the compose file passes each one to the
  container. Two exceptions: `BULLSEYE_PUBLIC_HTTPS_PORT` is made from `BULLSEYE_HTTPS_PUBLISH`,
  and `BULLSEYE_KEY_DIR` is the image's own. A variable that is not listed under `environment:` in
  `docker-compose.yml` does not reach the container, whatever `.env` says.
- `BULLSEYE_PUSH_EXTRA_HOSTS` is **for tests only**. It adds `host:port` entries to the push
  services the server may send to, so that a test can stand in for one. Nothing in a real
  installation sets it, and the compose file does not pass it on.
- **Push notifications** need a certificate that each phone and browser trusts. See
  [Notifications › Push notifications](./notifications.md#push-notifications).

### Plain HTTP on the local network

For a device that cannot use the server's certificate, such as a wall tablet or a TV, the app can
open over plain HTTP too. It is off by default. Set `BULLSEYE_PLAIN_HTTP=1` in `.env`, run
`docker compose up --detach`, and open `http://<address of the machine>/` (with the port, when
`BULLSEYE_HTTP_PUBLISH` is not 80). HTTPS stays as it is, on its own port.

- **Nothing is protected on the way.** Anyone who can read the traffic on your network sees the
  password and the video. The sign-in page says so. To be rid of the browser's warning alone, trust
  the server's certificate instead (above).
- **Only private addresses are served:** `10.x`, `172.16.x` to `172.31.x`, `192.168.x`, `169.254.x`,
  the machine itself, and IPv6 `fc00::/7` and `fe80::/10`. Anyone else is sent to HTTPS. Do not
  forward the port from the internet all the same: where Docker or a router replaces the visitor's
  address with its own, a stranger looks like your network. On Docker's own (bridge) network that can
  happen to IPv6 visitors without any forwarding: there, block the port from the internet in the
  machine's firewall.
- **What needs HTTPS:** push notifications, Talk (the browser gives no microphone), and keeping a
  wall screen awake (set the device itself never to sleep). Fast
  playback and scrubbing show fewer pictures a second, as the browser's own decoder needs HTTPS too.
- **The two sign-ins are separate:** signed in over HTTPS, you sign in once more over HTTP, and the
  one over HTTP, if somebody copies it, does not open HTTPS. A copied password does, so use a user
  with few permissions on such a device. Losing `plain-http.key` in the key directory signs out the
  browsers signed in over HTTP, and nothing else.
- **Links made there are plain too:** an invite or a share link made while you use Bullseye over HTTP
  starts with `http://`, unless the [public address](./network.md#public-address) is set.
- **With your own certificate** (`BULLSEYE_TLS_CERT`), a browser that opened the server by its name
  over HTTPS goes on using HTTPS until it opens it over HTTPS once more with plain HTTP on.
- It cannot be used with `BULLSEYE_PROXY=1`.

## Names

The server answers only to names that cannot belong to someone else: its IP address, `localhost`, a
one-word name (`nvr`), a `.local` or `.home.arpa` name, and the names in `BULLSEYE_HOSTNAMES`
(comma-separated, for example `nvr.example.com,nvr.lan`).

- Opened by any other name, it answers "This server is not reached by that name" (400). This stops a
  web page elsewhere from reaching the server by pointing its own name at the server's address.
- **A name your router or DNS gives the server** (`nvr.lan`, `nvr.fritz.box`) and any public name
  must be listed.
- The first account can be made on the first-run screen through any accepted name, with the
  [setup code](#the-setup-code) from the server's log, or with the two admin variables.

## Signing in

Wrong passwords slow down further attempts from the same source (the client's address); a browser
in which the right password was typed before is counted on its own.

- **Behind Docker Desktop, rootless Docker, or a reverse proxy without proxy mode**, the server sees
  every client come from one address. They are then one source: one person's wrong guesses make
  everyone else wait too. On a Linux host with ordinary Docker the clients' own addresses are seen.
  Behind a proxy, use [proxy mode](#behind-a-reverse-proxy).
- **Scripts.** A script that changes things with the session cookie must send the server's own
  `Origin` (`Origin: https://<address of the server>`, with the port if it is not 443) or
  `Sec-Fetch-Site: same-origin`. Only a request without the cookie, such as signing in, may send
  neither. Any other `Origin` is refused (403), as a request from another web site would be.

## Cameras

- **A camera needs a private address**: in 10.0.0.0/8, 172.16.0.0/12, 192.168.0.0/16 or
  fc00::/7. The documentation ranges (192.0.2.0/24, 198.51.100.0/24, 203.0.113.0/24,
  2001:db8::/32), which lead nowhere, are allowed too, for the simulated cameras and the tests.
  The recorder connects to such addresses only, and judges the address again at every connection.
  - A camera on a link-local address (169.254.x.x, fe80::) needs a real address first: give it
    one in its own settings or in your router.
  - Public addresses, carrier-grade NAT (100.64.0.0/10) and port-forwarded cameras cannot be added
    in this version.
  - The wizard does not use `HTTP_PROXY` or `HTTPS_PROXY`: it talks to the cameras directly.
- **Finding cameras** uses WS-Discovery, which needs multicast on the cameras' LAN. A container on
  Docker's own network does not get it. Either add the cameras by their address (which also works
  across subnets), or give the container the machine's network: in `docker-compose.yml` add
  `network_mode: host`, remove `ports`, and set `BULLSEYE_HTTPS_PUBLISH=8443` in `.env`. The server
  then listens on 8443 and 8080 of the machine itself, and the link between its two processes on
  the machine's loopback port 7443 (see [How the image runs](#how-the-image-runs)).
  - If something on the machine already uses port 7443, the recorder cannot listen: it stops with
    exit code 2 again and again, the alert says the recorder does not answer, and nothing is
    recorded. Set `BULLSEYE_MEDIA_LISTEN=127.0.0.1:7444` and `BULLSEYE_MEDIA_URL=https://127.0.0.1:7444`
    in `.env`: always the two together, to the same port.
- A camera needs ONVIF switched on and an ONVIF user. A camera without ONVIF is added by its RTSP
  stream addresses.
- **Adding a camera** that was started and left is forgotten after 15 minutes; at most 32 are kept
  open, and the oldest goes first. At most four stream previews run at once.
- The wizard's log lines have the category `Bullseye.Control.Adoption`; see
  [Logging](./troubleshooting/logging.md).

## H.265 cameras

Bullseye records whatever a camera sends and shows it in the browser without converting it. A
browser plays H.265 only where the device decodes it in hardware: current Chrome, Edge and Safari
on most recent hardware. Where it cannot, the tile says so. Until transcoding arrives, use such a
browser or set the camera to H.264.

## Behind a reverse proxy

Set `BULLSEYE_PROXY=1`, and `BULLSEYE_TRUSTED_PROXIES` to the **proxy's own** address or a small
network, for example `192.0.2.1` or the subnet of the proxy's Docker network.

- **Do not publish 8080.** Remove `ports` from `docker-compose.yml` and put the server on the proxy's
  network (or use `expose:`). Anyone who reaches the plain port directly talks plain HTTP, and the
  password crosses the network in clear.
  - The server answers only the listed proxies and itself (the loopback, for the health check).
    Anyone else is told "Open Bullseye through its proxy" (403).
  - Never list the Docker bridge gateway of a published port: behind Docker's port mapping, LAN
    clients come from that address, and the server would take them for the proxy. `0.0.0.0/0` is
    refused; a network wider than /16 is warned of.
- The server then serves plain HTTP on 8080 only and makes no certificate. `BULLSEYE_TLS_CERT` and
  `BULLSEYE_CERT_ADDRESSES` are refused in this mode.
- List the public name in `BULLSEYE_HOSTNAMES`. Without it, only IP addresses and local names work,
  and the server warns at start.
- Set the **Public address** under **Settings › Network** to the proxy's address, so that share
  links and invites name it. See [Network](./network.md#public-address).
- Cameras that need Basic Notification for their events cannot use it in this mode. See
  [Camera events](./camera-events.md#how-events-reach-the-server).
- **The proxy must set** (not pass on from the client) `X-Forwarded-Host` with the port,
  `X-Forwarded-Proto` and `X-Forwarded-For`, and pass WebSocket upgrades through. In nginx:

  ```nginx
  proxy_set_header X-Forwarded-Host $http_host;  # not $host, which drops the port
  proxy_set_header X-Forwarded-Proto $scheme;
  proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
  proxy_http_version 1.1;
  proxy_set_header Upgrade $http_upgrade;
  proxy_set_header Connection "upgrade";
  ```

  Only the nearest proxy's entry in `X-Forwarded-For` is believed. A proxy that sends none makes
  all browsers one source to the sign-in throttle, and the server warns once.
- To serve under a path such as `https://example.org/bullseye/`, set `BULLSEYE_BASE_PATH=/bullseye`
  and have the proxy pass the path through unstripped, in the same letter case.
- **The way in without the proxy** (while it is down, say): set `BULLSEYE_PROXY=0` and restart. The
  server then serves its own HTTPS again; publish 8443 for the time.
- Behind a proxy **without** proxy mode, every client is one source to the sign-in throttle, and
  every change through a TLS proxy is refused (403), because the server sees `http` where the browser
  says `https`.

## How the image runs

- A small supervisor, `/app/supervisor.sh`, starts two processes and starts either one again when
  it ends, after a wait that grows from 1 to 30 seconds while it keeps ending at once:
  - **the recorder** (the media core), started as `Bullseye.Media.Host --serve`, at normal
    priority. It listens for the control plane on `127.0.0.1:7443` only (`BULLSEYE_MEDIA_LISTEN`;
    an address off the loopback stops its start);
  - **the control plane**, the web app and its API, at a lower priority. It reaches the recorder
    at `BULLSEYE_MEDIA_URL` (`https://127.0.0.1:7443`).
- The two speak mutual TLS with one identity, which both find in `BULLSEYE_KEY_DIR` (`/data/keys`):
  the two must always be given the same key directory.
- The control plane can stop and start again without the recorder noticing; the recording goes on.
- The AI host listens for the control plane on a socket file, `/data/run/ai.sock` by default
  (`BULLSEYE_AI_SOCKET`). When an AI host was killed and left the file behind, the next start
  removes it; a socket another process still listens on, or anything there that is not a socket,
  is left alone, and the AI host does not start (exit code 2, with the reason). The recorder treats
  its analysis feed socket, `/data/run/media-feed.sock` (`BULLSEYE_MEDIA_FEED_SOCKET`), the same way,
  except that a path it cannot use costs only the analysis feed: the recorder starts, records, and
  gives the reason in its status.
- **On stop** (`docker compose stop`, or a `SIGTERM`), the supervisor asks its processes to stop
  one after another: the AI host when it runs, the control plane, then the recorder, which completes
  its open segments (within 9 seconds). An AI host that still runs after about 5 seconds, or a
  control plane after about 12, is ended by force and named in the log, so that Docker does not have
  to kill the whole container. The recorder is asked to stop after 11 seconds at the latest and is
  never ended by the supervisor. The compose file gives the whole stop 30 seconds. Run without the
  compose file, `docker run` needs `--init` (the supervisor reaps only its own children) and
  `--stop-timeout 30`.
- **The health check** runs every 2 minutes (every 5 seconds while the server starts): each check
  starts a small .NET process, which a small server should not pay for often.
- **What it checks:** it asks the control plane, on the loopback, `GET /api/v1/health/ready`. It is
  healthy whenever the control plane answers. The answer also says whether the recorder answers
  (`"mediaCore":"answers"` or `"away"`), but a recorder that is away does not make the container
  unhealthy: a tool that restarts unhealthy containers would stop the recording too. The web app's
  health indicator says what is wrong instead.
- **The update check is stricter.** An update is not counted as done because Docker says healthy:
  `--update-check verify` also needs the recorder to answer, run the database's configuration, and
  record again on every camera that recorded before. `--update-check preflight` refuses, before
  anything stops, an update that would break the install. See
  [The update check](./updating.md#the-update-check).
- **Keep ICU.** The image is the full ASP.NET runtime image with the ICU libraries. The account
  store needs them to compare user names, and refuses to start without them; do not rebuild the
  image as globalization-invariant or on a chiseled base.

## Updating

Set the new release in `BULLSEYE_VERSION` in `.env`, then run
`docker compose pull && docker compose up --detach`. Recording stops for the seconds the container
restarts. [Updating](./updating.md) has the rest: which version runs, the tags and channels, the
release files and their signature, backups, going back to an earlier release, and updating without
internet access. Automatic updates are off by default: the release changes only when you change it.

## Troubleshooting

**Exit codes.** The supervisor's log line says which process ended and with what code. The control
plane uses 0, 1 and 2 itself; 3 is the recorder's alone. The container itself exits 0 only when both
stopped in order.

| Code | Meaning |
| --- | --- |
| 0 | Stopped in order. |
| 1 | Stopped, but not cleanly. The recorder: it could not complete everything in time, and footage at the end may be missing. The control plane: a part of it did not stop in time, and the log says so; no footage is affected. |
| 2 | Could not start: a setting, a port that is taken, a key directory that cannot be written. The reason is printed just before. |
| 3 | The recorder's segment index cannot be used (nothing was recorded). The reason is printed just before; a full disk is the usual one, see [Disk space](#disk-space). |
| 134 | Crashed. The error is printed just before. |
| 137 | Ended by force. On a stop the log says which process did not stop in time; without such a line, Docker or the system ended it (out of memory, for one). |

When the recorder, the control plane or the AI host crashes, it writes no copy of its memory. Version
0.1.0 and earlier could leave such copies in the data directory, as files named `core.` and a number,
hundreds of megabytes each. They can hold passwords. Bullseye does not use them: delete them, and do
not share them.

**Alerts about the recorder's own state.** The health indicator in the top bar lists what is
wrong. Five of its kinds need a word here:

- `index-incomplete`: the recorder cannot read the whole recordings location (a directory it may
  not enter, say), so its index does not account for everything there. Give user id 1654 access
  to the whole volume.
- `index-row-invalid`: an entry of the recordings index makes no sense; the footage it concerns is
  not deleted. Stopping the server and deleting `index.sqlite` from the recordings volume makes the
  index again from the files.
- `analysis-feed-unavailable` ("Detection can't receive video"): recording goes on, but the recorder
  cannot pass video to detection. Its message says which of two things is wrong. Either the folder
  `/data/run` in the data volume can be reached by other users (make it the container user's alone,
  `chmod 700`) or does not take a socket (the data volume is on a network share: move it to a local
  disk). Or the key file `ai-host.key` in `/data/keys` is damaged: remove it, and detection makes a
  new one the next time it starts.
- `retention-short-history`: an information alert, under the automatic (by space) retention. The
  low quality recording history of a camera, at the rate it writes, is under a day; it clears
  above a day and a half. The disk is small for the cameras: add disk space, lower the cameras'
  bitrate, or move the slider in Settings toward longer history.
- `camera-clock-rate-corrected`: an information alert naming a camera whose media clock runs at the
  wrong rate. Cheap firmware often stamps video as if time passed at half the speed (or twice the
  speed) of real time; footage would then be stored as holes, play back too fast, and live view would
  never catch up. The recorder measures the rate over the first minute or two and, when it is steadily
  more than 2 % off, scales the camera's timestamps by it, so a minute of real time is a minute of
  footage. The rate is only trusted when it is at least 10 % off, steadily, over a window of at least
  two minutes, so the first two or three minutes stay as they were recorded (a slow clock leaves one
  gap on the timeline, at the moment the correction starts; in that first stretch the frames' lengths
  in the files follow the camera's wrong clock, so it plays too fast, and it is not buffered until the
  rate is known because recording comes first). A camera whose clock runs fast was stamped ahead of the
  clock in that first stretch; time never steps back, so there is no overlap: the corrected footage
  goes on from where the time stood, 10 % slower than real time (a catch-up), until it has caught up with
  the clock, which takes about ten times as long as the time it was ahead (a camera that ran two minutes
  ahead takes about twenty minutes). The playback timeline shows footage in the future until then. A camera whose rate keeps changing has its frames
  stamped by the time they arrive instead. Nothing needs to be done; the alert clears when the camera's
  clock comes right. It shows on the camera's alerts only, and is not a problem with a length: the
  log keeps one information entry per camera and stream when the correction is first applied, and one
  more only if the rate later moves by 2 % or more or the frames come to be stamped by their arrival
  (see [Health](./health.md)). The setting `cameras.timestamps` (global, with a camera override) can force
  `camera` (always trust the camera's timestamps) or `arrival` (always use the arrival time); the
  default is `auto`.
- `configuration-not-saved`: the recorder runs the newest settings but could not save them in
  `/data`, so after a restart it would begin with older ones until the control plane connects.
  Check that the `data` volume has free space and belongs to user id 1654.
- `write-queue-budget-too-small`: a camera's frames are larger than the write-queue budget can
  hold, so they are dropped. This is a setting, not the disk: raise the write-queue budget
  (`storage.write_queue_budget_bytes`) under **Settings**, or remove the value set there.

**The recorder runs a configuration this database does not know** (alert
`configuration-replacement-held`). The recorder runs a newer configuration than the control plane's database: the
database was restored from a backup or made anew, and pushing it would stop cameras that record
now. Nothing is changed on the recorder, and those cameras go on recording, until an admin
confirms. To confirm that the database's cameras and settings replace what the recorder runs (the
cameras it does not list stop recording; their footage stays), sign in and send
`POST /api/v1/media/replace` with the session cookie, for example:

```sh
server='https://<address of the server>'   # exactly as in the browser, with the port if it is not 443
read -rs password                    # typed, not shown, and kept out of the shell history
curl --insecure --cookie-jar jar --header 'Content-Type: application/json' \
  --data "{\"username\":\"admin\",\"password\":\"$password\"}" "$server/api/v1/session"
curl --insecure --cookie jar --header "Origin: $server" --request POST "$server/api/v1/media/replace"
rm jar; unset password
```

The second call carries the session cookie, so it must say it comes from the server itself
(`Origin`, see [Scripts](#signing-in)); without it the answer is 403. A password with `"` or `\` in
it needs a backslash before each. An answer of 204 means done; 404 means nothing was waiting.

The confirmation is written to the log with the user's name. Meanwhile the server stays healthy.

**The recorder does not answer** (alert `media-core-unreachable`). The container stays healthy:
`/api/v1/health/ready` answers `"mediaCore":"away"`, and the supervisor starts the recorder again.
Look at the log for its exit code (see above). Right after a start the recorder answers a moment
before it records: cameras show as connecting for a few seconds.

**The index was set aside.** An index the recorder cannot open (owned by another user, damaged) is
moved aside as `index.sqlite.unusable-<milliseconds>` and made again from the files; nothing is
deleted.

**Cameras that cannot be added.**

- A camera that answers ONVIF only over `https` with a self-signed certificate shows as having
  stopped answering.
- A camera that needs its login inside the stream address (`rtsp://user:password@…`) cannot be
  added in this version.

**Video.**

- A live tile closes when its session ends (the socket closes with code 4401): sign in again.
- One session reads at most eight recordings at once; a player needs one or two. More are refused
  for the moment ("Too many recordings are being read at once").
- The timeline of a camera's whole history takes a second or two to come on a small server.

**Logs.** `docker compose logs bullseye`. The categories and how to read a line are under
[Logging](./troubleshooting/logging.md).
