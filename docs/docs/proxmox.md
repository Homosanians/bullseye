---
title: Proxmox
---

# Proxmox

On Proxmox VE, Bullseye runs in Docker inside a virtual machine (recommended) or inside an LXC
container. Either way the rest is the ordinary install: the [install script](./installation.md#install-with-the-script)
or [the compose file](./installation.md#start-it).

Proxmox's documentation calls nesting containers inside a QEMU VM a recommended practice where the
most isolation is wanted ([Linux Container](https://pve.proxmox.com/wiki/Linux_Container)). A VM has
its own kernel, so a Proxmox upgrade does not change what Docker runs on. An LXC container uses less memory and disk, and
shares the host's kernel.

## Docker in a VM (recommended)

1. Make a VM with a 64-bit Debian or Ubuntu server, and give it 4 GB of memory, the size
   the recording-only tier is planned for (see [Hardware](./hardware.md)).
2. Put its network card on the bridge that reaches your cameras (`vmbr0` in most set-ups), so the VM
   is on the cameras' network.
3. For the recordings, add a second virtual disk on the storage you want them on, format it and mount
   it in the VM, for example at `/mnt/video`. Then give it to the user Bullseye runs as:

   ```bash
   sudo chown 1654:1654 /mnt/video
   ```

4. Install Docker Engine with the Compose plugin in the VM (Compose 2.17 or newer).
5. Install Bullseye with the script or the compose file. In `docker-compose.yml`, replace
   `recordings` under `volumes:` with `/mnt/video`, as
   [Where things are kept](./installation.md#where-things-are-kept) says.

Finding cameras by discovery needs the cameras' network inside the container: the comment in
`docker-compose.yml` says how to turn on host networking. Adding a camera by its address works
without it.

## Docker in an LXC container

Use an **unprivileged** container. A privileged one gives root in the container root on the host.

1. Make an unprivileged container from a Debian template, with 4 GB of memory.
2. Turn on **nesting** and **keyctl** under the container's **Options › Features**, or on the host:

   ```bash
   pct set <id> --features nesting=1,keyctl=1
   ```

   Docker in an unprivileged container needs both. Restart the container afterwards.
3. Put its network on the bridge that reaches your cameras, as for a VM.
4. Install Docker Engine with the Compose plugin in the container. Check that Docker uses the
   `overlay2` storage driver: `docker info --format '{{.Driver}}'`. Another driver, such as `vfs`,
   works but copies every image layer whole and fills the disk faster.
5. Install Bullseye with the script or the compose file.

### Recordings on a bind mount

Keep the recordings on host storage, bind-mounted into the container, rather than inside the
container's own disk: they can then be larger than the container's disk, and survive the container.

An unprivileged container shifts user ids. With Proxmox's default mapping, user id 1654 in the
container, the user Bullseye runs as, is user id 101654 on the host (100000 + 1654). So, on the host:

```bash
mkdir -p /tank/video
chown 101654:101654 /tank/video
pct set <id> --mp0 /tank/video,mp=/mnt/video
```

`/tank/video` is an example: use a folder on the storage you want. Inside the container,
`/mnt/video` then belongs to user id 1654. In `docker-compose.yml`, replace `recordings` under
`volumes:` with `/mnt/video`.

If the container has its own id mapping (`lxc.idmap` lines in `/etc/pve/lxc/<id>.conf`), the host
owner is the host id that container id 1654 maps to. `ls -ln /mnt/video` inside the container shows
`1654 1654` when the owner is right; `65534` (nobody) means the host id is wrong.

### GPU

The current image runs detection on the CPU and needs no device passed in, in a VM or in an LXC
container. Passing an Intel or NVIDIA GPU through is for the GPU images that come later.
