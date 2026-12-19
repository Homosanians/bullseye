---
title: Network
---

**Settings › Network** (admins) shows how the server sits on its network and how people reach it.
It changes one setting, the public address. Everything else on it is set when Bullseye starts, in
the `.env` file, and each fact's (i) names the variable to change.

## This server

- **Host name:** the name the server has on its network. In a container this is the container's
  id, not a name you chose.
- **Container:** whether Bullseye runs in a container.
- **Gateway** and **DNS servers:** as the server sees them.
- **Network interfaces:** each interface's name, status, MAC address and addresses. In a
  container on Docker's own network these are the container's, not the machine's.

## How it is reached

These are read at start. To change one, edit its line in `.env` (beside `docker-compose.yml`) and
restart Bullseye with `docker compose up --detach`.

| On the page | Variable | What it is |
| --- | --- | --- |
| HTTPS port | `BULLSEYE_HTTPS_PORT` | The container port Bullseye serves HTTPS on (8443). When Docker maps it to another port on the host, `BULLSEYE_PUBLIC_HTTPS_PORT` names the port people use; the compose file sets it from `BULLSEYE_HTTPS_PUBLISH`. Not used behind a proxy. |
| HTTP port | `BULLSEYE_HTTP_PORT` | The plain HTTP port (8080). Reached directly, it only sends people to HTTPS, unless Plain HTTP is on, except for [camera event notifications](./camera-events.md#how-events-reach-the-server). Behind a proxy it is the one port served. |
| Plain HTTP | `BULLSEYE_PLAIN_HTTP` | On when the app opens over plain HTTP too, from private addresses only. See [Plain HTTP on the local network](./installation.md#plain-http-on-the-local-network). |
| Proxy mode | `BULLSEYE_PROXY` | On when a reverse proxy in front of Bullseye ends HTTPS. |
| Base path | `BULLSEYE_BASE_PATH` | The path a proxy serves Bullseye under, such as `/bullseye`. |
| Trusted proxies | `BULLSEYE_TRUSTED_PROXIES` | The proxies whose forwarded headers Bullseye believes. |
| Host names | `BULLSEYE_HOSTNAMES` | The names Bullseye answers to, besides its addresses. |
| Certificate addresses | `BULLSEYE_CERT_ADDRESSES` | The addresses put in the certificate Bullseye makes for itself. |

The ports Docker publishes on the host are set in `.env` too, by `BULLSEYE_HTTPS_PUBLISH` and
`BULLSEYE_HTTP_PUBLISH`. Those two are read by the compose file, not by Bullseye. See
[Installation](./installation.md#https-and-the-certificate) for each of them, and
[Behind a reverse proxy](./installation.md#behind-a-reverse-proxy) for proxy mode.

## Public address

**Public address** (`network.public_url`) is the address people outside your network open
Bullseye by, such as `https://bullseye.example.com`. Share links and invites are built from it.

- It must be a full `https://` address, without a login, a query or a fragment. A path such as
  `https://example.com/bullseye` is fine.
- **Empty** (the default): links use the address you opened Bullseye by when you made them.
- **Set it behind a reverse proxy**, or when you use Bullseye by a local address but share with
  people who use another one. Otherwise a share link, and the cookie that counts its devices, use
  the address the request came in on.
- **E-mailed invites need it.** Without it, an invite is shown as a link only. See
  [Users](./users.md#adding-a-user-invites).

## Connectivity

**Check connections** (admins) tries whether the server reaches the services that deliver push notifications
(Google, Mozilla, Apple and Microsoft) and your mail server, giving each 5 seconds. Each line says
**Reachable** or **Not reachable**. Push and e-mail need these; see
[Notifications](./notifications.md).
