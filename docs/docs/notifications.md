---
title: Notifications
---

# Notifications

Bullseye tells you about events by **push** (to a browser or a phone) and by **e-mail**. Each user
chooses their own under **Settings › Notifications**.

## What to notify

The page lists every kind of event as a row, with two switches: the bell is push, the envelope is
e-mail. The rows are in three groups, and the groups are never merged:

- **Camera alarms:** what the camera's basic alarms report: Motion, Tamper, Audio alarm and Input
  signal.
- **Camera analytics:** what the camera's own analytics report: Person, Vehicle, Face, Plate,
  Line crossing and Intrusion.
- **Server:** Camera offline, Camera back online, Recorder not answering and Storage problem.

**For cameras** under the matrix says which cameras may send you notices (All, All except, or
Only). Whatever you choose, only cameras you may watch can send you anything.

A camera event notifies only when its type is **detected** and is an **Alert** (see
[Camera events](./camera-events.md#detect-and-alert)). When it is not, the row says so ("Not
detected" or "Not an alert") and links admins to the place to change it.

### The defaults

Until a user changes their matrix:

| Row | Admins | Everyone else |
| --- | --- | --- |
| Camera offline | push and e-mail | push |
| Camera back online | push | off |
| Recorder not answering | push and e-mail | off |
| Storage problem | push and e-mail | (not listed) |
| Tamper, and every camera analytics row | push | push |
| Motion, Audio alarm, Input signal | off | off |

Motion is off because many cameras report it all day. Storage problem is listed for admins only.

### How often you are told

- **At most one notice per camera and kind in 5 minutes.** What comes in between is counted, and
  the next notice says how many it stands for.
- **At most 60 notices an hour per user.** Camera events and the server's own rows are counted
  apart, so a busy scene cannot hold back a camera going offline. When the cap first holds a
  notice back, one summary goes out in its place.

### Camera counts as offline after

Admins set **Camera counts as offline after** (`events.offline_after`) on the same page: how long
a camera may send nothing before it counts as offline and the Camera offline notice goes out. The
default is 60 seconds, from 10 to 3600.

## Push notifications

**Push needs HTTPS with a certificate the phone or browser trusts.** The server's own certificate
is self-signed, so until you trust it, **This device** says the browser "does not trust the
server's address". A private or incognito window cannot receive push at all.

There are two ways to get a trusted certificate:

1. **Use a name of your own with a publicly trusted certificate: the reliable way.** Put the
   server behind a reverse proxy with your own domain and its certificate, or give the server such
   a certificate yourself (`BULLSEYE_TLS_CERT` and `BULLSEYE_TLS_KEY`). See
   [Installation](./installation.md#behind-a-reverse-proxy). No device needs anything installed,
   and it is the only way that works for people outside your network.
2. **Trust the server's own certificate on each device** (below). Read the warning first.

Either way, open Bullseye by a name or an address that the certificate holds.

Once the address is trusted, open **Settings › Notifications** on the device and choose **Turn on
push on this device**, then allow notifications when the browser asks. **Send a test** checks it.
**Your devices** lists every device that gets your push notices; remove the ones you no longer use.

### Trusting the server's own certificate on a phone

:::warning Not tested on a phone yet

The server's own certificate is a plain server certificate, not a certificate authority (CA)
certificate. **Android may refuse to install it as a CA certificate**, and Chrome may still reject
the server after it is installed. **An iPhone may accept it** through a profile. Neither has been
tried on a real device yet. If it does not work on your phone, use a reverse proxy with your own
domain instead.

:::

### Get the certificate file

1. Make sure the certificate names the address you will use: list the server's name in
   `BULLSEYE_HOSTNAMES`, or its LAN address (for example `192.0.2.5`) in
   `BULLSEYE_CERT_ADDRESSES`, and restart. See
   [HTTPS and the certificate](./installation.md#https-and-the-certificate).
2. On a computer, open Bullseye by that address, open the browser's certificate viewer from the
   address bar, and export the certificate (in Chrome: **Details › Export**; in Firefox: the
   **PEM (cert)** download). This gives a file that holds only the public certificate.
   **Save it as `.crt`** (or `.cer`): an iPhone does not install a `.pem` file. If the browser
   saved `bullseye.pem`, rename it to `bullseye.crt`.
3. Move that file to the phone: by e-mail, a chat to yourself, a cloud drive or AirDrop.

**Never copy `tls.pfx` from the key directory.** It holds the server's private key.

### iPhone and iPad

Push on iPhone and iPad needs **iOS or iPadOS 16.4 or later**, and works only from Bullseye
**added to the Home Screen**. In Safari's ordinary tabs the page says to add it first.

1. Open the certificate file on the iPhone. iOS says **Profile Downloaded**.
2. Open **Settings › General › VPN & Device Management**, tap the downloaded profile (it is
   called *Bullseye*), tap **Install**, and confirm with your passcode.
3. Open **Settings › General › About › Certificate Trust Settings**, and switch on full trust
   for *Bullseye*. Without this step, Safari still does not trust the server.
4. Open Bullseye in Safari by the address in the certificate. There should be no warning.
5. Tap **Share**, then **Add to Home Screen**, then **Add**.
6. Open Bullseye **from the Home Screen icon**, sign in, and go to **Settings › Notifications ›
   Turn on push on this device**. Allow notifications when iOS asks.

### Android

1. **Set a screen lock** (a PIN, pattern or password) if the phone has none. Android installs no
   certificate without one.
2. Open **Settings › Security & privacy › More security settings › Encryption & credentials ›
   Install a certificate › CA certificate**. The path varies by maker and version; if yours differs,
   search Settings for **CA certificate**.
3. Confirm **Install anyway**, and choose the certificate file.
4. Open Bullseye **in Chrome** by the address in the certificate, and turn on push under
   **Settings › Notifications**. To keep it like an app, use Chrome's **Add to Home screen**.
   Other browsers may ignore certificates installed this way.

If the phone refuses the file ("not a CA certificate", say), or Chrome still warns, use a reverse
proxy with your own domain.

### Renewal

The server's own certificate lasts 825 days, and is renewed at a start when fewer than 30 days
remain. A new certificate (also one made because you added a name or an address) has to be trusted
again on every device. You can tell when a device needs it: **This device** says again that the
browser "does not trust the server's address".

### What the server needs

The server sends push through the browser makers' push services: Google, Mozilla, Apple and
Microsoft. It must reach them over HTTPS. **Check connections** under **Settings › Network ›
Connectivity** tests this.

## E-mail

E-mail notices and [invites](./users.md#adding-a-user-invites) go through a mail server that
you give the server under **Settings › Notifications › Mail server** (admins). Use your own mail
account:

| Field | What to enter |
| --- | --- |
| Mail host | Your provider's outgoing (SMTP) server, for example `smtp.gmail.com` or `smtp.yandex.ru`. |
| Security | STARTTLS or TLS. |
| Mail port | 587 is usual for STARTTLS, 465 for TLS. |
| User name | The account's login, usually the full address. |
| Password | For Gmail and Yandex, an **app password**, made in the account's security settings. These providers do not take the account's own password here. |
| Mail from address | The sender of the mails, usually the same address. |

The password is never shown again: the page says only that one is stored, and **Change** replaces
it.

- **Send a test e-mail** sends one to your own address, the one in your user record.
- E-mail notices go to each user's own address. A user without one gets push only.
- **Three failed mails in a row** raise the "mail failing" alert in the health indicator. The next
  mail that goes, or a change of the mail server, clears it.
- **Remove** stops all e-mail: notices and invites go nowhere until a mail server is set again.

**Settings › Network › Connectivity** also checks that the mail server can be reached.
