---
title: Modules and analysis
---

# Modules and analysis

A module is a feature of analysis that can be switched on and off as one piece: object detection is
one, [licence plates](./plates.md) another. A module that is off shows nothing anywhere: no screen,
no menu entry, no search filter, no setting. Its data is kept while it is off, so switching it back
on brings back what it made.

Modules that read recorded footage, such as licence plates, share one queue of work and one
**analysis budget**, so Bullseye never spends more time on them than you allow. This page covers
the switch, the budget, the backlog and **Re-analyse footage**. A module runs on a server whose
analysis worker can run it; when none can, its switch says so (see below).

## Switching a module on

Each module has its own tab on **Settings › Intelligence**, after **Detection**, **Analysis budget**
and **Models**, named after it (**Licence plates**, **Face recognition**, **Smart search**). That tab
is the one place for everything about the module. Object detection's is the **Detection** tab. The tab
is there whether the module is on or off: it is where you switch it on.

The settings search finds a module's switch and its settings on that tab: a search for "plate
height" shows **Intelligence › Licence plates**, and opening it goes to the tab with **Minimum plate
height** focused. A setting Bullseye refused that sits on another tab is a link in the Save bar that
goes to the same place. A camera's own values are not in the search; they are in the camera's panel.

**Settings › Modules** lists the modules Bullseye has, with the cameras each runs on, its licence,
where it runs and its version. Nothing is changed there: a row opens the module's tab. Its
**Cameras** column says what is saved: **All**, **All but 1**, **2 cameras** or **Off**.

A module's tab, from the top:

- **The switch** turns the module on or off. It reads **On** while the module runs on any camera;
  when that is some cameras but not all, the line under it names them, such as "On for Dune,
  Pantry, Fence". Switching it **Off** turns the module off on every camera, the cameras' own
  values included. Switching it **On** while no camera is ticked turns it on for all of them.
  A badge beside it says when it cannot simply run:
  - **Needs models:** it is on, but its models are not installed yet. The link under the switch
    leads to the **Models** tab of **Settings › Intelligence**. See
    [Installing the models](./plates.md#installing-the-models).
  - **Coming later:** there are no models for it to run yet; the switch stays off.
  - **No worker can run this:** no machine of this installation has the hardware it needs; the note says
    which.
  - **Failed:** its manifest did not pass Bullseye's checks; the tab says why.
- **Cameras** picks the cameras it runs on: **All cameras**, or some of them. A camera the module
  runs on also has a block of the module's rows in its own panel, in the **Detection** group: its
  switch first, then the values that camera may have of its own. A camera the module does not run
  on has no block; tick it here first. Each block ends with an **All cameras** link back to the
  module's tab. A block changes that camera's values only.
- **Settings** holds the module's own settings, for every camera. It is shown only while the
  module is on.
- **Cameras that differ** lists the cameras that have a value of their own of any of the module's
  settings, its switch included, and which settings those are. A camera's name opens its panel at
  the module's block, where its own values are changed or reset. Changes not saved yet count: a
  camera ticked under **Cameras** shows up at once. A camera that was deleted, or whose settings
  are still being read, is not listed. With no camera different the list is not shown, and while
  the module is off neither is it. A camera the module is off for has no block, so its name takes
  you to its box under **Cameras** on the same tab, where it is switched back on.
- **Shared** says what the module uses with other modules, each with a link: the analysis budget
  ("Uses the analysis budget, shared with Smart search.") for a module that reads recorded
  footage, and its models, which are on the **Models** tab. It is shown only while the module is
  on.
- **About** says its licence, where it runs and where it runs faster, its version, its models and
  who signed it. **Resources** shows the memory, CPU and GPU time it declares, marked estimated
  until they are measured on a server.
- **Permissions** lists what it may do, such as read recorded footage, and how sensitive that is.
- **Data** deletes everything the module made: its rows in the shared tables and its own tables.
  It cannot be undone. Its settings are kept. Switch the module off on every camera first.

While a module is off its tab keeps the switch, **Cameras**, **About**, **Resources**,
**Permissions** and **Data**. **Settings**, **Cameras that differ** and **Shared** are not shown, and the values in them are
kept for when the module is switched on again.

### Face recognition

The **Face recognition** tab's **Settings** card holds six rows. All but **High confidence margin**
and **Break between pushes about one person** have a value for every camera, and a camera may have
its own, in its block in the camera's panel.

- **Match threshold:** how alike a face must be to a known person's to be named as them, shown as
  a whole percent. It starts at 28% and is not calibrated until a user with Face recognition at
  Manage accepts one calibrated from reviewed matches; until then the tab says **Not calibrated
  yet** under it. Afterwards it says the day the threshold was accepted, in the date format of
  **Settings › Time** ("Calibrated on 20/11/2026"), for as long as the threshold is still the value
  accepted; once someone sets another value by hand it says **Set by hand** instead. When the
  reviews propose a threshold, the row says so ("Raise to 35% suggested", "Lower to 23%
  suggested") with an **Accept 35%** button beside it (a camera's own row says none of this). See
  [How sure a face match is](#how-sure-a-face-match-is).
- **High confidence margin** (`faces.high_margin`, for all cameras only): 1 to 30%, 5% by
  default. Once the match threshold is calibrated, a match this far above it is called **high**.
- **Minimum face height:** faces shorter than this on the main stream's picture are not compared.
- **Middle tier:** **Automatic**, **On** or **Off**. A face too small to name alone may still be
  named, or suggested, from the other face crops of the same track, checked by the person's body
  within that track. **Automatic** runs it on cameras whose main stream is 4 MP or less, where
  faces are often small; **On** runs it on every camera, **Off** on none.
- **Keep face vectors of unknown people for:** 0 to 3650 days, 14 by default. A face vector is what
  Bullseye compares faces by. The vectors of sightings whose faces named nobody are deleted once
  they are this many days old; the face pictures are not deleted by this row. **0** keeps the
  vectors as long as the objects they belong to. A shorter time keeps less about people you do not
  know.
- **Break between pushes about one person** (`faces.list_cooldown`, for all cameras only): 0 to a
  day, 60 seconds by default. A face list without a break of its own follows it. See
  [When a face list notifies](#when-a-face-list-notifies).

**How face data of unknown people is deleted.** Bullseye checks once an hour, camera by camera,
with each camera's own values; a camera that was removed follows the values for all cameras, and
switching face recognition off does not stop the deletes.

- The face pictures and vectors of a sighting whose faces named nobody are deleted once its newest
  face is older than `analysis.unknown_face_days` (14 days by default; 0 deletes them at the next
  check, indefinitely keeps them). This setting has no row of its own.
- A check is skipped when the server's clock has jumped ahead of the time that really passed since
  the check before. This only delays a jump that lasts: the next check, about an hour later, goes
  by the clock as it is then. The first check after Bullseye starts has nothing to compare with, so
  it goes by the clock as it is.
- The vectors go earlier when **Keep face vectors of unknown people for** is shorter.
- Never deleted by these checks: the samples of a person you enrolled, the faces of a sighting
  that named a person (deleting the person takes those), the events and objects themselves, other
  modules' data, and the faces of any sighting a case holds, open or closed: one whose event is a
  clip of the case, or whose time meets a clip of the case on the same camera.
- Only files in the face pictures' own folder are deleted. If a picture cannot be deleted at that
  moment, its record is gone already and the hourly crop clean-up takes the file.

Face recognition is coming later. When it is available, these rules hold for the people it knows:

- **Only a user with Face recognition at Manage enrols a person** (admins have it), and every
  enrolment, rename, sample added or removed, list change and delete is written to the audit log
  with who did it. The row names the person as they are when it is read, so a rename shows in
  older rows too.
- **A person's sample is a face Bullseye saw clearly.** Of the faces of one sighting, Bullseye
  takes the best that is at least 80 pixels high (or the camera's minimum face size, if that is
  larger) and sharp and frontal enough. A smaller face never becomes a sample, never names anyone
  and never suggests a name. If a sighting has no such face, nobody is enrolled from it.
- **Each sample is kept on its own.** A person has up to 20 samples; a better face replaces the
  weakest. Bullseye never averages a person's faces into one: a face is compared with every
  sample, and the closest one counts.
- **A sample is a copy.** It stays when the sighting it came from is deleted by retention, and it
  goes only when it is removed or its person is deleted.
- **Deleting a person deletes everything Bullseye holds for them**, so they are never matched,
  grouped among unknown faces or found by name again. A person can be deleted while face
  recognition is switched off. See [What deleting a person removes and keeps](#what-deleting-a-person-removes-and-keeps).

### What deleting a person removes and keeps

**Removed:**

- the person, their name and every sample, with its picture and its face data;
- their place on every face list, the list breaks kept for them, and the right or wrong marks
  given to their matches;
- the face pictures and face data of every sighting that named them, that only suggested them
  ("Might be …"), or that one of their samples was taken from while it named nobody.

**Kept:**

- **The recordings and the events.** Each face event of those sightings stays, marked as a
  deleted person's, with no name, no list, no score and no face picture, so the history still
  shows that a face was seen there. The detection events and tracks are not touched.
- **Case clips.** A clip over one of those sightings keeps its footage. Because the footage stays,
  analysing it again later can find the face again, as an unknown face.
- **Everybody else.** Other people's samples, faces, lists and marks stay, even a sample someone
  else has from a sighting this person was also seen in, and so does a sighting that named
  someone else.
- **Other modules' data**, such as a plate read of the same moment.
- **The audit log.** It shows who started the delete and when it finished. Its rows keep a
  reference to the person, never their name, and the name is looked up when a row is shown: once
  the person is deleted, every row about them reads "a deleted person", and the delete's own rows
  read "a person" ("admin deleted a person of Face recognition"), so the log keeps who did what and
  when without keeping who the person was. No row is removed. Rows written by an earlier version
  of Bullseye keep the name they were written with. See
  [How a row names a person](./logs.md#the-audit-log).

**Who may delete a person:** a user with Face recognition at Manage who may watch the recordings
of every camera the person was seen on, since the delete takes their faces on all of them. A
person with an uploaded sample needs every camera. Anyone else is told they may not.

**A delete that is cut short finishes by itself.** If Bullseye stops in the middle (a restart,
a power cut), it finishes the delete as it starts again, and the audit log shows it finished by
Bullseye. Asking again finishes it too. If the database is busy right then (someone reading it), the
person is already gone and Bullseye finishes the rest by itself within minutes; the audit log's
end row comes then.

**Saved filters keep a deleted person.** A filter that asked for them keeps the person, so it is
never widened to anyone, and finds nothing from then on. The filter editor counts them with the
people you are not shown: "1 person you are not shown, or a deleted person, is kept. A deleted
person matches nothing."

**Backups made before the delete still hold the person.** Bullseye cannot reach into a copy
taken earlier.

### Merging two people

The same person is sometimes enrolled twice: a manager who sees only the gate camera uses **Add
to list** on a face and makes a second "Person A". **Merge into…** on a person's card in the People
tab puts that person into another one you pick, and the person merged in goes. The dialog lists the
other people you are shown with their samples, so two people of one name can be told apart. Before
you merge it names both, and says how many samples will be dropped when the two hold more than 20.

**The person kept** keeps their id, their name and when they were enrolled. They get:

- **The samples of both.** A person keeps at most 20 samples. When the two together have more, the
  best ones by quality are kept and the others are dropped, with their pictures, the same way a
  better sample replaces the weakest when one is added. The samples kept move into the kept
  person's own picture folder, and the folder of the person merged in goes.
- **A place on every face list either was on**, once each. Where both had a break running on the
  same list and camera, the later one is kept, so the merge never brings a push sooner.
- **The right or wrong marks** given to the merged person's matches. Where both were marked on the
  same sighting, the kept person's own mark stays.
- **The sightings.** Every face that named the merged person names the kept one, and every face
  event that named or suggested them now names or suggests the kept person, with the kept person's
  name. Lists, score and word stay as they were when the face was seen. This change is quiet: no
  notice, e-mail or rule acts on it, and screens that are open show the new name.
- **Saved filters.** A filter that asked for the merged person asks for the kept one, so a "Person
  B" filter keeps finding them. A filter that asked for both asks for the kept person once. A filter
  made by a newer version of Bullseye, which this one cannot read, is left as it is.

**Nothing else changes:** other people, the recordings, the events (none is added or removed),
case clips, other modules' data, and the log of notices already sent stay as they were.

**The audit log** gets one row, about the kept person: "admin merged a merged person into "Person
A" of Face recognition…". The merged person is not named, by name or by id, because they are gone.
Older rows about the merged person stay as they were written and read "a deleted person" from then
on, as for a deleted person.

**Who may merge:** a user with Face recognition at Manage who may watch the recordings of every
camera either person was seen on, since the merge moves their faces on all of them; a person with
an uploaded sample needs every camera. This is the rule for deleting a person. Anyone else is told
they may not, and nothing changes. A person cannot be merged into themselves, and a person whose
delete has begun cannot be merged.

**A merge that is cut short is finished by merging again.** The person merged in goes last, so if
Bullseye stops in the middle, they are still there: Merge into… the same person again finishes the
job and changes nothing else. A merge that has finished finds no such person the second time.

### When a face list notifies

Face recognition is coming later; when it is available, a face list notifies the same way a
[plate list](./plates.md#when-a-list-notifies) does. Every face list has a filter, made with it and
named after it, whose one condition is **On a list**, that list; whoever made the list is told of
its matches, and anyone may follow its filter.

- **The notice names who, where and how sure:** "Person A on Staff", with the camera, the time, and
  the method with its score as a whole percent and its word, such as "face 82%, likely" (see
  [How sure a face match is](#how-sure-a-face-match-is)). The person's best face of the
  sighting is its picture, fetched by your device with your own session, so it opens only for
  someone who may see that camera's recordings.
- **Only a face that names the person notifies.** A face shorter than **Minimum face height** never
  names anyone, so it never notifies; nor does a middle-tier suggestion, a link made by the body
  check alone, or a face that named nobody. Those are kept and shown, never pushed.
- **One notice per person, list and camera within the list's break.** A list's card on the Faces
  screen says its break and has **Change break**: a duration of the list's own (0 is no break, a
  day at most), or empty to follow **Break between pushes about one person** above. What comes in
  between is held back, and the next notice says how many it stands for. The camera's own break
  between notices (`notifications.break_time`) never holds back a face list's notice, so a person
  alert a moment before cannot hide it. Changing a list's break is written to the audit log with
  both values.
- **Home and Away:** a face list's filter is a filter like any other. Add a **Mode** card to it to
  be told only in Away, as in [Notify only in a mode](./notifications.md#notify-only-in-a-mode).
- **Re-analysed footage never notifies.** Its matches are recorded and found by a search only.
- **Who is told:** a list's notice needs the access level of the module whose list it is, so a
  plate list's still needs Licence plates whatever face recognition allows. A notice that names a
  person, by push or e-mail, goes only to the filter's followers with **Face recognition** at View
  (see [Who sees named people](#who-sees-named-people)) and only for a camera whose recordings they
  may watch; its picture opens for them alone.

### Who sees named people

Face recognition is a [feature of its own](./users.md#features) in each user's panel, with two
levels. Admins have both. Every other user has neither until an admin gives it, whatever cameras
they see: seeing every camera alone shows no one.

- **View:** the Faces screen's people and face lists. A face, its picture, the person it names and
  a push or e-mail naming them come only from a camera whose recordings the user may watch.
- **A person's pictures keep their camera.** Each sample remembers the camera its face was seen
  on, so its picture is shown only to users who may watch that camera, even after the sighting
  itself is deleted. An uploaded photo, or a sample kept before Bullseye remembered its camera, is
  shown only to users who may watch every camera.
- **People are shown through their pictures.** The people list, a list's people and a person's
  page show a user only the people with at least one picture they may see, and only those
  pictures, and a face list's count of people counts only those. Users who may watch every camera
  see everyone.
- **Manage:** also enrol, rename, merge and delete people, add and remove samples, make, rename
  and delete face lists and change their break, mark matches right or wrong, and read and accept
  the calibrated threshold. A face from a camera the user may not watch cannot be enrolled or
  reviewed by them, and a person they are not shown cannot be renamed, put on or taken off a list,
  given a sample, merged or deleted by them: Bullseye answers as if there were no such person.

Bullseye decides all of this in one place, so the screen, the pictures, the notices and the
calibration always agree.

### The Faces screen

Face recognition is coming later; when it is available, the **Faces** screen has four tabs:
**People**, **Lists**, **Recent sightings** and **Unknown faces**. Users with Face recognition at
View see all four. Only users at Manage see the buttons that change something.

- **Recent sightings** lists the faces Bullseye saw, newest first, and only from cameras whose
  recordings you may watch. A press on a face plays its moment, from the same lead-in as an
  event. A sighting is the track's face event, so a track is listed only while the face event
  kind is recorded for its camera, and only while its face is kept: once retention deletes an
  unknown face, its sighting leaves the list (the event stays). A page holds at most 50 faces,
  and **Show more** brings the next.
- **A name comes from the match, never from the list.** A sighting names a person only when
  the match stored the method, the score and the word with it, and the person is still enrolled.
  A deleted person's sightings, and any face whose match is incomplete, say **Unknown**.
- **A name always says how it was made and how sure:** the method, the score and the word, such
  as "face 82%, likely" (see [How sure a face match is](#how-sure-a-face-match-is)). A face
  that names nobody says **Unknown**.
- **A suggestion is never a name.** When the middle tier only suggests someone, the face still
  says **Unknown**, with a muted line under it: "Might be Person A, face crops + body 47%". A
  suggestion has no word and never notifies. Bullseye suggests someone only when at least one face
  of the track, at least **Minimum face height** tall, scores at or above the match threshold
  minus 5 points. The body check never makes a suggestion and never raises one.
- **A small face never names anyone.** A face shorter than **Minimum face height**, or a link
  made by the body check alone, may tie a track together. The screen still shows that face as
  **Unknown**, never as the person.
- **Unknown faces** groups the faces that named nobody by how alike they are, with how many times
  each group was seen, when, and on which cameras. Two faces are in one group when they are at
  least as alike as the **Match threshold** for all cameras, and so is every face alike to either;
  the faces of one track are always together. A group is not a person and is never stored as
  one: Bullseye works the groups out each time the tab is opened, from the newest faces (at most
  600 of them, of the newest 4000 face vectors). When those bounds leave older faces out, the tab
  says **Showing the newest unknown faces**. Small faces are in no group. A face from a camera whose recordings you may not
  watch is left out before the groups are made, so it never shows and never joins two of your
  faces into one group: someone who watches fewer cameras may see a smaller group, or none.
  Faces older than their camera's `analysis.unknown_face_days` are in no group.
- **Name this person** (Manage) asks for a name and the face lists to put the person on. Of the
  group's tracks, the five with the best faces each give their best face that is fit to be a
  sample (at least 80 pixels high, sharp and frontal enough), and each sample keeps the camera it
  was seen on. If no face of the group is fit, nobody is made. The group's tracks are then
  matched again against the new person, so their faces name the person and the group goes: a
  group is named once. This is a correction of the past: there is no push or email for past
  events, by any filter, and a past event is only rewritten while it is still kept (one deleted
  is never made again, nor a face retention took). Pressing **Name** twice makes one person; another
  manager sending the same naming makes their own request, and finds the group gone once named.
- **A group that looks like someone already enrolled asks first.** When a face of the group is
  alike to a track that already names someone, or that a sample was enrolled from (such as the
  far end of a named group's chain that the new samples do not match), **Name** says "This looks
  like Person A" and offers **Add to Person A** (the group's best faces become their samples) or
  **Make a new person**. Bullseye knows this from the stored faces, so it holds after a restart.
  It asks only about a person you are shown; a link to someone you may not see is never told,
  and the group is named as a new person. Faces of named tracks only say whom a group looks like:
  they never join two groups and are never shown or counted in one. The naming and
  each list the person is put on are written to the audit log.

### Faces in Events, Search and the feed

Face recognition is coming later; when it is available, faces show outside the Faces screen too,
only for users with Face recognition at View, and only for faces from cameras whose recordings
they may watch.

- **Person** and **Unknown faces** are filters of the Events page's search, drawn only while face
  recognition is on. **Person** lists the people you are shown; ticking some finds the faces that
  named any of them, with the word that named them. A suggestion never counts as the person.
  **Unknown faces** finds the faces that named nobody, suggestions included. With both, a face
  found by either is shown. A person is asked by id, so renaming them changes nothing. You are
  shown a person when one of their pictures comes from a camera whose recordings you may watch,
  or when a face on such a camera named them: whoever may see a face may see who it named. Anyone
  else is not offered, and asking for them by id is answered as for nobody: the search never
  tells who exists. A user who sees a camera's events but not its recordings finds no face from it.
- **Saved filters, the feed and notifications** hold the same two conditions (`identity_match`
  and `unknown_face`): in the filter editor they are **Person** and **Unknown face** under
  **Add condition**, offered while face recognition is on and you have it at View, and a filter
  saved as a copy of the search keeps them. Every place that reads a filter decides its faces for
  the person reading it, event by event: the feed, Search's saved filter, the editor's preview and
  counts, "Why is this here?" and each notification's recipient find a face only on cameras whose
  recordings they may watch, and only with Face recognition at View. For anyone else the face
  part of the filter finds nothing and the rest of it works as ever, so a public filter shared
  with them, or your own filter after you lose Face recognition, keeps working and never shows an
  error. A notification from a filter with a face condition names the person, as another recorder does,
  only to a recipient who may see that face (Face recognition at View and the camera's
  recordings): "Person A, Door", with how sure Bullseye is, or "Unknown face, Door"; a push
  also carries the face's picture, an e-mail never does. Everyone else told by the filter gets its
  name and the camera, never the person's name nor the face; a notification sent again later is
  checked again for who receives it then. **Rules** for everyone (Urgency, Keep footage, Follow with
  a PTZ camera) are not offered on a filter that holds a person or an unknown face, and Bullseye
  refuses them, with the reason: a rule acts on the detection, not the face, so it would never act.
  Everyone the filter tells is still told; only those who may see the face get the name. A rule
  kept from before may only be turned off or removed. A filter that has a rule cannot take a face
  condition either. A person you are not shown can only be saved into a filter
  by someone who is shown them; a filter that already holds them keeps them, and the editor says
  how many it keeps without naming them.
- **On a result, a feed row and the event's details** a face says who it named in bold and how
  sure on the line under it ("face 82%, likely"), or **Unknown** with a suggestion's muted line
  under it, as on the Faces screen. The words are asked once for a page of rows.
- **Right person** and **Wrong person** (Manage) in the event's details review a face that names
  or suggests someone, as on the Faces screen's matches; each review feeds the calibration
  (see [How sure a face match is](#how-sure-a-face-match-is)). The button you pressed turns busy
  while Bullseye saves it, then stays pressed.
- **Add to list** (Manage) on any face, named or not, asks for a name and the face lists. The
  face's best crop that is fit to be a sample (at least 80 pixels high, sharp and frontal enough)
  becomes the new person's sample and keeps the camera it was seen on; a smaller face only ties a
  track together and is refused, and nobody is made. When the face already names someone you are
  shown (a face on a camera you may read naming them is enough), or is already one of their
  samples, it asks first: **Add to Person A** (the face becomes
  their sample, if it is not already, and they go on the lists) or **Make a new person**. It never
  adds the face to someone silently. Pressing **Add** twice makes one person (each manager's request is
  their own: a second manager asking the same is asked first, and audited as theirs); adding a face that is
  already theirs adds no second sample. The track is then matched again quietly, so its face names
  the person from then on and no list notifies for it. The enrolment, the sample and each list the
  person is put on are written to the audit log.

### How sure a face match is

Face recognition is coming later; when it is available, every name it gives shows how it was made
and how sure it is: the method (**face**, or **face crops + body** for the middle tier), the score
as a whole percent with no space, rounded down so 99.6% shows as 99%, and a word. Every score in
Bullseye is shown this way, a plate read's "82% sure" too.

- **likely:** the score is at or above the camera's **Match threshold**.
- **high:** the score is at or above the threshold plus **High confidence margin**, and only once
  the threshold is calibrated. Until then no match is called high, however close it is: the
  starting threshold comes from public test faces, not from your cameras. The word stays
  **likely**; "Not calibrated yet" is said only on the Face recognition tab, never in a match's
  words or a notice.
- A score below the threshold names nobody and has no word. A suggestion has no word either.
- The word is set when the face is matched. Calibrating later does not change the words of matches
  already made.

**Calibrating the threshold.** A user with Face recognition at Manage marks matches **Right
person** or **Wrong person**, and middle-tier suggestions too, each at its own score. A review never names anyone and never sends
a notice. A later mark of the same match replaces the earlier one. Once at least 30 matches are reviewed,
at least 5 of them wrong, Bullseye may propose a threshold. Lowering the threshold names more
people, strangers too, so it needs much more proof than raising it:

- **Lowering** is proposed only when, above the lower threshold, the wrong share is under 1 in 100
  with 95% confidence (the one-sided Clopper-Pearson upper bound). With no wrong match there, that
  takes at least 299 reviewed matches; with one wrong, about 473. A good-looking run of 34 right
  matches and none wrong is not enough: its bound is 8.4%. The tab then says how many more
  confirmed matches a lowering needs, such as "Lowering needs 272 more confirmed matches".
- **Raising** is proposed when today's threshold still keeps wrong matches: the lowest whole
  percent above it at which fewer than 1 in 100 of the reviewed matches are wrong. The tab says
  "Raise to 35% suggested". It is no promise that matches above it are wrong fewer than 1 time in
  100, only that the reviewed ones were.
- Otherwise nothing is proposed: today's threshold already keeps the reviewed wrong matches under
  that share, or no threshold up to 99% keeps a right match with them.
- Each match counts at its own score, the best face of its sighting. Matches are never averaged.
  A proposal is a whole percent from 20% to 99%, never lower than the lowest reviewed score:
  nothing is known about faces below that.
- Every accept works it out again from the threshold as it is then, so accepting again and again
  never walks the threshold down without that proof.

**Accept** on the threshold's row takes the proposal at once: it does not wait for the page's
**Save**, and the row shows the new value as soon as Bullseye has saved it. It sends the value on
the button: if Bullseye proposes another one by then (more matches were reviewed, or a threshold
was saved meanwhile), nothing is changed, the button is marked refused and the note reads the
proposal again. While the threshold has an unsaved edit of your own, **Accept** is disabled and
says why: save or undo the edit first, so the proposal never overwrites a value you were typing, or
your edit the proposal. It also waits while a **Save** is on its way. After every **Save** the note
reads the calibration again, so a threshold saved by hand at the proposed value takes the proposal
away.

Accepting the proposal sets **Match threshold** for all cameras and makes it calibrated. A camera
with its own threshold keeps it, as with every setting a camera can override, and stays listed in
**Cameras that differ**; the audit row says so. The audit log records who accepted it, the setting, the old and
the new value, and how many matches it came from. Changing the threshold by hand afterwards keeps
it calibrated. Deleting face recognition's data deletes the reviews and the calibration, and the
threshold is uncalibrated again (its value stays). Deleting a person deletes the reviews of their
matches.

### Jurisdiction presets

A jurisdiction preset (`privacy.jurisdiction`, global, `none` by default) suggests starting values
for how long face data of unknown people is kept and whether sound is recorded. It is chosen on
**Settings › General**, administrators only: **No preset**, then each preset on its own line,
each marked **Unverified** and with an (i) saying what it suggests and why. The presets' notice
(not legal advice, your responsibility) is under the picker. The picker is there while face
recognition is still coming later, because a preset also keeps sound off; its face values wait,
unused, until face recognition runs.

Choosing another preset says under the picker what **Save** will change, one line per value, such
as "Keep faces of unknown people for: 14 days to 3 days". Only values still at their starting
value are listed (see below); a value you set yourself, or edit in the same save, is not.
**Keep faces of unknown people for** has no row of its own anywhere: a preset is the only place
that sets it, and this line the only place that shows it.

**The presets are not legal advice.** None has been checked by a qualified person, and each is
marked unverified. Their values are Bullseye's conservative choices, informed by the sources
named, not legal requirements: none of these laws sets a number of days. You are responsible for
meeting the law where your cameras are.

- **European Union and United Kingdom:** the 3 days follow the EDPB guidance that a few days of
  footage is usual and a longer period needs justification. UK law names no period either.
- **Illinois:** BIPA asks for a published retention schedule and destruction guidelines
  (740 ILCS 14/15(a)) and for informed written consent before face geometry is captured
  (740 ILCS 14/15(b)). Keeping unknown faces for 0 days lowers exposure but meets neither
  requirement, so they remain yours. Illinois' eavesdropping law (720 ILCS 5/14-2) covers
  surreptitiously recording private conversations, which is why the preset keeps sound off.

| Preset                                      | Unknown faces kept (`analysis.unknown_face_days`)          | Face vectors of unknown people (`analysis.face_embedding_days`) | Sound (`recording.audio`) | Sources                                                                             |
| ------------------------------------------- | ---------------------------------------------------------- | --------------------------------------------------------------- | ------------------------- | ----------------------------------------------------------------------------------- |
| European Union (GDPR) `eu-gdpr`             | 3 days                                                     | 3 days                                                          | Off                       | GDPR Articles 5 and 9; EDPB Guidelines 3/2019 on video devices                      |
| United Kingdom (UK GDPR) `uk-gdpr`          | 3 days                                                     | 3 days                                                          | Off                       | UK GDPR Articles 5 and 9, Data Protection Act 2018; ICO video surveillance guidance |
| United States, Illinois (BIPA) `us-il-bipa` | 0 (deleted at the next hourly check, within about an hour) | 1 day                                                           | Off                       | 740 ILCS 14/15; 720 ILCS 5/14-2                                                     |

No preset allows hosted search; Bullseye has none. How a preset behaves:

- **Choosing a preset sets only values still at their starting value.** A value is at its starting
  value when it equals the previous preset's, or the built-in default when there was none. A value
  you set yourself stays. Choosing **No preset** changes nothing.
- **A preset never locks a value.** Saving a value beyond the preset (keeping faces longer, keeping
  face vectors as long as their objects with **0**, or switching sound on), globally or for one
  camera, asks you to confirm first. Nothing is saved until you do: the save bar (or the camera
  panel's) lists each value with what the preset suggests, such as "Beyond the European Union
  (GDPR) preset, which suggests 3 days.", the row says it too, and **Save beyond the preset** saves
  the whole change; **Keep editing** leaves it unsaved. The question stays, its button waiting,
  until Bullseye answers. Editing any value it asks about takes the question away: press **Save**
  again, and Bullseye asks about the new value, never the old one. A value that was beyond the preset already
  does not hold up other changes.
- **Both are written to the audit log:** choosing a preset with each value it set, and each value
  saved beyond the preset with who saved it, the setting, the old and new value and what the preset
  suggests. No face data is ever written there.

Each module that has a screen also has a feature in the [user permissions](./users.md#features):
**Licence plates** is offered there only while the module is on.

## The analysis budget

On **Settings › Intelligence**, the **Analysis budget** tab shows how much time Bullseye has spent
analysing recorded footage in the last hour and tonight, decoding included, against what it may. It is shown to administrators while
a module of recorded footage is on.

| Setting       | Key                             | Default            | Range         |
| ------------- | ------------------------------- | ------------------ | ------------- |
| Hourly budget | `analysis.tier2_hourly_seconds` | 600 s (10 minutes) | 0 to 3600 s   |
| Night starts  | `analysis.overnight_from`       | 01:00              | a time of day |
| Night ends    | `analysis.overnight_to`         | 06:00              | a time of day |
| Night budget  | `analysis.overnight_seconds`    | 3600 s (1 hour)    | 0 to 86400 s  |

- **The hourly budget is counted over the last hour, rolling.** It is the whole job's time,
  decoding of the footage included, of every module together.
- **A camera can have its own share.** The hourly budget is also in each camera's panel, under
  **Detection**, while a module of recorded footage is on: that camera's work stops at its own
  share even when Bullseye has room. Without one, a camera may use the whole global budget.
- **The night is extra.** Between **Night starts** and **Night ends**, in the server's time zone, work
  the hour holds back may run within the night budget, on top of the hourly one. A night that ends
  before it starts ends the next morning; with both the same there is no night.
- **Alerts are never held.** Work that can raise an alert runs at once: a vehicle that is already
  part of an alert, or one on a camera where a filter could fire on its read (such as a plate
  list's filter). It is still counted against the hour, so the meter can show **Over the budget**.
  Everything else waits for room in the hour or for the night.

The card says how many jobs wait for the budget and when work resumes, such as "tomorrow at 01:00".
Jobs held back by a camera's own share are counted apart.

### The order of work

The queue takes work that can raise an alert first, then the other reads of new footage, then
**Re-analyse footage**, so a long re-analysis never holds up new footage. Only Smart search's catch-up
of older footage and the second look at skipped moments come after it. Among work of the same kind,
the module that has used least of the last hour goes first. The whole order, and how background work
shares the server with live detection, is on [Background analysis](./background-analysis.md).

## The backlog

**Backlog**, under the budget, lists the work waiting per camera and module:

- **Waiting:** the jobs in the queue.
- **Held:** of those, the jobs the budget holds now.
- **Oldest:** how long the oldest has waited.
- **Skipped:** jobs dropped in the last two days because their footage was deleted before they
  could run.
- **This hour:** that camera and module's analysis in the last hour, against the camera's own
  share when it has one.

Each module of footage has its own rows, named as the module: **Licence plates** and, once it
runs, **Face recognition**, one row per camera it is on for.

A backlog that only grows means the budget is too small for what the cameras see: raise the hourly
or the night budget, give a busy camera less, or switch the module off where it is not needed.
On a phone the backlog is summed per module, its cameras listed under it.

## Re-analyse footage

**Re-analyse footage** (a re-index) runs a module's current model over recorded footage again,
such as after a model update. It is on the **Analysis budget** tab of **Settings › Intelligence**, for administrators.

1. Press **Re-analyse**.
2. Pick the **Module**, the **Cameras** (**All cameras** it is on for, or some) and the **Time**: a
   span that has ended. The module must be on for each camera picked.
3. **Next** says what will happen and roughly how many hours of footage it is. **Start** queues it.

- **It runs within the budget,** after the reads of new footage, so a long one may take a while.
- **A track read again with a new result loses its older results** of this module. A track whose
  footage is gone, or where nothing is found this time, keeps its older ones.
- **Old matches never notify.** A plate found on a list by a re-analysis is recorded and found by
  a search, but pushes no one.
- **Runs** are listed with their progress ("12 of 40 tracks") and state: Waiting, Running, Done
  or Cancelled. **Cancel** stops one: what was read again stays replaced, the rest keep their
  results.
- Above the runs, a line per module says how many hours still hold results of an older model.

The same is available to administrators through the API, under `/api/v1/reindex`.
