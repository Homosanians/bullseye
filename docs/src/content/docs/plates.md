---
title: Licence plates
---

With the Licence plates module on, Bullseye reads the plates of vehicles from a camera's recorded
main stream. Each read is shown on the **Plates** screen with its crop, its text, the camera and
the time, and with the events of that vehicle wherever they are shown. A read on one of your
plate lists can notify you.

Plates are read on a server whose analysis worker can run the module, and the module is off until
you switch it on. It reads the vehicles that Bullseye's own object detection finds (a car, truck, bus,
motorcycle or vehicle), so detection must be on for the camera too.

## Placing the camera

A plate is a small thing read at speed. A camera that is good for watching a yard is often
poor at reading plates, so a dedicated camera, or one placed with plates in mind, reads far
better.

- **Frame the plate, not the scene.** Point the camera where vehicles slow down or stop: a gate, a
  yard entrance, a barrier. A plate must be at least **Minimum plate height** high on the main
  stream's picture to be read (`plates.min_height`, 38 pixels by default, 8 to 200). Below 38
  pixels most reads get several characters wrong.
- **A short shutter.** A moving plate smears with a long exposure, above all at night. Set a fixed,
  short shutter on the camera rather than an automatic one, and give it light (its own infrared or
  a lamp) for the night.
- **A low angle.** Mount the camera so that it looks at the plate as straight on as it can, not
  steeply down nor far to the side. A plate seen at a sharp angle is narrowed and its characters
  run together.
- **Keyframes 1 to 2 seconds apart.** A read comes about one keyframe gap after the frame it is
  read from. On a camera whose main stream has keyframes further apart, plates are read late, and
  the **Licence plates** tab of **Settings › Intelligence** says so: for plates, set keyframes to 1–2 s and turn
  off the smart codec.
- **Keep the camera's clock off the road.** Move the date and time the camera draws on its picture
  to a corner away from where vehicles pass, or switch it off. Text beside a car can be taken for
  its plate (see [On-screen text](#on-screen-text)).

## Setting it up

1. **Switch object detection on for the camera.** Plates are read only from the vehicles that
   detection tracks, so a camera without detection reads none.
2. **Switch plates on.** On **Settings › Intelligence**, open the **Licence plates** tab, switch it
   on and pick the cameras it runs on. A camera plates run on has the same switch in its own
   panel, in its **Detection** group. See
   [Modules and analysis](./modules.md#switching-a-module-on).
3. **Let its models download**, about 11 MB: saving the switch starts it; see below.
4. **Check its settings** on the same tab, in its **Settings** card. Each but **Own plate formats**
   can be set for one camera in that camera's **Detection** group.
5. **Make your lists**, if you want to be told when a vehicle comes: see
   [Plate lists](#plate-lists).

### Installing the models

The module needs two models: one finds licence plates, the other reads them. Switching the module on
says how much they are, and saving downloads them; the tab shows how far they are, with **Stop**.
Until they are installed the switch says **Needs models**, with a **Download** button.

You can also install them one by one. They are in the
**Models** tab of **Settings › Intelligence**, listed while the module is on, each with what it
does, its size and its licence. Press **Install** on each; the card shows its progress. A model
that has no download says so: upload its file on the same card instead. Once both are installed,
the module starts reading. What each plate model does is on
[Model library](./models.md#the-plate-models).

### Its settings

| Setting | Key | Default | Range |
| --- | --- | --- | --- |
| Licence plates | `analysis.plates` | Off | on or off, globally and per camera |
| Minimum confidence | `plates.min_confidence` | 60 % | 50 to 99 % |
| Minimum plate height | `plates.min_height` | 38 pixels | 8 to 200 pixels |
| Plate formats | `plates.formats` | Russia, car | see [Plate formats](#plate-formats) |
| Own plate formats | `plates.own_formats` | None | globally only; see [Own formats](#own-formats) |

**Minimum confidence** is how sure the reader must be of a read before it can notify. A read below
it is still kept and shown, marked **Unsure**, and never notifies.

## The Plates screen

**Plates** is in the main menu while the module is on. It has three tabs.

- **Recent reads:** the newest reads first, a page at a time (**Show more**). Each read shows the
  plate's crop, its text as read, the camera and the time, how sure the reader was (**Sure**, or
  **Unsure** marked), its format (the country, or **Unknown format**), and the lists and the known
  vehicle it is on. Pressing a read plays its moment. Everyone who may play back sees the reads of
  the cameras they may play back.
- **Lists:** your plate lists and the vehicles on them. See [Plate lists](#plate-lists).
- **Vehicles:** the known vehicles, each with its name, its plates and the lists it is on. One
  vehicle can have several plates. Deleting a vehicle takes it off every list it is on. **New
  filter** on its card tells you when it comes: see
  [Be told of one vehicle](#be-told-of-one-vehicle).

The Lists and Vehicles tabs need the **Licence plates** feature: View to read them, Manage to
change them (see [Users](./users.md#features)).

### Searching for a plate

The search box on **Recent reads** finds a plate by its text:

- **`?` stands for one character and `*` for any run of them,** so `A12?BC45` finds a plate whose
  fourth character could not be made out.
- **Similar characters count as one,** always: 0, O, D and Q; 1, I and L; 2 and Z; 5 and S; 8 and
  B; 6 and G. Spaces, dashes and dots are ignored, and so is case.
- **Without `?` or `*`, plates one character off are found too,** listed after the exact ones.
  Each result says how it matched: **Similar characters** or **One character off**.

**Search** has two filters for the same while the module is on: **Plate** (the same rules) and
**List** (a read on any of the lists ticked; shown once there is a list you may read). **Save as
copy** of a search keeps them as the new filter's conditions.

A plate is at most 32 characters, with at least one letter, digit or `?`; the **Plate** field takes
no more. An address made elsewhere (a bookmark, a link) can still hold a longer one, or only `*`.
The Events page then says the plate cannot be searched and offers **Clear the plate**, which runs
the search without it.

While Licence plates is off on every camera, the page offers no **Plate** field and no lists. If it
is switched off while a page still asks for a plate (another tab, another user), the search says
Licence plates is off, with **Switch Licence plates on**, a link to its tab in Settings,
Intelligence; nothing typed is wrong.

### Add to list

A user with Manage on Licence plates can put a read's plate on a list from the read itself: in
Recent reads and in an event's details. **Add to list** offers the lists there
are, or a new one by name.

## Where reads are shown

A vehicle's read is shown with its events: on the cards and rows of **Search**, in the feed, and in
an event's details. It is the plate as read, its format, and **Sure** or **Unsure**, never a
percentage. Cards, rows and the feed only show the read; an event's details also list the lists it is on and offer **Add to list**.

## Plate lists

A list is a named set of known vehicles, such as Staff, VIP or Blacklist (**New list** suggests
these names). On the **Lists** tab, a user with Manage makes a list, renames it, deletes it, adds a
plate to it (with a name for a vehicle not known yet) and takes a vehicle off it.

- **A plate on a list can hold `?`** for a character you cannot make out: it stands for any one
  character.
- **A read is on a list when its plate matches exactly,** with similar characters counted as one,
  as in a search. A list never takes a plate one character off: that would put the wrong car on a
  blacklist.
- **Every list has a filter,** made with it and named after it: a public filter whose one
  condition is **On a list**, that list. It belongs to licence plates, not to a person, so lists of
  filters show it under **Plate lists**. **Open its filter**, in the menu (**⋯**) of the list's
  card, leads to it. You can change what it matches and who it tells, but not its name, and you
  cannot delete it there. Renaming the list renames its filter too. Deleting the list deletes its
  filter, and its vehicles stay known.
- **Notify me** on a list's card is your own subscription to that filter: on, you are told of the
  list's matches; off, you are not, and everyone else still is. It saves at once. Whoever made the
  list starts with it on. The channels and a pause are in the filter; a filter you leave and follow
  again later starts with the usual ones.
- **A list whose filter was deleted gets it back** the next time Bullseye starts. An earlier version
  let people delete it, and until then the card says that the list notifies no one. The filter comes
  back with no followers, so turn **Notify me** on again.
- **The list stays in its own filter.** The filter's **On a list** card shows it, and it cannot be
  unticked there. Add other conditions beside it, such as a camera or a **Mode**.
- **Any other filter can use the lists too:** see [Lists and plates in a filter](#lists-and-plates-in-a-filter).

### Lists and plates in a filter

The filter editor's **Add condition** offers three conditions for plates, while Licence plates is on
and you have it at View:

- **On a list:** a match of any of the lists ticked. The lists of every module are there together, so
  one filter can hold a plate list and a [face list](./faces.md#face-lists): "my cars or my family,
  only in Away". A filter takes this condition once: tick every list you want in it. A list's own
  filter keeps to its one list, so make a filter of your own for several.
- **By name:** a match of any of the vehicles ticked, known by name on the **Vehicles** tab. The people
  Face recognition knows are there too, so one filter can hold a person and a car. A filter takes this
  condition once.
- **Read text:** one plate, `?` and `*` included. It matches the whole plate: Search also
  finds parts of a plate, and a filter does not. Without `?` or `*` it also matches a plate one character
  off.

A filter saved from a search keeps the plate and the lists searched for, and opens with both.

**Each person is told only of the lists, people and vehicles they may view.** Someone with Licence plates but without Face
recognition gets a shared filter's plate notices, and none of its faces. A face list's match also needs
the recordings of the camera it was seen on. The Events page, the filter's preview and its count follow
the same rule. A filter that asks only for what you may not view shows you nothing, and its count is 0.

A list, a person or a vehicle you are not shown is kept in the filter and counted under the card, never
named. It was deleted, is not yours to view, or belongs to a module that is off. **Save as copy** leaves
such ones out and says how many. A filter with a condition that asks only for such ones cannot be copied.
One you delete stays in the filters that name it. It matches nothing new, and shows its old matches to
nobody who was not shown them before.

### Be told of one vehicle

**New filter** on a vehicle's card, on the **Vehicles** tab, opens the filter editor with that vehicle
ticked under **By name**, the vehicle's name as the filter's, and **Notify me** on. Nothing is made until
you press **Save**. Add a camera, a schedule or a **Mode** first if you like, or turn **Notify me** off.
Anyone who sees the vehicle can do this: the filter is theirs alone.

- **Once a filter of that vehicle alone notifies you,** the card says **Open filter** and opens it to
  change. A shared one you follow counts too. One that does not notify you, that names others beside
  it, or that is kept to a camera, hours or a mode, does not. If a filter of yours has the vehicle's name
  already, a new one gets a number: "Grey van 2".
- **Under the filter's name one sentence says what is set** and whether it notifies you: "Grey van, on any
  camera. Notifies me." It says so only when something would come: a pause says until when, and with no
  channel on for it, with none in your Settings, or with push alone and no
  [device set up](./notifications.md#when-no-device-is-set-up), it says that. If you are shown none of the names in the
  filter, it says nothing of notices, as nothing would come.
- **A vehicle needs no list for this.** The filter matches the plates the vehicle has when it is read, so
  a plate you add to the vehicle counts from then on. **A read is of one vehicle, decided once for
  every list, filter and page.** If you know a vehicle with that very plate, the read is of that one alone: a
  vehicle whose plate has a `?` is not taken for it, also when only the other is on a list. If only plates
  with a `?` fit, the read is of the one whose plate you added first, and is on the lists of each that fits. Reads from before the vehicle was known, or from
  before this version while it was on no list, stay without its name, and the filter does not find them.
- **The notice names the vehicle:** "Grey van, Drive", with the time, the plate and how sure the read is.
  Only someone who may view Licence plates is told. Of a shared filter that also matches in another way,
  anyone else gets its name and the camera, never the vehicle. A read Bullseye is not sure of tells no one.
- **Each vehicle has a break of its own:** the camera's break between notices, and 5 minutes at the
  least. A vehicle that comes again to the same camera within it is counted into its next notice. What else
  happens on the camera does not hold the vehicle's notice back, nor does another vehicle of the same
  filter. If you choose a time under **At most once every**, the filter also sends at most one notice in
  that time for each camera. A time shorter than 5 minutes does not shorten a vehicle's own break.
- **The read of one pass rings once,** however many of your filters match it. The vehicle's detection has a
  notice of its own: with a filter for vehicles on that camera too, you get one for the vehicle seen and one
  for whose it is. A filter that is held back never keeps
  another from telling you: of a vehicle on a list that a filter also names, the list tells by its own
  break while the other waits.

- **Old footage read again tells no one,** neither by a name, a list nor the text of a plate. Its reads
  are only added to what you can find.
- **If you delete the vehicle,** the filters that name it stay, and find nothing new for that name. The
  question before you delete it says so.

### When a list notifies

A read on a list sends a notice through the list's filter, such as "Grey van on Staff", with the
camera, the time, the plate and how sure the read was, and the plate's crop as its picture. A vehicle
without a name is told by its plate.

- **Only sure reads notify.** A read below **Minimum confidence**, and any read of unknown format,
  is kept and found but never notifies.
- **One notice per vehicle, list and camera** within the camera's break between notices
  (`notifications.break_time`, 60 seconds by default). What comes in between is held back and
  counted. The break is the list's, whichever filter it is in: a filter of a plate list and a face
  list holds each match by its own list's break. **At most once every** in the filter's **Notify me** does
  not hold a list's matches; it holds what the filter's other conditions let through.
- **Re-analysed footage never notifies.** Its matches are recorded and found by a search only.
- **Reads that can notify go first.** On a camera where a filter of a list, a plate or a name could fire, the reads run
  at once, ahead of other
  [background analysis](./modules.md#background-analysis). Even so, a notice comes a few seconds
  after the vehicle: the plate is read from the recording, about one keyframe gap later.

## How long reads are kept

**Reads are kept as long as their events and recordings.** They follow the events'
[retention](./recording/index.md#how-old-footage-is-removed): when an event and its footage go,
its reads go with them. The plates' pictures (the crops) are also held under the module's own cap
of 512 MiB, oldest day first, so a picture can go before its read. Lists and known vehicles are
kept until you delete them.

Switching the module off keeps every read, list and vehicle, and switching it on again brings them
back. To delete them, use **Data** on the **Licence plates** tab of **Settings › Intelligence**.

## Plate formats

The plate reader sees one character per place and is often torn between look-alikes: 0 and O, 8 and B. A plate format says which characters a country's plate allows at each place, so the reader's doubt is settled the way the plate itself allows.

- **A format is data.** Each one lists its places (a Russian car plate: a letter, three digits, two letters, then a region of two or three digits), its layout, and the letters of other alphabets that stand for its own (the twelve Cyrillic letters that look Latin). A new country is a new entry in the module's formats file, never new code.
- **Formats of many countries ship**: Europe, the CIS, North America and others, each with where it is stated (a regulation or a public page), so it can be checked. Only the Russian car format is on by default; add the others to the list.
- **Alphabets.** Each format names its script (Latin, Cyrillic, Greek, kana). The reader reads Latin letters and digits, so a Cyrillic or Greek letter that looks like a Latin one is read as its twin, and the read is shown back in its script (a Russian plate in Cyrillic). Search takes either script: А123ВЕ00 and A123BE00 find the same reads.
- **A format whose letters the reader cannot read** (Mongolian Ө, Japanese kana) is listed, but cannot be added: it says it needs a reader of its script. A format that leaves a few of its country's letters out says which (Germany's Ä, Ö, Ü): a plate with one is kept as unknown format. One whose longest forms are longer than the reader reads (10 characters) stops short of them and says so (India, car (longest forms not read)).
- **Plate formats**, on the **Licence plates** tab of **Settings › Intelligence**, lists the formats tried, first preferred; drag a format by its handle to move it. A camera can have its own list in its panel's Detection group.
- **The best fit wins, not the first.** Each read is fitted to every listed format, and the format the reader had to be pushed least to fit is kept. The order only settles near-ties, so a foreign car is never forced into the first format.
- **Not a replacement of characters afterwards.** The read is decoded from the reader's own confidence in every character, place by place: a sure character costs much to change, a doubtful one little.
- **The frames of one vehicle vote within one format.** The format most of the frames fit, most surely, is the vehicle's; its characters are then voted.

## Own formats

For plates no listed country has (a site's own passes, a country not listed yet), an administrator
defines formats of their own in **Own plate formats**, on the **Licence plates** tab of **Settings › Intelligence**:
a name, a country if there is one, the script its letters are in, its sets of letters (typed in that
script), and a mask:

- a set's letter (L) stands for one of that set's letters, 9 for a digit;
- ? after either marks one that may be left out;
- spaces, dashes, dots and slashes are as on the plate, and never read.

So `L 999 LL` is a letter, three digits and two letters, and a region mask `99 9?` two or three
digits. A format may have at most 10 characters with its region, and at most 4 marked ?. A new
format joins the plate formats list at its end, where it is ranked like any other; one whose letters
the reader cannot read is kept, but no read is fitted to it.

## How a plate is read

The plate detector draws a box around the plate. The reader then reads what is in that box:

- **The box, a little wider.** 4 % of the box's size is added on each side, so a character at the plate's edge is not cut. Wider crops were measured (8, 12 and 15 %) and read fewer plates right: the reader sees the plate smaller and more of the car around it.
- **A tilted plate is read twice.** A camera above an entrance sees a car turning in at an angle, so its plate slopes across the box, and the reader sees the characters slanted and the plate's ends cut. When the plate's rows slope by 5 degrees or more, Bullseye measures the slope from the plate's edges and the characters' rows, rotates the plate back to level and reads it again. It does this only when the first read fits no format, and keeps the levelled read only when it fits one. A first read that fits is always kept, so a well-read plate costs nothing more. A plate only its levelled read fitted is marked **Unsure** whatever its confidence: it is stored, shown and found by a search, but never alerts. About half such reads were wrong when measured. A plate sloping by less than 5 degrees is read once: reading it levelled changed nothing.
- **A plate that looks cut short is read again wider.** A box sometimes cuts the plate's end off, a region's third digit say. The read can still fit the format as a plate with a shorter region, and the reader still sees part of the cut digit. So when the reader was not sure the plate ended after its read (where the format allows a longer plate), or the read fits no format, Bullseye reads the plate again with a tenth of the box's width added on each side. If the wider read is the same plate with one more character at its end, in the same format, it is kept. It is a sure read that can alert only when the reader was at least as sure of the added character as **Minimum confidence**; otherwise it is marked **Unsure**. If it reads a different plate, the first read is kept and marked **Unsure**, but it still counts as a plate on a learned place, since it fitted by itself. If only the wider read fits a format, it is kept and marked **Unsure**. A plate the reader was sure ended is read once, so most plates cost nothing more, and a plate only its levelled read fitted is not read wider. On a place where Bullseye has learned to ignore on-screen text, a plate only the wider read fitted counts as no plate, like one only the levelled read fitted.
- **0 and O are counted alike as a last try.** The reader can be sure of the digit 0 where the format puts the letter O, or of O where it puts 0, so the read fits no format. When nothing else fitted it, Bullseye decodes the read again with 0 and O counted as one character, each slot taking whichever the format allows there. No other characters are bent: 8 and B counted alike fitted no more plates when measured. A plate fitted only this way is marked **Unsure**, so it is stored, shown and found by a search, but never alerts.

## Unknown format

A read that no listed format fits, even after the least push, is kept as **Unknown format**:

- its text is the reader's own, unchanged;
- it is always marked **Unsure**, so it never alerts, whatever the confidence setting;
- it is shown and found by a search like any other read.

A foreign or custom plate is real information, so it is kept rather than dropped. But lettering is read as a plate too: a taxi's door, a print on a jacket, a shop sign, a fence. So an unknown-format read needs more evidence than a read that fits a format.

**It must be read in two frames.** Bullseye reads a vehicle's plate in several frames at once (one job). An unknown-format read is kept only when at least 2 of those frames read it:

- each time on a box the plate detector scored at least 0.6 (out of 1);
- each time as the same text, or as text one character apart (a blurred plate seldom reads the same twice).

Lettering on a moving car is usually read once as a plate and then as something else, or on a box the detector doubts, so it is dropped. A real plate is read again frame after frame. The cost: a plate seen in only one frame of its job, too blurred to fit a format, is no longer kept as unknown format. Such reads were rarely right.

**It must not look like noise.** An unknown-format read is also dropped when it has:

- fewer than 4 characters;
- one character making up more than 70 % of it (gravel and car paint read as one digit over and over);
- no letter at all, unless a listed format allows a plate of digits only. A camera's date and clock printed beside a car read as digits alone, such as `20261128`. The reader sometimes reads a clock's 8 as B or its 0 as O, as in `2O27OB` for `2027-08`, so B and O count as digits here. Russia's car format always has letters, so with it alone every digits-only read is dropped. If your plates can be all digits, add an [own format](#own-formats) that allows that (for example the mask `999999`) and list it, and digits-only reads are kept again.

A read that fits a format is never put to these tests: the format is the far better test of a plate.

With no format listed, every read is of unknown format.

## On-screen text

A plate counts only when it lies on the vehicle. The camera's clock and other on-screen text often sit right beside a car, and the plate detector can take them for a plate, so a plate is the vehicle's only when:

- its centre lies on the vehicle, give or take a twentieth of the vehicle's size;
- at least 60 % of it lies on the vehicle widened by a quarter of its size on each side.

The vehicle's box comes from the detection stream, which is noted a few times a second, while the plate is read from the main stream's frame, which can lie a little later or earlier, and up to half a second away on a camera whose offset between its two streams is not yet measured. So Bullseye takes the vehicle to be anywhere its box was over that time, from the box noted just before to the box noted just after. A moving car's plate, ahead of where the box was last noted, still counts as its own. A parked car's box stays put, so text beside it is refused.

On-screen text that lies on the vehicle's box, such as the clock over a car parked under it, is handled by place. The camera's job can carry places on its picture known to hold on-screen text. A plate box lying almost exactly on one (an intersection over union of 0.8 or more) is read first. When its read fits an enabled format, it is a real plate there and is kept, as any plate is. When it fits none, it is set aside and the vehicle's plate is chosen among the rest. A real plate in the same frame therefore still counts, and a plate only partly over such a place is read as usual. Each answer names the places that set a box aside, so places still in use are known.

### How places are learned

Bullseye learns these places on its own, for each camera:

- Each time a vehicle's plate is read, Bullseye notes where on the picture the chosen plate box was.
- A read that fits no plate format is one sighting of that spot.
- A spot sighted in 5 different tracks, with at least 2 hours between the first and the last, is learned as on-screen text. From then on, a plate box on it is set aside unless its read fits a format.
- The vehicles of those sightings must have stood in at least 3 places apart from each other (their boxes overlapping less than half). On-screen text stays put while the vehicles under it move. A car parked in one spot is one place however many tracks its stay splits into, so its plate is never learned, even when its format is not enabled (a trailer, a foreign car).
- Two boxes are one spot when they overlap almost exactly (an intersection over union of 0.8 or more).

Some reads never teach a spot:

- **A read that fits a plate format.** It counts on its own spot and on any spot it half overlaps (an intersection over union of 0.5 or more). Bullseye never learns such a spot. A learned one is un-learned: it stops being set aside at once and is never learned again. Your own car parked in one place shows its plate at the same spot in many tracks, and a dirty plate there may read as no format now and then. Its reads that do fit a format keep the spot from being learned, and un-learn it if it was. Because a box on a learned place is read before it is set aside, such a read always reaches Bullseye.
- **A read from the sub stream,** which is used when the main stream is gone. That picture may be shaped differently, so its spots are not the main picture's. A job that reads the sub stream carries no places either.

Learning a place changes only what comes next: new plate boxes on it are set aside. Reads, crops and events already stored stay as they are, and nothing is deleted from them.

### How places are forgotten

- A learned place stays while it is in use. Each time it sets a box aside, it counts as used.
- A learned place not used for 30 days is forgotten.
- A spot not yet learned is dropped after 2 days with no new sighting.
- A spot kept from being learned by a fitted read stays unlearnable until it is forgotten: by age, or by Forget, which clears a place and its sightings at once. It is kept for 30 days after it was last seen when reads that fit no format were also sighted there (a car that comes back often never turns into a place), and for 2 days when not (a passing car's plate).

Forgetting a place deletes only the place and its sightings, never a read, crop or event.

### Seeing and forgetting places

The learned places are listed on **Settings › Intelligence › Licence plates**, under **On-screen text**, for administrators. Nothing is shown there while no place is learned, or while Licence plates is off.

- Each camera with learned places has a line such as "Ignored as on-screen text: 2 places, Gate".
- Under it, the camera's latest picture is shown small, with an outline over each place. A camera with no recording yet has no picture; the places are then listed in words only. The picture is the camera's snapshot, taken from the detection stream, while places are learned on the main stream's picture. On a camera whose two streams frame the scene differently, an outline can sit a little beside its text; the words under it are exact.
- Each place is a row that says where it lies on the picture, by thirds, and how wide it is ("Top right, about 20% wide"), with the last time it set a box aside.

**Forget** clears one place at once, with every sighting that taught it:

- The camera's next plate jobs no longer carry it, so plate boxes there are read and chosen as anywhere else.
- If the text is still on the picture, the place is learned again from scratch: 5 new tracks over at least 2 hours, with the vehicles in 3 places apart. Forget is for a place that should never have been learned, or for text that has moved; the camera's clock left where it is comes back.
- A spot that a fitted read blocked can be forgotten the same way through the API. Its block goes with it, so it becomes learnable again like any new spot. It is blocked again by the next read there that fits a format.
- Forget deletes nothing else: no read, crop or event, and no other place, on this camera or another.

While it runs, the **Forget** button shows that it is busy; the row leaves the list once Bullseye has forgotten the place. If Bullseye refuses, the button says why on its tooltip, and the place stays. Each place forgotten is written to the audit log ("forgot an on-screen text place on Gate of Licence plates"); forgetting a place that was already gone changes nothing and writes nothing.

The API lists every place, not just the learned ones: `GET /api/v1/plates/static-places`, optionally with `?camera=` for one camera, gives each place's state (`candidate`, `learned` or `blocked`), its camera, its box in fractions of the picture, when it was first and last seen, and how many tracks were sighted on it. `DELETE /api/v1/plates/static-places/{id}` forgets one place, whatever its state, and answers 204 whether or not it was there. Both are for administrators only.
