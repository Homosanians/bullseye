---
title: Face recognition
---

:::note[Model files first]

Face recognition can be switched on, but it runs only once its model files are installed. Saving its
switch downloads them, after the line under it said how much they are; no upload is needed. The
optional body re-identification file is the one that is still uploaded. While it is off its tab says **Off**; switched on without the files it says
**Needs models**, and no face job runs. See
[The face models](models.md#the-face-models).

:::

With the Face recognition module on, Bullseye looks for faces on the people its own object
detection tracks, compares each face with the people you have enrolled, and names a person only
when the face is close enough to one of their samples. Every name says how it was made and how
sure Bullseye is. A face list can notify you when someone on it is seen.

Faces are read on a server whose analysis worker can run the module, from the recorded main
stream, and the module is off on every camera until you switch it on. While it is on for some
cameras, a camera added later has it off; while it is on for all cameras, a camera added later has
it on too.

## What it does and does not do

- **It names only people you enrolled.** A face is compared with the samples of the people on the
  **Faces** screen and nobody else. A face that is close to no one stays **Unknown**. Bullseye
  never looks a face up anywhere: it has no hosted search, and the comparison runs on your server.
- **Unknown faces are grouped, never named.** Faces that named nobody are grouped by how alike
  they are, so you can name a person once, but a group is worked out when you look at it and is
  never stored as a person (see [The Faces screen](#the-faces-screen)).
- **A suggestion never counts as a name.** A face a little below the match threshold may suggest
  someone ("Might be Person A"), and so may a face above it that the track's other faces outvote
  (see [How a track's faces name a person](#how-a-tracks-faces-name-a-person)). The face still says **Unknown**: a suggestion has no word, never
  notifies, never puts the person on a list, and is not found by the **Person** filter.
- **The middle tier.** On cameras where faces are often small, the faces of one track can be
  checked against each other with the person's body, within that track only. When at least two
  large faces of the track that the body check ties together agree on one person, the name or
  suggestion says **face crops + body** instead of **face**. The score is still the best single
  face's, and only a face at least **Minimum face height** tall ever names or suggests anyone.
- **Body re-identification never names anyone.** The body check only tells whether two pictures of
  one track show the same person. It never compares a body with an enrolled person, never links
  two different tracks, never makes or raises a suggestion, and its vectors are thrown away when
  the track's job ends.
- **One exception, only when an admin measures.** The [body matching measurement](./body-matching.md) groups the image vectors
  smart search stores for person tracks by the person a face named, in memory, to count how often the same person's body matches
  across cameras and days. It shows numbers only, never names anyone, keeps no vectors or links, only the latest numbers, in memory
  until a restart, and runs only when an admin starts it.
- **A face is never enhanced.** Faces are cut from the main stream's own pixels and only ever
  scaled down. A picture that was enlarged or enhanced is refused before a face is looked for.
- **Faces are never averaged.** Each sample of a person and each face of a track keeps its own
  vector, and a match is scored by the closest pair, so a brief clear moment is not lost in a
  blur of others.

## Placing the camera

A face is small and turns away easily. A camera that covers a yard well is often poor at faces; one
placed for them does far better.

- **At about head height, where people face it.** Point the camera at a door, a gate or a corridor
  that people walk towards, not steeply down from a roof. A face seen from far above or from the
  side scores lower and may name no one.
- **Big enough.** A face must be at least **Minimum face height** high on the main stream's
  picture to be compared (`faces.min_size`, 80 pixels by default, 16 to 400). A face to be
  enrolled must be at least 80 pixels high whatever the setting. A smaller face never names or
  suggests anyone; on a camera with the middle tier it can only tie a track together.
- **Recognition may go lower than samples.** You may lower **Minimum face height** under 80
  pixels, say to 64, so smaller faces are recognised. The sample floor stays 80 pixels: a face of
  64 to 79 pixels can name someone but never becomes a sample. The screens know this: such a face
  offers no **Add as sample** or **Identify** and says why, such as "Too small: 70 px, needs 80".
- **Sharp and lit.** Bullseye looks at a person track when it is confirmed, and again when the
  track ends unless it is surely named already, at up to 5 moments where the person was largest. Each time it compares the best 3
  faces by size, sharpness and how frontal they are. Give the camera light at night and a short
  enough shutter that a walking face does not smear. See [How faces are picked](#how-faces-are-picked).

## Setting it up

1. **Switch object detection on for the camera.** Faces are looked for only on the people that
   detection tracks, so a camera without detection finds none.
2. **Switch the module on** on the **Face recognition** tab of **Settings › Intelligence**, for
   every camera or for some. How the switch works is on
   [Modules and analysis](./modules.md#switching-a-module-on).
3. **Let its models download**, about 16 MB: saving the switch starts it (below).
4. **Give users access.** Only admins see named people until you give others the **Face
   recognition** feature; see [Who sees named people](#who-sees-named-people).
5. **Enrol people** from the faces Bullseye saw: **Identify** on any face or group of unknown
   faces, then put them on lists from their card on the **People** tab.

### Installing the models

Face recognition needs two models and can use a third. They are on the **Models** tab of
**Settings › Intelligence**:

- **`scrfd-500m`** finds faces and their landmarks inside a person's box;
- **a face embedder** turns each face into the vector Bullseye compares: **MobileFaceNet**
  (`arcface-mbf-w600k`) or **ResNet-50** (`arcface-r50-w600k`);
- **`osnet-x0-25`**, the body re-identification model, is optional: only the middle tier uses it.

Switching the module on downloads the face finder and **MobileFaceNet**, when no embedder is installed
yet. The face finder and the embedders also download from their cards, and the optional body re-identification
model is uploaded on its card; Bullseye checks each file before it is installed. What each model does, and what switching the embedder means for the people you
enrolled, is on [Model library](./models.md#the-face-models).

### Its settings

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
- **Minimum face height** (`faces.min_size`): 16 to 400 pixels, 80 by default. Faces shorter than
  this on the main stream's picture never name or suggest anyone.
- **Middle tier** (`faces.middle_tier`): **Automatic**, **On** or **Off**. The faces of one track
  are checked against each other by the person's body, within that track. Faces shorter than
  **Minimum face height** are kept too, but only to tie the track together: they never name or
  suggest anyone. When two or more large faces tied together agree on a person, the method shown
  is **face crops + body**; the name itself still comes from the best single face. **Automatic**
  runs it on cameras whose main stream is 4 MP or less, where faces are often small, and only
  while the body re-ID model is installed; **On** runs it on every camera, and without the model
  faces are compared one by one and the server's log says, once per camera, that the model is
  missing; **Off** runs it on none.
- **Keep face vectors of unknown people for** (`analysis.face_embedding_days`): 0 to 3650 days, 14 by default. A face vector is what
  Bullseye compares faces by. The vectors of sightings whose faces named nobody are deleted once
  they are this many days old; the face pictures are not deleted by this row. **0** keeps the
  vectors as long as the objects they belong to. A shorter time keeps less about people you do not
  know.
- **Break between pushes about one person** (`faces.list_cooldown`, for all cameras only): 0 to a
  day, 60 seconds by default. A face list without a break of its own follows it. See
  [When a face list notifies](#when-a-face-list-notifies).

## Who sees named people

Face recognition is a [feature of its own](./users.md#features) in each user's panel, with two
levels. Admins have both. Every other user has neither until an admin gives it, whatever cameras
they see: seeing every camera alone shows no one.

- **View:** the Faces screen's people and face lists. A face, its picture, the person it names and
  a push or e-mail naming them come only from a camera whose recordings the user may watch.
- **A person's pictures keep their camera.** Each sample remembers the camera its face was seen
  on, so its picture is shown only to users who may watch that camera, even after the sighting
  itself is deleted. A sample from an uploaded photo has no camera, and neither has a sample kept
  before Bullseye remembered its camera: those are shown only to users who may watch every camera.
- **Who you are shown.** The people list, a list's people, a person's page, Search's **Person**
  filter and the audit log show you a person when at least one of their pictures comes from a
  camera whose recordings you may watch, or when a face on such a camera named them: whoever may
  see a face may see who it named. You see only the pictures you may see, and a face list's count
  of people counts only the people you are shown. Users who may watch every camera see everyone.
- **Manage:** also enrol, rename, merge and delete people, add and remove samples, make, rename
  and delete face lists and change their break, mark matches right or wrong, and read and accept
  the calibrated threshold. A face from a camera the user may not watch cannot be enrolled or
  reviewed by them, and a person they are not shown cannot be renamed, put on or taken off a list,
  given a sample, merged or deleted by them: Bullseye answers as if there were no such person.
  Enrolling from an uploaded photo also needs every camera, because a photo has no camera of its
  own.

Bullseye decides all of this in one place, so the screen, the pictures, the notices and the
calibration always agree.

## People and their samples

A person is a name and their samples: the faces Bullseye compares new faces with. These rules
hold for every person:

- **Only a user with Face recognition at Manage enrols a person** (admins have it), and every
  enrolment, rename, sample added or removed, list change and delete is written to the audit log
  with who did it. The row names the person as they are when it is read, so a rename shows in
  older rows too.
- **A person's sample is a clear face.** Of the faces of one sighting, Bullseye takes the best
  that is at least 80 pixels high (or the camera's minimum face size, if that is larger) and sharp
  and frontal enough. A smaller face never becomes a sample, never names anyone and never suggests
  a name. If a sighting has no such face, nobody is enrolled from it. A sample comes from a face
  Bullseye saw on one of your cameras, or from a photo you upload (see
  [Enrolling from a photo](#enrolling-from-a-photo)).
- **Each sample is kept on its own.** A person has up to 20 samples; a better face replaces the
  weakest. Bullseye never averages a person's faces into one: a face is compared with every
  sample, and the closest one counts.
- **A sample is a copy.** It stays when the sighting it came from is deleted by retention, and it
  goes only when it is removed or its person is deleted.
- **Deleting a person deletes everything Bullseye holds for them**, so they are never matched,
  grouped among unknown faces or found by name again. A person can be deleted while face
  recognition is switched off. See [What deleting a person removes and keeps](#what-deleting-a-person-removes-and-keeps).

**The People tab** lists the people you are shown: each one's face, name, how many times they
were seen and when last, counting only the faces that named them on cameras whose recordings you
may watch. **Search people** narrows the list by name. With Manage, **New person** makes a person
by name, from a photo or with no sample yet; a person with no sample names no face until one is
added.

A press on a person opens their card beside the list (on a phone, in its own view, with a back
arrow to the list), and where they were seen beside that:

- **Their face**, the best of their samples, with **Upload photo** (Manage) over its corner (see
  [Enrolling from a photo](#enrolling-from-a-photo)).
- **The name.** With Manage it is a field: change it in place. **…** next to it holds
  **Merge into…**.
- **Last 24 hours**: how often the person was seen each hour of the last day, a bar an hour, from
  their sightings on cameras you may watch.
- **Samples**, each its own face. With Manage, **Remove** shows on a sample under the pointer and
  takes it at once. On a touch screen, **Select** puts a box on each sample: tick some and press
  **Remove** with their count, which asks first. If some cannot be removed, they stay ticked and
  **Remove** says how many and why. With one sample cut from a sighting ticked, **Identify** adds that
  face to someone else (it stays this person's sample too; see
  [Saying who a face is](#saying-who-a-face-is)).
- **In lists:** the face lists the person is on. **Change** (Manage) shows the lists to tick.
- **Delete, Cancel and Save** (Manage). A new name and the ticked lists wait for **Save**, which is
  disabled until something changed and turns busy while Bullseye saves; the card then closes (on a
  phone, back to the list). **Cancel** puts back what you changed. **Delete** says what goes before
  it does anything (see [What deleting a person removes and keeps](#what-deleting-a-person-removes-and-keeps)).
- **Seen N times**, beside the card: the person's sightings on cameras you may watch, newest
  first, as two grids of faces with the camera and time; **All cameras** narrows them to one
  camera. A press on a face plays its moment.
  - **Can be a sample**: the faces that pass the sample rule. With Manage, **Add as sample** over a
    face (on a phone, in the face's **⋯**) adds it to the person's samples at once, with nothing to
    confirm: it is the same person. A face that is a sample already says **Already a sample**.
  - **Too small or unclear**: the rest, with no add. The (i) on a face says why: **Too small: 70 px**
    (under 80 pixels, or the camera's minimum face size if that is larger), **Turned away**,
    **Blurred**, **Face unclear** or **No face kept** (its picture is gone).

  Bullseye decides which grid a face is in by the same rule it uses when adding, so the screen
  never offers an add Bullseye refuses. Should a face change between the list and the press, the
  refusal says the real cause on the button, never a general error.

### Saying who a face is

**Identify** (Manage) says who a face is: someone already enrolled, or a new person. It is on
every face Bullseye shows: a group of **Unknown faces**, a row of **Recent sightings**, a face in
an event's details (from Events, Search or the feed), and a person's sample. It opens one picker:

- **Looks like** comes first: the person the face already names (with the word that named them),
  or the person a group looks like. A suggestion is no name, and is never offered here.
- **People** follows: everyone else you are shown, with their face.
- **Typing** narrows the people by name, and the last row is **New person:** with what you typed.
  What you typed highlights a person only when it is their whole name (in any case); otherwise it
  highlights **New person**, so typing "Person" never picks "Person A". The arrow keys move the
  highlighted row, and Enter picks it.

Picking a person asks once, in the picker: "Add to Person A?", with **Back** and **Add**. **Add**
adds the face, or the group's faces, to them. Picking **New person** makes that person from the
face or the group at once; if the faces look like someone already enrolled, it asks first:
**Add to Person A** (the faces become theirs) or **Make a new person**. The picker does not ask for
lists: a new person's lists are set on their card, **In lists**, **Change**, where every person's
lists are kept, so a list is chosen in one place whether the person was just made or not. On a person's sample, **Identify** offers only the other people, and
no new person.

- **Which face.** From a sighting, its best face that is fit to be a sample (at least 80 pixels
  high, or the camera's minimum face size if that is larger, and sharp and frontal enough). From a group of unknown
  faces, the faces of up to five of its tracks that look alike to the person picked and to each
  other, as naming a group takes them (see [Which faces of a group are enrolled](#which-faces-of-a-group-are-enrolled)).
  Each sample keeps the camera it was seen on. A face too small or unclear is refused with the
  reason, and nothing is added. **Unknown faces** shows only groups with at least one face fit to
  be a sample, by this same rule, so a group you can open there can be named.
- **The 20-sample cap.** A person with 20 samples keeps the best 20: a better face replaces the
  weakest, and a face no better than all of them is refused with that reason.
- **A face that names someone else asks first.** When the face already names someone you are shown
  (with the word that named them), or is already one of their samples, or a group looks like
  them, the picker says "This looks like Person A" and offers **Add to Person A** or
  **Add to Person B anyway**, Person B being the one you picked. It never adds the face to
  someone silently. A suggestion is no name, and never asks.
- **Once.** Picking the person twice, or adding a face that is already the person's sample, adds no
  second sample and writes one audit row. The track is then matched again quietly, so its face
  names the person from then on and no list notifies for it.
- **Who may.** Face recognition at Manage, and the recordings of the face's camera. A face, a group
  or a person you are not shown is answered as if it were not there.

### Correcting a face

A named face's **⋯** (Manage) corrects it in place, wherever it is shown: a row of **Recent
sightings**, a face of **Seen N times**, and a sighting of an opened group (there against the person
the group looks like). The row changes where it is; the list keeps its place and what it has read.

- **Not Person A** takes the sighting off that person. Bullseye keeps that this track is not them,
  so no later look at it (a re-index, a catch-up, naming a group it is in) names it as them again.
  It deletes no face, no sample and no event: the sighting becomes unknown, or names someone else
  it matches. A merge carries it to the person kept; deleting the person removes it.
- **The sample it matched.** A named row shows, beside its claim, the person's sample the name
  rests on. When that sample caused the wrong name, **Not Person A** shows it and offers **Remove
  that sample too**. If the Not is saved but the sample cannot be removed, the row still changes at
  once and says, in red, that the sample was not removed and why. A sighting named before Bullseye
  kept this shows none.
- **On a phone or a touch screen** the **⋯** opens its commands in a sheet from the bottom edge.
- **Move to…** opens the Identify picker without the person it is taken off: pick someone else, or
  a new person. It is **Not Person A** and an add together, by the add's own rules and questions
  ("Add to Person B?", a face that looks like someone else). When the face is itself one of Person
  A's samples, the confirm says "Also removes it from Person A's samples": that sample leaves Person
  A's gallery, so it can never name Person B's face as Person A. A move is one change: the new
  person, the sample, the removal and the Not are all saved, or none is.
- **Split off earlier.** A face split off from a person's group (see Split off) asks once before it
  is added to that person: "Split off from Person A earlier; add anyway?".
- **Adding it back.** Any add of a face to a person you said it is not asks first: "You said this
  is not Person A. Add anyway?". This holds when the Not was said in another tab or by someone
  else. **Add anyway** adds it and takes back the Not.
- **Filtered lists.** A row you correct leaves a list whose filter no longer finds it (a person's
  sightings, unknown faces), rather than staying with its new name.

### Enrolling from a photo

**Upload photo** on a person's card adds a face from a photo to them; **New person** can make a
person from a photo the same way. Choose a photo: Bullseye shows the face it found, as the square
picture it would keep, and nothing is saved until you press **Save** (or **Create**).

- **What leaves your browser.** The browser opens the photo, turns it upright, makes it smaller if
  it is larger than 1280 pixels on its long side (never larger), and sends only its pixels. The
  photo's file, and the metadata in it (EXIF, the place it was taken, the phone or camera that took
  it), never reach Bullseye.
- **What is kept.** Only the face's square picture, cut from those pixels and written as a new
  picture with no metadata in it, and the face's vector, as for any sample. The photo itself is not
  kept anywhere. A photo you check but do not save is forgotten after 10 minutes (a manager holds
  at most 4 at once), and nothing of it was written. Once saved, only that it was saved is
  remembered: saving it again to the same person gives the same answer, never a second sample;
  saving it to anyone else is refused; and once its person is deleted, merged into someone else
  or no longer shown to you, saving it again gives nothing at all.
- **What is refused.** A photo with no face or with more than one face, a face under the minimum
  face size (`faces.min_size`, and never under 80 pixels), and a face not sharp or frontal
  enough. The reason shows under **Choose a photo**. The photo is never enhanced or enlarged to
  pass.
- **How faces are counted.** Bullseye finds the face to keep on its detector's usual 320 pixel
  square, then, on detectors that take any size, counts the faces again on a 640 pixel one, so a
  small face in the background still counts. A detector exported at one fixed size counts on its
  own square only, and the AI host's log says so when it loads.
- **The sample.** It counts as an upload: it has no camera, so it is shown only to users who may
  watch every camera, and it follows the 20-sample cap. It is matched like any other sample.
- **Who may.** Face recognition at Manage and the recordings of every camera, because a photo has
  no camera of its own (the same rule as deleting a person with a sample of no camera). Each save
  is written to the audit log; saving the same photo twice adds it once. Bullseye's AI host must
  be running face recognition (on for at least one camera) to read a photo.

## Face lists

A face list is a named set of people, such as Staff or Family. On the **Lists** tab, a user with
Manage makes a list (**New list**), renames it, deletes it, puts a person on it (**Add a person**)
and takes one off (**Remove**). Each of these is written to the audit log.

- **A face is on a list only through the person it names.** A suggestion never puts anyone on a
  list, and a person on no list is still named wherever faces show.
- **Every list has a filter,** made with it and named after it, whose one condition is **On a
  list**, that list. It belongs to face recognition, not to a person, so lists of filters show it
  under **Face lists**. **Open its filter**, in the menu (**⋯**) of the list's card, leads to it. You
  can change what it matches and who it tells, but not its name, and you cannot delete it there.
  Renaming the list renames its filter too. Deleting the list deletes its filter, with who followed
  it; its people stay enrolled.
- **Notify me** on a list's card is your own subscription to that filter: on, you are told when
  someone on the list is seen; off, you are not, and everyone else still is. It saves at once.
  Whoever made the list starts with it on. The channels and a pause are in the filter; a filter you
  leave and follow again later starts with the usual ones. How often you are told is the list's own
  break, below.
- **A list whose filter was deleted gets it back** the next time Bullseye starts, with no followers:
  turn **Notify me** on again. Until then the card says that the list notifies no one.
- **For one person, no list is needed.** **New filter** on the person's page opens the filter editor with
  them ticked under **By name**, their name as the filter's, and **Notify me** on. Nothing is made until
  you press **Save**. Once a filter of that person alone, on any camera and at any time, notifies you, the
  page says **Open filter** instead and opens it to change. Anyone who sees the person can do this.
- **Any other filter can use the list too,** under **Add condition**, **On a list**, together with the
  lists of other modules: see [Lists and plates in a filter](./plates.md#lists-and-plates-in-a-filter).
- **A list's break between pushes** is under **Change break** in the card's menu: see
  [When a face list notifies](#when-a-face-list-notifies).
- **Lists are not ranked.** A person on two lists is matched on both, and each list's filter
  notifies on its own.

## The Faces screen

The **Faces** screen has four tabs: **People**, **Lists**, **Recent sightings** and **Unknown
faces**. Users with Face recognition at View see all four. Only users at Manage see the buttons that change something.

- **Recent sightings** lists the faces Bullseye saw, newest first, and only from cameras whose
  recordings you may watch. A press on a face plays its moment, from the same lead-in as an
  event. A sighting is the track's face event, so a track is listed only while the face event
  kind is recorded for its camera, and only while its face is kept: once retention deletes an
  unknown face, its sighting leaves the list (the event stays). A page holds at most 50 faces,
  and **Show more** brings the next. With Manage, each row has **Identify** (see
  [Saying who a face is](#saying-who-a-face-is)). Every answer of it makes the face a sample, so a
  face that cannot be one (too small, not sharp or frontal, marked small) has none: a muted line
  says why instead, such as "Too small: 70 px, needs 80". The face in an event's details does
  the same.
- **A name comes from the match, never from the list.** A sighting names a person only when
  the match stored the method, the score and the word with it, and the person is still enrolled.
  A deleted person's sightings, and any face whose match is incomplete, say **Unknown**.
- **A name always says how it was made and how sure:** the method, the score and the word, such
  as "face 82%, likely" (see [How sure a face match is](#how-sure-a-face-match-is)). A face
  that names nobody says **Unknown**.
- **A suggestion is never a name.** When a match only suggests someone, the face still
  says **Unknown**, with a muted line under it: "Might be Person A, face crops + body 47%". A
  suggestion has no word and never notifies. Bullseye suggests someone only when at least one face
  of the track, at least **Minimum face height** tall, scores at or above the match threshold
  minus 5 points. The body check never makes a suggestion and never raises one.
- **A small face never names anyone.** A face shorter than **Minimum face height**, or a link
  made by the body check alone, may tie a track together. The screen still shows that face as
  **Unknown**, never as the person.
- **Unknown faces** groups the faces that named nobody by how alike they are, with how many times
  each group was seen, when, and on which cameras. Two groups join only when their faces are, on
  average over every pair, at least as alike as the **Match threshold** for all cameras; a face
  alike only to its neighbour never pulls in a third face unlike the first. Two groups of several
  sightings join only through two faces that each have at least two faces of other sightings alike
  to them, so one stray face alike to two people never merges them. The faces of one track are
  always together, and two sightings seen at the same moment (within a second) on one camera are two
  people, never one group. Unclear faces (see [Which faces are recognised](#which-faces-are-recognised))
  are in no group. A group is not a person and is never stored as
  one: Bullseye works the groups out each time the tab is opened, from the newest faces (at most
  600 of them, of the newest 4000 face vectors). When those bounds leave older faces out, the tab
  says **Showing the newest unknown faces**. Small faces are in no group. A face from a camera whose recordings you may not
  watch is left out before the groups are made, so it never shows and never joins two of your
  faces into one group: someone who watches fewer cameras may see a smaller group, or none.
  Faces older than their camera's `analysis.unknown_face_days` are in no group.
- **Only groups you can name are shown.** The tab is for naming people, so a group is shown only
  when at least one of its faces is fit to be a sample: at least 80 pixels high, or its camera's
  **Minimum face height** if that is larger, and sharp and frontal enough (the rule of
  **Which face** in [Saying who a face is](#saying-who-a-face-is)). A group of faces that are all too small, blurred or turned
  away is missing from the tab, because naming it would be refused. Its faces are not deleted: they
  stay in **Recent sightings** and are found by the Events search's **Unknown faces** filter until
  their camera's `analysis.unknown_face_days` takes them. The groups are worked out first and
  checked after, so the faces unfit to be a sample still join the group of a face that is fit, and
  a group's count, cameras and days include them.
- The groups are a grid of faces. Each tile shows the group's best face, the camera it was seen
  on (or how many cameras) and how many times it was seen. **Most seen** puts the groups seen most
  often first, **Most recent** the ones seen last. The time choice (**Last 7 days** at first, then
  **Today**, **Last 24 hours**, **Last 30 days** or **Any time**) shows only the groups last seen
  in it. There is no "Broad … Precise" control: the groups always follow the **Match threshold**
  for all cameras.
- **Opening a group** (a press on its face) shows it beside the grid, or in a sheet from the
  bottom on a phone: how many sightings, on how many cameras, from which day to which, and whom
  it looks like when you are shown them. Under that is every sighting of the group, one per
  track, newest first and by day, each with its face, the time and the camera, 50 at a time
  (**Show more**). A press on a sighting plays that moment.
- **Split off** (Manage) takes faces that are someone else out of a group: tick their sightings
  and press **Split off 2**. The sightings ticked become a group of their own (alike to each
  other, they stay together), and the rest stay where they were. Nothing is deleted: no face,
  face vector, track or sample. Bullseye only notes, apart from the faces, which tracks were
  split off and which stayed, so the two sides are never joined again however alike their faces
  are, and a re-index of their faces changes nothing. The same split again changes nothing. A
  face seen later joins the side it is most alike to, never both, and never joins the two. This
  holds once a side is named, and for a side older than the newest faces Bullseye groups: a
  group split off from someone never looks like them, and **Identify** refuses to add it to them
  ("These faces were split off from Person A, so they are not added to them"). A
  split sighting goes on following its camera's retention like any unknown face, and the note
  goes with its track. Only sightings you may watch can be split, and never every sighting of a
  group (nothing would be left): **Select all** leaves the group's best face, and with every
  face ticked **Split off** waits and says to leave one.
- **Identify** (Manage) names a group (see [Saying who a face is](#saying-who-a-face-is)).
  As a **New person**, of the group's tracks, up to five whose best faces look alike to each other
  each give that face (fit to be a sample: at least 80 pixels high, sharp and frontal enough), and
  each sample keeps the camera it was seen on (see [Which faces of a group are enrolled](#which-faces-of-a-group-are-enrolled)).
  Picked as someone already enrolled, the group's faces alike to them become their samples. If no
  face of the group is fit, nobody is made and Bullseye says why at once, before it asks whom the
  group looks like. The group's tracks are then
  matched again against the person, so their faces name the person and the group goes: a
  group is named once. This is a correction of the past: there is no push or email for past
  events, by any filter, and a past event is only rewritten while it is still kept (one deleted
  is never made again, nor a face retention took). Picking twice makes one person; another
  manager sending the same naming makes their own request, and finds the group gone once named.
- **A group that looks like someone already enrolled says so.** When a face of the group is
  alike to a track that already names someone, or that a sample was enrolled from (such as a face
  of a named group that the new samples did not take), and adding the group to that person would
  add at least one of its faces by the rule below, the group's tile says "Looks like Person A", and
  **Identify** offers Person A first. A link alone is not enough: a group whose faces could not be
  added to them looks like no one. Picked as anyone else, Bullseye first checks that adding to the
  person picked would add a face (else it says why at once), then asks: **Add to Person A** or
  **Add to Person B anyway**. So every add offered is one Bullseye takes. Bullseye knows this from the stored
  faces, so it holds after a restart. It tells only about a person you are shown; a link to
  someone you may not see is never told. Faces of named tracks only say whom a group looks like:
  they never join two groups and are never shown or counted in one. The naming is written to the
  audit log.

#### Which faces of a group are enrolled

A group's faces are alike on average, not each to each: two people can still share one group when
their faces are alike enough overall (a turned head, a blurred frame). So a group never gives all
its faces to one person:

- The bar is the **Match threshold** plus `faces.high_margin`.
- Adding to someone: a face can be added only when it is at least as alike as the **Match
  threshold** of its camera to one of that person's samples, the rule that names a face. Bullseye
  starts from the face most like them. A face under it is never added, however the group chains it
  to them. When no face reaches it, nothing is added and Bullseye says the group does not look
  enough like them. When the person's samples are all of another face model, nothing can be
  compared and Bullseye says so.
- Naming a new person: Bullseye starts from the group's best face.
- It then takes, best first, each face at least as alike as the bar to **every** face already
  taken, up to five.
- A face between two people, alike enough to both, can still be added to one of them. Only a
  person's eye can tell; showing each face of a group to tick is planned next.
- The faces that do not agree stay unknown. They are not enrolled and not matched again with the
  group, and they show again as a group of their own. Its card says whom it looks like ("Looks like
  Person A") for as long as it is shown. The audit log says how many faces were left out.
- When **Add to Person A** is pressed, the dialog sends Person A with it (Bullseye refuses the
  answer without it). If the group has come to
  look like someone else meanwhile (a newer face of them joined the chain), Bullseye asks again
  about that person rather than adding the faces to them.
- Only a face fit to be a sample (at least 80 pixels high, or the camera's minimum face size if
  that is larger, and sharp and frontal enough) is considered. A group can be shown and still have
  none: its faces are large but blurred or turned. Naming it, or adding it to someone, is refused
  with that reason. A group whose usable faces are all already that person's samples says so.

## Faces in Events, Search and the feed

Faces show outside the Faces screen too, only for users with Face recognition at View, and only
for faces from cameras whose recordings they may watch.

- **Person** and **Unknown faces** are filters of the Events page's search, drawn only while face
  recognition is on. **Person** lists the people you are shown; ticking some finds the faces that
  named any of them, with the word that named them. A suggestion never counts as the person.
  **Unknown faces** finds the faces that named nobody, suggestions included. With both, a face
  found by either is shown. A person is asked by id, so renaming them changes nothing. You are
  shown a person when one of their pictures comes from a camera whose recordings you may watch,
  or when a face on such a camera named them: whoever may see a face may see who it named. Anyone
  else is not offered, and asking for them by id finds nothing, as asking for nobody does: the
  search never tells who exists. The people ticked stay in the page's address, so a bookmark or
  Back can still ask for a person who was deleted or merged since. That person finds nothing and
  the others are searched as usual; the search never fails because of them. A user who sees a
  camera's events but not its recordings finds no face from it. If Face recognition is switched off
  while a page still asks for a person or unknown faces, the search says Face recognition is off,
  with **Switch Face recognition on**, a link to its tab in Settings, Intelligence.
- **Saved filters, the feed and notifications** hold the same two conditions (`identity_match`
  and `unknown_face`): in the filter editor they are **By name**, which also holds the vehicles that
  [Licence plates](./plates.md#lists-and-plates-in-a-filter) knows, and **Unknown face** under
  **Add condition**, offered while face recognition is on and you have it at View, and a filter
  saved as a copy of the search keeps them. Every place that reads a filter decides its faces for
  the person reading it, event by event: the feed, Search's saved filter, the editor's preview and
  counts, "Why is this here?" and each notification's recipient find a face only on cameras whose
  recordings they may watch, and only with Face recognition at View. For anyone else the face
  part of the filter finds nothing and the rest of it works as ever, so a public filter shared
  with them, or your own filter after you lose Face recognition, keeps working and never shows an
  error. A notification from a filter with a face condition names the person
  only to a recipient who may see that face (Face recognition at View and the camera's
  recordings): "Person A, Door", with how sure Bullseye is, or "Unknown face, Door"; a push
  also carries the face's picture, an e-mail never does. Everyone else told by the filter gets its
  name and the camera, never the person's name nor the face; a notification sent again later is
  checked again for who receives it then. Each person a filter names has a break of their own, the
  camera's break between notices and 5 minutes at the least: nothing else that happens on the
  camera, nor another person of the filter, holds the notification back, and the same person seen
  again within it is counted into their next one. With a time under **At most once every** the
  filter also sends at most one in that time for each camera; one shorter than 5 minutes does not shorten a
  person's own break. A face of one pass notifies you once, however many of your
  filters match it, and a filter that is held back never keeps another from telling you. The person's
  detection has a notice of its own: with a filter for people on that camera too, you get one for the person
  seen and one for who it is. Old footage read again notifies no one, neither of a name nor of an unknown face.
  **Rules** for everyone (Urgency, Keep footage, Follow with a PTZ camera) are not offered on a filter that asks who was seen, by name or an unknown face, and
  Bullseye refuses them for now, with the reason: a rule acts on the detection, not on who it was, so it
  would never act on them.
  Everyone the filter tells is still told; only those who may see who it was get the name. A rule
  kept from before may only be turned off or removed. A filter that has a rule cannot take such a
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
- **Identify** (Manage) on any face, named or not, adds it to someone or makes a new person
  from it, the person it names offered first (see [Saying who a face is](#saying-who-a-face-is)).
  As a new person, the face's best crop that is fit to be a sample (at least 80 pixels high, sharp
  and frontal enough) becomes their sample and keeps the camera it was seen on; a smaller face only
  ties a track together and is refused, and nobody is made. It never adds the face to someone
  silently. Picking twice makes one person (each manager's request is their own); adding a face
  that is already theirs adds no second sample. The track is then matched again quietly, so its
  face names the person from then on and no list notifies for it. The enrolment and the sample are
  written to the audit log.

## How faces are picked

A person is usually nearest the camera, so their face is largest, just before they leave the
picture. Bullseye picks faces so that this moment is read.

- **Two looks at a track.** Bullseye reads a person track around the moment it is confirmed,
  and again when it ends. A name from the first look stops the second only when it is sure: at
  least 2 faces agree on the person and the best of them could be a sample (80 pixels or more,
  quality 0.30 or more). A name resting on one face, or on a small or soft one, still gets the
  near look, and so does every track that names no one. After each look the track is decided again
  from all its faces, so the second look can confirm a name, change it or take it back.
- **A changed name never pushes twice.** When the second look changes a name the event already
  carried, or takes it back, the event is corrected quietly: no push, e-mail or list notice for
  the new name, and no unknown-face notice for a name taken back. Only a first name (from Unknown
  or a "Might be") or the same name again may notify.
- **The near moment counts.** The second look reads up to 5 moments where the person's box was
  largest, half a second apart at least. A box cut at the bottom of the picture counts: a person
  close to the camera is cut at the feet while their head is whole. A box cut at the top or a
  side never counts, as the head itself may be cut there.
- **The head, at its own resolution.** For an upright person whose box is more than about 270
  pixels high (320 with a tenth added above and below), the face detector reads only the top of
  the box: its top 30%, a tenth of its height above it, and a quarter of its width on each side.
  That crop is read at up to 480 pixels instead of the whole box squeezed into 320, so the
  detector sees a near face about twice as large. Upright means a box at least twice as tall as
  wide; a box cut at the bottom of the picture shows only the person's top part, so there it means
  at least as tall as wide, and the crop reaches at least 0.8 of the box's width down, so a person
  cut at the knees or the chest keeps their chin in it. A smaller box, or a person lying, bending
  or sitting, is read whole as before. Either way the face is cut and aligned from the main
  stream's own pixels.

### How a track's faces name a person

A track's faces vote. Only a face at least **Minimum face height** tall and clear enough to
recognise (see [Which faces are recognised](#which-faces-are-recognised)) takes part. For each
enrolled person, each face adds how far its score lies above or below the **Match threshold**,
times its quality: a sharp face that does not look like the person counts against them, a blurred
one only a little. Bullseye names the person with the highest total only when:

- the total is zero or more, and higher than anyone else's;
- at least 2 faces of the track have that person as their closest match, at or above the match
  threshold. A track with only one face that takes part is named by that face alone, as before.

So one lucky face among faces that disagree names no one. It may still suggest the person
("Might be"), which never notifies. The score shown with a name is its best agreeing face's. Faces
are never averaged: each keeps its own vector and score.

## Which faces are recognised

Not everything the face detector finds on a person is a face worth a name: a hat, the back of a
head, a turned profile, a blurred blob. Bullseye judges every face twice.

**On the AI host, before a face is kept.** The detector gives each face a score and five points
(the eyes, the nose and the mouth corners). A face is dropped when:

- the detector's score is under 0.6;
- the five points, turned, moved and scaled as the crop is cut, miss the standard face layout by
  more than 9 pixels on average (of a 112 pixel face). A layout no face has (a nose above the eyes,
  crossed mouth corners, points on one line) cannot be fitted; a tilted head fits;
- the points are bunched into a small part of the face's box, or spread far past it;
- the face is turned more than about 60 degrees to the side.

**On the server, for every face kept.** Each face has a **quality** from 0 to 1: its height (24
pixels or less is 0, 112 or more is 1), its sharpness, how frontal it is and the detector's score,
multiplied. A face under **0.10** is **unclear**: about a 52 pixel face, half sharp, slightly
turned, that the detector was 75% sure of. An unclear face:

- never names anyone, is never a "Might be", and is never counted as a sighting of a person;
- is never in a group of unknown faces, never makes a group look like someone, and is never an
  unknown face for a filter;
- is never offered to **Identify** or add;
- is still kept, and listed in **Recent sightings** as **Face unclear**, so nothing disappears.

A sample needs more: a quality of at least 0.30 and 80 pixels (see
[People and their samples](#people-and-their-samples)). Both floors are fixed values for now, not
settings, until real faces from your cameras are measured.

An event's details show the face's **Face quality**, "0.42", and for an unclear face why: too small,
blurred, turned away, may not be a face, or low quality (for faces stored before the reason was
kept). Faces named before this rule existed are judged again each time they are listed: a name on
an unclear face is shown as **Face unclear** and no longer counted, while the stored name and the
face itself are left as they are.

The "face 82%" beside a name is not the quality: it is how alike the face is to the person's
closest sample (the cosine of the two face vectors), compared with the **Match threshold**.

## How sure a face match is

Every name face recognition gives shows how it was made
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
the calibration record, so matches can still be called **high**, and the row's note says **Set by
hand** until a proposal is accepted again. Deleting face recognition's data deletes the reviews and the calibration, and the
threshold is uncalibrated again (its value stays). Deleting a person deletes the reviews of their
matches.

## When a face list notifies

A face list notifies the same way a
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
  screen has **Change break** in its menu (**⋯**): a duration of the list's own, which the card then
  shows (0 is no break, a day at most), or empty to follow **Break between pushes about one person**
  above. What comes in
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

## How long face data is kept

**Face data of unknown people.** Bullseye checks once an hour, camera by camera,
with each camera's own values; a camera that was removed follows the values for all cameras, and
switching face recognition off does not stop the deletes.

- The face pictures and vectors of a sighting whose faces named nobody are deleted once its newest
  face is older than `analysis.unknown_face_days` (14 days by default). 0 deletes them at the next
  check, once they are 10 minutes old; **indefinitely** keeps them. This setting has no row of its
  own: a [jurisdiction preset](#jurisdiction-presets) sets it.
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

**Face pictures have a cap of their own.** The face pictures of sightings are held under 1 GiB,
oldest first, so on a busy server a picture can go before its retention ends: its face and its
vector stay, and the picture is no longer shown. A picture written in the last moments is never
taken. A person's samples are kept apart from this cap and never thinned by it.

**What stays until you delete it:** the people, their samples and the face lists. The faces of
sightings that named a person are not deleted by these checks: they go with their tracks, when the
events' [retention](./recording/index.md#how-old-footage-is-removed) removes them, or when the
person is deleted. Switching the module off keeps all of it.
**Data** on the **Face recognition** tab deletes everything the module made, the reviews and the
calibration included.

## What deleting a person removes and keeps

**Removed:**

- the person, their name and every sample, with its picture and its face data;
- their place on every face list, the list breaks kept for them, and the right or wrong marks
  given to their matches;
- the face pictures and face data of every sighting that named them, that only suggested them
  ("Might be …"), or that one of their samples was taken from while it named nobody.

**Kept:**

- **The filters that name them.** They stay, and find nothing new for that name; the question before the
  delete says so.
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
person with a sample whose camera is not known needs every camera. Anyone else is told they may not.

**A delete that is cut short finishes by itself.** If Bullseye stops in the middle (a restart,
a power cut), it finishes the delete as it starts again, and the audit log shows it finished by
Bullseye. Asking again finishes it too. If the database is busy right then (someone reading it), the
person is already gone and Bullseye finishes the rest by itself within minutes; the audit log's
end row comes then.

**Saved filters keep a deleted person.** A filter that asked for them keeps the person, so it is
never widened to anyone, and finds nothing new from then on. The filter editor counts them with the
names you are not shown: "1 name you are not shown is kept: deleted, not yours to view, or of a module
that is off. A deleted one matches nothing new."

**Backups made before the delete still hold the person.** Bullseye cannot reach into a copy
taken earlier, so a deleted person stays in:

- the copy of the database Bullseye makes before an update changes its layout
  (`control.sqlite.v<N>.bak` on the `data` volume, see [Backups](./updating.md#backups)), which
  Bullseye never removes;
- the updater's backups in `/data/backups`, until the updater removes them: it keeps the newest 3
  by default, and some for good (see [Old backups](./updating.md#old-backups));
- any copy of the `data` volume you made yourself.

To be rid of a deleted person entirely, remove those copies by hand once you no longer need them.

## Merging two people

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
on, as for a deleted person. See [How a row names a person](./logs.md#the-audit-log).

**Who may merge:** a user with Face recognition at Manage who may watch the recordings of every
camera either person was seen on, since the merge moves their faces on all of them; a person with
an uploaded sample needs every camera. This is the rule for deleting a person. Anyone else is told
they may not, and nothing changes. A person cannot be merged into themselves, and a person whose
delete has begun cannot be merged. A person with no sample and no face on any camera can be merged
by anyone who may merge and is shown the person kept, even if they are not shown that empty person,
as long as they give its id; saved filters that asked for it then ask for the person kept.

**A merge that is cut short is finished by merging again.** The person merged in goes last, so if
Bullseye stops in the middle (a restart, a power cut), they are still there: Merge into… the same
person again finishes the job and changes nothing else. Whoever started the merge can finish it,
also when the merged person is left with no picture or face on any camera. A merge that has
finished finds no such person the second time.

## Jurisdiction presets

A jurisdiction preset (`privacy.jurisdiction`, global, `none` by default) suggests starting values
for how long face data of unknown people is kept and whether sound is recorded. It is chosen on
**Settings › General**, administrators only: **No preset**, then each preset on its own line,
each marked **Unverified** and with an (i) saying what it suggests and why. The presets' notice
(not legal advice, your responsibility) is under the picker. The picker is there whether or not
face recognition is on, because a preset also keeps sound off; its face values wait, unused,
until face recognition runs.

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
