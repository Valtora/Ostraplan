# Using Ostraplan

A practical walkthrough. For the whole feature set on one page see
[FEATURES.md](FEATURES.md); for where the tool's remit starts and stops see
[SCOPE.md](SCOPE.md); for how the game works internally (and what Ostraplan ports) see
[GAME-INTERNALS.md](GAME-INTERNALS.md); for what shipped when see
[CHANGELOG.md](../CHANGELOG.md).

Press **F1** in-app at any time for the full keybinding table, and **Help ▾ ▸ Tips…** for a
short tour of the features people tend to miss.

## Getting started

1. **Install the game.** Ostraplan reads its data and sprites from a local
   Ostranauts install — it finds a Steam install automatically. If yours is
   elsewhere, point it at the folder when asked (the choice is remembered).
2. **Install Ostraplan.** Download `Ostraplan-win-Setup.exe` from
   [Releases](https://github.com/Valtora/Ostraplan/releases) and run it. It installs
   for your user only (no admin, nothing outside your user profile), makes Start-Menu /
   Desktop shortcuts and an Add/Remove Programs entry, and opens the app. It isn't
   code-signed, so Windows SmartScreen warns the first time (click **More info ▸ Run
   anyway**) and antivirus tools may flag it. That is normal for unsigned open-source
   software. Prefer not to install? Download `Ostraplan-win-Portable.zip`, unzip it
   anywhere and run `Ostraplan.exe`. Or build from source
   (`dotnet run --project src\Ostraplan.App`). On Linux, follow [LINUX.md](LINUX.md)
   to run the portable zip under Wine.
3. **Updates are automatic.** When a newer version is out, Ostraplan downloads it
   quietly in the background on launch and shows a **Restart to update to vX** button
   in the toolbar; it applies only when you click, so you never lose unsaved work.
   You can also check on demand from **Help ▾ ▸ Controls & keybinds** (the *Check for
   updates* button). The first launch after an update shows what it brought, covering
   every release you crossed if you have been away a while; **Help ▾ ▸ View Changelog**
   brings it back whenever you want it. Your settings and activity log live in
   `%APPDATA%\Ostraplan` and survive updates and uninstalls.
4. A new design opens with a single **Primary Airlock** at the origin. Every ship
   has exactly one; it's locked (you can't move or delete it), just like in-game.
5. **You can have several designs open at once.** New, Open and every Import start
   theirs in a tab of its own, so nothing you are working on is closed to make room.
   See [Working on more than one design](#working-on-more-than-one-design).

If the version banner warns that the game is newer than the version Ostraplan was
verified against, the validation may have drifted — the numbers are usually still
right, but treat a mismatch as "double-check in-game".

## The window

| Region | What's there |
|---|---|
| **Palette** (left) | Every buildable part, split into the game's eight tabs (HULL · HVAC · POWR · SENS · CTRL · FURN · APPS · MISC) plus **All**, an **ITEMS** tab for loose floor cargo, a **SPECIAL** tab for the structure the game places but never lets you build, and a **FAV/REC** tab at the front for the parts you pinned and the ones you just placed. Search by friendly or internal name: words match in any order, and a word starting with `-` leaves out parts that name it, so `rcs -loose` lists the RCS parts without their loose forms. Modded parts show a small origin badge. |
| **Tool strip** (left of the canvas) | The tool a left click on the plan uses, lit while it is the one in use. From the top: **Select** (an arrow; **Esc**), **Place** (a brush; lit while a part is armed, and with nothing armed it arms the last part you placed), **Pan** (a hand; a plain drag moves the view, as **Space**+drag does), **Pick** (an eyedropper; the next click on a part arms it, as **Alt+click** does) and **Erase** (an eraser; **X**, see [Selecting & editing](#selecting--editing)). Click the lit Pan, Pick or Erase again, right-click the plan, or press **Esc** to put it down. Point at a button for its key. |
| **Canvas** (centre) | The tile grid. Place, paint, select, pan and zoom here. A **tab strip** appears above it as soon as a second design is open, and disappears again when you are back to one. |
| **Inspector** (right) | The selected part's details, ship stats, the **Problems** list, and the **Law report**. |
| **Toolbar** (top) | The menus and the two reports (**File**, **Design**, **Simulate**, **Ship Rating**, **Diagnostics**, **Help**) are words. Everything else is an icon: point at one for its name and its key, or turn on **Settings ▸ Toolbar labels** to have the names written beside them. The actions, grouped **File · Edit · Design · Analyse**, with the undo and redo arrows and the padlock under Edit, and the bulb for tips (see [Tips](#tips)), the gear for **Settings** and the **Help** menu on the right. Then two groups, divided by what a button does. **Edit modes** change what a click does: **Symmetry** (mirrored triangles; click to cycle the axes), **Surfaces** (stacked layers), and **Force** (a gavel with a no-entry sign), which stops the placement law refusing anything (see [Force place](#the-law--live-validation)) and puts a red **FORCE PLACE** marker in the status bar for as long as it is on. **Overlays** only change what you see and never affect editing: **Zones** (a dashed square) · **Rooms** (a floor plan) · **Power** (a lightning bolt) · **Light** (a sun) · **Walk** (a walking figure) · **Access** (a pointing hand) · **Wire** (two linked dots) · **Spawners** (boxes). Each highlights in the accent colour while active, and **Light**, **Walk** and **Spawners** carry a **▾** for their own options. **Spawners** is the one that hides rather than adds: it takes the loot spawners off the plan, and its ▾ decides how much of a spawner's scatter square is drawn (see [Loot spawners](#loot-spawners--what-a-ship-arrives-carrying)). **Fit** (four arrows round a square) frames the design. Narrow the window past the point where all of that fits on one line and the two groups drop to a second row of their own, returning beside the actions when there is room again. The design's name sits in the middle, with its make, model and designation underneath once you have set them in **Ship Info**. When a newer release exists it is downloaded in the background and a **Restart to update to vX** button appears in the toolbar; clicking it applies the update and reopens Ostraplan. |

### Settings

**Settings** (the gear in the toolbar, or **Ctrl+,**) holds everything that is Ostraplan's own preference rather
than part of a design. Changes apply as you make them.

| Setting | What it does |
|---|---|
| **Theme** | Follow Windows, or force light or dark. Chrome only. The canvas follows **The plan's backdrop** below instead, not the theme. |
| **The plan's backdrop** | What the plan is drawn on: a solid colour, a checkerboard fixed to the screen or laid on the tile grid, or one of the game's own places. See [The plan's backdrop](#the-plans-backdrop). |
| **Tabs** | Reopening last session's designs, the backup of unsaved changes, and what closing does with them. See [Picking up where you left off](#picking-up-where-you-left-off). |
| **Scale markings** | A brighter grid line every 5, 10 or 20 tiles, for judging the size of a hull at a glance. Off by default. |
| **Panels** | The palette and the inspector are both resizable: drag the divider beside either one, down to a minimum that keeps the panel readable. Double-click a divider, or press **F2** for the palette and **F3** for the inspector, to hide that panel entirely and give the canvas the whole window; the same gesture brings it back at the width you had. Both widths are remembered between sessions. |
| **Toolbar labels** | Writes each toolbar icon's name beside it. Off by default, since the toolbar then needs more width and moves its edit modes and overlays to a second row sooner. With it off, pointing at an icon gives its name and key. |
| **UI scale** | 80% to 200%, scaling everything Ostraplan draws, right-click menus, dropdowns and tooltips included. Above 100% for a high-resolution monitor run at 100% Windows scaling, where the app's text would otherwise be tiny; below it to fit more into the window you have, on a laptop panel or beside a second copy of the app. It is a layout scale, not a magnifying glass, so text and vectors stay sharp. Dialogs and reports resize with it; the main window keeps the size you gave it, and below 100% spends the space it saves on the canvas. |
| **Open as** | Ostraplan remembers where its window was and how big it was, and reopens like that, maximised if you closed it maximised. Set this to **Maximised** to have it fill the screen every launch whatever you closed it at; un-maximising still gives back the window you had. A remembered position is checked against your monitors as they are at launch, so unplugging the screen it was on opens it centred rather than off the edge. Read at launch, so a change takes effect next time Ostraplan starts. |
| **Files** | Which copy of Ostraplan opens `.oplanz`, `.oplan` and `.oplanmod` files double-clicked in Explorer, and **Use this copy** to make it this one. The installed copy sets this up itself; a portable copy only from here. See [Opening from Explorer](#opening-from-explorer). |
| **Mod overrides** | Let a modded part be placed where the core-game rules say it doesn't fit (see [The Law](#the-law--live-validation)). |
| **Tips** | Whether tips appear, how often at startup, and whether the bulb sits in the toolbar. **Choose topics and tips…** opens the list of them. See [Tips](#tips). |
| **Ostranauts install** | Where the game's data and sprites are read from, and the version of the game found there. Found through Steam automatically. Read once at launch, so a change takes effect next time you start Ostraplan. |
| **Saves** | Where your save games are. Ostraplan follows the game's own save-location setting, so set this only if your saves are somewhere neither the game nor Ostraplan knows about. Applies immediately. |

Both folders show what they resolved to and where that came from, and **Automatic** puts
either back.

## Placing parts

- **Arm a part:** click it in the palette. Your cursor becomes a ghost preview.
- **Place:** left-click. Keep clicking to place more; **Esc** disarms.
- **Rotate** the armed part: **R** (clockwise), **Shift+R** (counter-clockwise).
  Walls and floors don't rotate — they autotile to their neighbours instead. The angle
  **sticks when you arm another part**, so a run of consoles can all face the same way
  without re-rotating each one. Which way it faces is always on screen: the ghost draws a
  needle from its centre towards its leading edge, at every angle including 0°, and the
  status bar reads out the angle. Walls and floors get neither, since they don't turn.
- **Paint:** left-drag to place along a stroke (one undo step).
- **Box fill:** **Shift**-drag a rectangle. **Ctrl+Shift**-drag fills only the
  rectangle's border (a hollow room).
- **Symmetry:** the **Symmetry** button or **M**, either of which cycles off → vertical →
  horizontal → both; placements mirror
  live, positions *and* rotations. Rotating or moving a selection stays symmetric only
  when the selection is a genuine mirror set (its partners are selected too); an
  arbitrary selection, such as a fresh paste on one side of the axis, rotates about its
  own centre and moves rigidly instead.
  - **Where the axes start.** **M** puts them on the tile under the cursor, so point at
    the spot before you press it. The **Symmetry** button centres them on the design
    instead, because your cursor is up on the toolbar at the moment you click it.
  - **Moving them.** Drag the diamond handle where the axes cross. It snaps to the
    nearest half tile, so the axis can run down the middle of a column *or* along the
    seam between two — an even-width hull needs the seam, and an odd-width one the
    column. Only the handle drags; the long axis lines are not grab targets, so clicking
    along them still builds and selects as usual.

### Parts you can't build — SPECIAL

The build tabs hold what the game will let a character install. The **SPECIAL** tab holds
the rest of the placeable structure: asteroid and ice cores, regolith walls, floor signs
and emblems, station kiosks, embassies, terminals and transit lifts, station floors and
furniture, and the running states of things like a reactor or a blast door. The game
places all of it and none of it has a build job, so short of copying it out of a ship
template there was previously no way to get one into a design.

Every station vendor is on the tab: supply, cargo, scrap, medical, faction, licence, ship
broker and real estate kiosks, and the food carts. Most mount on a wall and need floor in
front of them, so they go where any wall fitting goes. Ostraplan places the kiosk as the
station does; what it trades, and whether it trades away from its home station, is up to
the game.

They place, autotile, seal rooms and count towards the rating exactly like anything else,
and both export routes carry them: a mod spawns the ship whole, and a save write injects
them the same way it injects any part.

What they cannot do is be *built*. No install job means no install kit, so the bill of
materials counts them under **not buildable** alongside raw hull and the fixed airlock,
and no character could assemble the ship from parts. Most carry no `StatBasePrice`
either, so they add nothing to the save-edit cost estimate.

### Finding a part again — FAV/REC

The palette's first tab keeps the parts you actually use within one click of any tab.

- **Favorites** — click the ☆ on any palette row, or right-click a placed tile or loose
  item ▸ **More ▸ Add to Favorites**, to pin it. The star fills gold.
- **Recent** — every part you place is recorded automatically, newest first (the last
  8). Favorited parts are left out of Recent, since they already have a home, and
  reappear there if you unpin them.

Both lists persist across sessions and honour the search box. Once you have pins, the
palette opens on this tab; a fresh install still lands on the full catalogue.

### The Law — live validation

Ostraplan runs the game's real placement check. **You cannot place anything the
game would refuse**, unless you deliberately turn that off (see **Force place**
below). The ghost is **green** where it fits and **red** where it
doesn't, with the offending tiles highlighted and the reason in the status bar
(e.g. "needs a wall alongside", "needs floor beneath", "beyond the airlock face").

Moving or rotating an already-placed part into an illegal spot *is* allowed, but
it's flagged: the tiles hazard-tint and the part is listed in **Problems**,
grouped by reason. Imported (pre-existing) structure is exempt until you move it —
moving a part re-applies the law to it.

**Modded parts and the Law.** Ostraplan's rules are a port of the *base game's*
logic, so they're exact for vanilla parts but only best-effort for modded ones (a
mod can add its own conditions or even code). So a modded part flagged illegal is a
**yellow warning**, not a red error — "modded part may not fit; verify in-game." To
place a modded part where the rules say it doesn't fit, turn on **Mod overrides**
in **Settings**: the ghost turns **amber** (placing against the rules, flagged) and
the part lands, flagged in Problems. That toggle only affects modded content. For core
parts, **Force place** below is the deliberate way out.

**Build last.** Some fittings are only legal in one build sequence: a rack under an
overhead bin has to go up after the bin, because the bin wants that tile clear at the
moment it is installed. Ostraplan searches for a build order that works, but it never
takes anything down again, so it cannot find an order that needs a part laid *after*
something already standing in the way, and it reports the pair as unbuildable. Right-click
the part that should go up last and choose **More ▸ Build last**. Nothing about the part moves,
and it is not drawn any differently. It goes to the end of its own class (docking, then
floors, then walls, then fittings), which is the order the game builds in, and the choice
is saved with the design and travels into the game on export.

**Force place.** The **Force** button on the toolbar stops the placement law blocking
anything at all, core parts included. It is the escape hatch for a build Ostraplan cannot
describe, the clearest case being one that needs temporary flooring laid and then taken up
again, which no ordering of the finished ship can represent. Try **Build last** first,
because it fixes an ordering problem without breaking any rule.

What Force place does **not** do is make a placement legal. Everything you put down under
it is still checked and still listed in **Problems** as a blocking build-order failure, and
that flag never clears. The ghost turns **amber** and the status bar says "forcing" while
it is on. It is remembered between sessions, so the status bar reads **FORCE PLACE** in red
for as long as it is on and every bug report records it. Turn it off when you are done.

**Overhead lights and power conduits.** Overhead ceiling lights are the one part the
game's *interactive* builder only lets a crew hang on a power conduit — but every
in-game ship drops them freely and powers them through the electrical network, so
Ostraplan lets you place them anywhere. A light with no conduit on its anchor tile
places with an **amber** ghost ("places, but no power conduit adjacent") and a
dismissible **Problems** warning pointing at that tile; run a **POWR** conduit onto
the adjoining tile (or rotate the light to face an existing one) and the flag clears.

## Selecting & editing

- **Select:** left-click a part. **Box-select:** drag over empty space. A box catches
  loose items lying on the deck as well as structure, and everything below (delete,
  move, rotate, flip, copy) then acts on both halves as one.
- **Click again to go down:** click a selected part again and the selection steps to
  whatever is under it on that tile, the way the game's own editor works: a wall, then the
  floor under it, then back to the top. A press that drags the selection moves it instead,
  so this only happens on a click that stays put. **`** does the same from the keyboard.
- **Flood-select:** **Alt+double-click** a 1×1 part to grab every connected tile of
  the same kind (a whole wall run, a floor). **Ctrl+Alt+double-click** adds to the
  selection. (A plain double-click used to do this; its second click now steps down the
  pile, above.)
- **Fill a compartment:** **double-click enclosed empty space** to highlight the
  whole sealed compartment, then arm a part and press **Enter** to fill it in one
  step (each tile is placed only where it actually fits; **Esc** cancels). Space that
  opens to vacuum can't be selected, so a fill never leaks out.
- **Use as brush (eyedropper):** **Alt+click** or **middle-click** a part to arm it, at
  its own rotation, and keep painting it, or take up **Pick** in the tool strip and click
  the part. A middle *drag* still pans. **Replace with…:** **Ctrl+R** swaps the selection for a
  compatible part — one on the same layer and the same size on the deck, so a floor
  swaps for a floor and a 3×3 machine for a 3×3 machine. **Find and Replace All…**
  (right-click ▸ **Replace**) does the same to every copy of that part in the ship at once.
- **Paint over the deck:** **Surfaces** mode (**T**) lets a wall/floor brush re-skin the
  tile it lands on rather than refusing it, and ghosts everything else out of the way.
  See [Surfaces mode](#surfaces-mode--painting-the-deck).
- **Erase:** **X**, or **Erase** in the tool strip, picks up the eraser. Click a tile to delete
  the topmost thing on it, or drag to delete the topmost thing on every tile you cross; the
  whole stroke is one undo step, and what it will take is tinted red before you click.
  Hidden and locked layers are out of its reach, so locking the floors and dragging over a
  room clears what stands on them and leaves the deck. The primary airlock is never erased.
  Arming a part, a right-click or **Esc** puts the eraser down.
- **Hide or lock a layer:** see [the Layers panel](#the-layers-panel).
- **Move:** drag a selection. **Rotate a selection/group:** **R** / **Shift+R**.
- **Flip a selection:** **H** mirrors it left↔right (horizontal), **Shift+H** up↔down
  (vertical), about the selection's centre. Each part reflects its position and snaps
  its rotation to the nearest buildable orientation; walls and floors move but autotile
  rather than turn. (There's no "flipped" state in Ostranauts, so a single asymmetric
  part can't be truly mirrored — flip a *group* to mirror a whole room or subassembly.)
- **Narrow a box-select:** right-click inside it for **Select only ▸** one kind, or use
  the filter chips offered after a **Shift+drag** (which combine, where "Select only"
  picks one). Both list the render layers in the catch plus a **Loose items** row, so a
  drag over a room can keep just its walls, or just the clutter on its floor. Keeping only
  the loose items and pressing **Del** clears a deck without touching the ship. Loot
  spawners get rows of their own, **Loot spawners** and **Person spawns**, so the editor
  objects can be kept or dropped apart from the cargo they sit among. To clear
  every deck at once, use **Design ▸ Remove All Loose Items…**.
- **Ctrl+click** a loose item to add it to (or take it out of) the selection by hand, the
  same as Ctrl+click on a part. To reach the structure *under* a loose item, click it again
  or press **`** to step down the pile, use the right-click stacked picker, lock **Loose
  items** in the [Layers panel](#the-layers-panel), or turn on **Surfaces** mode, which puts
  clutter out of the way of clicks entirely.
- **Right-click** for the context menu. It opens on what is under the cursor, then what
  the part itself does (a door, a power switch, wiring, contents, its name), then
  Duplicate (**Ctrl+D**), Copy (**Ctrl+C**), Paste (**Ctrl+V**) and Delete (**Del**). The
  rest is folded into submenus: **Rotate and flip**, **Replace** (**Replace with…**,
  **Ctrl+R**, and **Find and Replace All…**), **Draw order**, **Condition** (**Repair** and
  **Clear painted condition**), and **More** (**Make Loose Item**, **Use as brush**, the
  eyedropper on **Alt+click**, **Add to Favorites**, **Build last** and **Run loot
  spawners…**). Point at any entry for a line on what it does.
- **Reach what's underneath:** a second click on the selection, or **`**, steps it down
  the pile of things under the cursor, wrapping at the bottom; the right-click menu lists
  the whole pile too. To keep a layer out of the way for a while rather than one click at a
  time, lock or hide it in the [Layers panel](#the-layers-panel).
  **Move Back** / **Move Forward** (**Ctrl+[** / **Ctrl+]**) change which of them draws
  on top. See [what draws on top of what](#what-draws-on-top-of-what).
- **Undo / redo:** **Ctrl+Z** / **Ctrl+Y**, unbounded. Paint strokes and fills
  are single steps. Each undo and redo shows what it changed:
  - The view jumps to the change and frames it, and whatever it touched that is still on
    the plan becomes the selection. Anything it took off the plan, and any zone paint, flashes
    blue where it was.
  - The status bar says what the step did, such as *Undid: placed Nav Station at 12, 7*.
    That covers the edits nothing on the plan shows, like a container's contents or a
    device's panel.
  - **Hold** the Undo or Redo button, or **right-click** it, for the list of edits it would
    step through. Pick one to undo (or redo) back to it in one go.

### The Layers panel

The panel at the bottom left of the plan has a row for each layer: **Floors**, **Walls &
doors**, **Fixtures**, **Conduits**, **Loose items** and **Spawners**. Each row has two
switches:

- **The eye** shows or hides the layer. A hidden layer is not drawn at all, which is how
  you see the conduit run under a wall or the floor under a row of lockers.
- **The padlock** locks the layer. A locked layer is still drawn, but the mouse goes
  straight through it: clicks, box-selects, the right-click menu, the eraser and the
  eyedropper all act on what is underneath. Lock **Walls & doors** and the floor under an
  airlock is one click away, with the airlock still in view.

A ship opened from a save for editing keeps what lies on its deck as parts, so the save can
be written back item by item. The panel still puts those items on **Loose items**.

Hidden or locked, a layer is out of reach of every pick, so nothing you cannot see or click
can be selected or deleted by accident; whatever was selected on it is dropped from the
selection when you switch it off. Neither changes the design. The placement law still sees
a hidden wall, so a part refused over one is refused for a reason you cannot see until you
show the layer again, and Export and the ship's portrait include every layer.

Nothing is placed on a hidden layer. Picking a part from the palette shows the layer it goes
on, so arming a conduit with **Conduits** hidden turns the conduits back on, and a paste
does the same for whatever it lands. Hiding the layer of the part in hand puts the part
down. A locked layer is still drawn, so a part on it stays in hand and its padlock is left
alone.

The state is remembered between sessions and applies to every open design. While any layer
is hidden or locked the status bar says so in amber, for example **LAYERS: WALLS & DOORS
HIDDEN**, and **Reset** at the top of the panel shows and unlocks everything. The
**Spawners** eye is the same switch as the **Spawners** toolbar button, and hiding spawners
alone does not raise the marker, since that button already shows it. Click the panel's
heading to fold it down when it is in the way.

### Navigating

- **Pan:** **WASD**, **Space**+left-drag, or middle-drag (a middle click without a drag is
  the eyedropper). With **Pan** taken up in the tool strip, a plain left-drag pans. Hold
  **Shift** with WASD to pan about three times as fast, which is what makes crossing a
  station bearable.
- **Zoom:** mouse wheel (integer 0.125×–8×, crisp pixel art). Zoom right out to
  frame a whole station; zoom in to 8× for tile-precise work.
- **Rotate the view:** **Q** / **E**, in 90° steps, like the in-game camera. All
  input stays rotation-aware.

## Analysing the ship

- **Ship Rating** (Analyse): runs the full room / airtightness / certification /
  rating pass and opens the **law report** — uncertifiable rooms with reasons,
  air-leak tracing to the unsealed tile, and the six-slot rating broken down.
- **Propulsion**, in the same report: **RCS acceleration** in G, **RCS delta-v**,
  **torch acceleration** in G, and **reactant remaining** in hours. In game these
  appear on a nav console and nowhere else, so you cannot see them until the ship is
  built and flying; here they come off the plan.
  - Reaction mass counts only tanks sitting on an installed RCS **distributor's** gas
    inputs. A canister in a rack feeds nothing, which the report tells you rather than
    leaving you to work out. Any airtight tank counts, and every gas in it counts by
    mass, so an O2 tank is reaction mass too.
  - **The big N2 Tank** (Ostranauts 1.1) feeds only where a gas input sits over its middle
    3×3; the ring of under-floor tiles around it feeds nothing, and no regulator reaches the
    very centre. Select the tank to see its eight ports. The 2×2 Kang "2202" regulator
    does this neatly: the half holding its gas input overhangs the tank, and the other half
    stands on floor beside it. A tank that several gas inputs reach counts once.
  - **More thrusters do not buy more delta-v.** The count cancels out of the game's
    own maths: delta-v is reaction mass over ship mass, and thrusters buy acceleration.
  - **A faster exhaust buys both.** From Ostranauts 1.1 each RCS thruster has an exhaust
    speed, and the average across the ship's thrusters scales acceleration, delta-v and the
    Maneuver grade together. The Miura "Chimera" exhausts at twice the S-Lift's speed, so it
    goes twice as far on the same tank; the Washburne at 0.9 trades range for its higher
    thrust. The report says when the average is not the standard one.
  - Torch thrust and burn time both scale with the reactor's pellet ceiling, so a laser
    array with no capacitor driving it, or a pellet feeder with no fuel regulator, adds
    nothing. The report names whichever side is capping you.
  - **Dead weight to haul** models a ship under tow or a hold of salvage: mass the layout
    itself does not carry. It divides into every figure exactly where the game puts a
    docked ship's mass, and it is saved with the design. It is **not** fuel — it adds no
    reaction mass, so raising it only makes the numbers worse. Stowed container cargo
    weighs nothing in game either, so put it here if you want it counted.
- **Diagnostics** (toolbar): the game's **own** ship checklist, off your plan. Sitting at
  a nav console in game, the Diagnostics module prints sixteen rows in green or red —
  transponder, transponder antenna, nav station, reactor and its helium-3 and deuterium,
  RCS thrusters, RCS distributor, reaction mass, backup power, and the four life-support
  rows (working O2 pumps, O2 stores, heat, cool), under the rating code and the ship's
  mass. Ostraplan answers all sixteen from the design, on the game's own pass/fail
  thresholds, so you find out you forgot the antenna before you build the ship rather than
  after. Every red row says what is missing and which build tab it comes from, and **Copy
  report** puts the lot on the clipboard.
  - Some thresholds surprise people, and they are the game's, not ours: **two** switched-on
    RCS clusters (one thruster can push but not turn), more than 100 kg of helium-3, more
    than 1000 kg of deuterium, at least 200 kg of reaction mass, at least 20 kWh of backup
    power, and more than 35 kg of O2 stores.
  - Two rows are measured somewhere specific rather than ship-wide. **Backup power** is
    read at the nav console's own power inputs, so a battery your conduits never reach
    counts for nothing (turn on PowerViz to see which runs are live). **O2 stores** are the
    oxygen in the canisters sitting on a pump's gas-input tile, so a hold full of O2 with
    no pump plumbed to a can reads zero — in game too.
  - Three rows read differently here than at a console, because a plan is not a running
    ship, and each says so in the report: **NAV STATION** is a real presence test (the
    console hardcodes ONLINE, since you are reading the page at it), **TRANSPONDER** shows
    INSTALLED where the console shows the registration ID the game assigns at spawn, and
    **REACTOR** shows INSTALLED where the console shows OFFLINE until the reactor is lit —
    which a planned one never is. Quantities are what the ship spawns holding, so this is
    the readout a freshly built or freshly bought ship gives.
  - It is the game's checklist, not the whole Law: rooms, airtightness, certification and
    the full propulsion figures are the Ship Rating report above.
- **Both reports stay out of your way.** Neither blocks the editor: leave a report open,
  carry on placing parts, and read it against the ship it describes. That is what makes the
  Ship Rating's **Show** buttons and its **Value Opportunities** list usable, since the room
  a hint is talking about is highlighted on a canvas you can still work on.
  - A report measures the design as it stood when it ran, so the moment you edit anything a
    bar appears across the top saying its figures describe the earlier ship. **Re-run**
    recomputes in place. Running the report again from the toolbar refreshes the window that
    is already open rather than stacking another one.
  - Opening or importing a different design closes an open report, since its figures and its
    dead-weight box belong to the design that produced them.
- **RoomViz overlay** — the **Rooms** toolbar button or **C**. The same
  certification, live on the canvas: every compartment tinted in its own colour and
  labelled with what it certifies as, its tile count and its value. An uncertified
  room also lists what it needs and, importantly, which item **in** it blocks the
  spec — a gas canister left in a quarters keeps the room Blank and costs you its
  value, and this is where you see that. Unsealed rooms are red; the exterior isn't
  tinted, so a compartment open to space simply loses its tint. A room walled in
  around cargo webbing or damaged floor is red too and says it leaks air: the game
  counts it as a closed room for certification, but those parts bleed it into space,
  so it never holds pressure. Like PowerViz it only computes while it's on.
- **Light Viz overlay** — the **Light** toolbar button or **L**, **off by
  default** (the plan opens on the flat sprite view). The game's own lighting
  reproduced pixel-exact on the plan: real occluders (glass windows pass light, open
  doors spill it, beds and canisters cast shadows while staying lit), lit wall faces,
  normal-mapped relief, and soft light stacking. Press **L** to toggle it on, and
  again for the flat, fully-lit view. Under **View ▸ Light Viz** you can also switch on
  **exterior daylight** for a parallax location and sun angle, hull-occluded and
  streaming through glass. Manipulating parts with the overlay on stays smooth: the ship
  keeps its lit look while you drag, and the composite refreshes in place without a
  flash. It is a faithful preview, not a validation step (Ostranauts has no darkness
  gameplay).
- **WalkViz overlay** — the **Walk** toolbar button or **K**. Every tile crew can
  stand on, tinted by which connected area it belongs to. Two tiles sharing a colour
  are reachable from each other on foot; two colours mean there is no route, which is
  the fast way to catch a compartment you have walled yourself out of. On top of that:
  - **Fittings nobody can operate** are ringed in solid red **on the fitting itself**, so
    clicking one selects the part at fault. The game requires a crew member to reach a
    specific point on the device, within that interaction's own range and with line of
    sight, so a cooler boxed in by a bench is unusable however close you can get. The Law
    report lists them by kind with counts.
  - **Amber dashes mean "suit up", not "broken".** Kit mounted on the hull (lift rotors,
    external cargo pods) has no interior tile to work from, which is just how you reach
    it, so it is dashed rather than flagged. A doorway with vacuum on one side is dashed
    the same way: crossable, in a suit. (Pressure is read from the compartments either
    side, since a plan has no gas simulation.)
  - **Door state matters here**, unlike for rooms and the rating. A closed door only
    seals a section off if it is unpowered, locked or damaged; a powered one crew simply
    open, so it still joins both sides. What counts is whether power reaches the door,
    not the state it was placed in: a door shut in the plan switches itself on when the
    ship loads if a charged battery or a generator reaches it, and stays shut if nothing
    does or a breaker holds it off.
  - The **▾** beside **Walk** turns on **EVA Access** (include routes over the hull, off
    by default so interior routes are what you see) and chooses whether **Forbid zones**
    apply. Both settings are remembered.
- **Access overlay** — the **Access** toolbar button or **J**. Point at a fitting and it
  marks the tile a crew member would work it from, with a green reticle. The plan on its own
  cannot tell you an arcade cabinet is usable from one side only, or which side that is, and
  the answer changes what you can put next to it.
  - **One tile, the nearest**, which is the one the game settles on. Painting every tile in
    range answers a question nobody asked and reads as a smear around the part.
  - **One part at a time**, because the question is asked about a particular thing.
    Selecting a part pins its mark so you can look elsewhere; with nothing selected it
    follows the cursor.
  - **Nothing marked means nothing can reach it**, which the Walk overlay is where to
    read about.
  - **Amber instead of green** means it can only be reached from outside the hull. That is
    normal for hull-mounted kit, not a fault, exactly as it is in the Walk overlay.
  - It reads the same analysis the Walk overlay does, so the **View ▸ Walk overlay**
    switches apply to it too, and turning either one on computes it.
  - It also draws every part's **declared use point** at once, as **blue footprints** — the
    game's own art, read from your install, and the same mark it puts under the build cursor
    while you install something. That is a different claim from the reticle above: it is the
    side the part is worked from according to its own definition, whether or not anybody can
    currently stand there, so a deck of racks and cabinets reads at a glance and at any zoom.
    103 of the 355 buildable parts have one, and walls, floors and conduit have none.
  - **The two marks look different on purpose.** They sit on the same tile more often than
    not, and telling "the game says this is the working side" from "a crew member can
    actually get there" is the whole point of having both. Footprints in blue are the
    game's own; a reticle in green is Ostraplan's answer about the deck you have built.
- **Use-point footprints while you build.** The same mark appears on the part under the
  cursor as you place it, and on a selected part beside its power connector nubs, which is
  exactly where and when the game itself shows it. This needs no overlay turned on. A part
  whose use point sits at its own centre gets no mark, since that says nothing about which
  way it faces, and the game skips it for the same reason.
- **Problems** (inspector): live blocking/warning issues for placement, airtightness,
  crew access, power and the airlock envelope. Each entry expands for the detail and
  lists every place it applies, one line each, and a click on a line jumps to it.
  - **Show** highlights every place the entry applies on the plan, as a cyan outline, and
    zooms to them. It stays lit while that entry is on the plan, so the list says which
    entry the highlight belongs to, and a second click clears it. The highlight follows
    the entry through your edits, so fixing one place leaves the rest lit.
  - **Next** appears when an entry applies in more than one place and steps through them
    one at a time, zooming to each. A line under the buttons reads "2 of 5: Heater at 12,
    7" so you know which one you are looking at. Show puts them all back and resets the
    step. This is the way through a problem scattered across a big ship, where showing all
    of it at once leaves the plan zoomed out too far to see any one tile.
- **Materials…** (Analyse): the **bill of materials** — each part's install-kit
  count, for the whole ship or the current selection, with **Copy list**.
  - **Retrofit from…** nets the bill against a ship you already have, so it reads as
    what the *conversion* costs rather than what the design costs. The starting ship
    can be another **design**, a **ship template**, or a **ship in a save**; it is only
    read and measured, never imported, and your design is untouched. The list becomes a
    diff: `+N` kits to obtain, `−N` recovered, `=` for a part type that already matches,
    with each line's before → after counts beside it. Retrofit mode always compares the
    **whole** design, even if a selection is active.
  - **Recovered means recovered.** Uninstalling a part yields its own uninstalled form,
    which is the same kit the bill counts, so a part the design drops is material back
    rather than material spent.
  - **It prices material, not labour.** A part that only moves nets to zero: no kit
    changes hands, but you still pay the uninstall and re-install jobs. Non-buildable
    structure (raw hull, fixed systems, the primary airlock) is reported as a count on
    each side rather than as lines, since you cannot buy it either way.
- **Item Manifest…** (Design): every **item** the design carries, wherever it is — lying
  on a deck, inside a container, or nested any depth inside either. Grouped by item type
  the way a shop window is; click a row to open it onto the individual items, each with
  where it actually sits.
  - **Scope it to the whole ship or to one zone**, which is what a shop window does when
    it lists a counter. Any zone, not only a Haul or Barter one. A container counts as
    being in a zone when any part of its body is, and everything inside it comes with it.
  - **Arrange it by type or by location.** By type is the stock list: how many of these
    does the ship carry and what are they worth. **By location** keeps the ship's own
    organisation instead — zone, then the thing it is in, then whatever that is in, down
    to the items — with the totals rolled up at every level, so a hold's whole contents
    are one figure on its own row. Neither replaces the other, and both answer for exactly
    the same items, so the scope and the filter mean one thing whichever you are in. A
    design with no zones starts at the containers rather than under an empty heading.
  - **Three things per item.** **Show** selects it and centres the plan on it, so a stray
    on a deck you never look at is one click from found. **Rename** is the game's own
    rename, the same one the inspector and the container view use. **Delete** removes it,
    and a container takes its contents with it. Each of them is one undo step. In the
    location view these are on the right-click menu, since a tree is mostly structure and
    a column of buttons at every depth would bury it.
  - **Deleting does not ask.** It is one undo step and undo is the confirmation. You are
    still asked in the two cases where the row is not the whole story: a container that
    takes cargo down with it, and a host's own pocket, whose removal leaves the thing
    holding it with nowhere to keep anything.
  - **Right-click a type row to remove every one of them**, wherever on the ship they are,
    as a single undo step. Sixty-eight loose floor panels spread across a dozen containers
    are one action here and sixty-eight errands anywhere else. This one *does* ask, because
    the scale is the part that is not on screen.
  - **Type in the filter box** to narrow the list by an item's name, the name you gave it,
    or where it is. The figures at the top always describe the whole scope.
  - **It is not the bill of materials, and is not meant to be.** The bill counts install
    kits for structure you build, so an installed locker is priced there and what is
    inside it is here. A container *lying on a deck* is an item, so it is listed and so is
    everything in it; an installed one is not.
  - **A host's own pockets and pouches are listed**, and each row says "part of it".
    They are part of the design and they are written into the game — a garment that
    arrives with no pockets cannot hold anything — but nobody put them there, so a row
    that stayed quiet about it would read as a stray. They are still left out of the bill
    of materials and the edit cost, because you do not buy a coat's pockets separately.
  - **Value is the game's own base price**, not what a broker would pay for it. **Copy
    list** puts the whole thing on the clipboard as text, every row expanded.
  - **Adding items is still done where it was**: a container's own **View contents…**, and
    the **ITEMS** palette tab for the decks. The manifest is for seeing what is aboard and
    tidying it.
  - It stays open while you work, like the other reports, and re-walks the design whenever
    you change it.
- **Flight Dynamics…** (Design): what the design does **in air**. The game shows this
  only on a flying ship, in the nav console's own Flight Dynamics module, and only for
  wherever that ship happens to be. Here the place is an input.
  - **Pick a body and an altitude.** Venus, Earth, Mars, Titan and the four gas giants
    have authored atmospheres in the game's data; the report reads the local **gravity,
    pressure, density and temperature** straight out of them. All three figures the maths
    uses stay **editable**, so you can fly somewhere the game does not have.
  - **Set how it is flying**: airspeed (measured against the air, which moves with the
    body), angle of attack, and how far the nose sits off the horizontal. Lift dies at
    90° on either.
  - **Read**: lift, drag, rotor thrust and RCS in G, then **minimum thrust to hover** as a
    percentage. 100% is exactly enough; under it the design sinks. Below the figures, the
    rotor numbers with and without turbo, the airspeed at which wings alone would carry
    it, and a warning when the game's own caps (lift at ten local gravities, drag at
    2000 m/s²) are what is limiting the answer.
  - **The percentage counts wings and rotors, not RCS.** `Ship.Maneuver` really does fire
    RCS alongside the rotors, so a design under 100% can still hang on the thrusters, and
    the report says for how long: RCS delta-v over whatever the airframe leaves uncovered.
    But that ends when the reaction mass does, so it is reported as a countdown beside the
    percentage rather than counted into it. RCS with nothing plumbed in to feed it counts
    for nothing at all, which is what the game does too.
  - **what these numbers mean** at the top opens a note on all of the above, and stays
    however you leave it.
  - **Mass hurts twice.** The game divides lift by mass in the coefficient and again to
    make an acceleration, so **doubling a design's mass quarters its lift**. That, not
    wing area, is usually what decides whether something flies.
  - **Aero hull** (`StatAeroLift`) is what makes lift at all, and it cuts **frontal**
    drag only, past a threshold: the divisor is `max(1, aero / 100)`, so the first
    hundred points buy nothing and broadside drag is never reduced.
  - **Rotors need air.** A heavy lift rotor gives its rated thrust at 100 kPa, nothing in
    vacuum, and half as much again in Venus's deep cloud layer.
- **Power Budget…** (Design): what everything switched on draws, what the batteries hold,
  and how long they last. In game you only get this one battery at a time, on its own
  panel, once the ship is flying. See [The power budget](#the-power-budget) below.
- **Ship Re-skin…** (Design): swap every wall and/or floor to a different cooverlay
  skin, ship-wide, in one undo step. Sprites and names only — rooms, airtightness
  and rating are untouched. (Named "Re-skin" so it isn't confused with the app's
  light/dark theme.) To re-skin an *area* rather than the whole ship, see
  [Surfaces mode](#surfaces-mode--painting-the-deck).
- **Repair All…** (Design): swap every broken part on the ship — damaged walls, patched
  hull plates, wrecked devices — for its working form, ship-wide, in one undo step. See
  [Repairing damage](#repairing-damage).
- **Docking Compatibility…** (Design): whether the design can actually hard-dock. See
  [Docking](#docking--will-it-actually-mate) below.

## Docking — will it actually mate

A **Primary** airlock is all but guaranteed to mate with another ship's Primary, because
the build rules keep the space in front of it clear. A **Secondary** has no such guarantee,
and until now the only way to find out was to build the ship and try it in game.

**Design ▸ Docking Compatibility…** answers it, at either of two ranges.

- **Against one ship** lists every pairing: one row per airlock of that ship against an
  airlock of yours, reading **Docks** or **Blocked** with the number of tiles in the way. Pick
  the other ship from a **ship template** (the usual question: will this fit that station),
  **another open design** in a second tab, a saved **.oplan** file, or a **ship in a save**.
  An airlock you have named is listed under that name rather than as "Primary" or "Secondary",
  on both sides of the pairing, with its tile still beside it so two docks sharing a name are
  still told apart.

  Each row has a **Show on Planner** button, and it **draws the two ships docked** on the
  plan: the other hull is ghosted at the pose that mates it with yours, under your own design
  and dimmer, so the design you are editing stays the thing you read. On a blocked row it also
  highlights the tiles of *your* design that are in the way, which together are normally all
  you need to see what to move. Blocked rows are worth looking at for exactly that reason: you
  see the two hulls overlapping and where. The ghosted ship is an overlay and nothing more: it
  is not part of your design, cannot be edited, and is not saved or exported.
- **Against every stock ship template** answers the vaguer question, "will this airlock dock
  with a Primary at all". The game has no such rule — it only ever answers for two specific
  ships — so this runs your airlocks against the Primary airlock of every ship template in
  your install, the ones your mods add included, and reports the score. One that takes every
  ship is as good as a Primary of your own; one that takes none will not dock with anything.
  It reads every ship file, so it runs on the button rather than when the window opens.

Three things about the answer are worth knowing, because none of them is visible on the plan.

- **Two hulls must stay a full tile apart.** The only place they may close up is the collar
  itself. So a wall standing level with your airlock can refuse a dock even though nothing
  actually touches: it needs a tile of clear space around it that the other ship also wants.
  Six of the shipped ships (the SecurityOutpost and the Vector line) refuse *each other* for
  exactly this reason while mating with everything else.
- **Deck cargo counts.** A crate near the airlock occupies space the same as a wall, so a
  design that docks fine empty can stop docking once it is loaded. That is the game's rule,
  not an Ostraplan one.
- **Primary and Secondary make no difference here.** The distinction decides which airlock
  bounds where you may build, and nothing at all about whether two ships can mate. A
  Secondary fails more often only because it is put in places a Primary never is.

Your design is always the ship flying *in*, and the ship you pick is the one being docked
with. The game's own check is directional, so the two are not interchangeable.

**Editing to fix a refusal.** The window stays out of your way like the other reports, so you
can move the offending wall or crate with the ghosted ship still on screen. Doing that raises
a bar across the top of the window saying the design has changed, and the ghost deliberately
**stays where it was** rather than following your edits: the pose is what you are aiming at,
and a target that moved every time you touched something would be no use. **Re-run** measures
the design as it now stands, against the same ship, and puts the ghost back at the new pose.

## Simulate — what a hit would break, and wear you put there yourself

**Simulate ▸ Micrometeoroid Strike…** and **Simulate ▸ Weapon Impact…** fire something at the
design and mark every part they damage. Both open the same window on
a different tab. **Simulate ▸ Damage Brush…** is the other half of the menu and works the other
way round: it paints condition onto the design and keeps it.

**Drag a line across the plan** to aim. The line sets the heading the strike travels on, and it
carries on along that heading until it hits something or leaves the ship, however short the drag.
So how far you pull decides the angle and nothing else, and the aim past the end of the drag is
drawn faintly so a hit landing beyond it is not a surprise. A weapon's shot starts where the drag
starts; a micrometeoroid comes in from beyond the ship (see below). Let go and it fires. Drag another to fire again. Damage builds up across strikes and is
**never saved**: it lives beside the design, not in it, so closing the window or pressing
**Start over** puts the ship back to pristine. Your `.oplan` is untouched throughout.

- **Three marks, three different things**, keyed in the window itself so nothing has to be
  guessed at:
  - **Damaged** (blue, thin outline) — still the part you drew, with less left in it. Nothing
    about the ship has changed.
  - **Broken** (amber, hatched) — it filled its pool and a *different part* stands there now.
    This is the one that changes a design, and the window lists what each one turned into.
  - **Destroyed** (red, cross-hatched) — gone, the tile is empty.

  These are states rather than points on a scale, because that is how the game works: a part is
  replaced outright when its pool fills, not degraded smoothly. How far through its life it is
  rides along as the strength of the fill, which grades within a state without competing with it.
  The marks sit on a darkened patch so they read the same over any hull colour, and each state
  has its own hatching as well as its own colour, so none of it depends on telling two shades
  apart. The mark covers the object itself, not the clearance around it, so a dead LHe tank
  marks the tank rather than the deck it stands on.
- **It tells you what the hit did to the ship, not only to the parts.** After every strike the
  hull is asked four questions, and only the answers that *changed* are reported:
  - **which compartments lost their air.** The compartments are the ones the *undamaged* ship
    had, so a hit that merges two rooms by taking the wall between them is reported as the
    rooms you drew losing their seal rather than as a new room appearing. Where a compartment
    sits inside a zone you named, the report calls it by that name.
  - **what the crew can no longer get to** — fittings that were operable on foot and are not
    any more, and deck that is still standable but has no route back to the main body. A
    damaged or unpowered closed door is a solid wall to pathing, so a stuck door counts, and
    so does a closed door whose power the hit cut.
  - **what lost power**, to a cut conduit run or a dead battery.
  - **which of the ship's own systems stopped working** — the reactor, its He3 and D2O, the
    thrusters, their distributor and reaction mass, backup power, and life support's pumps,
    stores, heat and cool. These are the rows off the game's own nav-console diagnostic, in its
    own words, so a line here reads exactly as the console would.

  Faults the design already had are never reported here. A ship that was leaking before you
  fired says so in the **PROBLEMS** panel, and this list is only what the strike cost you.
  It is still a measurement of one instant: what happens *next* (fire, venting, a reactor
  cooking off over time) is a simulation and is out of scope.
- **Nothing has to breach to get inside.** A strike is a damage budget spent along its line, and
  a wall it only cracks costs it that wall's damage and no more. The rest carries on into the
  compartment behind, which is why you will see interior damage under a hull that is still
  standing. That is the game's own rule, not an approximation here.
- **A wreck is a smaller target than the thing it used to be.** Breaking a part replaces it, so
  what a later strike meets is whatever is there now, at whatever size that is.
- **Broken and destroyed are different things, and scrap counts as destroyed.** A wall that
  breaks into a damaged wall is still a wall: it still holds air, and it reads **broken**. A
  storage bay or an LHe tank whose chain ends in scrap is not a part any more, whatever the
  game calls the heap it leaves, so it reads **destroyed** and the tile is treated as clear.
  The report still names the wreckage, so you know what is lying there.
- **Two very different things can hit you**, and the game treats them nothing alike:
  - a **micrometeoroid** advances a part exactly one stage, so it cracks a wall and can never
    finish it in one strike;
  - a **weapon** prices the whole chain at once, so a missile takes that same wall from whole
    to gone in one go.

### Micrometeoroid

Draw the aim, set the **strike strength**, and it fires on release.

- **Every line you draw is a strike the game can fire.** In Ostranauts a micrometeoroid comes in
  from space through a random tile of the ship, from a random direction, and carries on out the
  far side. So the strike crosses the whole ship along your line, in the direction you drew it,
  whether the drag started outside the hull or in the middle of it. The arrowhead on the plan
  shows which way it is travelling.
- **Random strike fires one the way the game does.** It picks a tile and a direction at random,
  draws the line through that tile and fires along it. Any tile of the ship's grid can be picked,
  including empty space and the margin round the hull, so now and then a random strike misses
  altogether, as it would in game. Press **Fire** to hit the same line again, or **Random strike**
  for another. A run of them shows what a long trip does to the hull, except that each one hits
  at the strength on the slider rather than at a roll below it.
- **Strike strength is measured in damage**, because damage is what a hull meets, and the range
  is the one the game allows for a micrometeoroid. It is read out of your install rather than
  hard-coded: the bottom is the floor the game clamps to, and the top is the fastest strike any
  authored atmosphere band can deliver, so a mod that adds one moves it. **Type a figure** for
  an exact one, and **Reset** puts 55 back.
- **Almost everywhere, the answer is just 55.** The game spawns micrometeoroids from two places
  and only one of them reaches normal play: it fires anywhere in the system at a ship that is
  not docked, not on a station, not running the torch and not inside an atmosphere, and it
  always fires at full strength. The other spawn rolls per atmosphere shell, and in stock data
  only **Earth's** shells declare a chance at all — which is why the whole range above 55
  describes one planet's air and nowhere the game is usually played. The window says which
  bodies those are on your install, and the slider carries a tick at 55 so the standard strike
  is a landmark rather than a position on a track. Above it, the faster you are going through
  that air the harder you are hit.
- **The figure is the worst case, not the average.** The game rolls every strike's strength and
  this is the top of the roll, so a hull that survives the number on the slider survives all of
  them. That is the figure worth designing against, and it is why firing the same line twice
  gives the same answer here and would not in game.

### Weapon impact

Pick the weapon — every attack your install and your mods declare, from 20 mm point-defence
fire up to the heaviest missile — then draw the path the same way.

- **Missiles detonate on the hull**, not in the middle: they trigger on the first tile along
  the line carrying one of the attack's own trigger conditions (for the missiles, a wall, a
  rigid object or a portal), and the blast falls off with distance from there.
- **A wall stops a missile whenever there is a wall there**, whatever else shares the tile with
  it and in whatever order it was built. That is the game's own rule from version 1.0.0.17. Up
  to 1.0.0.16 the game looked at the first part on a tile that still had anything left to give
  and then stopped looking, so a wall sharing its tile with a floor stopped a missile only when
  the ship's item list happened to name the wall first, which on a real hull left about one
  trigger-carrying tile in seven unable to stop anything. Ostraplan reported the tile through
  all of that, and it now simply agrees with the game.
- **You may still see a shot slip past a wall on a diagonal.** That one *is* the game's rule:
  a shot steps one tile at a time along its heading and rounds to the nearest cell, so a
  diagonal can cross a column and a row in the same step and miss the cell in between. Drawing
  a line straight along a row or a column samples every cell it crosses and avoids it.
- **Keep firing to see how deep a hull really is.** Anything with nothing left to give is
  passed over on the next shot, so the impact point walks inward as you go and the readout
  says where each one went off. Watching that number move in is how you answer "how many of
  these would it take to reach the middle". The tally counts only the shots that landed.
- **Point-defence fire cannot take a part from whole to gone in one burst.** Its whole spread
  is "soft edge", which caps a part it finds intact at its first broken form. The cap is on
  the part rather than on the burst, though, so a second burst on the same tile finishes what
  the first cracked. That is the game's rule, not a rounding here.
- **A miss is not the same as a shot that found nothing left.** "Missed" means nothing along
  the line you drew could set the weapon off. If it went off and still did nothing, the window
  says so and gives the tile, which means that part of the hull is already spent and the line
  needs redrawing rather than firing again.
- **Damage is the worst case.** In game every shot is jittered before it lands and fires are
  rolled per part; neither is reproduced, because a plan should tell you what a bad day looks
  like rather than sample one.

### Damage Brush — a ship that has been lived in

**Simulate ▸ Damage Brush…** is the one entry in this menu that *writes* to the design rather
than measuring it. Drag across the plan and everything the stroke crosses takes the condition
you set. Wear appears on the parts as you paint, exactly as the game will draw it.

**Shift+drag** boxes an area instead of a line, the same gesture as a box fill in the palette
or a zone: rubber-band a rectangle and everything inside it is painted when you let go. Nothing
changes while you are still sizing the box, because shrinking it could not take the wear back
off. Use it for a whole compartment, a deck, or a ship, and the freehand brush for the trail of
scuffing between them.

Set either **one condition** for everything the brush touches, or **a range** it rolls within,
per object, as it goes. The range is the one to reach for: a corridor painted at a flat 60%
reads as uniformly tired, where 25–70% reads as a place where some things have held up and
others have not. An area rolls exactly as the brush does, once per object, so boxing a room at
25–70% gives it the same varied look as dragging over every tile of it would have.

- **Nothing shows above 80% condition.** The game draws no wear at all until a part is below
  it, which is why its own second-hand ships look clean — they average about 84%. A range that
  stops at 85% will look like you did nothing, so aim well under.
- **Painting a part to nothing breaks it.** At 0% it becomes its damaged form — a cracked wall,
  a wrecked alarm — because a part in Ostranauts cannot sit at a full damage pool; it breaks.
  So a range like 0–40% breaks some of what it crosses and merely wears the rest, in one
  stroke, which is what gives a derelict its mix. The damaged form it leaves behind is a fresh
  one, and each object is rolled once per stroke however many of its tiles you cross, so
  dragging the length of a big tank breaks it once rather than a stage per tile.
- **A whole stroke is one undo step**, however many tiles it crossed, and a boxed area is one
  stroke however big it was.
- **Deck items take it too**, so a battered crate reads as part of the room. Untick **Include
  loose items** to paint the structure alone. A stack is worn as a stack.
- **Not everything can be worn.** Ship systems and parts with no damage pool of their own are
  left alone, exactly as the game leaves them, and the window says how many a stroke passed
  over.
- **To undo a painted part later**, select it and use **right-click ▸ Condition ▸ Clear painted condition**.
  That is not the same as painting it to 100%: cleared means "whatever the export's wear
  setting decides", where 100% means pristine no matter what that setting says. The inspector
  shows a **Condition** row on anything you have painted, so its presence answers "did I paint
  this".

**It reaches the game.** A painted condition is part of the design: it goes into the `.oplan`,
into an exported mod, and into a save write-back, and it beats the whole-ship **Condition /
Wear** setting on all three — including "repair everything", because that is a statement about
the parts you did *not* speak for. This is the opposite of a strike, whose damage is never
stored.

## Saving & sharing

Designs are saved as **`.oplanz`** files: a small, shareable JSON document, zipped. It
stores your parts (def, position, rotation), the mods the design depends on, and
document notes. It does **not** embed game assets. See
[OPLAN-FORMAT.md](OPLAN-FORMAT.md) for the exact shape.

Zipped, a design is typically a twentieth of the size, which matters for a ship imported
from a save with full holds when you post it somewhere with an attachment limit.

**Designs from before 1.33** are plain **`.oplan`** files, and they open as they always did.
The first Ctrl+S on one asks before converting it, then writes the `.oplanz` beside it and
leaves the `.oplan` as it was, so nothing that points at the old file breaks. Opening an
`.oplan` that has a newer `.oplanz` beside it asks whether you meant the `.oplanz`, since the
`.oplan` is then out of date; an `.oplan` that is no longer there opens its `.oplanz` without
asking. A ship pack follows its designs to their new files in the same way. To keep a design as readable JSON, for example one
you keep in git, answer **Keep .oplan**, or pick **Uncompressed Ostraplan ship (\*.oplan)** in
**File ▸ Save As**; either holds for that tab while it is open.

**File ▸ Open** reads both forms, and also a `.zip` that has one design in it (choose
**Zipped ship** in the dialog). A design opened from a `.zip` comes in untitled, so the first
save asks where to put it rather than writing into somebody's archive.

### Opening from Explorer

Double-click an `.oplanz` or `.oplan` to open it, and an `.oplanmod` to open the pack in the
**Ship Bundle** editor. With Ostraplan already open, the file goes to that window, which comes
forward and opens the design in a tab of its own, as **File ▸ Open** would; selecting several
designs and pressing Enter opens them all there. A file that arrives while a dialog is open
waits until you close it. Started by a double-click, Ostraplan reopens last session's designs
first and puts the one you clicked on top.

The installer sets this up and the uninstaller takes it away again. An update leaves it alone
if you have pointed the files at another copy. A portable copy never claims them by itself: use
**Settings ▸ Files ▸ Use this copy**. A choice made in Windows' own **Open with** dialog wins
over all of this.

**Sharing a modded design:** the `.oplan` records which mods it needs. If someone
opens it without those mods, Ostraplan names the missing parts and their mods and
holds the design **read-only** — a standing "MISSING MODS" warning appears. This is
deliberate: saving rewrites the design as it stands, so it would drop those parts
for good, and building over where they belong would break the ship in-game.

Two ways out, and it's your call which:

- **You still want the parts:** enable the mods and reopen, and they come back. Use
  [Ostrasort](https://github.com/Valtora/Ostrasort) to confirm they're subscribed,
  enabled, and in a working order.
- **You're done with those mods:** just **Save** and confirm. The parts are dropped,
  the warning clears, and the design carries on as a normal, complete one.

### Working on more than one design

Ostraplan holds as many designs open as you like, one per tab. **File ▸ New**
(**Ctrl+N**), **File ▸ Open** and every **Import** start theirs in a tab of its own, so
opening something never closes what you already have — there is no "save your changes
first?" prompt on the way in any more. The tab strip appears above the canvas the moment
there are two, and hides again when you are back to one.

**File ▸ Open** takes several designs at once: Ctrl+click or Shift+click them in the dialog
and each opens in a tab of its own, the last one on screen. One that fails to open does not
stop the rest, and anything that went wrong, or any design missing its mods, is reported
once at the end rather than a dialog per file. **A design that is already open is not
opened again.** Its tab comes forward instead, because two tabs on one file would both
write it and whichever saved last would lose the other's work.

| | |
|---|---|
| **Switch** | Click a tab, or **Ctrl+Tab** / **Ctrl+Shift+Tab** to step through them. |
| **New tab** | **Ctrl+N**, or the **+** at the end of the strip. |
| **Close** | The **✕** on the tab, **Ctrl+W**, or **File ▸ Close Design**. You're asked about unsaved changes then, not before. The last design can't be closed: Ostraplan always has one open. |

A tab is labelled with the file's name once the design has one, and with the design name
until then. A name too long for the tab is trimmed with an ellipsis, and an apartment
shows its designation alone: the game calls one "K-Leg: Port Azikiwe | Asteroid
Residence", and the tab says "Asteroid Residence". Hover a tab for the full name and the
file it is in.

Each tab is a design in full: its own undo history, its own view (zoom, pan,
orientation and overlays), its own zones and its own **Ship Rating**, **Diagnostics**,
**Flight Dynamics** and **Power Budget** reports, which close with it. An unsaved tab wears the same
**\*** in the strip as the title bar, and closing the window asks about each one in
turn, showing you the design it means.

**Copy and paste work between tabs.** Copy a selection in one design (**Ctrl+C**) and
paste it into another (**Ctrl+V**) — which is the quick way to carry a section, or a
set of renamed containers, from one version of a ship to the next.

**A paste lands under the cursor**, in the design you are pasting into, and that is the
whole rule — it does not matter which tab the selection came from. Pasting from the
right-click menu uses the tile you right-clicked. With the cursor off the canvas
entirely (over the palette, or another window) there is nothing to point at, so it goes
to the middle of the view, where you can see it.

**A copy takes what you authored.** Paste and **Duplicate** carry a part's contents, the
name you gave it, a container's fill, painted condition, device settings, stacking order
and a nav console's screen arrangement — so a bank of labelled, filled tanks pastes
labelled and filled. What they cannot carry is the copy's link back to a save game: a
pasted part is new construction, priced and legality-checked as such.

### Locking a design

Lock a design to look at it without being able to change it: a ship somebody sent you, or
one of your own kept as the reference you build variations from. A stray click, a key
pressed out of habit or a Ctrl+S then cannot touch the file.

- **The padlock** in the toolbar, after the undo and redo arrows, locks and unlocks the design on
  screen. **File ▸ Lock Design…** does the same. It is only there for a design saved to a
  file, since locking is about keeping that file as it is.
- **File ▸ Open Read-only…** (**Alt+Shift+O**) opens designs already locked, as many at once
  as you select.

Either way you are asked first. Unlocking is always allowed: the lock guards against
accidents and is not a security measure. **A design with unsaved changes cannot be locked as
it stands.** You are asked to save the changes or discard them, and discarding reloads the
design from its file, because a locked design is exactly what is in its file.

While a design is locked, the tab and the title bar show 🔒, the padlock in the toolbar is
drawn closed, the status bar says **READ ONLY**, and
nothing that would change it works. Arming a part, painting, moving, deleting, pasting,
renaming, zones, wiring, fills, the damage brush, dismissing a warning, Ship Info, undo and
redo are all refused, and the status bar says why. Looking still works: pan, zoom, rotate
the view (which does not count as a change on a locked design), select, every overlay, the
reports, snapshots and the contents viewer. **Export** asks you to unlock first, because the
wizard writes the ship's identity and any stand-in parts back into the design.

**Saving a locked design offers an editable copy instead.** Pick a name and the copy opens
in a tab of its own ready to edit, with the locked original left open beside it.

The lock belongs to the tab, not the file. It is never written into the `.oplan`, so a
design you send somebody opens editable for them, and it is remembered with your open tabs,
so a locked tab reopens locked next time. **A design can only be open one way at a time.**
Opening a file read-only while it is open to edit in another tab, or the other way round,
brings that tab forward and points you at its padlock instead of opening a second copy.

### Picking up where you left off

**Settings ▸ Tabs** holds three settings about what survives closing Ostraplan.

| | |
|---|---|
| **Reopen tabs** | On by default. Each design open when you closed Ostraplan comes back from its own file, in the same tab order, with the one you were looking at on screen. A file that has since been moved or deleted is listed in a warning rather than skipped without a word. |
| **Backup** | On by default, every **30 seconds** (5 seconds to 10 minutes). Keeps one copy of the unsaved changes in each open design, untitled ones included. It is written only when a design has changed since its last backup, and never to your own `.oplan`. |
| **When closing with unsaved changes** | **Ask me to save or discard each one** (the default), or **Keep them in the backup for next time**. Needs the backup on. |

**If Ostraplan does not close properly**, whether it crashed, was killed, or the machine lost
power, the next launch brings back every design that had a backup, with its changes still
marked unsaved, and tells you which. Saving one writes to its own file as usual, and an
untitled one asks where to put it. This happens whatever **Reopen tabs** is set to, because
it is unsaved work you never chose to discard.

**Asking on close is the default on purpose.** With it, a change is finished only once it is
in your `.oplan`, and the backup exists for the crash alone. **Keeping them** closes without a
prompt and reopens those designs next time with the changes still unsaved, which is quicker,
but the change then lives in the backup and nowhere else until you save it, and an `.oplan`
you send somebody does not have it. A design whose mods are missing is always asked about,
because it cannot be backed up without dropping the parts it is missing.

The backup lives in `%APPDATA%\Ostraplan\session`, beside the auto-save folder. It is not
the same thing as auto-save: auto-save keeps a history of snapshots you recover by hand, and
the backup keeps one current copy per open design that comes back on its own.

**Only one copy of Ostraplan remembers its designs.** Start a second copy while the first is
running and the second one reopens nothing and records nothing, so it can neither overwrite
the first copy's tabs nor mistake the first copy for a crash.

### Auto-save

**File ▸ Auto-save** takes a rotating snapshot of the open design on a timer. It is
**off until you turn it on**, and the defaults are then **every 10 minutes**, keeping
**3 snapshots per design**. Both are adjustable in the same submenu (1 to 60 minutes,
1 to 20 kept).

Auto-save never writes your `.oplan`. **Ctrl+S is still the only thing that does.**
Snapshots go to `%APPDATA%\Ostraplan\autosave` and the unsaved-changes star stays up,
so an auto-save can't quietly commit an edit you were going to undo.

Each design keeps its own set, keyed on its file path, so two ships that happen to
both be called `Kestrel.oplan` in different folders never rotate each other out.
A design you have never saved has no path to key on, so it keys on the tab it is in
instead: two untitled sketches open side by side keep separate sets rather than
rotating each other away. Every open design is snapshotted, not just the one on
screen, so a tab you left in the background is covered too.

**Recovering:** **File ▸ Auto-save ▸ Recover auto-save…** lists every snapshot,
newest first. Recovering one loads it as *unsaved changes* to the design it came
from: nothing is written until you save, and saving goes back to that design's own
file. A snapshot of a design that had never been saved will ask you where to put it.
**Open auto-save folder** shows the files themselves, which is also how you clear out
snapshots of a design you have since deleted (rotation only prunes designs that are
still being snapshotted).

A tick is skipped, per design, when there is nothing to record or recording would be
wrong: no unsaved changes, a design held read-only because its mods are missing, or
an analysis reading the design at that moment. If a snapshot can't be written at all, Ostraplan
says so once and then only logs it, rather than interrupting you every interval.

### Snapshots

**PNG snapshot** exports the current design as an image for sharing. The **Ship
Rating** room map can also be saved as **SVG** (its "Save image…" dialog offers PNG or
SVG), so the room tints and labels stay crisp at any zoom. Both the plain snapshot and
the room map render in your current view orientation, so if you've rotated the plan
with **Q**/**E** the image matches; the room labels stay upright. The plain snapshot is
drawn on whatever you set as [the plan's backdrop](#the-plans-backdrop), so a place from the
game is one way to make a shareable image of a ship.

## Import & export

Everything below is under **File ▸ Import** / the **Export** button.

- **Import a template:** browse core and modded `data/ships` and start from an
  existing hull (a Vagabond, say). No in-game identity, wear or damage.
- **From a ship file (.json):** pick a game-format `data/ships` file anywhere on disk,
  such as one shared online, one written by **Export ▸ As a ship file**, or one from a mod
  you don't have installed. A file holding several ships lists them and asks which one.
  It comes in exactly as a template does, with no in-game identity, wear or damage. Parts
  from mods you haven't enabled are left out and named in the import report.
- **From a ship or apartment in a save (layout only):** pick a save, then pick
  **anything you own in it** — every vessel and every station apartment, in one list,
  each row tagged with which it is. The layout comes across as a pristine design.
  Nothing is written to the save, then or ever, which makes this the route for using a
  ship you own as a planning template.
- **Your ship, for editing:** the same ship with its in-game identity and per-part
  condition intact, so **Update Ship in Save…** can write the redesign back onto it.

**What comes in besides the structure.** The first three ask, and remember the answer:

| | |
|---|---|
| **Container contents** | Everything inside lockers, racks and crates, as viewable and editable cargo. Select a container and press **Contents…** in the inspector, or **Enter**. |
| **Items lying on the deck** | Tools, scrap and other loose objects on the floor. |
| **Loot spawners** | The editor objects that decide what the ship arrives carrying. Separate from the deck items, because a spawner stands for cargo rather than being cargo, and is invisible in play. |

All three default to **on**. Crew are never imported.

- **"For editing" always brings both**, and doesn't ask, because the write-back emits
  each container's contents from what was imported: importing without cargo would delete
  that cargo from the save. Contents that arrive this way stay the *ship's*, so a
  write-back re-reads them from the ship it is about to write over and does not revert a
  locker you have rearranged in game since. Edit a container yourself and it becomes the
  design's, and nothing overwrites it after that.
- **On the other three routes the contents become the design's own** straight away.
- Either way they are stored in the `.oplan` and travel through **Export**.
- **Deck items are cargo, not structure.** A tool or a piece of scrap lying on the floor
  comes in as a loose object: it renders and travels with the ship but takes no part in
  the placement law or the bill of materials. (Before, these imported as buildable parts,
  so a shirt on the deck counted as ship structure.)
- The import report says what came in **and** what was left behind, so a ship that
  arrives without its cargo says so rather than leaving you to notice.
- **Export** opens a **wizard**. Step one asks where the design should go, and the rail
  down the left then shows only that destination's steps, so you never scroll past
  settings that belong to a path you didn't choose. Every destination shares one **The
  ship** step (name, in-game identity, condition), because all of them want exactly
  those.

Four destinations are offered. One that can't be used is shown **disabled with the
reason on it** rather than hidden; today that only happens when you have no save games
at all, which stops both save destinations.

**Choosing a save.** Every flow that asks for one shows the same list: the **character**
first, then the ship or station they're on, then a quieter line with **when the save was
written, how long it's been played, the game build, and the folder name**. The character
leads because several saves of one character docked at one station is the normal case,
and the metadata line is what actually tells those apart. A build shown as
`0.15.1.15 → 1.0.0.9` means the save was made on the first and last written by the
second, which is worth knowing about a save that won't open.

The last two steps are the same everywhere:

- **Review** runs the real engine and tells you what the export will actually produce:
  the part and room counts, the rating, any placement warnings, the price against your
  balance, and exactly where it will be written. Nothing has been written at this point.
  Anything the export would overwrite or delete appears as a checkbox you have to tick
  before the commit button arms, and so does any **blocking design problem** the PROBLEMS
  list is showing (a hull with no docking port, say). Those acknowledge rather than refuse,
  because a blocking problem is not equally fatal everywhere: a ship with no docking port
  is a broken purchase and a perfectly good derelict.
- **Done** reports what happened, in the wizard, with no box to dismiss first.

Your last-used destination, wear, kiosk choices, price and write target are remembered.
Reopening **Export** always starts you at **Destination**, and every step that still holds
is marked done, so the rail lights up and **Review** is a single click away: a repeat
export stays one click without the wizard opening one click from a write.

The rail is clickable. Any step you've already completed, and anything behind you, jumps
straight there on a click (they highlight as you hover). Steps ahead of an unfinished one
don't, so you can't skip past something that still needs an answer.

If something has changed since the last export — the save was deleted, the output folder
is gone — it opens on the step that can explain it, and the rail won't skip past it.

Remembered settings live in Ostraplan's own settings file, never in the `.oplan`, so a
design you share carries no folder paths, save names or credit amounts. The ship's name
and in-game identity do travel with the design.

### As a mod

Writes a spawnable local mod (`data/ships/<Name>.json` in
  the game's own shape, rooms and rating precomputed) to a folder, or staged into
  your `Mods/` folder. This is the way to get a **standalone, shareable ship** that
  doesn't depend on any save. Its steps are **Mod details**, **Obtainable in game** and
  **Where to write**, and between them they let you:
  - **Ship with its own picture.** Alongside the ship file the export writes
    `images/ships/<Name>/`, the folder the game looks in for a ship's portrait: one image
    of the whole ship plus a thumbnail per certified room, drawn from your design at the
    same size the game's own ship editor uses. This is not optional decoration. Character
    creation has no fallback picture, so a ship offered as a Shipbreaker start draws a red
    X without it, and the broker kiosk falls back to a plain silhouette. Re-exporting
    redraws the set and clears out images of rooms the design no longer has.
  - **Name it and give it flavour** — the in-game ship name (kept exactly as typed)
    plus make / model / year / designation / description. Leave the name blank and the game
    names the ship, a different name for each copy it spawns, exactly as it does for the ships
    it ships with. The design's own name is a file name, and it never becomes the ship's.
  - **Replace an existing ship** — pick any vanilla or modded ship and your design
    takes over its identity, so the game spawns yours in its place everywhere. Great
    for retrofitting: import a vanilla hull, rebuild it with your installed parts mods,
    and export it back over the original. Structure only (the original's cargo/crew
    loadout isn't carried over), and it affects new spawns, not ships already in a save.
    The **mod** is named separately from the ship (defaulting to
    "{replaced ship} - Replaced via Ostraplan" so you can tell it apart in the MODS
    screen) — rename it in the **Mod name** field to whatever you like.
  - **Make it obtainable in game** without hand-editing `loot.json`: add it to any
    **ship broker kiosk** (K-Leg / BCER / BCRS / Venus / VORB), pin it as a station's
    **Special Offer**, offer it as a **Shipbreaker starting ship** (a weighted
    chance in a fresh start — vanilla has no true ship picker), and/or scatter it through
    the **derelict fields** as a wreck to be found while salvaging. Other ship mods'
    entries in the same pools are preserved. **At least one of these is required**: without
    one the mod writes a ship file nothing in the game will ever spawn, so the wizard
    refuses rather than letting you find out in game. If a bare ship file is genuinely what
    you want — assembling a modpack, wiring `loot.json` yourself, referencing the ship from
    another mod — tick **No route: I'll wire it up myself** under **Advanced**. That section
    opens on its own when nothing is ticked and stays shut once the step has routes in it.
    Exporting again over the same mod folder rewrites this to match what you have chosen now: a
    route you have since unticked is deleted rather than left behind, and a ship you have renamed
    leaves no entry under its old name. Ships other mods added to the same kiosks are untouched.
  - **Derelict fields** come in three size bands plus Venus. Two things are worth knowing.
    They are filled when a world is generated, so ticking one reaches a **new game only** —
    a save you already have will never grow one. And the game wrecks a derelict itself when
    it first loads, so an export aimed only at the fields turns the condition slider off for
    you rather than baking damage on top of damage; move the slider yourself and your
    choice stands. The bands overlap a lot in practice (Small runs 107 to 800 parts, Big
    starts at 520), so Ostraplan shows each band's real range and suggests the nearest
    rather than claiming your hull "is" a given size.
  - **Register with Ostrasort** in one click (when staging into `Mods/`): Ostraplan
    hands the mod to Ostrasort to register it (and patch any kiosk conflicts with
    other ship mods). **Ostraplan itself never writes `loading_order.json`** — that
    stays Ostrasort/ModTools' job. Untick it to register the mod yourself later.
  - **Wear** — a mod ship starts **pristine**, because the game wears it for you: a
    broker ship arrives at about 84% condition, and a derelict or a starting ship is
    broken in when it first loads. The one exception is the **Special Offer** slot,
    whose ship arrives exactly as built, so pick **Worn** there if you want it used.
    The slider picks the target **average** condition, and damage is spread randomly
    across parts (none below 10%). Drag it left for a grungier ship.
    (Wear lives on **The ship** step, because every destination bakes it the same way.)
    The roll is pinned when **Review** builds, so the ship you're told about is the ship
    that gets written, part for part.

### Several ships in one mod

**File ▸ Ship Bundle** gathers designs you have saved into a single mod, each configured on
its own. Use it for a pack of hulls rather than a mod per ship. The alternative was
exporting each one separately and merging the folders by hand, which does not work: the game
replaces loot data whole rather than merging it, so two ships exported into the same kiosk
leave only the second one for sale.

The window is the mod at the top, its ships down the left, and the selected ship's settings
on the right.

- **Add designs…** takes `.oplan` files, several at a time. A design that cannot be part of
  a ship mod says so on the spot rather than at the export: an apartment, an empty design,
  or one using parts that aren't in your currently loaded mods. That last one matters,
  because those parts would simply be left out and the mod would ship a hull with holes in
  it.
- **A member is a file.** The pack stores the path, and the file on disk is what gets
  exported. If a design is also open in a tab with unsaved changes, its row says so, so
  save it first if you want those changes in the mod.
- **Each ship gets its own everything**: its name in the game's data, the existing ship it
  replaces if any, its condition, and its own kiosks, Special Offer slot, derelict fields
  and Shipbreaker start. It is the same **Obtainable in game** panel the single-design
  export uses, asked once per ship.
- **Two ships in a pack cannot share a name.** The name is what the game keys the ship, its
  pictures and its kiosk listing on. Where two designs collide, rename one **in the pack**
  rather than editing the design.
- **Guaranteed Shipbreaker start** is asked once for the mod, not per ship: the career rolls
  a single pool, so the only thing "only mine" can mean in a pack is "only this mod's
  ships".
- **Review** runs the real engine over every design and reports each one, plus anything the
  export will remove. Exporting writes **one** mod folder: one `data/ships` file holding
  every ship, a picture set per ship, and one merged set of loot files, so ships sharing a
  kiosk are all in it and the ships already there are kept.
- **Save pack** writes an `.oplanmod` file: the mod's details and each ship's settings, with
  the designs referenced by path rather than copied in. Reopen it to change one ship and
  export the lot again. Editing a design updates the pack too, because the pack points at
  the file. Paths are stored relative to the pack where they can be, so a folder holding a
  pack and its designs can be moved or shared whole. As with an `.oplan`, no folder of yours
  is written into it.
- **Exporting again over the same mod folder** rewrites it to match the pack as it stands:
  a ship you have dropped loses its kiosk entries and its pictures, and a route you have
  unticked is removed. If the write fails, nothing is changed and the export you already had
  is left as it was.

### As a ship file

Writes the ship's `data/ships` entry as a single `.json` and nothing else: no
`mod_info.json`, no preview art and no kiosk listing. It is for modders putting together
their own mod, who drop the file into that mod's `data/ships` folder and add it to
whatever loot pool they like.

- The ship is built exactly as the mod destination builds it, docking ports and all, and
  starts **pristine** for the same reason: the game wears a broker, derelict or starting
  ship itself when it first loads.
- The game knows the ship by its **strName**, which is the design name, not by the file
  name. Nothing sells or spawns it until a loot pool names it.
- **Where to write** picks the file. The folder is remembered; the file name is taken
  from the design each time, so exporting a second design never offers to overwrite the
  first one's file. Review asks before replacing a file that is already there.

### Into a save game

Adds the design to a save as a brand-new ship you already own, without replacing
anything that's already there. Use it to fly a design you've just drawn, or to move a
ship from one save to another.

Its one destination-specific step is **Save & price**:

1. Pick the **save game**. Ostraplan reads it and tells you where the ship will appear.
2. Choose where it **writes to**: a copy, or the original save in place. A copy is the
   default and leaves the original untouched. In place is for when you don't want a
   pile of copies as you iterate; it keeps a backup save unless you untick that too,
   and it asks you to confirm before it writes.
3. Optionally tick **Charge for the ship** and type a price. Your character's balance
   is shown live, and Next refuses with the reason if you can't afford it. Left
   unticked, the ship is a gift.
4. **Review** shows the registration the ship will be given, how far out it will be
   parked, and which save it lands in. Click **Add ship** to write it.

What you get:

- Writing to a copy: a new save folder, `<save> (Ostraplan)`, with **your original save
  never modified** — not even opened for writing. Writing in place: the save itself,
  and a backup save named `<save> (backup)` beside it in your Saves folder unless you
  turned that off. Either way, press **Refresh** in the game's Load menu if the save
  isn't listed.
- The ship parked **3 to 5 km** from wherever you are, undocked, exactly where the game
  itself puts a ship you've bought when the station has no free port. Take the
  **P.A.S.S. ferry** to board it (that range limit is 5,000 km, so it's comfortably
  inside). It isn't docked to the station on purpose: faking a dock means writing
  matching entries on both ships and a berth position the game derives from port
  geometry, which is a lot of ways to break a save for a short walk.
- The ship registered to you properly, so it shows in the broker's sell list, the ferry
  offers it, and your crew treat it as yours and will work on it.

Do this from the game's **Main Menu**, not while the save is loaded, or the game may
overwrite the write on its next autosave. That matters for either destination, and it
matters most in place: the game holds the whole save in memory and writes it back on
its own schedule.

A design you imported from a save can still be *added* to one; the dialog reminds you that
this creates a **separate new ship** rather than updating the one you imported. To change
that ship, use **Analyse ▸ "Update Ship in Save…"** instead.

## Transferring a ship between saves

**File ▸ "Transfer Ship to Another Save…"** (or **"Transfer Apartment to Another Save…"**)
moves a ship or an apartment from one playthrough into another in one action. It was always possible as two separate steps and almost nobody
found it, which is the only reason this exists.

1. Pick the **source** save and the ship in it. Ostraplan reads the ship in and puts it
   on the canvas, so you can look at what you're about to copy before it goes anywhere.
2. The export wizard opens on **Into a save game**, already selected. Pick the
   **destination** save on the **Save & price** step (it names the save the ship came
   out of, so a list of similar autosaves doesn't trip you up), then Review and write.

What makes the trip: **layout, cargo, loose items, zones, device wiring, the ship's
in-game identity, and each part's real condition**. The ship arrives worn exactly as it
was, part by part, rather than at a fresh average.

What does not:

- **Crew.** They belong to the save they're in, not to the ship. In practice they're
  usually not even aboard: crew are stored on whichever ship record they're physically
  standing on, so while you're docked they're all in the station's record.
- **The original.** This **copies** rather than moves. Both saves keep working, and
  neither original is modified: the ship is written into a *copy* of the destination
  save, and the source save is only read.

Because it's a copy, granting a ship back into the save it came from is legal, and is
how you clone a ship within one playthrough.

**Re-rolling the condition instead.** The **Condition / Wear** panel on **The ship**
step picks "Keep each part's condition from the source save" by default for a transfer.
The other two answers are a pristine ship or one worn to a chosen average — see
[The condition a ship arrives in](#the-condition-a-ship-arrives-in). Parts you drew in
after importing were never on the original, so they arrive undamaged whichever you pick.

## Editing your live in-game ship

**File ▸ Import ▸ "Your ship, for editing"** imports your live ship *with its
identity*, so you can redesign the structure out-of-game and write it back. Your station
apartment has its own entry, **"Your apartment, for editing"**, and works the same way:
see [Apartments](#apartments).

- Pick the ship, confirm, and redesign as normal.
- **Analyse ▸ "Update Ship in Save…"** opens the export wizard with the **Update a ship
  in a save** destination already selected. (**Export** reaches the same place; the menu
  item is the shortcut.) It writes the result back into a **copy** of the save by
  default: crew, cargo and world position preserved, the original untouched.
  Overwriting in place is an explicit opt-in and keeps a backup save unless
  you untick it. Do it from the game's **Main Menu**, not while the save is loaded, or
  the game will overwrite your edit on its next autosave. In the in-game Load menu,
  press **Refresh** to see the just-written copy.
- A design you imported from a save **this sitting** needs no save picker: Ostraplan
  still has the ship it came from and offers that one. Reopen the design another day and
  it is asked which ship it replaces, like any other, because the file names no save.
- **A design that never came from a save is asked which ship to replace.** Pick the save,
  pick the ship, and the design is written onto it. Nothing on that ship is recognised as
  already built, so every part currently on it is torn out and the design goes up in its
  place, while the crew, cargo, world position, registration and identity that make it
  *that ship* are all kept. Cargo carries over wherever the container holding it survives
  the swap; cargo in a container your design doesn't have is destroyed, and **Review**
  lists exactly what before anything is written. This is how you move a live ship onto a
  different hull — take the Edelweiss template, or any design you've drawn, and put your
  crew and cargo on it — without redrawing the layout by hand.
- **A docked ship stays docked by an airlock it still has.** The game re-docks a ship on
  load by the airlock it was docked with, so when the write removes that airlock (a new
  hull, or the airlock deleted and placed again) the dock moves to the design's Primary
  Airlock, and the ship lines up with the station when the save loads. A design with no
  airlock free to dock by is undocked instead, and **Review** warns you.
- The ship's **identity is editable** here, and it is written onto the ship. The import
  seeds it from the ship's own record, so **Ship Info** and **The ship** open on what the
  ship really is (make, model, year, designation, description) rather than on blanks.
  Change any of them and the write-back changes them in game. The one field that reads
  differently is the **in-game name**: leave it blank and the ship keeps the name it has,
  because a ship with no stored name gets a random one on every load. **Review** restates
  the identity and says whether it changed, so an accidental edit is visible before an
  in-place write.
- The **Write target & cost** step carries the cost model: **two multipliers over base
  value**, one for parts you added (default **2.0×**) and one for parts you **moved or
  un/installed** (default **1.0×**). Deleted parts are free, and authored cargo is priced
  like an added part. Pricing the two separately means a modular refit, or extending the
  nose of a ship, need not cost like a rebuild just because a lot of tiles shifted: drop
  the moved multiplier to **0×** and only the genuinely new parts are billed.
- The bill is shown as a **tally**: one row per kind of change with its base value,
  multiplier and figure in aligned columns, then a total. Under it, a **balance meter**
  shows what the edit takes out of your credits and how much is left. Both follow the
  sliders live. The meter turns red and tells you how far short you are once the cost
  passes your balance, which is exactly when Next refuses.
- **The deduction follows your character, not the ship.** Your credits sit on your
  character, and in a save that character is filed wherever they were standing when the game
  wrote it: on your ship while you're aboard, in the station's record while you're docked. So
  the cost comes off your balance whether or not you're on the ship you're editing, and
  whether or not you're on a ship at all. The option only greys out on a save with no
  readable character record to charge.
- **"Make Loose Item", "Install item", toggling a door and repairing a part count as moves,
  not purchases.** A part you already own that only changes *state* is priced on the moved
  multiplier, and the counts line names it separately (`… · 3 un/installed · …`).
  Uninstalling and re-installing the same part is free: it ends up exactly where it started.
  Replacing a part with a genuinely **different** part is still new material and prices as
  added.
- **Condition** is on **The ship** step, as it is for every destination. On a save edit you
  can keep the wear the ship already has, **repair everything** back to 100%, or re-roll it
  to a chosen average — the last two both act on every installed part, not just the ones you
  edited. See [The condition a ship arrives in](#the-condition-a-ship-arrives-in).
- Like every destination, it reopens at the start rather than on Review. Landing one click
  from rewriting a save you already have is a footgun, and this is the path where it would
  cost the most.
- **An `.oplan` is a design and nothing else.** It records no save and no ship. Delete
  the save it came from, move it to another machine, or hand it to somebody who has
  never seen your playthrough, and it still opens, edits, prices and exports. What a
  write-back needs from a save is read out of whichever ship you point it at when you
  run it.

### If your ship uses mods you don't have loaded

Ostraplan will say so on import, and it matters more than it sounds. It can't see
those items at all, but they're still in your save — so it works out your rooms and
the ship's grid *as if they weren't there*. A missing modded **wall** means a room
runs straight through it; a missing part at the hull edge throws the grid out. Write
back like that and you can get ghost rooms and shifted zones in game.

- **Best fix:** cancel, enable the mods (Ostrasort will confirm they're subscribed
  and enabled), and import again.
- **Otherwise:** pick a real part to stand in for each missing one. A stand-in
  **replaces** that item in the save you write back — the modded part isn't kept —
  so choose something the same size where you can. Delete a stand-in and you're back
  to leaving the modded item untouched.
- The wizard offers the same choice again on its **Missing parts** step, which only
  appears on the update destination and only while something is still unresolved. A
  stand-in applied there is a **real edit to the design**, not an export setting, so
  cancelling the wizard afterwards asks whether to keep it.
- Leaving them alone is allowed; **Review** carries an acknowledgement you have to tick
  before it will write.

Editing a ship you don't own (a station, another vessel) is gated behind a stern
warning — it's unsupported.

## Apartments

An apartment is a ship as far as Ostraplan is concerned: the same grid, the same
placement rules, the same rooms, airtightness, certification and overlays. Everything in
this guide applies to one unchanged, so this section is only about the ways it differs.

**Its own menu entries, everywhere.** A ship and an apartment are edited the same way but
they are not the same errand, so each has its own action and each lists only its own kind:

| Ships | Apartments |
|---|---|
| Import ▸ From ship template… | Import ▸ From apartment template… |
| Import ▸ Your ship, for editing… | Import ▸ Your apartment, for editing… |
| Transfer Ship to Another Save… | Transfer Apartment to Another Save… |

The one action that lists both together is **Import ▸ "From a ship or apartment in a save
(layout only)"**, which writes nothing to your save and so has no wrong row to land on.
Your apartments appear there beside your ships, tagged, which is the quickest way to use
one you already own as a starting point for another.
**Import ▸ From a ship file (.json)** takes either too, since it opens whatever the file
holds; a residence in it is tagged in the list and comes in as an apartment.

The apartment template list is the eleven residences a Real Estate broker sells, read from
the game's own broker data, so a mod that adds one shows up there too.

**Finding the one you own.** Ostranauts does not file an apartment with your ships. Buying
one registers it in a different place entirely, which is why your apartment never appeared
in the ship list and why it now has a list of its own. If you own no apartment yet, the
picker says so and tells you the save read fine.

**What Ostraplan stops showing.** A residence has no drive and no nav, so the Ship Rating,
the nav-console **Diagnostics** checklist, the propulsion figures and **Flight Dynamics**
do not apply and are hidden rather than reporting a design with no engine as a disaster.
The Ship Rating button becomes **Residence Report** and keeps everything that does apply:
rooms, certification, near-misses, airtightness and the snapshot. Kiosk prices go too,
because the game does not price a residence through the ship broker — a Real Estate broker
charges the summed room values ×10, and that figure appears on the export **Review**.

**Getting one into your game.** The same three save routes a ship has: write your edited
apartment back over the one you own, add a new one to a save, or move one between
playthroughs. Adding or transferring one asks **which station** it belongs at, on the
**Save & price** step. There is no mod export: the game sells a residence through a Real
Estate broker, which a ship mod cannot stock.

**The station list.** Alphabetical by name, and it holds only real stations: the game
builds an apartment's registration off a station proper, never off the residential module
hanging under it, so a name like "Azikiwe Estates Transfer Station" is not offered even
though that is the place you catch the lift from. Pick "K-Leg: Port Azikiwe" and the
transit kiosk at the transfer station will offer your apartment. The picker opens on the
station you are standing in, or failing that on one the game can actually reach.

**The station warning is worth reading.** An apartment is reached through its station's
transit kiosk, and a station only offers that route if the game's data defines one. Pick a
station that has none and Ostraplan says so twice, on the step and again on Review: the
apartment would be yours and completely unreachable. In vanilla, **Mercury Volanus** is the
one that sells apartments without a route to them.

**If Ostraplan guesses wrong.** The design's kind is shown in **Ship Info** and you can
change it there. It is set on import from the registration when there is one (conclusive)
and from the designation otherwise.

## Containers & cargo

Select a container — a locker, a nav console, a crate from a save-imported ship — and
press the **Contents…** button in the inspector's **PART** block, or **Enter**, to see its
inventory laid out on the grid and drill into nested containers. The button says how many
items are in there. The right-click **View contents…** entry does the same thing and is
still there. All three work on a deck item as well as a bolted-down one.

On an editable design you can also **add, remove and rearrange** loose cargo; contents
travel with the ship through **Export** and save write-back.

**Removing.** **Del** takes one off the selected stack and **Shift+Del** takes the whole
stack, matching the right-click menu's two entries. The selection stays on the tile while
anything is still there, so emptying a stack of five is one click and five presses rather
than five clicks and five presses.

### Pockets are shown where they are, not one level down

An orange backpack is a 4×4 grid **and** four one-tile pouches, and the container view draws
it that way: the pouches sit in a row under the grid with their contents visible, exactly
where the game puts them. A Bingham-12 EVA suit is four compartments across its front, and
it used to open on four empty boxes with everything it carried a level down.

This goes as deep as the nesting does, so a clip point hanging off a suit shows what is on it
without drilling for it, and it follows the game's own rule about which things open: a slot
the item hides, and a compartment that is locked, stay shut and show as a plain slot.

**Every grid on screen is live.** Drop an item on whichever one you want it in and it goes
there, so a battery drags straight from the backpack into a pouch. Each grid keeps its own
idea of what it will hold, so a drop the pouch refuses is refused, exactly as the **Add item**
list has always been per container.

**One grid is the active one**, outlined, and it is the one **Add item** fills and the one the
summary line above describes. It starts as the container you opened. Click another grid, or
its name in the breadcrumb, to move to it: the outline moves and the rest of the figure stays
put, so you keep the context while working in a pouch. That is why a pouch is still a
breadcrumb entry even though you can see inside it without going there.

### The window, and the sidebar

The container view is laid out in two columns under the breadcrumb. On the left is the grid
you are working in and the button that fills it; on the right a sidebar holding the two things
that are reference rather than contents, **LEVELS ABOVE** and **COMPATIBLE ITEMS**.

**The window sizes itself and cannot be dragged.** It is as big as what it is showing, which
is why the three things that can make it grow are toggles you control: the levels column, the
**how to use** line under the grid, and the filter block. Each remembers whether you left it
open.

### The levels above

Drill down a few containers and the breadcrumb across the top makes the window wide, while
what you are actually looking at may be one tile. **LEVELS ABOVE** puts that space to work: a
column at the top of the sidebar holding every container between the root and the one on
screen, in the same order as the breadcrumb, each showing what it holds.

Only the levels that are not already drawn appear there. A backpack's pouch is shown on the
backpack, so its host is not repeated beside it.

Each one is a way back as well as a look: **click** it to go to that level, and **drop an
item on it** to move the item out to it, the same as dropping on its name in the breadcrumb.
**hide levels**, next to the breadcrumb, puts the column away and is remembered.

### Compatible items

**Add item** has always offered only what a container accepts. **COMPATIBLE ITEMS**, in the
sidebar on the right, is that rule shown rather than only applied. It is shut until you click
it, and it describes whichever grid is active.

It opens on the figure that answers most questions on its own, "holds 720 of 1330 items", and
then the rule as a couple of sentences: a backpack **won't hold** a Backpack, Crate, Toolbox,
Long, Cumbersome, Oversized or Installed, and **must be** Solid or Explosion. The conjunction
is spelled out rather than left as a separator, because which one it is *is* the rule: a nav
console must be `IsNavMod` **or** `IsExplosion` and nothing carries both, so reading that as
an "and" would tell you the console holds nothing at all.

**show the raw filter** underneath opens the condtriggers behind it, nested as the data nests
them, with the trigger names in italics and the raw condition names and descriptions on hover.
That is the half written for modders; you do not need it to stock a ship.

Underneath, **SLOTS** lists the equipment slots the container declares and how many items in
your data fit each. A slot filters nothing itself: an item goes in a slot by naming that slot,
so the useful answer is which items name it, and hovering gives you a few of them. Slots that
take the same thing are grouped, which is why a backpack shows one line reading Small Pouch
×4 rather than four identical ones.

### What an item is, and naming it

**Alt+click any item** in the container view for its info panel, or use **right-click ▸
Info…**. It shows what the game's own object panel shows: the name, the description, the
factions the item belongs to, and its value.

- **The factions are the interesting part.** They come off the item itself rather than its
  def, so an item that arrived with an imported ship reads as whoever it came from — a pouch
  out of a Ceres station names that station. An item you added here belongs to none, and the
  panel says `n/a`, which is what the game says too.
- **RAW CONDITIONS** underneath is Ostraplan's own addition and labelled as such. The game
  hides these; they are here because they are what you actually want when you are editing a
  save and need to know what a def carries.
- The panel stays open while you browse, re-points when you Alt+click something else, and
  closes itself if the item is removed behind it.

**Any item can be named**, not just containers — a labelled round in a locker is as much a
part of a design as a labelled crate. Three ways in, all of them the same rename and all one
undo step:

- **Type over the name** at the top of the info panel, the way you rename a part in the
  inspector. Clear it, or type the stock name back, to put it back.
- **Right-click ▸ Rename…** on the item.
- **Click the title** at the top of the container view to name the container you are looking
  inside. At the root that is the part or deck item itself; drilled in, it is the nested
  container — which is what makes a crate of pouches labelable pouch by pouch.

The name is the game's own rename, so it goes into the game through **Export** and **Update
Ship in Save…**, and comes back when you import a ship carrying one. A stack is named as a
stack.

To see everything the ship carries at once rather than one container at a time, use
**Design ▸ Item Manifest…** (above). It lists every item wherever it is, nested containers
included, and each row can be shown on the grid, renamed or deleted.

### Moving things around the grid

- **Drag** an item to move it. It rides centred on the cursor, and the cell it will land in
  is drawn on the grid as you go: **green** when the drop is legal, **red** when it is not.
  A red drop snaps back, so nothing is committed by accident.
- **R** while dragging turns the item in hand, 90° at a time, and the ghost re-draws at its
  new footprint. Nothing is written until you let go, so position and rotation land as one
  undo step. This is how the game does it too.
- **R** with an item selected but nothing in hand turns it where it sits. It pivots about
  its own centre and slides to the nearest cell that takes the turned footprint, rather than
  refusing because the far edge is in the way.
- Walls and floors never rotate, in a container as on the ship grid. The game refuses to
  turn them at all, so a rotation authored for one would not survive a load.
- **Drop it into a container** to nest it inside, **onto another grid** when more than one is
  drawn (a backpack's pouches), or **onto a name at the top** to move it out to a container
  further up, or **onto a level in the sidebar**, which does the same thing. Any of them lands
  it in the first cell that takes it. Those names only appear once you have drilled into
  something, so **how to use** offers that drop only when there is somewhere above to drop onto.

**how to use**, under the grid, lists every gesture the grid answers to. It is shut by default,
because it is read once and is the widest thing in the window thereafter.

An item is turned on its side when it no longer fits upright, both when you add one and when
you drop one into another container. That is what lets a 3×5 Polaris decoy launcher take
**five** 1×3 decoy missiles: three standing up across the columns, two lying flat in the band
left over. The quantity the **Add item** picker offers counts both orientations, so it stops
at the real capacity rather than at the upright count.

A **nav console** is a container too, and an important one: the console itself is only a
frame, and every screen on it is a separate module sitting inside. A console that comes in
with no modules — any ship from before 1.0, where consoles had no inventory at all, and
stock ship templates, whose modules are spawned by something Ostraplan doesn't import — is
fitted with the stock loadout at import, and the import summary says so. The data chip in
the console's own slot doesn't count as a module, and is kept. Open the console with **View
contents…** to see what it carries, pull a module you don't want, or add one you do (the
weapons and torch-drive modules included). A console that already has modules is left
alone, so a stripped salvage console stays stripped.

The set is the game's stock one, plus **course plot** and **flight dynamics** for the trips
that need them. Those two ride along without a place on the screen: a stock console's
thirteen modules tile it exactly, and neither of the extras fits the one gap left. They are
still aboard, and the arrange window below is where you decide what goes where. Everything
else appears exactly where the game puts it on a stock console, which Ostraplan writes into
the ship so it does not depend on what order the game happens to read the modules in.

### Arranging the console screen

Right-click a nav console and choose **Arrange screen…** for the planner's version of the
console's own edit menu in game. The board is the console screen; each module is a panel at
its place on it, drawn as the panel you would see at the console: the game's own chrome,
knobs, switches and labels, read out of your install. That is a picture of the module, not
a live screen. The fuel and power bars stay empty, the map is dark glass, the transponder
shows no callsign, and a warning lamp shows whatever state the artist left it in. The point
is that a layout can be judged by eye, and a module told from its neighbour without reading
its name. The tray carries each module's item sprite beside its name, the way the game's own
tray does.

The art comes from the engine's asset file rather than from the game's data, so it is the
one part of the planner that can go missing on a game update that changes the engine. When
it cannot be read, the window falls back to flat labelled panels and the activity log says
why. **Settings ▸ Console module art** turns it off if you prefer the flat panels.

- **Drag a panel** to move it. A module keeps the size its def gives it, so only its corner
  moves, and it lands on the same two-decimal grid the game's own drag uses.
- **Drag it onto the tray** on the right to take it off the screen. It stays aboard the
  ship, exactly like a module you shelve in game, and you can put it back at the console any
  time.
- **Drag one out of the tray** to place it, or **double-click** it to drop it in the first
  free spot that takes it.
- A panel turns **red** while it would not fit: off the screen, or overlapping another. Two
  panels may share an edge, which is how the stock thirteen tile the board exactly. Dropping
  a red panel snaps it back to where it came from.
- **Reset to stock** puts the console back to the arrangement the game itself would produce.

The arrangement is part of the design: it is saved with the `.oplan`, undone with `Ctrl+Z`,
and written into the ship on export or a save write-back. A console you never arrange
carries no arrangement of its own, so it follows the stock layout. On a ship you are writing
back into a save, arranging a console overwrites whatever arrangement it had in game — that
being the point — while a console you leave alone keeps the layout you built at it.

## Filling canisters and tanks

Right-click a canister, an RTA or a fuel tank and choose **Fill…** to set how much of what
it carries. It changes what the ship is worth, how much reaction mass it has for the RCS,
and how long a torch drive can burn, so a design that flies on paper flies on the same
numbers in game.

The important thing to know is that **the gases share one budget**. That is how the game
works: a container's pressure is the total moles of everything in it at once, so oxygen and
nitrogen compete for the same space rather than each getting a share of the volume. Each
slider's own maximum is therefore "everything left, plus what this one already holds" —
drag one to the far right and the tank is full of that gas, pull it back and the others can
take the room. The gauge across the top shows the total against the container's pressure
rating, and the total can never be pushed past it. That is not a safety rail Ostraplan
invented: a canister over its rating takes damage every second in game and eventually bursts
into shrapnel, and the game's own "full" sits exactly on the rating.

Any of the ordinary canisters will hold any gas — an N2 can and an O2 can are the same
0.787 m³ shell rated to the same pressure, and the label is just what it shipped with. So
you can fill an RTA with whatever the ship actually needs. Eight gases are on offer: oxygen,
nitrogen, carbon dioxide, methane, carbon monoxide, ammonia, sulfuric acid and smoke. Water
vapour, hydrogen and helium are not, because the game has no condition for them and cannot
store them however much its code looks like it could.

**Fuel tanks are different, and are kept that way.** A deuterium, helium-3, cryogenic helium
or water tank is built around the one thing it carries, and the reactor matches its tanks by
name, so those tanks are offered **only their own payload** and no gas at all. Filling one
with oxygen would be weight the drive cannot use. Their payload has no pressure and no
shared budget, so it is simply capped at what a full tank carries.

**Empty** drains everything, **Reset to stock** puts the container back to what its def
ships with, and a container at stock carries nothing in the design at all. The fill is saved
with the `.oplan`, undone with `Ctrl+Z`, and written into the ship on export or a save
write-back. Importing a ship out of a save reads the real contents of every tank on it, so a
half-empty ship is priced and flown as a half-empty ship.

## Power

Three aids for a ship's electrics, all driven by the game's own power model.

- **Connector badges.** A powered part shows labelled connector badges while you're
  placing it (and when it's selected): a lightning glyph plus **IN** (blue, where it
  draws power) or **OUT** (green, where a source feeds the network). They rotate with
  the part (staying upright), so you can turn a device to line its plug up with a
  conduit before you place it. A part that takes gas, such as an RCS Intake Regulator
  or an air pump, also shows an amber **GAS** badge with a bubbles glyph at each gas
  input: the tank or canister that feeds it has to sit under that badge. A tank or
  canister shows the other end, a round amber port on each tile a gas input can feed it
  from: the one tile of an RTA, or the eight tiles round the edge of the big N2 Tank's
  middle. The game marks neither, and lining a badge up with a port is how you plumb
  the big N2 Tank.
- **PowerViz overlay** — the **Power** toolbar button or **P**. It floods power from
  every installed generator and battery out along the conduit network: **live runs**
  animate a cyan flow, **orphaned runs** (conduit that reaches no live source) draw
  dim dashed red, and a **wired device with no feed** gets an **amber warning
  marker** on its plug. Turn it on to confirm at a glance that everything is hooked
  up; the toolbar tooltip says how many device plugs aren't connected.

PowerViz shows *connectivity*: what is wired to a live source. What that source has to
carry is the third aid, the power budget.

### The power budget

**Design ▸ Power Budget…** adds up what every switched-on device draws, at the rate the
game charges it, and sets it against what the batteries hold. The headline is how long
until something goes dark; below it is one card per **network**, meaning every battery and
generator joined by conduit, with the devices that draw from it.

- **Load, Stored, and On batteries alone** for each network, then its devices grouped and
  sorted by draw, so you can see that the hardened antenna is a third of the bill.
- **What counts as on.** A device draws whenever it is installed, connected, and nothing
  holds it off. A pump waiting on its sensor costs as much as a running one: the sensor
  decides whether gas moves, not whether it draws. A device the plan has **switched off**
  still counts if nothing keeps it off, because the game switches it straight back on once
  power reaches it. The report flags it: set its bus knob to **Off**, or wire it to a signal
  box.
- **Several networks.** A spare battery on a run of its own helps nobody, and gets a
  one-line card saying nothing draws from it. The headline is the network that runs out
  first.
- **Not connected** lists devices that would draw but reach no battery or generator.
  You don't need the report open to find them: **Problems** carries a warning naming
  them, and its **Show** button highlights them on the plan and zooms to them. A device the plan has switched off is
  left out of that warning, because with no power it stays off, which is what the plan
  says.
- **The reactor card** says how the fusion core spawns (cold, in Battery Mode, running, or
  set running but missing what it needs to stay lit, with the reason). It also says what
  starting it costs: about 504 kW in Battery Mode, how long the batteries at its power
  input hold that, the capacitors' one-off charge, and the warning that field coils
  switched on before ignition draw 5.7 MW each. Then it covers what it does once it runs.
  A running core powers its network with no practical limit, with or without an MHD.
  Recharging the batteries is what needs the MHD, fitted and switched on, and takes them to
  90% in 38 minutes and 99% in 77, from empty.
- **Station generators** (a residence's power uplink) supply about 3.6 MW and cover any
  ordinary load.
- **An RTG** (the RC-5, from Ostranauts 1.1) supplies a steady 15 kW or so, enough for
  three heaters. A network whose load stays under that never runs down.
- **Times are game time** at normal speed. Battery capacity follows painted condition.

It is a budget, not a run. Each figure is the game's own rate summed once, and endurance is
one division. A battery that empties early does not switch anything off here. Per-use
draws are not counted: a weapon's shot, or a lift rotor while manoeuvring. Neither are
batteries sitting in a charging locker.

### Wiring devices together

Ostranauts has **two** kinds of device wiring, and a working ship usually needs both.

**Sensor wiring (green) is the one that makes things run.** An **air pump**, either
**atmo scrubber**, a **heater** and a **cooler** each follow one sensor and do nothing
until they have it: they spend their time asking "is my alarm going off?", and with no
alarm to ask they ask themselves and the answer is always no. So wire each pump to a
pressure alarm, each scrubber to its CO2 or contaminants alarm, and the heater and cooler
to the thermostat. Pumps and scrubbers accept any alarm; the heater and cooler accept only
the thermostat. Each device follows exactly one sensor, so pointing it at a second one
replaces the first. (The CO2 scrubber is the one thing that runs unwired, because the game
never gives it a signal to wait for.)

**Signal box wiring (violet) switches things on and off.** The **'SB-8011' Signal Box** is
the only thing that can drive this channel, and it can drive anything installed and
signalable: lights, vents, doors, pumps, the lot. It is a breaker board, not a sensor, so
wiring an alarm straight to a pump here does nothing in game — that is what the sensor
channel above is for, and Ostraplan will only offer you the connection that actually works.

#### Wiring something up

Start from the part. **Right-click** it, choose **Wiring…**, then **click its partner** in
the plan. Everything that part can legally be wired to rings while you are picking, so you
are choosing from what will work rather than guessing; clicking one that is already
connected disconnects it instead. **Esc** or a right-click cancels.

You are never asked which kind of wire you are drawing, or which end you are at. A sensor
or a signal box drives, a pump or a cooler is driven, and no part is both, so the answer is
already known from what you right-clicked.

**A sensor can drive as many devices as you like.** One thermostat commonly runs every
heater and cooler on a deck, and the game's own ships take this quite far — `02.json` runs
three air pumps off a single O2 alarm. So a sensor or a box stays armed after each pick and
you can keep clicking. The limit is at the other end: a device follows exactly **one**
sensor, because it has a single input to name one in, so a device is finished after one
pick and pointing it at a second sensor replaces the first.

The same right-click menu lists what the part is already wired to, as **Disconnect…**
entries, so you can unwire from either end without hunting for the other one.

#### Seeing the wiring

The **Wire** toolbar button is a view, like **Power** or **Rooms**: it shows the wiring and
changes nothing about what a click does. Each link draws from the driving device to the one
it drives with a dot at the driven end, green for a sensor and violet for a signal box.
Starting a wire turns the view on for you, since a pick you cannot see is a guess.

#### A device's own panel

Selecting a device that takes a sensor gives you its control panel under **DEVICE** in the
inspector: which sensor it is following (or a warning that it has none), its
three-position **bus** knob (**Off** / **Auto** / **On**), and whatever modes that model
offers — **Reverse** and **Slow mode** on the standard air pump. **Auto** is the normal
setting and means "follow the sensor". **On** forces the device to run regardless, which is
the only way an unwired one ever does anything, and **Off** stops it dead.

All of this is baked into an **exported** ship and written back into an **edited save**, so
the ship spawns already wired, and importing a ship reads the wiring it already had rather
than throwing it away. Gate, threshold and delay logic stays with the in-game signal box —
Ostraplan authors the connections and the per-device switches, not the logic.

#### A reactor's own panel

Selecting a fusion core gives you its control panel under **REACTOR**, the same set of
controls the game shows when you open one in a ship: the **PWR BUS** knob (**OFF** /
**BATT**, which draws starter power off the batteries, / **CHRG**, which charges them off
the MHD), the **CORE PURGE** knob (**OFF** / **RGH** / **TRB**), the eight switches of the
ignition sequence, the torch-thrust toggle, and the **Cycle** and **Flow** sliders as
numbers from 0 to 1.

A line at the top says what the ship will actually spawn as. A core is lit only with the
bus on and **Core ignition** thrown, and the game refuses ignition without the **pellet
feeder**, the **fuel regulator** and **laser alignment**, so the panel says which of those
three is still off rather than letting you ship a core that will not light.

Nothing here is greyed out on the def, unlike a pump's modes. The game's own panel greys a
switch out on what is bolted to the core at that moment (lasers, cryo pumps, field coils, an
MHD), which a plan has no way to know, and the reactor turns a switch back off itself if the
part it needs is missing.

This is what the game's own ships use to spawn with the reactor already running: 34 of the
57 reactor panels they carry set the bus to **CHRG** with the ignition switch on. It goes
into an **exported** ship, into an **edited save**, and comes back on **import** —
which used to lose it, so a station whose core spawns lit came back out of Ostraplan cold.

## Zones

Zones are the painted crew/trade areas the game lets you draw on a ship — **Haul**
(stockpile), **Barter**, **Forbid** (no-go), plus the content **trigger/spawn**
zones authored ships use for scripted encounters. Ostraplan draws them, lets you
manage them, and — importantly — **keeps them correct through import, export and
save write-back** (they used to be dropped on export and shifted onto the wrong
tiles on save-edit).

- **Show/hide** the overlay: the **Zones** toolbar button, or **Z**. Each zone is a
  translucent tint in its own colour with its name at the centre.
- **Add** a zone: **+ Add** in the **Zones** panel (right inspector). It's created
  and immediately *armed for painting*.
- **Paint** a zone: click it in the panel to make it active, then, on the canvas —
  **drag** to add tiles, **Ctrl**-drag to erase, **Shift**-drag a rectangle, or
  **double-click** inside walls to fill that whole room. Each stroke is one undo
  step. **Esc** stops painting.
- **Edit** (panel row): name, type (Haul/Barter/Forbid are independent checkboxes —
  a zone can be several, like the vanilla "cargo" zone), who it applies to, and
  colour. **Advanced** exposes the content-zone fields (encounter trigger, owner and
  target person-specs, category conditions) for station/quest authoring. **✕**
  deletes a zone.

Zones are saved in the `.oplan`, written into an **exported** ship's `aZones`, and
carried through **Update Ship in Save…** — re-projected onto the right tiles even
when the grid grows. Zones you don't author (a station's trigger zones on an
imported ship) are preserved untouched.

## Loose items & fixtures

Right-click a placed fixture — a sink, an appliance, a gas canister — and choose
**More ▸ Make Loose Item** to uninstall it into its packaged (loose) form on the tile, or
**Install item** to do the reverse. Only parts the game can actually uninstall are
offered (raw hull, walls and the fixed airlock never are). The swap keeps the
tile, rotation and any contents, and is one undo step. A loose fixture no longer
certifies its room, and an item that ships full — a gas canister comes charged
with its gas — keeps that charge across the swap. Re-installing into a spot that
no longer fits isn't blocked, just flagged in **Problems** (like a move into an
illegal tile).

## Loot spawners — what a ship arrives carrying

A ship doesn't ship with its cargo baked in. It carries **loot spawners**, invisible markers
that fill it when the game creates it, which is how one station template yields a clean ship
with supplies in the infirmary and a wreck strewn with scrap. The game's own ships use
thousands of them.

A ship you import brings its spawners with it, as long as **Loot spawners** is ticked at the
import dialog, and the import report counts them on their own line so you can see how many
arrived. That option is separate from **Items lying on the deck**, so you can take a ship's
actual contents and leave the machinery behind, or the other way round. A spawner is left
behind only if the option is off, or if it carries no spawn settings to read, in which case it
would have made nothing anyway.

Place one from the loose-item picker (**SysLootSpawner**), select it, and the **SPAWNER**
block in the inspector sets it up.

- **Spawns** — **Objects (loot)** for cargo and clutter, **A person (person spec)** for a
  named kind of crew or visitor, or **A person (from a loot table)** to let the game pick one.
- **What** — the button under it opens a searchable picker. The list is long (2,797 loot
  tables for objects, 400 person specs for a person), so type to filter it. Only entries that
  kind of spawner can actually use are offered.
- **Scatter** and **How many** — how far from its own tile it strews what it makes, and how
  much. Scatter 0 piles everything on the spawner's tile.
- **Fires when the ship spawns** — **New**, **Damaged**, **Derelict**. A spawner only runs for
  the conditions you tick, which is how one design fills differently depending on how the game
  decides to create it.

A spawner you haven't pointed at anything says so: it defaults to the game's empty table and
makes nothing.

### Seeing them, and its scatter

The toolbar's **Spawners** toggle shows or hides them on the plan. They are editor objects that
never appear in play, so turning them off leaves you the ship itself to lay out. Hiding one
changes nothing about the design: it still exports, and it is still there when the toggle comes
back on.

**Scatter is a square, not a circle.** A spawner reaches every tile of a box
(2 × **Scatter** + 1) tiles a side, centred on its own tile, corners included. The base game's
editor shows this by drawing the spawner itself at that size, which is why a spawner in the
game's editor can be far bigger than the 1×1 marker Ostraplan used to draw. The **▾** beside
the toggle picks how much of it you see:

| | |
|---|---|
| **Show the scatter** | **Never** (the origin marker alone), **Only when selected** (the default, so a deck full of spawners stays readable), or **Always**. |
| **Draw it as** | **A box over the tiles it reaches**, which covers nothing up, or **the spawner, enlarged**, which is what the base editor draws. |

Both are remembered, and both apply to every design you have open.

### Running them

**Right-click a spawner ▸ Run spawner…**, or right-click a selection holding several and choose
**More ▸ Run loot spawners…**, to roll what they would make and lay it on the deck as ordinary items.
It uses the game's own loot tables and the game's own arithmetic, so what comes out is what the
ship would actually have arrived with.

The spawner is **replaced** by what it rolls. A design holding both would arrive carrying the
cargo twice, once as the items and once as the spawner rolling again in game. It is one undo
step, so a deck that came out wrong is one **Ctrl+Z** from the spawners that made it.

- **Run** — the spawners you selected, or every one in the design.
- **As a ship the game builds** — **New**, **Damaged** or **Derelict**. A spawner whose flags do
  not cover the case you pick makes nothing and is left where it is.
- **Seed** — leave it blank for a fresh roll. The number used is reported afterwards, so a
  result you liked can be typed back in to get it again exactly.

Only object spawners can be run. A person spawner makes crew, and crew are never part of a
design.

Some of what a spawner rolls can have nowhere to go, and the report says how many. The game
loses these too: it refuses a tile another object already claims, so a spawner with **Scatter**
0 places one item and destroys the rest. Widen the scatter for more room.

> **Where people arrive.** Ostraplan works out a boarding point and a crew-spawn point for
> every ship, because one without them drops arrivals at the map origin, often outside the
> hull. Place a person spawner set to **Boarding** or **NotBoarding** and yours is used
> instead, for that role only, so you can put an arrival at the airlock you meant. Author
> neither and nothing changes.

Spawners are saved in the `.oplan`, written into an **exported** ship, and **kept on import** —
so opening one of the game's stations and exporting it again keeps everything it was meant to
spawn, which it did not used to.

## Repairing damage

A ship imported out of a save arrives with everything that has happened to it. There are
**two** kinds of damage in Ostranauts, they are stored in completely different places, and
each has its own fix.

**Parts that are broken as parts.** A damaged wall, a patched hull plate, a wrecked alarm
is a different *part* in the game's data, not a healthy part with a number on it — so it
belongs to the design and travels in the `.oplan`. **Design ▸ Repair All…** swaps every one
of them for the working part, using the game's own repair jobs, so nothing is invented.

- It tells you how many it found, and of how many kinds, before it changes anything.
- Tile, rotation, custom name and contents all ride across. One undo step for the lot.
- To fix a section rather than the whole ship, select it, right-click and choose **Condition ▸ Repair**.
  The entry only appears when something in the selection is actually broken.
- A **themed** wall or floor is repaired into the same theme (a damaged Testudo wall
  becomes an intact Testudo wall, not a generic one).
- **Repaired devices come back switched on**, the same as a device you build. The game's
  repair job hands back the *off* state; Ostraplan prefers the on one wherever it can name
  it, exactly as it does on install.
- On a save write-back a repair counts as a **move**, not a purchase — you already own the
  part (see [What an edit costs](#what-an-edit-costs)).

**Wear a part has accumulated.** This is the other kind, and it is *not* in the design: it
is a running total against each part's health pool, stored on the ship in your save. It is
what the ship's **Condition** rating averages. You clear it on the way in, from the
**Condition / Wear** panel — see below.

## The condition a ship arrives in

The **Condition / Wear** panel on the **The ship** step of the export wizard is one choice
with three answers:

| Choice | What it does |
|---|---|
| **Keep each part's condition** | The ship keeps the wear it has. Offered only where there is some to keep: updating a ship in a save (its own), or granting a design imported from one (the source ship's, matched part by part). Parts you drew in afterwards were never on the original and arrive undamaged. |
| **Full condition** | Every installed part at 100%. On an update this is **"Repair everything"** and actively clears the accumulated wear across the whole ship, bringing Condition back to **A**. On a ship being built fresh it is simply a pristine build. |
| **Worn** | Damaged to a target **average** condition (10%–100%). Parts spread randomly around it, none below 10%. **84%** is the game's own kiosk ("Used") wear. |

Both **Full condition** and **Worn** act on **every** installed part on the ship, not only
the parts you edited. Neither touches parts that are broken as parts — that is **Repair
All**, above.

## Firing groups — sorting the guns out before you fly

A ship weapon fires when its **firing group's** key is pressed at the nav console. There are
nine groups, numbered 1 to 9 the way the console numbers them, and every weapon answers to
exactly one.

**No ship in the game sets them.** All 220 shipped ships leave every weapon at whatever group
its part happens to declare, which means every cannon starts in group 3, every missile launcher
in group 2, every decoy launcher in group 4, and every mass thrower in group 1. Sorting that out
in game means the Weapons MFD, one weapon at a time, stepping the group with a button that wraps
round at nine. Its only shortcut copies one weapon's whole setup onto *every* weapon of the same
kind aboard, so "these three cannons in group 2, those two in group 4" cannot be said at all.

**Design ▸ Firing Groups…** does the whole ship at once. Every weapon is listed under the
direction it bears — Fore, Starboard, Aft, Port — because a group holding a fore beam and an aft
one can only ever half-fire at anything. Missile and decoy launchers cover the whole circle, so
they sit under **Any bearing** rather than being filed under a side they do not have. Each row
shows what the weapon is, its arc and its reach, and a line at the top tells you how many weapons
are in each group, which is how you spot the group with one lonely cannon in it.

Tick some weapons and the buttons at the bottom set all of them at once, in a single undo step.
**Reset ticked to stock** hands them back to whatever their parts declare, and a weapon at its
stock group is marked as such in its dropdown, so it is always clear what "unchanged" means.

A single selected weapon also gets a **WEAPON** block in the inspector with the same controls,
plus **All weapons…** to open the full window.

Two other switches ride along, both of which the game's own page carries:

- **Firing mode.** *Automatic* lets the weapon fire itself once its targeting solution closes on
  the combat target. *Manual* keeps it out of that, so it fires only when you press its group's key.
- **Target select**, on point-defence cannons only. *Anything* engages ships and incoming alike;
  *Missiles + meteoroids* holds fire against ships; *Ships only* takes the cannon **out of the
  point-defence volley altogether**, so a ship whose cannons are all set that way has no missile or
  meteoroid defence at all. The other weapon types are not offered it because the game does not read
  it on them.

All of this reaches the game for real: it is written into the mod export and into a save
write-back, so the ship spawns with the groups you gave it. It also works the other way — importing
a ship you have already set up in game reads its groups back in, so editing that ship here does not
quietly reset them.

## Switching devices on and off

Right-click a placed device for **Switch on** or **Switch off**. The game installs
powered fixtures in their *off* state and Ostraplan builds the *on* one wherever it can
name it, but some devices have an on-state Ostraplan couldn't reach — the **Transponder**
is the one people hit, because its on-state is a colour variant. Those were placed off with
no way to switch them on. Now they can be switched either way, in one undo step, keeping
tile, rotation and contents.

The switch is separate from a device's **Bus** in the inspector. Switching decides whether
the device is on at all; Bus decides when a switched-on device runs: **Auto** when the sensor
it follows trips, **On** all the time, **Off** never.

This is not cosmetic. Both the **Ship Rating** and **Diagnostics** ignore anything switched
off, so a transponder left off really does read as a fault, and switching your lift rotors
on is what makes them count in **Flight Dynamics**.

**Alarms only ever switch to their nominal state**, never to an alert one, so a design can't
be authored mid-emergency. That is safe to bake in even if it looks wrong for the ship:
every switched-on alarm carries the game's own sensor, which reads the real conditions each
tick and trips the alarm itself. An O2 alarm set nominal aboard a ship in vacuum goes red on
its own. (An alarm left *off* carries no sensor and stays off, which is what off means.)

## Naming a part or a deck item

**Type over the name in the inspector**, the way the game's own object panel works: select a
part and the name at the top of the **PART** block is a text field. It reads as a plain line
until you click it, takes the whole name so typing replaces it, and commits on **Enter** or
when you click away. **Escape** puts it back. **Right-click ▸ Rename…** does the same thing
through a dialog, for when the menu is where you already are.

A name is the game's own rename rather than an Ostraplan label, so a hold of identical racks
reads "spare tool storage" and "spare reactor parts" instead of five identical rows. It shows
in the inspector, in the right-click menu and on the contents window, it travels into the game
through **Export** and **Update Ship in Save…**, and it comes back when you import.

- **Import reads names too.** A ship you labelled in game keeps those labels, and so do
  stock ships that ship with them (the **Babak Refit** carries 51, "Pressurization SB"
  on an electrical box among them). These used to be dropped on the way in.
- **Clearing the field restores the stock name**, and so does typing the stock name back into
  it. There is no separate action.
- **Anything can be named**, the same as in game: airlocks, canisters and signs as much
  as racks and pumps, the primary airlock included. Names typed here are capped at
  64 characters; a name read off an imported ship is kept exactly as the game stored it.
- **Items lying on the deck are named the same way**, because the game renames a tool on
  the floor as readily as the rack it belongs in. Select one and type over the name, or
  **right-click ▸ Rename…**. That is how a Smart Crate reads "Electrical" for the wire and
  sensors that go in it, a SuperHandy is labelled with the ship section it belongs to, and
  a stack of ablative liner replacements says what it is there for. The name shows on the
  item's menu, on its contents window and in the stacked-tile list, and travels with it into
  the game exactly as a part's does. On a stack it belongs to the stack as a whole.
- A name survives a move, an uninstall and a switch on or off, since none of those change
  what the thing is called.

Placing *arbitrary* loose inventory — tools, food, consumables — is the separate
**ITEMS** palette tab: arm one and click to lay it on the deck, or drop it into a
container under the cursor if one accepts it. Right-click a placed loose item for
**Rename…**, **Change Quantity** (stackable items, up to the item's stack limit) and
**Delete**, with **Draw order** and **More ▸ Add to Favorites** below them.
Loose cargo carries no structure, so it takes no part in the Law for building the ship; it
renders and travels with the ship through **Export** and save write-back.

**An item takes up as much room as it looks like it does.** Most items in the game are
bigger than one tile — a loose XPDR antenna is four tiles long — and laying one now goes by
the whole item rather than by the corner it is anchored to. It will not go down across a
wall, a bunk, a locker, or another item, which is the rule the game applies when a crew
member puts something down. The ghost turns red and tints the tiles that are in the way, and
the status bar says what stopped it. **R** turns the armed item, which changes which tiles it
needs, so something that will not fit up a corridor usually fits along it.

**Nothing you import is judged by it.** The game only applies that rule to a crew member
dropping something by hand; a ship spawned from a template places its cargo wherever the file
says, and the shipped ships make full use of that — regolith strewn over station exteriors,
wreckage on unfloored decks, several objects piled on one tile. A design opened from a save,
a template or an `.oplan` therefore comes in exactly as it was written, and nothing warns
about it. There is no requirement for deck underneath either, so you can dress an exterior
the way the game does.

Loose items select like anything else: a box-select catches them, **Ctrl+click** adds or
removes one, and the box-select filter (**Select only**, or the chips after a
**Shift+drag**) has a **Loose items** row for keeping or dropping the whole catch of them,
with **Loot spawners** and **Person spawns** on rows of their own.
Clicking anywhere on an item picks it up, not only the corner it is anchored to.
Once selected they move, rotate, flip, copy, duplicate and delete with the structure
around them, all in one undo step. Two things behave differently from structure, because
parts stack freely on a tile where deck items do not:

- A transform that would land one deck item across another is refused for the deck items
  only — the structure still moves, and the status bar says what stayed. A **paste** or
  **duplicate** instead places the ones that fit and reports the rest.
- **Symmetry** doesn't apply to them. A selection holding any loose item is transformed as
  a plain group about its own centre rather than mirrored about the symmetry axes.

**Design ▸ Remove All Loose Items…** clears every item lying on the ship's decks in one
undo step — the after-the-fact version of the import dialog's **Items lying on the deck**
option, for when you decide once you can see the ship. Cargo inside containers is not
loose and is untouched.

### What draws on top of what

Several things can share a tile — a deck plate, the fixture on it, a canister feeding
that fixture, a jacket dropped on the floor — and the order they draw in is worked out
for you:

- **The part decides, not the ship.** Every part in Ostranauts carries its own place in
  the draw order, and Ostraplan reads it off the game's data. Deck plates and floor
  decals are at the bottom, then seats and chargers, canisters, alarms and vents, then
  walls, doors and racks, and bulkhead bins and power conduit on top. Two of the same
  part draw the same way everywhere on the ship, whatever order they were built in.
- **Yes, walls draw over most fixtures.** That is the game's own order, not a slip. It is
  also why a wall can hide something mounted on its tile: click the wall again, press
  **`** or use the right-click list to reach it, or hide or lock the walls in the
  [Layers panel](#the-layers-panel).
- Where the game gives two parts the *same* place in the order it stops answering, and
  Ostraplan settles it: **canisters draw under what they feed** (a canister on an RCS
  regulator's input sits on the regulator's own row, so nothing else can separate them),
  **a small part inside a bigger one draws under it**, and loose deck clutter draws over
  installed parts, because that is what "lying on the floor" looks like.

When you disagree, say so: **Move Back** and **Move Forward** (right-click ▸ **Draw order**, or
**Ctrl+[** and **Ctrl+]**) step the selected part or loose item through the pile on its
tile, and **Reset order** puts that pile back to automatic. The choice is saved with the
design. A nudge only moves a part against the ones the game put at the same place in the
order as it — it will not push a fixture under a deck plate, and it will not put a rack
over the bin the game draws on top of it.

Anything drawn underneath is still one click away: click the selection again, or press
**`** with the cursor over a stacked tile, to step the selection down the pile, wrapping at
the bottom. The right-click menu lists the whole pile as well, loose items included, with ●
marking what is selected. Layers hidden or locked in the [Layers panel](#the-layers-panel)
are left out of both.

## Surfaces mode — painting the deck

**Surfaces** (toolbar, or **T**) treats the walls and floors as a canvas you paint on,
for the detail work a ship-wide re-skin can't express: checkerboard tiling in a
bathroom, caution markings around a reactor or a door, an armoured run of wall along
one flank. It changes two things while it is on, and nothing at all while it is off.

- **Everything but walls and floors is ghosted**, and steps out of the way of
  clicks, whichever button you use. The floor under a bed is one click away instead of a
  trip through the right-click layer picker, and right-clicking it opens the menu on *it*
  rather than on the bed, so **Rename…**, **View contents** and **Delete** act on the deck
  you can see rather than on the fixture standing over it. A box-select over the deck
  catches deck. Ghosted parts are still *there*, they just stop being the subject, and the
  right-click picker still lists the whole stack when one of them is what you were after.
  **GHOST** in the Surfaces bar sets how visible they stay (15% by default; 0% hides them
  outright). To narrow the deck to just the floors or just the walls, use the
  [Layers panel](#the-layers-panel); see [floors under walls](#floors-under-walls).
- **A 1×1 wall or floor brush re-skins what is already on the tile** instead of being
  refused for landing on it.

Every gesture you already know works, and now re-skins rather than refusing: **drag**
to paint a run, **Shift+drag** to box an area, **Ctrl at release** for the outline
only (which is how you get a border of caution floor around a compartment, or a line
of armoured wall). **Alt+click** picks a skin off the ship to paint with, and
**Alt+double-click** flood-selects a whole connected run of one skin if you would rather
select it and use **Replace with…**.

**R** turns the brush, and a re-skin lands the way the ghost shows it — which is how
you get an arrow decal pointing the right way under a door, or turn one you have
already laid without deleting it first. Autotiling skins (most walls and hull floors)
have no rotation of their own: they pick their sprite from their neighbours, so **R**
does nothing to them by design.

### What a stroke may do — Replace, Both, Fill

**PAINT** in the Surfaces bar decides what a stroke does to each tile, and it is
remembered between sessions.

- **Replace** (the default) only re-skins what is already there. Bare tiles are left
  bare, so a box or a checkerboard dragged across a room never spills new deck past
  its irregular edges. This is the skinning tool.
- **Both** re-skins where there is something and lays a new part where there isn't —
  one brush for everything, spills included.
- **Fill** only lays on bare tiles and never changes what is there.

The armed ghost tells you which way a tile will go before you click: green where the
stroke would land, red with the reason where the current mode declines it.

### Floors under walls

The game allows a floor and a wall on the same tile, in either build order, and the
ships it ships do it almost everywhere (the core 02 hull floors 335 of its 410 wall
tiles). Those floors matter even with the wall standing, because a floor's autotiling
reads its neighbours: whether the floor continues under a wall changes how the visible
floor beside it draws its edge. They also show during construction and wherever a wall
is later lost.

Ostraplan paints them like any other floor. On a wall tile with a floor beneath,
**Replace** re-skins that floor and leaves the wall alone; on a wall tile with no floor,
**Fill** or **Both** lays one under the wall. The one exception is flex flooring
(cargo webbing and the like), whose own socket mask forbids walls — the ghost refuses
it, because the game would.

To *see* and click what you are doing there, hide **Walls & doors** in the
[Layers panel](#the-layers-panel), which takes the walls off the plan and puts the floor
under the cursor within reach. Lock them instead to keep the walls in view and click
straight through them to the floor. Hiding **Floors** does the reverse, for reading a wall
run on its own.

Only 1×1 wall and floor skins paint. A stroke therefore runs straight past anything of
a different shape — a wide door keeps its own def while the wall either side of it
changes — and the primary airlock is never touched. Re-skinning changes sprites and
names only: rooms, airtightness, certification and the Ship Rating are unaffected,
exactly as with the ship-wide re-skin.

### Two-tone patterns

The **Surfaces bar** (top-left of the canvas, while the mode is on) holds two brushes.
**A** is whatever is armed from the palette. To set **B**, click the B slot and then
pick a second skin of the same kind — from the palette, or by **Alt+clicking a tile on
the plan**, which picks up whatever is already there. With both set, choose
**Checker**, **Rows** or **Columns** and every stroke alternates between them.

If the pick cannot pair with A (it is not a wall or floor skin, or it is the other
layer), it arms as an ordinary brush instead and the bar says so, rather than the click
appearing to do nothing.

The pattern is keyed to the ship's own tile grid rather than to where a stroke starts,
so two passes over neighbouring tiles continue one checkerboard instead of each
restarting it — and painting under active symmetry produces one continuous pattern
rather than a seam down the axis.

Light Viz switches off when Surfaces mode comes on: the lit view composites the whole
ship into one image, so there are no layers left in it to ghost.

## Theming

The **Theme** picker in **Settings** switches the app chrome between System / Light /
Dark; the choice persists. It covers the chrome only. What the plan itself is drawn on is
a separate setting, below, because the two are different questions: the chrome should match
your desktop, and the backdrop should make *your* ship easy to read.

## The plan's backdrop

The plan was drawn on one near-black for a long time, and a dark hull on a dark backdrop is
hard to read. **Settings ▸ The plan's backdrop** changes it. Four kinds:

- **Solid colour.** Type any `#RRGGBB`, or click one of the swatches: the app's own dark,
  black, white, three greys, and seven colours at three brightnesses each.
- **Checkerboard, fixed to the screen.** Two colours in squares of a size you set, which hold
  still while the ship moves over them. For when no single colour beats the hull, because a
  hull cannot match both squares at once.
- **Checkerboard, on the tile grid.** The same two colours as a 2×2 pattern inside every
  tile, like floor tiles, so it pans, zooms and turns with the ship and every square lines
  up with the grid. Zoomed far enough out that the squares would be a pixel or two, it fades
  to the two colours blended, since a pattern that fine only shimmers.
- **A place from the game.** Any of the thirty-two the game draws behind your ship, built
  from its own art: Venus from orbit, Jupiter's cloud tops, the Mars surface, the OKLG
  boneyard. **Dimming** darkens it so the art stays behind the ship rather than competing
  with it, and at 0% it is the art as the game draws it.

Both colours of either checkerboard can be typed as a hex code or picked from the swatches.
Every setting has a **Reset** beside it that says what the default is and puts it back, and
**Reset the backdrop to the default** at the bottom of the section puts everything back at
once: a solid Ostraplan dark with no scale markings.

Each place always composites the same way, so a backdrop you liked for a screenshot is one
you can go back to. A place and the screen checkerboard hold still while the ship moves over
them, so nothing drifts about while you pan.

Pick a light backdrop and the grid, the origin marker and the hover ring switch to dark ink
so they stay visible.

Two things worth knowing. It is **app-wide, not part of a design**: a ship you send somebody
opens on their backdrop, not yours. And it is what a **PNG snapshot** is drawn on, which is
the point if you are taking one to show off. The Ship Rating room map keeps its own neutral
background, and so does the ship portrait art an exported mod ships, because that one sits
beside the game's own portraits.

### Scale markings

**Scale markings** draws a brighter grid line every 5, 10 or 20 tiles, measured from the
ship's origin, so you can see how big a hull is getting without counting tiles. The
one-tile grid stays underneath, so you can still count when you want to. Off unless you
turn it on.

## Tips

Ostraplan does more than anyone finds by looking, so it shows a tip now and then: one
sentence or two about a feature you might not have come across, in a card over the
bottom-right corner of the plan. The card does not block anything, so you can keep working
with it open.

- **When they appear.** A tip appears at startup once the game data has loaded, at most
  once every 8 hours by default, and never on the launch that shows what an update brought.
  The bulb in the toolbar shows the next one whenever you want it.
- **The card.** **‹** and **›** step back and forward through the tips in order, so a tip
  you dismissed too quickly is one click away. **Hide this tip** stops that one appearing,
  and **✕** or **Esc** closes the card.
- **Which tips you see.** **Help ▾ ▸ Tips…** (or **All tips…** on the card) lists every tip
  in order under a heading for its topic, with a checkbox for each topic and for each
  tip. Turn off **Shortcuts** if you already know the keys, or **Apartments** if you never
  build one. **Start over** marks every tip unseen.
- **Tips come round again.** Once you have seen every tip, they carry on round the list
  from the last one shown, so a tip you waved away in a hurry gets another turn. A tip an
  update adds comes first, wherever it sits in the list.

**Settings ▸ Tips** turns tips off altogether, sets how often they appear at startup
(at most every 1 to 48 hours, every launch, or never), and takes the bulb out of the
toolbar.

## Help & reporting a bug

- **F1** — the full keybinding table.
- **Help ▾** (top-right) — that reference, plus **Tips…**, **View Changelog**, **Check for
  updates** (in the Controls & keybinds window), **Report a Bug** and the **activity log**.
- **View Changelog** shows this version's release notes, read from the changelog built
  into the copy you are running, so they describe your build rather than whatever is
  newest. **All releases on GitHub** in that window opens the published release.
- **Report a Bug** opens a pre-filled GitHub issue with diagnostics *and* writes a
  full diagnostics file (`%APPDATA%\Ostraplan\reports\Ostraplan-diagnostics-*.md`),
  revealing it in Explorer — **drag it into the issue to attach it.** The file holds
  your whole session's activity trail, any recent crash traces, and load warnings,
  all with your Windows account name and file paths scrubbed out.
- The **activity log** is an on-disk record of your actions (**View** / **Open folder**
  / **Clear**). Each entry names *what* and *where*, e.g. `Edit: placed Nav Station
  at 12, 7`, in the same words the status bar uses after an undo, so a problem can be
  pinned down after it happens.
