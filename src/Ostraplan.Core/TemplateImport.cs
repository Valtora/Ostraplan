using System.IO;
using System.Text.Json.Nodes;

namespace Ostraplan.Core;

/// <summary>One ship template on disk, for the browser: its display name, the source that
/// provides it (core or a mod label), the file path, and whether it is a vessel or a station residence.</summary>
public sealed record ShipFileEntry(string Name, string Origin, string Path, DocumentKind Kind = DocumentKind.Ship)
{
    /// <summary>Origin, with the kind appended for a residence — the browser's subtitle line, so the two lists
    /// still read correctly if they are ever shown together.</summary>
    public string OriginLabel => Kind == DocumentKind.Residence ? $"{Origin}  ·  residence" : Origin;
}

/// <summary>One ship inside a ship file picked off disk: its <c>strName</c>, how many items it carries, and whether
/// its designation makes it a station residence. See <see cref="TemplateImport.ShipsInFile"/>.</summary>
public sealed record ShipFileShip(string Name, int ItemCount, DocumentKind Kind);

/// <summary>A def an import couldn't resolve (its geometry isn't in the loaded data) and how
/// many tiles it dropped — surfaced so the user can enable the right mod and re-import.</summary>
public sealed record SkippedDef(string DefName, int Count);

/// <summary>
/// What an import should bring in besides the ship's structure.
///
/// <para>These exist because the three import paths used to disagree. Importing a ship "for editing" kept every
/// container's contents; importing the same ship layout-only, or importing a template, dropped them without
/// offering a choice — which is what people were reporting as cargo going missing depending on which menu item
/// they happened to use.</para>
/// </summary>
/// <param name="ContainerContents">Bring each container's contents in as viewable, editable cargo.</param>
/// <param name="LooseItems">Bring items lying loose on the deck in as loose objects.</param>
/// <param name="Spawners">Bring the ship's loot spawners in, with their panels. Separate from
/// <paramref name="LooseItems"/> since #65: a spawner is an editor object that stands for cargo rather than cargo
/// itself, it is invisible in play, and someone who wants a ship's actual contents and not the machinery behind
/// them had no way to say so while the two rode on one checkbox.</param>
public sealed record ImportOptions(bool ContainerContents = true, bool LooseItems = true, bool Spawners = true)
{
    /// <summary>Everything the ship carries. The default, and what the for-editing path always uses.</summary>
    public static readonly ImportOptions Everything = new(true, true, true);

    /// <summary>Structure only — what every path except the save-edit one used to do, with no way to say otherwise.</summary>
    public static readonly ImportOptions LayoutOnly = new(false, false, false);
}

/// <summary>
/// The outcome of an import: the new document, unresolved defs, the tallies of what came in and what did not, and
/// the ship's name.
/// </summary>
/// <param name="ContainedDropped">Contained sub-objects (cargo, tools, installed modules) <b>left behind</b>.</param>
/// <param name="SystemDropped">System objects left behind: fire, explosions, and anything else flagged
/// <c>IsSystem</c> that is runtime state rather than design data. Loot spawners are <b>not</b> counted here.
/// They were until #64, which put a report of "loot spawner and system object(s) were dropped" in front of an
/// import that had just kept every spawner it found: two unrelated things under one tally, and no way to tell
/// from the number which had happened. They have their own pair now, <see cref="ImportResult.SpawnersKept"/>
/// and <see cref="ImportResult.SpawnersDropped"/>.</param>
public sealed record ImportResult(
    ShipDocument Doc, IReadOnlyList<SkippedDef> Skipped, int ContainedDropped, int SystemDropped,
    string ShipName, int PartCount)
{
    /// <summary>Contained sub-objects brought in as container contents.</summary>
    public int ContainedKept { get; init; }

    /// <summary>Of <see cref="ContainedDropped"/>, how many are carried by crew (their holder is not one of the
    /// ship's items). No import option can ever bring these in — crew are never imported — so the report must not
    /// point the user at the "Container contents" checkbox for them.</summary>
    public int CrewDropped { get; init; }

    /// <summary>Of <see cref="ContainedDropped"/>, how many sit inside a container lying on the deck that could
    /// not be brought in. A deck item holds cargo of its own (see <see cref="LooseObject.Cargo"/>), so its
    /// contents come in with it when "Container contents" is on; this counts what is left when it is off.</summary>
    public int DeckDropped { get; init; }

    /// <summary>Items lying loose on the deck that were brought in as loose objects, stack members included.</summary>
    public int LooseKept { get; init; }

    /// <summary>Loot spawners brought in with their panel, from both <c>aItems</c> and <c>aShallowPSpecs</c>. They
    /// used to be dropped with the rest of the <c>IsSystem</c> objects, which stripped an imported station of
    /// everything it was meant to spawn (#55).</summary>
    public int SpawnersKept { get; init; }

    /// <summary>Loot spawners left behind: either the import was told not to bring spawners in
    /// (<see cref="ImportOptions.Spawners"/>), or the spawner carried no <c>GUILootSpawn</c> panel to read, and a
    /// spawner without its panel makes nothing. Counted apart from <see cref="SystemDropped"/> so the report can
    /// say which of the two happened (#64).</summary>
    public int SpawnersDropped { get; init; }

    /// <summary>Items lying loose on the deck that were left behind, stack members included.</summary>
    public int LooseDropped { get; init; }

    /// <summary>Nav consoles that arrived with nothing inside and were stocked with the standard module set
    /// (see <see cref="NavConsole.StockEmptyConsoles"/>). Reported because it is an addition to the design, not
    /// something the source ship carried.</summary>
    public int NavConsolesStocked { get; init; }

    /// <summary>Modules installed by that stocking, across every console. Not counted in
    /// <see cref="ContainedKept"/> — nothing brought them in.</summary>
    public int NavModulesInstalled { get; init; }

    /// <summary>Of those, how many the console screen has no room for and so start in the console's edit-menu
    /// tray (see <see cref="NavConsole.Arrange"/>) — aboard and usable, but not on screen until placed.</summary>
    public int NavModulesTrayed { get; init; }
}

/// <summary>
/// Imports a game ship template (core or mod <c>data/ships/*.json</c>) into an editable document —
/// the forward of the export mapping. Each stored item's centre <c>(fX,fY)</c> + CCW rotation becomes
/// a top-left tile placement via the shared <see cref="ShipGrid.TemplateTile"/>. Items whose geometry
/// can't be resolved at all (a def whose mod isn't loaded) are skipped and reported; everything else —
/// including the many non-buildable defs a real ship uses (raw hull, systems, tiles) — resolves through
/// <see cref="Catalog.Lookup"/> and both renders and analyses. Crew, wear and damage are never read, so an
/// import is always pristine; container contents and loose deck items come in or not per <see cref="ImportOptions"/>.
/// </summary>
public static class TemplateImport
{
    /// <summary>Every ship file across core + loaded mods, later source winning a filename clash, name-sorted.
    /// Optionally narrowed to one <see cref="DocumentKind"/>, which is what the two Import actions use.</summary>
    public static IReadOnlyList<ShipFileEntry> ListShipFiles(DataIndex index, DocumentKind? kind = null)
    {
        var residences = ResidenceTemplateNames(index);
        var byName = new Dictionary<string, ShipFileEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in index.Sources)
        {
            var dir = Path.Combine(source.DataDir, "ships");
            if (!Directory.Exists(dir)) continue;
            foreach (var path in Directory.EnumerateFiles(dir, "*.json", SearchOption.AllDirectories))
            {
                var name = Path.GetFileNameWithoutExtension(path);
                byName[name] = new ShipFileEntry(name, source.Label, path,
                    residences.Contains(name) ? DocumentKind.Residence : DocumentKind.Ship);
            }
        }
        return byName.Values
            .Where(e => kind is null || e.Kind == kind)
            .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Which ship templates are station residences, by the game's own test rather than a guess about the file.
    ///
    /// <para><c>Trader.GetShipLootByType("station")</c> is how a Real Estate broker finds its stock, and what it
    /// filters on is the <c>strType</c> of each template's <b>self-reference loot</b> — a one-line entry in
    /// <c>loot/loot_self_reference.json</c> naming the template and typed <c>"station"</c> rather than the
    /// <c>"item"</c> everything else carries. Reading that set costs nothing (the loot table is already indexed),
    /// it is mod-aware for free, and it agrees exactly with the eleven stock residences.</para>
    ///
    /// <para>This is a <b>listing</b> filter, not the authority on what a design is: a modded residence template
    /// nobody sells has no such loot and lands in the ship list, from where importing it still reads it as a
    /// residence off its designation (<see cref="DocumentKindGuess"/>). Getting the menu wrong is a nuisance;
    /// getting the document's kind wrong would matter, so the two use different evidence on purpose.</para>
    /// </summary>
    public static HashSet<string> ResidenceTemplateNames(DataIndex index) =>
        [.. index.Type("loot")
            .Where(kv => Json.Str(kv.Value.El, "strType") == "station")
            .Select(kv => kv.Key)];

    /// <summary>The actual <c>strName</c> of a ship file's primary ship (the largest, matching <see cref="LoadFile"/>'s
    /// choice) — the authoritative override key for "replace this ship" export, which the filename only usually
    /// matches. Null if the file can't be parsed or holds no ship.</summary>
    public static string? ResolveShipStrName(string path)
    {
        try
        {
            return ShipTemplate.ParseFile(File.ReadAllText(path)).ToList()
                .OrderByDescending(s => s.Items.Count).FirstOrDefault()?.Name;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// The ships in a <c>data/ships</c> file the user picked off disk, in file order, for File ▸ Import ▸ From a ship
    /// file. A game ship file is an array and may hold several ships, so the caller asks which one when there is more
    /// than one. Throws <see cref="InvalidDataException"/> with the parser's reason when the file holds no ship.
    /// </summary>
    public static IReadOnlyList<ShipFileShip> ShipsInFile(string path)
    {
        var ships = ShipTemplate.ParseFileChecked(File.ReadAllText(path), out var failure);
        if (ships.Count == 0)
            throw new InvalidDataException($"'{Path.GetFileName(path)}' contains no ship.\n\n{failure}");
        return [.. ships.Select(s => new ShipFileShip(s.Name, s.Items.Count,
            DocumentKindGuess.FromDesignation(s.Designation)))];
    }

    /// <summary>Parse a ship file and import one of its ships: the one whose <c>strName</c> is
    /// <paramref name="shipName"/>, or the largest when that is null (the template browser's choice for multi-ship
    /// batch files).</summary>
    public static ImportResult LoadFile(string path, Catalog catalog, ImportOptions? options = null, string? shipName = null)
    {
        var text = File.ReadAllText(path);
        var ships = ShipTemplate.ParseFileChecked(text, out var failure);
        var tmpl = (shipName is null
                       ? ships.OrderByDescending(s => s.Items.Count).FirstOrDefault()
                       : ships.FirstOrDefault(s => s.Name == shipName))
            ?? throw new InvalidDataException(shipName is null || ships.Count == 0
                ? $"'{Path.GetFileName(path)}' contains no ship.\n\n{failure}"
                : $"'{Path.GetFileName(path)}' has no ship named '{shipName}'.");
        // the raw-JSON parse only feeds container contents — skip it when they aren't wanted (the retrofit
        // picker's layout-only read is a hot path, and a real save ship is megabytes of JSON)
        var wantCargo = (options ?? ImportOptions.Everything).ContainerContents;
        var node = !wantCargo ? null : shipName is null ? ShipJson.Largest(text) : ShipJson.Named(text, shipName);
        return Build(tmpl, catalog, retainOrigin: false, options, node);
    }

    /// <summary>Build an editable document from a parsed template. Placed parts carry no save identity — for the
    /// save-edit import that tags each part, see <see cref="SaveEditImport"/>. Container contents need the ship's
    /// raw JSON (they live in its <c>aItems</c>/<c>aCOs</c>), so this overload brings in structure and loose deck
    /// items only; <see cref="LoadFile"/> and <see cref="SaveImport"/> pass the JSON and get cargo too.</summary>
    public static ImportResult FromTemplate(ShipTemplate tmpl, Catalog catalog, ImportOptions? options = null) =>
        Build(tmpl, catalog, retainOrigin: false, options);

    /// <summary>
    /// Shared import core. With <paramref name="retainOrigin"/> set (the save-edit path), each placed part
    /// is tagged with its source item <c>strID</c> via <see cref="Placement.OriginStrID"/>; otherwise
    /// (template / layout-only save import) that stays null and the part is treated as new construction on
    /// any later write-back.
    ///
    /// <para><paramref name="shipNode"/> is the same ship as raw JSON, needed only to build container contents
    /// (see <see cref="Cargo.BuildForest"/>). The save-edit path passes null and attaches its own cargo from the
    /// full context it retains, so the two never do it twice.</para>
    /// </summary>
    internal static ImportResult Build(
        ShipTemplate tmpl, Catalog catalog, bool retainOrigin,
        ImportOptions? options = null, JsonNode? shipNode = null)
    {
        var opts = options ?? ImportOptions.Everything;
        var deckTaken = 0;   // contained items hung on a DECK item, counted apart from a placement's cargo
        var doc = new ShipDocument(catalog)
        {
            Kind = DocumentKindGuess.FromDesignation(tmpl.Designation),
            // The anchor this ship already has, in the document coords TemplateTile is about to place parts in.
            // See ShipDocument.SourceShipPos: it is what places world origin, and so the wear pattern, on this hull.
            SourceShipPos = (-tmpl.VShipPosX, tmpl.VShipPosY),
        };
        var skipped = new Dictionary<string, int>(StringComparer.Ordinal);
        var systems = 0;
        var spawners = 0;
        var spawnersDropped = 0;
        int looseKept = 0, looseDropped = 0;

        // Structural parts by their source strID, so container contents can be hung on the right ones below.
        var placedByStrId = new Dictionary<string, Placement>(StringComparer.Ordinal);

        // The same for deck items: a crate or backpack lying on the floor holds cargo too, so its contents are
        // hung on the LooseObject rather than left behind (which is what used to happen).
        var looseByStrId = new Dictionary<string, LooseObject>(StringComparer.Ordinal);

        // The item graph, for the two walks below: a deck stack's members (absorbed into a quantity), and the
        // root-holder classification that tells crew-carried gear apart from a rack's contents.
        var byStrId = new Dictionary<string, TemplateItem>(StringComparer.Ordinal);
        foreach (var item in tmpl.Items)
            if (item.StrID is { Length: > 0 } id) byStrId.TryAdd(id, item);
        var childrenOf = tmpl.Items.Where(i => i.ParentId is not null).ToLookup(i => i.ParentId!, StringComparer.Ordinal);

        // Contained items consumed some other way than as container contents (today: deck-stack members folded
        // into their head's quantity) — excluded from every "left behind" tally.
        var absorbed = new HashSet<TemplateItem>();
        var taken = 0;   // contained items attached as container contents
        int navConsoles = 0, navModules = 0, navTrayed = 0;   // nav consoles stocked with the standard module set

        using (doc.SuspendChanged())
        {
            foreach (var item in tmpl.Items)
            {
                if (item.Contained) continue;   // handled as cargo below, absorbed into a stack, or left behind
                var part = catalog.Lookup(item.DefName);
                if (part is null)
                {
                    skipped[item.DefName] = skipped.GetValueOrDefault(item.DefName) + 1;
                    continue;
                }
                // A loot spawner is the one IsSystem object that is design data rather than runtime state: it is
                // what decides a ship spawns with medical supplies in the infirmary and scrap in a wrecked bay,
                // and the game's own ships carry 3,631 of them (#55). Everything else flagged IsSystem (fire,
                // explosions) really is runtime and is still dropped.
                //
                // NOT on the save-edit path, though, for the same reason deck items stay placements there: that
                // import exists to be written back, and SaveEdit rebuilds aItems as the surviving originals
                // verbatim, so a spawner left alone is already preserved byte for byte. Importing it as a loose
                // object with no OriginStrID would write a second copy beside the untouched original and double
                // every spawner on each round trip.
                if (!retainOrigin && part.StartingConds.Contains("IsLootSpawner"))
                {
                    // …except the lot overflow holder, which carries the same panel and the same IsLootSpawner
                    // cond but is the game parking an item it could not place on a ship it had not deep-loaded
                    // (see SpawnerSettings.IsLotOverflow). It names no loot table, there is nowhere in a design
                    // for the objects it is holding, and read as an ordinary spawner it arrives pointed at "aLot"
                    // and exports as an object that stocks nothing. It is runtime state, so it is counted with
                    // the runtime state.
                    if (item.IsLotOverflow) { systems++; continue; }
                    if (TakeSpawner(item, part)) spawners++; else spawnersDropped++;
                    continue;
                }
                if (part.StartingConds.Contains("IsSystem"))   // fire, explosions — runtime, not structure
                {
                    systems++;
                    continue;
                }

                // Not everything sitting at a tile is structure. A tool, a shirt, a piece of scrap is lying on the
                // deck, and the game tells them apart exactly as the palette does: installed structure carries
                // IsInstalled and a loose item does not. These used to import as grid placements, which made a
                // shirt a buildable part — counted in the bill of materials and re-checked against the placement
                // law.
                //
                // NOT on the save-edit path, though, and the reason is worth stating. That import exists to be
                // written back, and its invariant is that a no-op write-back preserves every item by strID. Only a
                // Placement carries an OriginStrID; a LooseObject has no identity to carry. Reclassifying there
                // would leave the save's own item untouched (nothing marks it deleted) while the loose object
                // wrote a fresh copy beside it, so every loose item on the deck would double on each round trip.
                // Keeping them as placements is what keeps that write-back lossless.
                if (!retainOrigin && !part.StartingConds.Contains("IsInstalled"))
                {
                    // A stack on the deck persists as a head plus same-def members parented to it (the same shape
                    // Cargo.BuildForest collapses). Fold the members into a quantity, or a pile of 20 scrap would
                    // import as one piece with 19 reported left behind — and export 1 where the save had 20.
                    var members = item.StrID is { Length: > 0 } hid && !part.IsContainer
                        ? childrenOf[hid].Where(m => m.DefName == item.DefName
                            && (m.StrID is not { Length: > 0 } mid || !childrenOf[mid].Any())).ToList()
                        : [];
                    var quantity = 1 + members.Count;
                    if (!opts.LooseItems)
                    {
                        looseDropped += quantity;
                        absorbed.UnionWith(members);
                        continue;
                    }
                    var (lcol, lrow, lrot) = ShipGrid.TemplateTile(
                        item.FX, item.FY, item.FRotation, part.Item.Width, part.Item.Height, tmpl.VShipPosX, tmpl.VShipPosY);
                    // A name the ship already carried rides in on a deck item exactly as it does on structure: a
                    // crate labelled in game keeps its label (see LooseObject.CustomName). The name is the head's,
                    // which is the item this object was built from; the members folded into the quantity carry
                    // their own and are not read.
                    var dropped = new LooseObject
                    {
                        DefName = item.DefName, X = lcol, Y = lrow, Rot = lrot, Quantity = quantity,
                        CustomName = item.CustomName,
                    };
                    doc.AddLoose(dropped);
                    if (item.StrID is { Length: > 0 } lid) looseByStrId[lid] = dropped;
                    looseKept += quantity;
                    absorbed.UnionWith(members);
                    continue;
                }

                var (col, row, rot) = ShipGrid.TemplateTile(
                    item.FX, item.FY, item.FRotation, part.Item.Width, part.Item.Height, tmpl.VShipPosX, tmpl.VShipPosY);
                // imported structure is "given" — pre-existing, not user-authored, so the placement
                // law (which the game applies only to new construction) doesn't re-validate it
                var placement = new Placement
                {
                    DefName = item.DefName, X = col, Y = row, Rot = rot, IsGiven = true,
                    OriginStrID = retainOrigin ? item.StrID : null,
                    // A name the ship already carried, from its Rename panel. Core ships use it and so do players
                    // labelling their racks, and it used to be dropped on the way in (see Rename).
                    CustomName = item.CustomName,
                    // Bus knob and modes off the device's own panel, the same way the name comes off its Rename
                    // one. Clamped to what this def actually offers, so a stale flag on an imported ship cannot
                    // travel back out (see DeviceSettings).
                    Device = item.Device?.ClampTo(part).OrNull(),
                    // A fusion core's knobs, switches and sliders, off its own panel. Dropping them used to cost
                    // an imported ship its reactor: a station whose core spawns lit came back out cold (#56).
                    Reactor = item.Reactor?.OrNull(),
                    // A nav console's own screen arrangement, off the same panel the game writes it to. Kept only
                    // when it differs from the console def's (see NavConsole.StoredLayout) — a template's console
                    // carries a verbatim copy of the defaults and has nothing to say.
                    NavLayout = NavConsole.IsConsole(part)
                        ? NavConsole.StoredLayout(catalog, part, item.NavLayout)
                        : null,
                    // A weapon's firing group and the rest of its MFD page, off the item's own cond overrides —
                    // the only place a template can carry them. No core template does, so this is null for every
                    // stock ship; it exists so a mod Ostraplan exported reopens with the groups it was given.
                    Weapon = WeaponPanel.FromConds(item.CondOverrides, part),
                };
                new PlaceCommand(placement).Do(doc);
                if (item.StrID is { Length: > 0 } sid) placedByStrId[sid] = placement;
            }

            // Both signal channels, restored from the items' own panels. Until now an import dropped every
            // connection a ship had, so a round trip through Ostraplan silently unwired the 1,780 sensor links the
            // stock ships carry. Endpoints that were not placed (a system item, a missing-mod part, a loose form)
            // simply do not resolve and their links are skipped.
            RestoreWiring(doc, tmpl, placedByStrId);

            // Container contents. The save-edit path passes no shipNode: it attaches cargo itself from the full
            // context it keeps, and doing it twice would be wasted work. Everything else gets it here, which is
            // what makes the three import routes agree.
            if (opts.ContainerContents && shipNode is not null && (placedByStrId.Count > 0 || looseByStrId.Count > 0))
                (taken, deckTaken) = AttachCargo(doc, catalog, shipNode, placedByStrId, looseByStrId, retainOrigin);

            // A nav console that came in empty gets the standard module set, so the planner shows what the export
            // will actually spawn (see NavConsole). Not on the save-edit path: its cargo is attached afterwards
            // from the retained context, which would overwrite this — SaveEditImport calls the same fill once that
            // is done.
            if (opts.ContainerContents && !retainOrigin)
                (navConsoles, navModules, navTrayed) = NavConsole.StockEmptyConsoles(doc, catalog);

            // Convert stored zones to document coordinates. On import the document origin coincides with the
            // game grid origin, so a flat index maps straight to a doc tile; indices past the grid are dropped
            // (a corrupt/stale ship). Zones are pure overlays — no placement law, no tile conds.
            var tileCount = tmpl.NCols * tmpl.NRows;
            foreach (var sz in tmpl.Zones)
            {
                var zone = new ShipZone
                {
                    Name = sz.Name,
                    Color = sz.Color,
                    TileConds = [.. sz.TileConds],
                    CategoryConds = [.. sz.CategoryConds],
                    PersonSpec = sz.PersonSpec,
                    TargetPSpec = sz.TargetPSpec,
                    TriggerOnOwner = sz.TriggerOnOwner,
                };
                foreach (var idx in sz.Tiles)
                    if (idx >= 0 && idx < tileCount && tmpl.NCols > 0)
                        zone.Tiles.Add(ZoneGeometry.IndexToDoc(idx, tmpl.NCols));
                doc.AddZone(zone);
            }

            // The person-spawn points, from the ship's other spawner array. Walked separately because they are
            // not items on the deck (see ShipTemplate.ShallowPSpecs), and skipped on the save-edit path for the
            // same reason the aItems spawners are.
            if (!retainOrigin)
                foreach (var item in tmpl.ShallowPSpecs)
                    if (catalog.Lookup(item.DefName) is { } pspecPart)
                    {
                        // A def the loaded data has never heard of is a missing mod and belongs to Skipped, not
                        // here; these two count the spawners we could read and chose what to do with.
                        if (TakeSpawner(item, pspecPart)) spawners++; else spawnersDropped++;
                    }
        }

        // A spawner as a deck item carrying its panel. Its position is read the same way any item's is, and its
        // panel is the whole of what it is, so one that will not parse is left behind rather than imported as a
        // spawner that makes nothing.
        bool TakeSpawner(TemplateItem item, PartDef part)
        {
            if (!opts.Spawners || item.Spawner is not { } panel) return false;
            var (col, row, rot) = ShipGrid.TemplateTile(
                item.FX, item.FY, item.FRotation, part.Item.Width, part.Item.Height, tmpl.VShipPosX, tmpl.VShipPosY);
            doc.AddLoose(new LooseObject
            {
                DefName = item.DefName, X = col, Y = row, Rot = rot, Spawner = panel.Clamped(),
            });
            return true;
        }

        // What is each left-behind contained item actually inside? Walking to the root holder splits the tally
        // into things a checkbox could have fetched (a placed container's contents), things no option ever can
        // (crew-carried gear — the holder is not one of the ship's items), and a deck container's contents (a
        // LooseObject holds no cargo). The report words each differently, so the split is computed here where the
        // graph is.
        int crewDropped = 0, deckDropped = 0, structureRooted = 0;
        foreach (var item in tmpl.Items)
        {
            if (!item.Contained || absorbed.Contains(item)) continue;
            var root = RootOf(item, byStrId);
            if (root is null) { crewDropped++; continue; }
            if (root.StrID is { Length: > 0 } rid && placedByStrId.ContainsKey(rid)) { structureRooted++; continue; }
            // inside a deck item whose contents we brought in: kept, not left behind
            if (root.StrID is { Length: > 0 } lid && looseByStrId.ContainsKey(lid) && deckTaken > 0) continue;
            // the root never made the grid: a deck item, or a skipped/system def (whose own notes tell that story)
            if (catalog.Lookup(root.DefName) is { StartingConds.Length: > 0 } rootDef
                && !rootDef.StartingConds.Contains("IsInstalled") && !rootDef.StartingConds.Contains("IsSystem"))
                deckDropped++;
            else
                structureRooted++;
        }

        var skippedList = skipped
            .Select(kv => new SkippedDef(kv.Key, kv.Value))
            .OrderByDescending(s => s.Count).ThenBy(s => s.DefName, StringComparer.Ordinal)
            .ToList();
        // taken counts raw-JSON nodes and structureRooted counts parsed items; they agree on well-formed ships,
        // and the clamp keeps a malformed one (an item with no strName) from driving the tally negative.
        var structureDropped = Math.Max(0, structureRooted - taken);
        return new ImportResult(doc, skippedList, structureDropped + deckDropped + crewDropped, systems,
            ShipName(tmpl), doc.Placements.Count)
        {
            // the stocked nav modules are Ostraplan's own addition, not something the ship carried in
            ContainedKept = doc.Placements.Sum(p => CountCargo(p.Cargo)) - navModules + deckTaken,
            CrewDropped = crewDropped,
            DeckDropped = deckDropped,
            LooseKept = looseKept,
            SpawnersKept = spawners,
            SpawnersDropped = spawnersDropped,
            LooseDropped = looseDropped,
            NavConsolesStocked = navConsoles,
            NavModulesInstalled = navModules,
            NavModulesTrayed = navTrayed,
        };
    }

    /// <summary>The top-level item ultimately holding <paramref name="item"/>, walking <see cref="TemplateItem.ParentId"/>
    /// — or null when the chain leaves the ship's items, which is what a crew member's carried gear does (crew are
    /// not items). Cycle-guarded.</summary>
    private static TemplateItem? RootOf(TemplateItem item, Dictionary<string, TemplateItem> byStrId)
    {
        var current = item;
        for (var hops = 0; hops < 100 && current.ParentId is { } parent; hops++)
        {
            if (!byStrId.TryGetValue(parent, out var holder)) return null;
            if (holder == current) return current;   // self-parented corruption
            current = holder;
        }
        return current;
    }

    /// <summary>
    /// Hang each container's contents on the placement that holds them, from the ship's raw JSON. Returns how many
    /// contained items were taken, so the caller can report the rest as left behind.
    ///
    /// <para>Outside the save-edit path there is no save to re-read the cargo from later, so the contents are
    /// marked <b>authored</b>: that is what makes them persist into the <c>.oplan</c> and survive a reopen. The
    /// save-edit path deliberately does not do this — its cargo is re-attached from the save it stays linked to.</para>
    /// </summary>
    private static (int Placed, int Deck) AttachCargo(
        ShipDocument doc, Catalog catalog, JsonNode shipNode,
        Dictionary<string, Placement> placedByStrId, Dictionary<string, LooseObject> looseByStrId, bool retainOrigin)
    {
        var (itemsById, cosById, children) = ShipJson.Index(shipNode);
        var taken = 0;
        foreach (var (strId, placement) in placedByStrId)
        {
            if (!children.ContainsKey(strId)) continue;
            var forest = Cargo.BuildForest(strId, children, itemsById, cosById, catalog);
            if (forest.Count == 0) continue;
            placement.Cargo = retainOrigin ? forest : Cargo.AsAuthored(forest);
            if (!retainOrigin) doc.MarkCargoEdited(placement);
            taken += CountCargo(forest);
        }

        // The same for a container lying on the deck. Its own pockets are re-seeded afterwards, since a file that
        // left them to the game's loot records none of them and the item would otherwise come in with none.
        var deckTaken = 0;
        foreach (var (strId, loose) in looseByStrId)
        {
            if (!children.ContainsKey(strId)) continue;
            var forest = Cargo.BuildForest(strId, children, itemsById, cosById, catalog);
            if (forest.Count == 0) continue;
            loose.Cargo = retainOrigin ? forest : Cargo.AsAuthored(forest);
            ShipDocument.SeedIntrinsics(loose, catalog);
            deckTaken += CountCargo(forest);
        }
        return (taken, deckTaken);
    }

    /// <summary>
    /// Rebuild both signal channels from the imported items' own panels: each device's sensor
    /// (<c>strInput01</c>) and each breaker's driven set (<c>outputConnections</c>).
    ///
    /// <para>Validity is <b>not</b> re-checked here. An imported ship is given structure — the same reason
    /// <see cref="Placement.IsGiven"/> exempts it from the placement law — and a link the game itself wrote is a
    /// fact about that ship whether or not Ostraplan's rules would have let the user draw it. Re-validating would
    /// quietly delete wiring on the way in and then on the way out. The only thing dropped is a link whose
    /// endpoint did not become a placement.</para>
    /// </summary>
    private static void RestoreWiring(ShipDocument doc, ShipTemplate tmpl, Dictionary<string, Placement> placedByStrId)
    {
        foreach (var item in tmpl.Items)
        {
            if (item.StrID is not { Length: > 0 } id || !placedByStrId.TryGetValue(id, out var self)) continue;

            if (item.SensorInputId is { Length: > 0 } sensorId
                && placedByStrId.TryGetValue(sensorId, out var sensor)
                && sensor.Id != self.Id)
                doc.AddSensorLink(new SensorLink(sensor.Id, self.Id));

            foreach (var targetId in item.ElectricalOutputs)
                if (placedByStrId.TryGetValue(targetId, out var target) && target.Id != self.Id)
                    doc.AddLink(new DeviceLink(self.Id, target.Id));
        }
    }

    /// <summary>Every node in a cargo forest, nested ones included.</summary>
    private static int CountCargo(IReadOnlyList<CargoItem> forest) =>
        forest.Sum(c => 1 + CountCargo(c.Children));

    /// <summary>The friendliest name for an imported ship: its player-given <c>publicName</c>
    /// (e.g. from a save) when it's a real one, else its <c>strName</c>.</summary>
    public static string ShipName(ShipTemplate tmpl) =>
        tmpl.PublicName is { Length: > 0 } pn && pn != "$TEMPLATE" ? pn
        : string.IsNullOrWhiteSpace(tmpl.Name) ? "Imported ship" : tmpl.Name;
}
