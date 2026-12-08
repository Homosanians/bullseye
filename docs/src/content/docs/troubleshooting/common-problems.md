---
title: Common problems
---

Problems with detection, users, notifications, share links, camera events and camera clocks, and
where each is explained.

## Reconnecting to Bullseye

- **"Reconnecting" at the right of the top bar, or on a phone "Reconnecting to Bullseye…" under
  it**: only one of the two shows, by the width of the window. The app cannot reach Bullseye, most often
  because it is restarting after an update or a deploy, or because the network is down. What is on
  screen stays, a page with nothing loaded yet says "Can't reach Bullseye", and the app tries again
  by itself every few seconds; when Bullseye answers, every page reads its data again. If Bullseye
  came back on a new version, a strip under the top bar says "Bullseye was updated" (on a phone,
  "Bullseye updated") and offers Reload; it pushes the page down rather than covering it. If it stays for minutes, check that the
  server is on and that this device is on its network.

## The app on a phone

- **Pinching does not zoom the app opened from the Home Screen**: on purpose. In the installed app
  the menus, bars and settings stay where they are, and a double tap or a pinch does not move them.
  The picture of a camera still zooms with a pinch, and so do the time scale and an event's
  picture in its preview. Text fields are
  16 px, so tapping one does not zoom the page either. In a browser tab the page zooms as usual,
  for anyone who needs larger text.

## Detection

- **A person was missed**, or something was reported that should not have been: an administrator
  can run that span of the recording through the camera's detection again and see which step lost
  it. See [Analysis replay](./analysis-replay.md).

## Push notifications

- **"This browser does not trust the server's address"**: the device does not trust the server's
  certificate, or Bullseye was opened by a name or an address that is not in the certificate. See
  [Push notifications](../notifications.md#push-notifications).
- **On iPhone, there is no way to turn push on**: add Bullseye to the Home Screen and open it from
  there (iOS 16.4 or later). See [iPhone and iPad](../notifications.md#iphone-and-ipad).
- **"Notifications are blocked for this site"**: allow notifications for the server's address in
  the browser's or the phone's settings.
- **Push stopped on every device at once**: the key `push-vapid.key` was lost or replaced (a restore
  without it, say), or the server made a new certificate that the devices do not trust yet (see
  [Renewal](../notifications.md#renewal)). Trust the certificate again where needed, and turn push
  on again on each device.
- **Nothing arrives for a camera event**: the type must be detected and an Alert, and the row must
  be on in your matrix. The row says which is missing. See
  [Camera events › Detect and Alert](../camera-events.md#detect-and-alert).
- **Fewer notices than events**: at most one per camera and kind comes in 5 minutes, and at most 60
  an hour. See [How often you are told](../notifications.md#how-often-you-are-told).

## E-mail

- **The "mail failing" alert**: three mails in a row failed. Use **Send a test e-mail** and
  **Check connections** to see why; for Gmail and Yandex, use an app password. See
  [E-mail](../notifications.md#e-mail).
- **An invite was not e-mailed**: a mail server, the user's address and the public address must
  all be set. See [Invites](../users.md#adding-a-user-invites).

## Share links

- **The link opens the wrong address, or does not open outside**: set the public address. See
  [The address in the link](../cases.md#the-address-in-the-link).
- **"This link has already been opened on as many devices as it allows"**: every place of the link
  is taken. Make a new link with more devices.
- **"This link has expired or was withdrawn"**: the link expired, was revoked, or `share-link.key`
  was lost. Make a new one.

## Adding a camera

The wizard's test of a stream says why no picture came, from how the last try ended. Bullseye keeps trying while the test
runs, so the message is about the last answer, not the first.

- **"The camera did not send a picture in time"**: the camera took the stream but no picture arrived before the test
  ended. A stream with a very long keyframe interval may need a second try.
- **"The camera refused to open this stream: it answered SETUP with 454 Session Not Found"** (or another request and
  status): the camera turned down a step of the stream's setup. The words after "with" are the camera's own. Check the
  stream's address on the camera, and that the stream is turned on there.
- **"Bullseye could not reach the camera at this address"**: nothing answered at the address. Check the address and
  that the camera is on the same network.

## Camera events

- **"This camera sends no events"**, or one of the Basic Notification lines: see
  [How events reach the server](../camera-events.md#how-events-reach-the-server).
- **The `camera-events-failing` alert**: a camera whose events worked has failed for 5 minutes.
  Check that it is online, and its login. The log lines "events failed" and "events failed again" say why
  each try failed, and at which step, with the camera's fault code when it gave one. A missed renewal alone does not raise
  the alert: the subscription is kept while it lives (see
  [How events reach the server](../camera-events.md#how-events-reach-the-server)).
- **Too many motion marks**: untick **Detect** for Motion on that camera. See
  [Detect and Alert](../camera-events.md#detect-and-alert).

## Camera clocks

- **"This camera's clock is N s off"** or **"The camera refused to be set"**: see
  [The clock in the camera panel](../camera-time.md#the-clock-in-the-camera-panel).
- **The server's own clock is off**: the container cannot set it. Set up time synchronisation on
  the host. See [The Time page](../camera-time.md#the-time-page).
