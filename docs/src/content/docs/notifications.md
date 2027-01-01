---
title: Notifications
---

Bullseye tells you about events by **push** (to a browser or a phone) and by **e-mail**. Each user
chooses their own in **Preferences**, opened from the avatar menu (from **More** on a phone).

## What to notify

The page lists every kind of event as a row, with two switches: the bell is push, the envelope is
e-mail. The rows are in three groups, and the groups are never merged:

- **Camera alarms:** what the camera's basic alarms report: Motion, Tamper, Audio alarm and Input
  signal.
- **Camera analytics:** what the camera's own analytics report: Person, Vehicle, Face, Plate,
  Line crossing and Intrusion.
- **Server:** Camera offline, Camera back online, Recorder not answering and Storage problem,
  and the camera health notices: Camera stream down, Camera stream keeps dropping, Recording low
  quality only, Recording has gaps and Cameras down together, each with a row of its own for when
  it is over. **Mode changed** tells you when Bullseye switches between Home and Away (see
  [Home and Away](./modes.md)). **Access token expiring** tells admins, 14 days ahead, that an
  [access token](./api.md#when-it-expires) stops working.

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
| Access token expiring | push | (not listed) |
| Camera stream down, Cameras down together | push and e-mail | off |
| Camera stream keeps dropping, Recording low quality only, Recording has gaps | push | off |
| Each health problem's "over" row | push | off |
| Tamper, and every camera analytics row | push | push |
| Motion, Audio alarm, Input signal | off | off |
| Mode changed | off | off |

Motion is off because many cameras report it all day. Storage problem, Access token expiring and
Cameras down together are listed for admins only. Anyone who gets Camera offline and would not get a group's notice by its own
row (everyone but admins, and an admin who turned that row off) is told of a group of cameras they may
see through it, on a server whose notices run on subscriptions; on the old notification matrix,
cameras in a group send no Camera offline (see [Camera and recording health](./health.md#who-is-told)). A server that already had its notices moved to subscriptions gets the
health rows once, at the first start of this version, with every admin subscribed as above.

### How often you are told

- **At most one notice per camera and kind in 5 minutes.** What comes in between is counted, and
  the next notice says how many it stands for. Each access token about to expire has a notice of its own.
  A person or a vehicle that a filter names has its own 5 minutes, and is not held by what else the camera
  tells; a match of a list keeps to its list's break only.
- **At most 60 notices an hour per user.** Camera events and the server's own rows are counted
  apart, so a busy scene cannot hold back a camera going offline. When the cap first holds a
  notice back, one summary goes out in its place.

### Camera health

Admins set the **Camera health** thresholds on the same page, among them **Stream counts as down
after** (`health.stream_down_after`): how long a stream may send no video before it counts as down.
A camera whose streams are all down is offline. The default is 30 seconds, from 10 to 3600. It
replaced **Camera counts as offline after** (`events.offline_after`): a value you set there is
kept and read as the new setting. A camera's **Notifications** tab holds its own values of five of
them; the two about cameras going down together are for the whole server. See
[Camera and recording health](./health.md) for each threshold and for when the notices go out.

## Filters of face and plate lists

Each [face list](./faces.md#face-lists) and [plate list](./plates.md) has a filter, made with it.
These filters are listed under **Face lists** and **Plate lists**, apart from the ones people made
under **Shared**. **Notify me**, conditions and rules work on them as on any filter. Rename or delete
the list itself, and its filter goes along.

**To be told when someone or some car on a list comes,** turn on **Notify me** on the list's card.
Nothing else is needed.

**To be told of one person or one vehicle,** press **New filter** on the person's page or on the
vehicle's card, then **Save**. The filter names only them and starts with **Notify me** on. It works the
same on a phone. See [Be told of one vehicle](./plates.md#be-told-of-one-vehicle).

**For more at once,** make a filter on **Events**: **New filter** is at the end of the filters in the left
column, and on a phone or a narrow window in the menu of the filters button. Then **Add condition**:
**On a list** holds the lists, face lists and plate lists together, and **By name** the people and the
vehicles you know by name. A filter with both conditions matches only what meets both, so a person who is
on the list and is ticked by name. Add a camera, a schedule or a **Mode** if you like, turn on **Notify
me** and save. Each person who follows the filter is told only of the lists, people and vehicles they may
view, and each list keeps its own break between notices.

**What you change in a filter stays until you save or discard it,** also when you turn a tablet. What
happens elsewhere in the meantime, on another page of yours or at another administrator's, is said above
**Save**:

- **The filter was changed.** Nothing is written over before you have seen it. What you did not touch
  shows the new version. With **Keep mine** the next **Save** puts your changes in place of the new
  version. **Discard mine, use the new one** drops your changes.
- **You may no longer change it,** because you are not an administrator any more or the filter now belongs
  to everyone. Your changes stay on screen, and **Save as copy** keeps them in a filter of your own.
- **The filter was deleted.** The editor stays open while it holds changes, and **Save as copy** keeps
  them. With nothing changed, it closes.

If you close the editor while it saves, it closes once everything you changed is saved. What you change
after you pressed **Save** is not part of that save, so the editor asks before it closes. If the save is
refused, it stays open and says why.

## Notify only in a mode

A filter can check the mode Bullseye was in when the event started: **Home** or **Away** (see
[Home and Away](./modes.md)). Open the filter on **Events**, and tick the modes in its **Mode**
card, under **What**, after the Schedule. Turn on **Notify me** on the filter as usual. The same
filter then decides what the feed and search show, too.

- **Nothing ticked** is any mode: the filter does not check the mode.
- **Away ticked** notifies for events that started while Bullseye was in Away. An event keeps the
  mode it started in: a person who arrives in Away and is still there after a switch to Home is
  still an Away event, and a notice about it still goes out.
- **Home and Away both ticked** is not the same as nothing ticked. Events from before modes existed
  have no mode, and no Mode condition matches them, so such a filter leaves them out of search.
- **The notification matrix** above is not a filter and does not check the mode. Its rows notify
  in every mode until you turn them off. To be told only in Away, turn the matching rows off and
  use a filter with a Mode condition instead.

**Quiet hours and Pause all still apply.** The filter decides which events match; your own
delivery settings below then decide how each notice reaches you. Away does not lift your quiet
hours or a pause, and works as in any mode: in quiet hours a normal notice is held back, an
important one arrives without a sound, and a critical one arrives as usual; during a pause only
critical notices reach you. A notice is critical when the filter's urgency is **Critical**, or when
your own **For me** on the filter raises it one level to critical.

Admins see the filters that check the mode under **Settings › Modes**, in **Filters that check the
mode**, each a link to its editor.

## How notices reach you

**Preferences › Account › Notifications** is how notices reach you; the Events page says what
notifies you. They are saved to your account on the server, so every browser you sign in on shows
the same. Each control saves as soon as you change it; the page has no Save.

- **Channels:** which of push and e-mail each level (normal, important, critical) uses. A filter's
  Notify picks the level.
- **E-mail address:** where your e-mail notices go.
- **Quiet hours:** a week of hours. In them normal notices are held back, important ones arrive
  without a sound, and critical ones arrive as usual. Held notices stay in Events.
- **Pause until:** until a time you pick, only critical notices reach you.
- **Your devices:** every device that gets your push notices. Rename one in place, send it a test,
  or remove it.

**Push notifications** for the browser you are using sits apart, under **Preferences › This
device**: it is this browser's alone. **Settings › Notifications** holds only the server's own
cards (camera pushes, camera health, mail server), for admins.

## Push notifications

**Push needs HTTPS with a certificate the phone or browser trusts.** Until a device trusts the
server, **Preferences › This device** says "Push isn't available in this browser", with why and how to
fix it under it. A private or incognito window cannot receive push at all.

If the server also serves plain HTTP on the local network (`BULLSEYE_PLAIN_HTTP`), push does not work
from that address, whatever the phone trusts: browsers allow it only over HTTPS. The page then says
"Push needs the secure address". Open Bullseye by its `https://` address instead. The two
addresses have different ports.

There are two ways to get there:

1. **Install the server's own certificate authority on each device** (below). The server makes a
   small certificate authority (CA) for itself and issues its HTTPS certificate from it. Install the
   CA once on a phone, and the phone trusts the server, also after the server's certificate is
   renewed.
2. **Use a name of your own with a publicly trusted certificate.** Put the server behind a reverse
   proxy with your own domain and its certificate, or give the server such a certificate yourself
   (`BULLSEYE_TLS_CERT` and `BULLSEYE_TLS_KEY`). See
   [Installation](./installation.md#behind-a-reverse-proxy). No device needs anything installed,
   and it is the way for public names and for people outside your network.

Either way, open Bullseye by a name or an address that the certificate holds.

Once the address is trusted, open **Preferences** on the device and, under **This device**, choose
**Turn on push on this device**, then allow notifications when the browser asks. **Send a test** checks it.
**Your devices** lists every device that gets your push notices; remove the ones you no longer use.

### The server's own certificate authority

The CA can vouch only for **private addresses** (10.x, 172.16–31.x, 192.168.x, and the private
IPv6 ones) and **local names**: names that end in `.local`, `.lan`, `.home.arpa` or `.internal`,
and `localhost`. Browsers such as Chrome and Safari refuse it for public sites, but some apps may
not check these limits, so **keep the key directory private**. A public name in
`BULLSEYE_HOSTNAMES` or a public address in `BULLSEYE_CERT_ADDRESSES` is left out of the server's
certificate, and the log says so: for a public name, use a reverse proxy.

1. Make sure the certificate names the address you will use: list the server's local name in
   `BULLSEYE_HOSTNAMES`, or its private LAN address in `BULLSEYE_CERT_ADDRESSES`, and restart. See
   [HTTPS and the certificate](./installation.md#https-and-the-certificate).
2. On the phone, open the certificate's address directly, without signing in:
   `https://<server address>:8443/api/v1/network/ca.crt` (leave out `:8443` when the server is on
   port 443). The browser warns about the connection this once; the file is `bullseye-ca.crt`.
   **Do not sign in to Bullseye on the phone before the CA is installed**: on a connection the
   phone does not trust yet, someone on your network could read the password.
3. **Check the fingerprint somewhere you already trust.** Compare the SHA-256 fingerprint the phone
   shows for the downloaded certificate with the one under **Settings › Network › Certificate for
   phones** on a computer that already trusts the server, or with the one the server writes to its
   log at every start ("Local CA … SHA-256 fingerprint …"). Install the certificate only if they
   are the same. The page on the phone itself cannot prove anything before the CA is installed.

**Never copy `local-ca.pfx` or `tls.pfx` from the key directory.** They hold the server's private
keys. The download holds only the public certificate.

### iPhone and iPad

Push on iPhone and iPad needs **iOS or iPadOS 16.4 or later**, and works only from Bullseye
**added to the Home Screen**. In Safari's ordinary tabs the page says to add it first.

1. Open the certificate's address in Safari (above), not from the Home Screen app. Only Safari
   offers the profile: Chrome and other browsers just save the file to Files. If that happened,
   open it in the Files app and tap it. iOS says **Profile Downloaded**.
2. Open **Settings › General › VPN & Device Management**, tap the downloaded profile (it is
   called *Bullseye local CA* and a short id), compare its fingerprint under **More Details**, tap
   **Install**, and confirm with your passcode.
3. Open **Settings › General › About › Certificate Trust Settings**, and switch on full trust
   for *Bullseye local CA*. Without this step, Safari still does not trust the server.
4. Open Bullseye in Safari by the address in the certificate. There should be no warning.
5. Tap **Share**, then **Add to Home Screen**, then **Add**.
6. Open Bullseye **from the Home Screen icon**, sign in, and go to **Preferences › This device ›
   Turn on push on this device**. Allow notifications when iOS asks.

### Android

1. **Set a screen lock** (a PIN, pattern or password) if the phone has none. Android installs no
   certificate without one.
2. Download the certificate (above).
3. Open **Settings › Security › Encryption & credentials › Install a certificate › CA
   certificate**. The menu path varies by maker and version; if yours differs, search Settings for
   **CA certificate**.
4. Confirm **Install anyway**, and choose `bullseye-ca.crt` from Downloads. Tapping the file in
   the browser or the Downloads list does not install it: Android only installs a CA from this
   menu. To check the fingerprint, open
   **Trusted credentials › User** and tap the certificate.
5. Open Bullseye **in Chrome** by the address in the certificate, and turn on push under
   **Preferences › This device**. To keep it like an app, use Chrome's **Add to Home screen**.
   Other browsers may ignore certificates installed this way.

### Renewal

The server's HTTPS certificate lasts 825 days and is renewed at a start when fewer than 30 days
remain; a new name or address also makes a new one. The CA issues each of them, so **a device
that has the CA installed keeps trusting the server** and needs nothing done.

The CA itself lasts 10 years and is never replaced by itself. **Back up `local-ca.pfx`** with the
other keys: if it is lost, the server makes a new CA, and every phone has to install the new one.

### What the server needs

The server sends push through the browser makers' push services: Google, Mozilla, Apple and
Microsoft. It must reach them over HTTPS. **Check connections** under **Settings › Network ›
Connectivity** tests this.

### When no device is set up

Turning **Notify me** on is not enough by itself: push needs at least one device of yours. While you have
none, a line says "None of your devices gets notifications.", with **Set up a device**. The link opens
**Preferences** at **This device**, where you turn push on, or read why this browser cannot have it. You see
the line:

- in a filter's editor, and on the card of a face or plate list, while its **Notify me** is on;
- in **Events › Notifications** and in a camera's **Notifications** tab, over the rows.

It is shown only when the filter would use push, and only when none of your devices is set up: if your phone
is, a computer that is not says nothing. The sentence under the filter's name then reads "Does not notify
me: no device is set up."

If the filter also goes by e-mail, what counts is whether e-mail can reach you: the server has a
[mail server](#e-mail), and you have an e-mail address in **Preferences**. Then the sentence says "Notifies me.",
and the line is information, not a warning: "E-mail reaches you. None of your devices gets notifications." A
filter that goes by e-mail alone, where e-mail cannot reach you, says "Does not notify me. E-mail is not set up."

While the line is shown, Bullseye looks for a new device every 30 seconds and when you come back to the page, so
it goes by itself once you have set up your phone.

Before you leave a filter with changes, Bullseye asks. It does so when you follow the link, close the editor, pick
another filter, start a new one, or go to another page, also with the browser's **Back**. **Save and continue** saves
the filter and then goes on; if the filter cannot be saved, you stay in the editor and **Save** says why. A new filter
that you have not changed yet closes without a question.

If nothing can notify you at all, the Notifications tab offers **New filter**: it opens the editor of a new
filter with **Notify me** on. Nothing is made until you save it.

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
