using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ostraplan.Core;
using Xunit;

namespace Ostraplan.Tests;

/// <summary>
/// <see cref="SaveEdit.BuildInjectedShip"/> exercised game-free with a hand-built <see cref="SaveShipContext"/>
/// and ship record — the write-back logic that had the most in-game E2E bugs. Covers the four diff outcomes
/// (kept verbatim / moved / new-with-synthesized-CO / deleted), the CO-per-item invariant a save load enforces,
/// nav-module injection, grid growth, cargo-loss reporting, and the atmosphere refill. No file I/O, no install.
/// The end-to-end version against a real save stays in the game-gated <c>SaveEditInjectTests</c>.
/// </summary>
public class SaveEditInjectSyntheticTests
{
    private static readonly IReadOnlyList<RoomSpecDef> NoSpecs = [];

    // ---- synthetic save-record builders ----

    private static JsonObject Item(string id, string name, double fx, double fy, double frot = 0) => new()
    {
        ["strID"] = id, ["strName"] = name, ["fX"] = fx, ["fY"] = fy, ["fRotation"] = frot,
    };

    private static JsonObject Co(string id, string def) => new()
    {
        ["strID"] = id, ["strCODef"] = def, ["bAlive"] = true, ["aConds"] = new JsonArray("DEFAULT"),
    };

    /// <summary>A sub-object held inside another item: cargo in a container, or a member under a stack head.
    /// It rides at its holder's world position, which is what a save records for contained items.</summary>
    private static JsonObject Contained(string id, string name, string parentId, double fx = 102, double fy = 199) => new()
    {
        ["strID"] = id, ["strName"] = name, ["fX"] = fx, ["fY"] = fy, ["fRotation"] = 0.0, ["strParentID"] = parentId,
    };

    /// <summary>
    /// A synthetic source ship. The default frame (4×3, content at doc (1,1)–(2,1)) is one the GAME could
    /// actually produce: it rebuilds the tilemap as the part bounding box plus a one-tile margin, so content is
    /// always inset by exactly 1. Only the tests that assert on <see cref="InjectReport.GridReframed"/> need
    /// that fidelity — the rest ignore the frame, so their fixtures may sit anywhere and simply get reframed.
    /// </summary>
    private static SaveShipContext Context(JsonArray items, JsonArray cos, Dictionary<string, OriginPart> origins,
        int nCols = 4, int nRows = 3, double vx = 100, double vy = 200)
    {
        var ship = new JsonObject
        {
            ["strName"] = "Test", ["strRegID"] = "H-ABC",
            // stored as doubles: a real save's numbers parse as JsonElement (double-readable), whereas a
            // CLR-int JsonValue fails TryGetValue<double>, which is how SaveEdit reads nCols/nRows.
            ["nCols"] = (double)nCols, ["nRows"] = (double)nRows,
            ["vShipPos"] = new JsonObject { ["x"] = vx, ["y"] = vy },
            ["aItems"] = items, ["aCOs"] = cos, ["aCrew"] = new JsonArray(),
        };
        var itemsById = items.Select(n => n!.AsObject()).ToDictionary(o => (string)o["strID"]!, o => (JsonNode)o);
        var cosById = cos.Select(n => n!.AsObject()).ToDictionary(o => (string)o["strID"]!, o => (JsonNode)o);
        return new SaveShipContext
        {
            Source = new SaveSourceRef("TestSave", "H-ABC"),
            ZipPath = @"C:\dummy\TestSave\TestSave.zip",   // never opened by BuildInjectedShip (pure)
            ShipRecord = ship,
            Origins = origins,
            ItemsById = itemsById,
            CosById = cosById,
            Epoch = 0,
        };
    }

    /// <summary>The same fixture as <see cref="Context"/>, but a station residence: a piped RegID (which is what
    /// the game keys sub-station behaviour off) and the body-orbit lock that pins it to its station.</summary>
    private static SaveShipContext ResidenceContext(JsonArray items, JsonArray cos,
        Dictionary<string, OriginPart> origins, Action<JsonObject>? mangle = null)
    {
        var ctx = Context(items, cos, origins);
        var ship = ctx.ShipRecord.AsObject();
        ship["strRegID"] = "BCRS|RES_1";
        ship["bShipHidden"] = true;
        ship["objSS"] = new JsonObject
        {
            ["bIsBO"] = true, ["bBOLocked"] = true, ["boPORShip"] = "Ceres",
            ["vPosx"] = 2.6, ["vPosy"] = -1.4, ["vBOOffsetx"] = 0.0, ["vBOOffsety"] = 0.0,
        };
        mangle?.Invoke(ship);
        return new SaveShipContext
        {
            Source = new SaveSourceRef("TestSave", "BCRS|RES_1"),
            ZipPath = ctx.ZipPath, ShipRecord = ship, Origins = ctx.Origins,
            ItemsById = ctx.ItemsById, CosById = ctx.CosById, Epoch = 0,
        };
    }

    private static (Catalog Cat, JsonArray Items, JsonArray Cos, Dictionary<string, OriginPart> Origins, ShipDocument Doc)
        ResidenceFixture()
    {
        var cat = new Fixtures().Floor("Floor").Build();
        var doc = Fixtures.Doc(cat,
            new Placement { DefName = "Floor", X = 1, Y = 1, OriginStrID = "a" },
            new Placement { DefName = "Floor", X = 2, Y = 1, OriginStrID = "b" });
        return (cat,
            new JsonArray(Item("a", "Floor", 101, 199), Item("b", "Floor", 102, 199)),
            new JsonArray(Co("a", "Floor"), Co("b", "Floor")),
            new() { ["a"] = new OriginPart(1, 1, 0, []), ["b"] = new OriginPart(2, 1, 0, []) },
            doc);
    }

    private static IEnumerable<JsonObject> Items(JsonObject ship) => ((JsonArray)ship["aItems"]!).Select(n => n!.AsObject());
    private static List<string> ItemIds(JsonObject ship) => Items(ship).Select(o => (string)o["strID"]!).ToList();
    private static List<string> CoIds(JsonObject ship) => ((JsonArray)ship["aCOs"]!).Select(n => (string)n!["strID"]!).ToList();

    // ---- tests ----

    [Fact]
    public void A_no_op_edit_keeps_every_part_verbatim_and_fills_atmosphere()
    {
        // the fixture's frame is the one the game would rebuild (content inset by 1 in a 4×3 grid), so a no-op
        // edit must leave it alone — see Context
        var cat = new Fixtures().Floor("Floor").Build();
        var ctx = Context(
            new JsonArray(Item("a", "Floor", 101, 199), Item("b", "Floor", 102, 199)),
            new JsonArray(Co("a", "Floor"), Co("b", "Floor")),
            new() { ["a"] = new OriginPart(1, 1, 0, []), ["b"] = new OriginPart(2, 1, 0, []) });
        var doc = Fixtures.Doc(cat,
            new Placement { DefName = "Floor", X = 1, Y = 1, OriginStrID = "a" },
            new Placement { DefName = "Floor", X = 2, Y = 1, OriginStrID = "b" });

        var (ship, report) = SaveEdit.BuildInjectedShip(doc, ctx, cat, NoSpecs);

        Assert.Equal((2, 0, 0, 0), (report.Kept, report.Moved, report.Added, report.Deleted));
        Assert.Equal(new[] { "a", "b" }, ItemIds(ship).OrderBy(x => x).ToArray());
        Assert.Equal(102.0, (double)Items(ship).Single(i => (string)i["strID"]! == "b")["fX"]!);   // world coords verbatim
        Assert.False(report.GridReframed);
        Assert.Equal((4, 3), (report.NCols, report.NRows));   // unchanged frame

        // the CO-per-item invariant a save load enforces (or the game skips the item)
        Assert.All(ItemIds(ship), id => Assert.Contains(id, CoIds(ship)));
        // regenerated rooms leave the ship in vacuum → it must be armed to refill on load
        Assert.True(report.AtmosphereFilled);
        Assert.True((bool)ship["bPrefill"]!);
        Assert.Equal(0, (int)ship["DMGStatus"]!);
    }

    [Fact]
    public void A_new_part_gets_a_synthesized_pristine_CO()
    {
        // loading a save (unlike a template) skips any item with no CO — a new part MUST carry a fresh one
        var cat = new Fixtures().Floor("Floor").Build();
        var ctx = Context(
            new JsonArray(Item("a", "Floor", 100, 200)),
            new JsonArray(Co("a", "Floor")),
            new() { ["a"] = new OriginPart(0, 0, 0, []) });
        var doc = Fixtures.Doc(cat,
            new Placement { DefName = "Floor", X = 0, Y = 0, OriginStrID = "a" },
            new Placement { DefName = "Floor", X = 1, Y = 0 });   // new, no origin

        var (ship, report) = SaveEdit.BuildInjectedShip(doc, ctx, cat, NoSpecs);

        Assert.Equal(1, report.Added);
        var newId = ItemIds(ship).Single(id => id != "a");
        Assert.Contains(newId, CoIds(ship));   // synthesized CO present, keyed to the item
        var newCo = ((JsonArray)ship["aCOs"]!).Select(n => n!.AsObject()).Single(o => (string)o["strID"]! == newId);
        Assert.Contains("DEFAULT", ((JsonArray)newCo["aConds"]!).Select(x => (string)x!));   // repopulates def conds on load
    }

    // ---- the self-heal over kept condition owners ----

    /// <summary>A synthetic damageable part, and a CO written the way an older Ostraplan wrote one: the def's
    /// conds and nothing else.</summary>
    private static Catalog HealCat() => new Fixtures()
        .Part("Panel", tileConds: ["IsFloor", "IsFloorSealed"], startingConds: ["IsInstalled", "StatDamageMax"],
              condValues: new Dictionary<string, double> { ["StatDamageMax"] = 15 })
        .Build();

    private static List<string> CondsOf(JsonNode ship, string id) =>
        ((JsonArray)((JsonArray)ship["aCOs"]!).Select(n => n!.AsObject()).Single(o => (string)o["strID"]! == id)["aConds"]!)
        .Select(n => (string)n!).ToList();

    [Fact]
    public void A_kept_co_missing_the_backfilled_conds_is_repaired_on_the_way_through()
    {
        var cat = HealCat();
        var co = Co("a", "Panel");
        co["aConds"] = new JsonArray("IsInstalled=1.0x1", "StatDamageMax=1.0x15");   // no IsDamageable, no ceilings
        var ctx = Context(new JsonArray(Item("a", "Panel", 100, 200)), new JsonArray(co),
            new() { ["a"] = new OriginPart(0, 0, 0, []) });
        var doc = Fixtures.Doc(cat, new Placement { DefName = "Panel", X = 0, Y = 0, OriginStrID = "a" });

        var (ship, report) = SaveEdit.BuildInjectedShip(doc, ctx, cat, NoSpecs);

        var conds = CondsOf(ship, "a");
        Assert.Contains("IsDamageable=1.0x1", conds);
        Assert.Contains("IsDestructable=1.0x1", conds);
        Assert.Contains("StatRepairProgressMax=1.0x1000", conds);
        Assert.Equal(["IsInstalled=1.0x1", "StatDamageMax=1.0x15"], conds.Take(2));   // the original say, untouched
        Assert.Equal(1, report.BehaviourFixed);
    }

    [Fact]
    public void A_kept_co_the_game_wrote_is_left_exactly_as_it_was()
    {
        var cat = HealCat();
        var original = new[]
        {
            "IsInstalled=1.0x1", "StatDamageMax=1.0x15", "IsDamageable=1.0x1", "IsDestructable=1.0x1",
            "StatRepairProgressMax=1.0x1000", "StatInstallProgressMax=1.0x1000", "StatUninstallProgressMax=1.0x1000",
        };
        var co = Co("a", "Panel");
        co["aConds"] = new JsonArray([.. original.Select(c => (JsonNode)c)]);
        co["fLastICOUpdate"] = 12345.0;
        var ctx = Context(new JsonArray(Item("a", "Panel", 100, 200)), new JsonArray(co),
            new() { ["a"] = new OriginPart(0, 0, 0, []) });
        var doc = Fixtures.Doc(cat, new Placement { DefName = "Panel", X = 0, Y = 0, OriginStrID = "a" });

        var (ship, report) = SaveEdit.BuildInjectedShip(doc, ctx, cat, NoSpecs);

        Assert.Equal(original, CondsOf(ship, "a"));
        Assert.Equal(0, report.BehaviourFixed);
        var healed = ((JsonArray)ship["aCOs"]!).Select(n => n!.AsObject()).Single(o => (string)o["strID"]! == "a");
        Assert.Equal(12345.0, (double)healed["fLastICOUpdate"]!);  // a real catch-up point is never overwritten
        // aCondRules is never healed: the save writer OMITS an empty array, so an absent field is the game saying
        // "no cond rules" rather than evidence that Ostraplan wrote this CO (340 of 487 on a real station).
        Assert.Null(healed["aCondRules"]);
    }

    /// <summary>The def cannot know what a part picked up in play. A CO that has been made undamageable or
    /// indestructable keeps that, however damageable its def says it is.</summary>
    [Fact]
    public void A_part_made_undamageable_in_play_is_not_healed_back()
    {
        var cat = HealCat();
        var co = Co("a", "Panel");
        co["aConds"] = new JsonArray("IsInstalled=1.0x1", "StatDamageMax=1.0x15",
                                     "IsUndamageable=1.0x1", "IsIndestructable=1.0x1");
        var ctx = Context(new JsonArray(Item("a", "Panel", 100, 200)), new JsonArray(co),
            new() { ["a"] = new OriginPart(0, 0, 0, []) });
        var doc = Fixtures.Doc(cat, new Placement { DefName = "Panel", X = 0, Y = 0, OriginStrID = "a" });

        var conds = CondsOf(SaveEdit.BuildInjectedShip(doc, ctx, cat, NoSpecs).Ship, "a");
        Assert.DoesNotContain("IsDamageable=1.0x1", conds);
        Assert.DoesNotContain("IsDestructable=1.0x1", conds);
        Assert.Contains("StatRepairProgressMax=1.0x1000", conds);   // the ceilings have no counter-cond and still land
    }

    [Fact]
    public void A_deleted_part_drops_its_item_and_its_CO()
    {
        var cat = new Fixtures().Floor("Floor").Build();
        var ctx = Context(
            new JsonArray(Item("a", "Floor", 100, 200), Item("b", "Floor", 101, 200)),
            new JsonArray(Co("a", "Floor"), Co("b", "Floor")),
            new() { ["a"] = new OriginPart(0, 0, 0, []), ["b"] = new OriginPart(1, 0, 0, []) });
        var doc = Fixtures.Doc(cat, new Placement { DefName = "Floor", X = 0, Y = 0, OriginStrID = "a" });   // b gone

        var (ship, report) = SaveEdit.BuildInjectedShip(doc, ctx, cat, NoSpecs);

        Assert.Equal(1, report.Deleted);
        Assert.DoesNotContain("b", ItemIds(ship));
        Assert.DoesNotContain("b", CoIds(ship));
        Assert.Contains("a", ItemIds(ship));
    }

    [Fact]
    public void A_moved_part_is_repositioned_in_the_ships_world_frame()
    {
        var cat = new Fixtures().Floor("Floor").Build();
        var ctx = Context(
            new JsonArray(Item("a", "Floor", 100, 200), Item("b", "Floor", 101, 200)),
            new JsonArray(Co("a", "Floor"), Co("b", "Floor")),
            new() { ["a"] = new OriginPart(0, 0, 0, []), ["b"] = new OriginPart(1, 0, 0, []) });
        var doc = Fixtures.Doc(cat,
            new Placement { DefName = "Floor", X = 0, Y = 0, OriginStrID = "a" },
            new Placement { DefName = "Floor", X = 2, Y = 0, OriginStrID = "b" });   // moved 1,0 → 2,0

        var (ship, report) = SaveEdit.BuildInjectedShip(doc, ctx, cat, NoSpecs);

        Assert.Equal(1, report.Moved);
        // doc tile 2 → world x = 2 + (1/2 − 0.5) + vShipPos.x(100) = 102
        Assert.Equal(102.0, (double)Items(ship).Single(i => (string)i["strID"]! == "b")["fX"]!);
    }

    [Fact]
    public void A_new_empty_nav_console_is_injected_with_the_standard_modules()
    {
        var cat = new Fixtures().Part("Nav", startingConds: ["IsNavStation"]).Build();
        var ctx = Context(new JsonArray(), new JsonArray(), new());   // empty original ship
        var doc = Fixtures.Doc(cat, new Placement { DefName = "Nav", X = 0, Y = 0 });   // a new console, no cargo

        var (ship, _) = SaveEdit.BuildInjectedShip(doc, ctx, cat, NoSpecs);

        var console = Items(ship).Single(i => (string)i["strName"]! == "Nav");
        var modules = Items(ship).Where(i => (string?)i["strParentID"] == (string)console["strID"]!).ToList();
        Assert.Equal(NavConsole.StandardModules.Count, modules.Count);
        // every injected module also carries its own CO (no item may load CO-less)
        Assert.All(ItemIds(ship), id => Assert.Contains(id, CoIds(ship)));
    }

    [Fact]
    public void The_grid_grows_to_fit_a_new_part_placed_outside_the_original()
    {
        var cat = new Fixtures().Floor("Floor").Build();
        var ctx = Context(
            new JsonArray(Item("a", "Floor", 100, 200)),
            new JsonArray(Co("a", "Floor")),
            new() { ["a"] = new OriginPart(0, 0, 0, []) }, nCols: 6, nRows: 6);
        var doc = Fixtures.Doc(cat,
            new Placement { DefName = "Floor", X = 0, Y = 0, OriginStrID = "a" },
            new Placement { DefName = "Floor", X = 20, Y = 20 });   // far outside the 6×6

        var (ship, report) = SaveEdit.BuildInjectedShip(doc, ctx, cat, NoSpecs);

        Assert.True(report.GridReframed);
        Assert.True(report.NCols >= 21 && report.NRows >= 21);
        Assert.Equal(report.NCols, (int)ship["nCols"]!);
        Assert.Equal(report.NRows, (int)ship["nRows"]!);
    }

    [Fact]
    public void Deleting_a_container_reports_and_drops_its_cargo()
    {
        var cat = new Fixtures().Floor("Floor").Container("Box").Build();
        var ctx = Context(
            new JsonArray(Item("a", "Floor", 100, 200), Item("b", "Box", 101, 200), Item("c1", "ItmThing", 101, 200)),
            new JsonArray(Co("a", "Floor"), Co("b", "Box"), Co("c1", "ItmThing")),
            new() { ["a"] = new OriginPart(0, 0, 0, []), ["b"] = new OriginPart(1, 0, 0, ["c1"]) });
        var doc = Fixtures.Doc(cat, new Placement { DefName = "Floor", X = 0, Y = 0, OriginStrID = "a" });   // delete the box

        var (ship, report) = SaveEdit.BuildInjectedShip(doc, ctx, cat, NoSpecs);

        Assert.Equal(1, report.Deleted);
        var loss = Assert.Single(report.CargoDropped);
        Assert.Equal("b", loss.ContainerStrID);
        Assert.Contains("ItmThing", loss.Items);
        Assert.DoesNotContain("c1", ItemIds(ship));   // the contained item is gone with its container
    }

    [Fact]
    public void A_dangling_reference_would_abort_the_inject()
    {
        // sanity: the hard integrity guard fires. An item parented to a missing strID must throw, never write.
        var cat = new Fixtures().Floor("Floor").Build();
        var ctx = Context(
            new JsonArray(
                Item("a", "Floor", 100, 200),
                new JsonObject { ["strID"] = "orphan", ["strName"] = "X", ["fX"] = 100, ["fY"] = 200, ["strParentID"] = "ghost" }),
            new JsonArray(Co("a", "Floor"), Co("orphan", "X")),
            new() { ["a"] = new OriginPart(0, 0, 0, []) });
        var doc = Fixtures.Doc(cat, new Placement { DefName = "Floor", X = 0, Y = 0, OriginStrID = "a" });

        Assert.Throws<System.IO.InvalidDataException>(() => SaveEdit.BuildInjectedShip(doc, ctx, cat, NoSpecs));
    }

    [Fact]
    public void A_loose_floor_item_is_injected_as_a_free_standing_item_with_a_CO()
    {
        // the ITEMS palette: a loose item dropped on a floor must reach the save (its own top-level item + a CO,
        // or the game skips it on load). A single item is one entry.
        var cat = new Fixtures().Floor("Floor").Part("Widget").Build();
        var ctx = Context(
            new JsonArray(Item("a", "Floor", 100, 200)),
            new JsonArray(Co("a", "Floor")),
            new() { ["a"] = new OriginPart(0, 0, 0, []) });
        var doc = Fixtures.Doc(cat, new Placement { DefName = "Floor", X = 0, Y = 0, OriginStrID = "a" });
        new PlaceLooseCommand(new LooseObject { DefName = "Widget", X = 0, Y = 0 }).Do(doc);

        var (ship, _) = SaveEdit.BuildInjectedShip(doc, ctx, cat, NoSpecs);

        var widget = Assert.Single(Items(ship), i => (string)i["strName"]! == "Widget");
        Assert.Null(widget["strParentID"]);                         // free-standing, not inside a container
        Assert.Contains((string)widget["strID"]!, CoIds(ship));      // has a CO (or a save load skips it)
    }

    /// <summary>
    /// Regression (Discord, ergo46): an EVA suit reached the game with no slots. A slotted item needs BOTH
    /// <c>strSlotParentID</c> on the item AND <c>strSlotName</c> on its condition owner — <c>Ship.SpawnItems</c>
    /// re-slots by calling <c>compSlots.SlotItem(co.jCOS.strSlotName, co)</c>, and <c>Slots.SlotItem</c> returns
    /// false outright on a null name, so the pocket never attaches to the garment holding it.
    /// </summary>
    [Fact]
    public void A_garments_pockets_are_injected_slotted_and_named()
    {
        var cat = new Fixtures()
            .Floor("Floor")
            .Container("Box")
            .ItemLoot("PocketLoot", ("Pocket", 2))
            .Part("Pocket", container: (1, 2), slotKeys: ["hipL", "hipR"])
            .Part("Coveralls", defaultLoot: "PocketLoot", slotsWeHave: ["hipL", "hipR"])
            .Build();
        var ctx = Context(
            new JsonArray(Item("a", "Floor", 100, 200)),
            new JsonArray(Co("a", "Floor")),
            new() { ["a"] = new OriginPart(0, 0, 0, []) });
        var box = new Placement { DefName = "Box", X = 1, Y = 0 };
        var doc = Fixtures.Doc(cat, new Placement { DefName = "Floor", X = 0, Y = 0, OriginStrID = "a" }, box);
        var added = CargoEdit.Add(box.Cargo, null, cat.Lookup("Box")!.ContainerGrid!.Value, cat.Lookup("Coveralls")!, 1, cat);
        new SetCargoCommand(box, box.Cargo, added!).Do(doc);

        var (ship, _) = SaveEdit.BuildInjectedShip(doc, ctx, cat, NoSpecs);

        var garment = Assert.Single(Items(ship), i => (string)i["strName"]! == "Coveralls");
        var pockets = Items(ship).Where(i => (string)i["strName"]! == "Pocket").ToList();
        Assert.Equal(2, pockets.Count);
        Assert.All(pockets, p =>
        {
            Assert.Equal((string)garment["strID"]!, (string?)p["strSlotParentID"]);
            Assert.Null(p["strParentID"]);   // slotted onto the garment, not stored inside it
        });

        var cos = ((JsonArray)ship["aCOs"]!).Select(n => n!.AsObject()).ToList();
        var names = pockets
            .Select(p => (string?)cos.Single(c => (string)c["strID"]! == (string)p["strID"]!)["strSlotName"])
            .ToList();
        Assert.Equal(new[] { "hipL", "hipR" }, names.Order().ToArray());

        // And each says where it sits, which a save-loaded item cannot work out for itself (#83): the garment is in
        // the box's grid, each pocket is in a slot.
        string[] CondsOf(JsonObject item) => [.. ((JsonArray)cos.Single(c => (string)c["strID"]! == (string)item["strID"]!)["aConds"]!)
            .Select(n => (string)n!)];
        Assert.Contains(ExportedCondOwnerSave.InContainerCond, CondsOf(garment));
        Assert.All(pockets, p =>
        {
            Assert.Contains(ExportedCondOwnerSave.SlottedCond, CondsOf(p));
            Assert.DoesNotContain(ExportedCondOwnerSave.InContainerCond, CondsOf(p));
        });
    }

    /// <summary>
    /// The other half of the pocket problem: a garment dropped straight on the deck has no cargo tree, and the CO
    /// every loose item must have is exactly what stops the game spawning its pockets itself
    /// (<c>GetCondOwner</c> runs the loot only when there is no save data). So they are written out here, or the
    /// garment reaches the save bare and stays useless.
    /// </summary>
    [Fact]
    public void A_garment_dropped_on_the_deck_is_injected_with_its_pockets()
    {
        var cat = new Fixtures()
            .Floor("Floor")
            .ItemLoot("PocketLoot", ("Pocket", 2))
            .Part("Pocket", container: (1, 2), slotKeys: ["hipL", "hipR"])
            .Part("Coveralls", defaultLoot: "PocketLoot", slotsWeHave: ["hipL", "hipR"])
            .Build();
        var ctx = Context(
            new JsonArray(Item("a", "Floor", 100, 200)),
            new JsonArray(Co("a", "Floor")),
            new() { ["a"] = new OriginPart(0, 0, 0, []) });
        var doc = Fixtures.Doc(cat, new Placement { DefName = "Floor", X = 0, Y = 0, OriginStrID = "a" });
        new PlaceLooseCommand(new LooseObject { DefName = "Coveralls", X = 0, Y = 0 }).Do(doc);

        var (ship, _) = SaveEdit.BuildInjectedShip(doc, ctx, cat, NoSpecs);

        var garment = Assert.Single(Items(ship), i => (string)i["strName"]! == "Coveralls");
        Assert.Null(garment["strParentID"]);   // still a free-standing item on the deck
        var pockets = Items(ship).Where(i => (string)i["strName"]! == "Pocket").ToList();
        Assert.Equal(2, pockets.Count);
        Assert.All(pockets, p => Assert.Equal((string)garment["strID"]!, (string?)p["strSlotParentID"]));
        Assert.All(pockets, p => Assert.Equal((double)garment["fX"]!, (double)p["fX"]!));   // rides at its holder
        var cos = ((JsonArray)ship["aCOs"]!).Select(n => n!.AsObject()).ToList();
        Assert.Equal(
            new[] { "hipL", "hipR" },
            pockets.Select(p => (string?)cos.Single(c => (string)c["strID"]! == (string)p["strID"]!)["strSlotName"])
                .Order().ToArray());
    }

    /// <summary>What the user puts into a deck container reaches the save, nested under the item that holds it.</summary>
    [Fact]
    public void What_a_deck_container_holds_is_injected_with_it()
    {
        var cat = new Fixtures().Floor("Floor").Container("Pack").Part("Widget").Build();
        var ctx = Context(
            new JsonArray(Item("a", "Floor", 100, 200)),
            new JsonArray(Co("a", "Floor")),
            new() { ["a"] = new OriginPart(0, 0, 0, []) });
        var doc = Fixtures.Doc(cat, new Placement { DefName = "Floor", X = 0, Y = 0, OriginStrID = "a" });
        var pack = new LooseObject { DefName = "Pack", X = 0, Y = 0 };
        new PlaceLooseCommand(pack).Do(doc);
        pack.Cargo = CargoEdit.Add(pack.Cargo, null, (4, 4), cat.Lookup("Widget")!, 2, cat)!;

        var (ship, _) = SaveEdit.BuildInjectedShip(doc, ctx, cat, NoSpecs);

        var host = Assert.Single(Items(ship), i => (string)i["strName"]! == "Pack");
        var held = Items(ship).Where(i => (string)i["strName"]! == "Widget").ToList();
        Assert.Equal(2, held.Count);
        Assert.All(held, w => Assert.Equal((string)host["strID"]!, (string?)w["strParentID"]));
        Assert.All(Items(ship), i => Assert.Contains((string)i["strID"]!, CoIds(ship)));   // every item needs a CO
    }

    [Fact]
    public void A_loose_item_with_no_pockets_gains_nothing()
    {
        // the guard on the above: only a def that actually declares intrinsic containers gets extra items, so a
        // plain loose item is still exactly one entry.
        var cat = new Fixtures().Floor("Floor").Part("Widget").Build();
        var ctx = Context(
            new JsonArray(Item("a", "Floor", 100, 200)),
            new JsonArray(Co("a", "Floor")),
            new() { ["a"] = new OriginPart(0, 0, 0, []) });
        var doc = Fixtures.Doc(cat, new Placement { DefName = "Floor", X = 0, Y = 0, OriginStrID = "a" });
        new PlaceLooseCommand(new LooseObject { DefName = "Widget", X = 0, Y = 0 }).Do(doc);

        var (ship, _) = SaveEdit.BuildInjectedShip(doc, ctx, cat, NoSpecs);

        Assert.Equal(2, Items(ship).Count());   // the floor and the widget, nothing else
    }

    [Fact]
    public void A_loose_stack_is_injected_as_a_head_plus_members_with_astack()
    {
        var cat = new Fixtures().Floor("Floor").Part("Ammo", stackLimit: 10).Build();
        var ctx = Context(
            new JsonArray(Item("a", "Floor", 100, 200)),
            new JsonArray(Co("a", "Floor")),
            new() { ["a"] = new OriginPart(0, 0, 0, []) });
        var doc = Fixtures.Doc(cat, new Placement { DefName = "Floor", X = 0, Y = 0, OriginStrID = "a" });
        new PlaceLooseCommand(new LooseObject { DefName = "Ammo", X = 0, Y = 0, Quantity = 3 }).Do(doc);

        var (ship, _) = SaveEdit.BuildInjectedShip(doc, ctx, cat, NoSpecs);

        var ammo = Items(ship).Where(i => (string)i["strName"]! == "Ammo").ToList();
        Assert.Equal(3, ammo.Count);                                            // head + 2 members
        var head = Assert.Single(ammo, i => i["strParentID"] is null);
        Assert.Equal(2, ammo.Count(i => (string?)i["strParentID"] == (string)head["strID"]!));
        Assert.All(ammo, i => Assert.Contains((string)i["strID"]!, CoIds(ship)));   // every copy carries a CO
        var headCo = ((JsonArray)ship["aCOs"]!).Select(n => n!.AsObject()).Single(o => (string)o["strID"]! == (string)head["strID"]!);
        Assert.Equal(2, ((JsonArray)headCo["aStack"]!).Count);                  // head lists its members
    }

    [Fact]
    public void A_named_loose_item_is_injected_with_its_rename_panel_on_the_head()
    {
        // a name the user gave a deck item reaches the save as the game's own Rename panel (#38), on the stack
        // head alone — the extra copies are members of it and the game keeps the name on the head's CO
        var cat = new Fixtures().Floor("Floor").Part("Ammo", stackLimit: 10).Build();
        var ctx = Context(
            new JsonArray(Item("a", "Floor", 100, 200)),
            new JsonArray(Co("a", "Floor")),
            new() { ["a"] = new OriginPart(0, 0, 0, []) });
        var doc = Fixtures.Doc(cat, new Placement { DefName = "Floor", X = 0, Y = 0, OriginStrID = "a" });
        new PlaceLooseCommand(new LooseObject { DefName = "Ammo", X = 0, Y = 0, Quantity = 3, CustomName = "Poison Bullet" }).Do(doc);

        var (ship, _) = SaveEdit.BuildInjectedShip(doc, ctx, cat, NoSpecs);

        var ammo = Items(ship).Where(i => (string)i["strName"]! == "Ammo").ToList();
        var head = Assert.Single(ammo, i => i["strParentID"] is null);
        Assert.Equal("Poison Bullet", Rename.FromItem(JsonDocument.Parse(head.ToJsonString()).RootElement));
        Assert.All(ammo.Where(i => i["strParentID"] is not null), m => Assert.Null(m["aGPMSettings"]));
    }

    [Fact]
    public void An_authored_stack_in_a_container_is_injected_with_astack_on_each_head()
    {
        // ammo authored into a ship weapon. Without the head's aStack the game orphans the members on load and the
        // weapon comes up holding N loose singles, which is how 40 rounds arrived as 40 separate bullets.
        var cat = new Fixtures().Floor("Floor").Container("Weapon", 3, 3).Part("Ammo", stackLimit: 20).Build();
        var ctx = Context(
            new JsonArray(Item("a", "Floor", 101, 199), Item("w", "Weapon", 102, 199)),
            new JsonArray(Co("a", "Floor"), Co("w", "Weapon")),
            new() { ["a"] = new OriginPart(1, 1, 0, []), ["w"] = new OriginPart(2, 1, 0, []) });
        var weapon = new Placement { DefName = "Weapon", X = 2, Y = 1, OriginStrID = "w" };
        var doc = Fixtures.Doc(cat, new Placement { DefName = "Floor", X = 1, Y = 1, OriginStrID = "a" }, weapon);
        weapon.Cargo = CargoEdit.Add([], null, (3, 3), cat.Lookup("Ammo")!, 40)!;   // two stacks of 20

        var (ship, _) = SaveEdit.BuildInjectedShip(doc, ctx, cat, NoSpecs);

        var ammo = Items(ship).Where(i => (string)i["strName"]! == "Ammo").ToList();
        Assert.Equal(40, ammo.Count);                                               // 2 heads + 38 members
        var heads = ammo.Where(i => (string?)i["strParentID"] == "w").ToList();
        Assert.Equal(2, heads.Count);
        var cos = ((JsonArray)ship["aCOs"]!).Select(n => n!.AsObject()).ToList();
        foreach (var head in heads)
        {
            var headCo = Assert.Single(cos, c => (string)c["strID"]! == (string)head["strID"]!);
            var members = Assert.IsType<JsonArray>(headCo["aStack"]);
            Assert.Equal(19, members.Count);                                        // head + 19 = a stack of 20
            Assert.All(members, m => Assert.Equal((string)head["strID"]!,
                (string?)Items(ship).Single(i => (string)i["strID"]! == (string)m!)["strParentID"]));
        }
        Assert.Equal(2, cos.Count(c => c["aStack"] is not null));                    // only the heads
    }

    [Fact]
    public void Topping_up_an_imported_stack_writes_the_added_members_and_relists_them()
    {
        // an ORIGINAL stack the user added to: the extra rounds are authored members appended under the save's own
        // head, so the descent has to reach them and the head's saved aStack has to be rewritten to match.
        var cat = new Fixtures().Floor("Floor").Container("Weapon", 3, 3).Part("Ammo", stackLimit: 20).Build();
        var ctx = Context(
            new JsonArray(
                Item("a", "Floor", 101, 199), Item("w", "Weapon", 102, 199),
                Contained("h", "Ammo", "w"), Contained("m1", "Ammo", "h"), Contained("m2", "Ammo", "h")),
            new JsonArray(Co("a", "Floor"), Co("w", "Weapon"), Co("h", "Ammo"), Co("m1", "Ammo"), Co("m2", "Ammo")),
            new()
            {
                ["a"] = new OriginPart(1, 1, 0, []),
                ["w"] = new OriginPart(2, 1, 0, ["h", "m1", "m2"]),
            });
        var head = new CargoItem("h", "Ammo", "Ammo", false,
            [new CargoItem("m1", "Ammo", "Ammo", false, []), new CargoItem("m2", "Ammo", "Ammo", false, [])])
        { Stack = 3, IsStack = true };
        var weapon = new Placement { DefName = "Weapon", X = 2, Y = 1, OriginStrID = "w", Cargo = [head] };
        var doc = Fixtures.Doc(cat, new Placement { DefName = "Floor", X = 1, Y = 1, OriginStrID = "a" }, weapon);
        weapon.Cargo = CargoEdit.Add(weapon.Cargo, null, (3, 3), cat.Lookup("Ammo")!, 10)!;   // 3 -> 13

        var (ship, _) = SaveEdit.BuildInjectedShip(doc, ctx, cat, NoSpecs);

        Assert.Equal(13, Items(ship).Count(i => (string)i["strName"]! == "Ammo"));
        var headCo = ((JsonArray)ship["aCOs"]!).Select(n => n!.AsObject()).Single(o => (string)o["strID"]! == "h");
        var members = Assert.IsType<JsonArray>(headCo["aStack"]);
        Assert.Equal(12, members.Count);                                            // the save's two, plus the ten
        Assert.Contains("m1", members.Select(m => (string)m!));
        Assert.All(members, m => Assert.Contains((string)m!, ItemIds(ship)));        // no id the save no longer has
    }

    [Fact]
    public void An_imported_stack_taken_down_to_one_item_loses_its_astack()
    {
        // the members go out with the drop set, so leaving the saved list behind would point the game at ids that
        // are no longer in aItems.
        var cat = new Fixtures().Floor("Floor").Container("Weapon", 3, 3).Part("Ammo", stackLimit: 20).Build();
        var ctx = Context(
            new JsonArray(
                Item("a", "Floor", 101, 199), Item("w", "Weapon", 102, 199),
                Contained("h", "Ammo", "w"), Contained("m1", "Ammo", "h")),
            new JsonArray(Co("a", "Floor"), Co("w", "Weapon"),
                new JsonObject
                {
                    ["strID"] = "h", ["strCODef"] = "Ammo", ["bAlive"] = true,
                    ["aConds"] = new JsonArray("DEFAULT"), ["aStack"] = new JsonArray("m1"),
                },
                Co("m1", "Ammo")),
            new()
            {
                ["a"] = new OriginPart(1, 1, 0, []),
                ["w"] = new OriginPart(2, 1, 0, ["h", "m1"]),
            });
        var head = new CargoItem("h", "Ammo", "Ammo", false, [new CargoItem("m1", "Ammo", "Ammo", false, [])])
        { Stack = 2, IsStack = true };
        var weapon = new Placement { DefName = "Weapon", X = 2, Y = 1, OriginStrID = "w", Cargo = [head] };
        var doc = Fixtures.Doc(cat, new Placement { DefName = "Floor", X = 1, Y = 1, OriginStrID = "a" }, weapon);
        weapon.Cargo = CargoEdit.RemoveOne(weapon.Cargo, "h");                       // 2 -> a lone round

        var (ship, _) = SaveEdit.BuildInjectedShip(doc, ctx, cat, NoSpecs);

        Assert.Equal(1, Items(ship).Count(i => (string)i["strName"]! == "Ammo"));
        Assert.DoesNotContain("m1", ItemIds(ship));
        var headCo = ((JsonArray)ship["aCOs"]!).Select(n => n!.AsObject()).Single(o => (string)o["strID"]! == "h");
        Assert.Null(headCo["aStack"]);
    }

    // ---- identity ----

    /// <summary>A one-part no-op edit with the ship's flavour identity stamped on: the smallest fixture that can
    /// show what the inject does (and does not do) to the identity fields.</summary>
    private static (SaveShipContext Ctx, ShipDocument Doc, Catalog Cat) IdentityFixture(string publicName = "Rusty Nail")
    {
        var cat = new Fixtures().Floor("Floor").Build();
        var ctx = Context(
            new JsonArray(Item("a", "Floor", 100, 200)),
            new JsonArray(Co("a", "Floor")),
            new() { ["a"] = new OriginPart(0, 0, 0, []) });
        var record = ctx.ShipRecord.AsObject();
        record["publicName"] = publicName;
        record["make"] = "Testudo";
        record["model"] = "Ibex";
        record["year"] = "2062";
        record["designation"] = "Salvage Tug";
        record["description"] = "It floats.";
        return (ctx, Fixtures.Doc(cat, new Placement { DefName = "Floor", X = 0, Y = 0, OriginStrID = "a" }), cat);
    }

    [Fact]
    public void The_identity_is_kept_verbatim_when_none_is_passed()
    {
        var (ctx, doc, cat) = IdentityFixture();

        var (ship, _) = SaveEdit.BuildInjectedShip(doc, ctx, cat, NoSpecs);

        Assert.Equal("Rusty Nail", (string)ship["publicName"]!);
        Assert.Equal("Salvage Tug", (string)ship["designation"]!);
        Assert.Equal("Testudo", (string)ship["make"]!);
    }

    [Fact]
    public void A_passed_identity_is_written_over_the_ships_own()
    {
        var (ctx, doc, cat) = IdentityFixture();
        var id = new ExportMetadata("Kestrel", "Langdon Phillips", "Babak", "2058", "Transport", "Rebuilt.");

        var (ship, _) = SaveEdit.BuildInjectedShip(doc, ctx, cat, NoSpecs, identity: id);

        Assert.Equal("Kestrel", (string)ship["publicName"]!);
        Assert.Equal("Langdon Phillips", (string)ship["make"]!);
        Assert.Equal("Babak", (string)ship["model"]!);
        Assert.Equal("2058", (string)ship["year"]!);
        Assert.Equal("Transport", (string)ship["designation"]!);
        Assert.Equal("Rebuilt.", (string)ship["description"]!);
        // the registration is what the rest of the save references the ship by, so it is never rewritten
        Assert.Equal("H-ABC", (string)ship["strRegID"]!);
        Assert.Equal("Test", (string)ship["strName"]!);
    }

    [Fact]
    public void A_cleared_flavour_field_is_written_as_blank_but_a_cleared_in_game_name_keeps_the_ships_own()
    {
        var (ctx, doc, cat) = IdentityFixture();

        var (ship, _) = SaveEdit.BuildInjectedShip(doc, ctx, cat, NoSpecs, identity: new ExportMetadata());

        Assert.Equal("", (string)ship["designation"]!);
        Assert.Equal("", (string)ship["make"]!);
        // blank/"$TEMPLATE" makes the game re-roll a random name on every load, so a blank must not be written
        Assert.Equal("Rusty Nail", (string)ship["publicName"]!);
    }

    [Fact]
    public void The_template_sentinel_reads_back_as_no_name()
    {
        var (ctx, _, _) = IdentityFixture(publicName: "$TEMPLATE");

        var id = SaveEdit.ReadIdentity(ctx);

        Assert.Equal("", id.PublicName);        // the sentinel is an instruction to roll a name, not a name
        Assert.Equal("Ibex", id.Model);
        Assert.Equal("Salvage Tug", id.Designation);
    }

    [Fact]
    public void A_nav_config_write_merges_into_the_consoles_own_panel()
    {
        // the console item as a save holds it: other panels present, and a NavModConfig the player has arranged
        var item = new JsonObject
        {
            ["strName"] = "ItmStationNav",
            ["aGPMSettings"] = new JsonArray
            {
                new JsonObject { ["strName"] = "Panel A", ["dictGUIPropMap"] = new JsonArray { "strGUIPrefab", "NavStation" } },
                new JsonObject { ["strName"] = "NavModConfig", ["dictGUIPropMap"] = new JsonArray { "NavModMap", "0.10|0.10|0.90|0.90", "NavModWarnings", "" } },
            },
        };

        SaveEdit.ApplyNavConfig(item, [("NavModMap", "0.25|0.00|0.65|0.80"), ("NavModWarnings", "0.75|0.80|1.00|1.00"), ("NavModCoursePlot", "")], onlyFillEmpty: true);

        var panels = (JsonArray)item["aGPMSettings"]!;
        Assert.Equal(2, panels.Count);                                          // no duplicate panel
        Assert.Equal("Panel A", (string?)panels[0]!["strName"]);                // other panels untouched
        var flat = ((JsonArray)panels[1]!["dictGUIPropMap"]!).Select(n => (string?)n).ToList();
        Assert.Equal(
            ["NavModMap", "0.10|0.10|0.90|0.90",          // the player put the map there: left alone
             "NavModWarnings", "0.75|0.80|1.00|1.00",     // empty, so ours fills it
             "NavModCoursePlot", ""],                     // new key, trayed
            flat);
    }

    [Fact]
    public void A_new_consoles_nav_config_is_written_over_the_defaults()
    {
        var item = new JsonObject
        {
            ["strName"] = "ItmStationNav",
            ["aGPMSettings"] = new JsonArray
            {
                new JsonObject { ["strName"] = "NavModConfig", ["dictGUIPropMap"] = new JsonArray { "NavModMap", "0.10|0.10|0.90|0.90" } },
            },
        };

        SaveEdit.ApplyNavConfig(item, [("NavModMap", "0.25|0.00|0.65|0.80")], onlyFillEmpty: false);

        var flat = ((JsonArray)((JsonArray)item["aGPMSettings"]!)[0]!["dictGUIPropMap"]!).Select(n => (string?)n).ToList();
        Assert.Equal(["NavModMap", "0.25|0.00|0.65|0.80"], flat);   // a console with no history to protect
    }

    // ---- residences: what pins an apartment to its station must survive the rebuild ----

    [Fact]
    public void Editing_a_residence_keeps_its_registration_and_its_station_lock()
    {
        // The whole of the residence delivery story rests on this: the rebuild clones every original field
        // verbatim except the structural ones, so objSS (the body-orbit lock) and strRegID come through
        // untouched. A grid reframe must not disturb them — objSS is absolute AU, not tile space.
        var (cat, items, cos, origins, doc) = ResidenceFixture();
        var ctx = ResidenceContext(items, cos, origins);

        var (ship, _) = SaveEdit.BuildInjectedShip(doc, ctx, cat, NoSpecs);

        Assert.Equal("BCRS|RES_1", (string)ship["strRegID"]!);
        Assert.True((bool)ship["bShipHidden"]!);
        var situ = ship["objSS"]!.AsObject();
        Assert.True((bool)situ["bIsBO"]!);
        Assert.True((bool)situ["bBOLocked"]!);
        Assert.Equal("Ceres", (string)situ["boPORShip"]!);
        Assert.Equal(2.6, (double)situ["vPosx"]!);
    }

    [Fact]
    public void Adding_a_part_to_a_residence_still_leaves_the_station_lock_alone()
    {
        var (cat, items, cos, origins, _) = ResidenceFixture();
        var ctx = ResidenceContext(items, cos, origins);
        var doc = Fixtures.Doc(cat,
            new Placement { DefName = "Floor", X = 1, Y = 1, OriginStrID = "a" },
            new Placement { DefName = "Floor", X = 2, Y = 1, OriginStrID = "b" },
            new Placement { DefName = "Floor", X = 8, Y = 6 });   // forces a reframe

        var (ship, report) = SaveEdit.BuildInjectedShip(doc, ctx, cat, NoSpecs);

        Assert.True(report.GridReframed);
        Assert.Equal("BCRS|RES_1", (string)ship["strRegID"]!);
        Assert.True((bool)ship["objSS"]!["bIsBO"]!);
        Assert.Equal(2.6, (double)ship["objSS"]!["vPosx"]!);
    }

    [Fact]
    public void A_residence_that_lost_its_situation_block_aborts_rather_than_writing()
    {
        // The failure this guards is silent otherwise: an unpinned apartment writes fine and only comes apart
        // when the save is loaded, by which point the player's home is adrift.
        var (cat, items, cos, origins, doc) = ResidenceFixture();
        var ctx = ResidenceContext(items, cos, origins, ship => ship.Remove("objSS"));

        var ex = Assert.Throws<InvalidDataException>(() => SaveEdit.BuildInjectedShip(doc, ctx, cat, NoSpecs));
        Assert.Contains("locks it to its station", ex.Message);
    }

    [Fact]
    public void A_residence_that_came_unlocked_from_its_body_orbit_aborts()
    {
        var (cat, items, cos, origins, doc) = ResidenceFixture();
        var ctx = ResidenceContext(items, cos, origins, ship => ship["objSS"]!["bBOLocked"] = false);

        var ex = Assert.Throws<InvalidDataException>(() => SaveEdit.BuildInjectedShip(doc, ctx, cat, NoSpecs));
        Assert.Contains("body orbit", ex.Message);
    }

    [Fact]
    public void An_ordinary_ship_is_not_held_to_the_residence_rules()
    {
        // A vessel has no objSS in this fixture at all and must still write: the guard keys on the piped RegID.
        var (cat, items, cos, origins, doc) = ResidenceFixture();
        var ctx = Context(items, cos, origins);

        var (ship, _) = SaveEdit.BuildInjectedShip(doc, ctx, cat, NoSpecs);

        Assert.Equal("H-ABC", (string)ship["strRegID"]!);
        Assert.Null(ship["objSS"]);
    }

    // ---- condowners that live in the session record ----

    [Fact]
    public void A_ship_whose_condowners_live_in_the_session_record_still_injects()
    {
        // The game keeps one global CO registry and splits it across records on save: the ship the player is
        // standing on gets its own COs, every other ship's go to the session record. So an owned ship the player
        // is away from — which is every apartment, and any second ship — reads back as items with no COs at all,
        // and the inject used to abort on its own CO-per-item invariant before writing anything.
        var (cat, items, cos, origins, doc) = ResidenceFixture();
        var ctx = AwayContext(items, cos, origins);

        var (ship, _) = SaveEdit.BuildInjectedShip(doc, ctx, cat, NoSpecs);

        // the adopted COs are written into the ship record, so the edited ship stands on its own
        Assert.Equal(["a", "b"], CoIds(ship).OrderBy(x => x, StringComparer.Ordinal));
        Assert.Equal(["a", "b"], ItemIds(ship).OrderBy(x => x, StringComparer.Ordinal));
    }

    [Fact]
    public void An_adopted_condowner_is_kept_verbatim_and_a_deleted_one_is_not_written_back()
    {
        var (cat, items, cos, origins, _) = ResidenceFixture();
        cos[0]!["fFuel"] = 41.5;                       // live state that only exists on the session-record CO
        var doc = Fixtures.Doc(cat, new Placement { DefName = "Floor", X = 1, Y = 1, OriginStrID = "a" });   // b gone
        var ctx = AwayContext(items, cos, origins);

        var (ship, report) = SaveEdit.BuildInjectedShip(doc, ctx, cat, NoSpecs);

        Assert.Equal(1, report.Deleted);
        Assert.Equal(["a"], CoIds(ship));
        Assert.Equal(41.5, (double)((JsonArray)ship["aCOs"]!)[0]!["fFuel"]!);
    }

    // ---- the docking record ----

    private const string Primary = "ItmDockSys02Closed";
    private const string Secondary = "ItmDockSys03Closed";

    private static Catalog DockCatalog() => new Fixtures()
        .Floor("Floor")
        .Trig(ProblemScan.DocksysTrigger, reqs: ["IsDockSys", "IsInstalled"])
        .Part(Primary, startingConds: ["IsDockSys", "IsInstalled"])
        .Part(Secondary, startingConds: ["IsDockSys", "IsInstalled", ProblemScan.TypeBCond])
        .Build();

    /// <summary>A ship docked to OKLG by its airlock <c>old</c> and moored to a buoy, the way the game saves it.</summary>
    private static SaveShipContext DockedContext()
    {
        var ctx = Context(
            new JsonArray(Item("a", "Floor", 101, 199), Item("old", Primary, 102, 199)),
            new JsonArray(Co("a", "Floor"), Co("old", Primary)),
            new() { ["a"] = new OriginPart(1, 1, 0, []), ["old"] = new OriginPart(2, 1, 0, []) });
        var ship = ctx.ShipRecord.AsObject();
        ship["aDocked"] = new JsonObject { ["old"] = "OKLG", ["MP|I|m1"] = "BUOY" };
        ship["aDockingPorts"] = new JsonArray("old", "MP|I|m1");
        ship["strPrimaryDockingPortID"] = "old";
        return ctx;
    }

    private static string IdOf(JsonObject ship, string def) =>
        (string)Items(ship).Single(o => (string)o["strName"]! == def)["strID"]!;

    [Fact]
    public void A_hull_swap_while_docked_moves_the_dock_onto_the_new_airlock()
    {
        // The reported case: a design that never came from this ship replaces it while it sits at a station. The
        // old airlock goes, the new one arrives with a fresh strID, and a record still naming the old one leaves
        // the game unable to snap the ship to the station's collar on load.
        var cat = DockCatalog();
        var doc = Fixtures.Doc(cat,
            new Placement { DefName = "Floor", X = 1, Y = 1 },
            new Placement { DefName = Secondary, X = 3, Y = 1 },
            new Placement { DefName = Primary, X = 2, Y = 1 });

        var (ship, report) = SaveEdit.BuildInjectedShip(doc, DockedContext(), cat, NoSpecs);

        var primary = IdOf(ship, Primary);
        var secondary = IdOf(ship, Secondary);
        Assert.DoesNotContain("old", ItemIds(ship));
        var docked = ship["aDocked"]!.AsObject();
        Assert.Equal(new[] { "MP|I|m1", primary }.Order(StringComparer.Ordinal), docked.Select(kv => kv.Key).Order(StringComparer.Ordinal));
        Assert.Equal("OKLG", (string)docked[primary]!);
        Assert.Equal("BUOY", (string)docked["MP|I|m1"]!);
        Assert.Equal([primary, secondary, "MP|I|m1"], ship["aDockingPorts"]!.AsArray().Select(n => (string)n!));
        Assert.Equal(primary, (string)ship["strPrimaryDockingPortID"]!);
        Assert.DoesNotContain(report.Warnings, w => w.StartsWith("Undocked", StringComparison.Ordinal));
    }

    [Fact]
    public void An_edit_that_keeps_the_airlock_writes_the_docking_record_verbatim()
    {
        var cat = DockCatalog();
        var ctx = DockedContext();
        var before = ctx.ShipRecord.DeepClone().AsObject();
        var doc = Fixtures.Doc(cat,
            new Placement { DefName = "Floor", X = 1, Y = 1, OriginStrID = "a" },
            new Placement { DefName = Primary, X = 2, Y = 1, OriginStrID = "old" });

        var (ship, _) = SaveEdit.BuildInjectedShip(doc, ctx, cat, NoSpecs);

        foreach (var key in new[] { "aDocked", "aDockingPorts", "strPrimaryDockingPortID" })
            Assert.True(JsonNode.DeepEquals(before[key], ship[key]), key);
    }

    [Fact]
    public void A_design_with_no_airlock_lets_go_of_the_dock_and_says_so()
    {
        var cat = DockCatalog();
        var doc = Fixtures.Doc(cat, new Placement { DefName = "Floor", X = 1, Y = 1, OriginStrID = "a" });   // airlock gone

        var (ship, report) = SaveEdit.BuildInjectedShip(doc, DockedContext(), cat, NoSpecs);

        Assert.Equal(["MP|I|m1"], ship["aDocked"]!.AsObject().Select(kv => kv.Key));
        Assert.Equal(["MP|I|m1"], ship["aDockingPorts"]!.AsArray().Select(n => (string)n!));
        Assert.Equal("", (string)ship["strPrimaryDockingPortID"]!);
        Assert.Contains(report.Warnings, w => w.StartsWith("Undocked from OKLG", StringComparison.Ordinal));
    }

    /// <summary>The same fixture as <see cref="Context"/>, but with the ship record's <c>aCOs</c> empty and the COs
    /// reached the way the import reaches them when the player is elsewhere: through <c>CosById</c>, named by
    /// <c>RelocatedCoIds</c>.</summary>
    private static SaveShipContext AwayContext(JsonArray items, JsonArray cos, Dictionary<string, OriginPart> origins)
    {
        var ctx = Context(items, new JsonArray(), origins);
        return new SaveShipContext
        {
            Source = ctx.Source, ZipPath = ctx.ZipPath, ShipRecord = ctx.ShipRecord, Origins = ctx.Origins,
            ItemsById = ctx.ItemsById, Epoch = 0,
            CosById = cos.Select(n => n!.AsObject()).ToDictionary(o => (string)o["strID"]!, o => (JsonNode)o),
            SessionEntryName = "Ada.json",
            RelocatedCoIds = [.. cos.Select(n => (string)n!["strID"]!)],
        };
    }
}
