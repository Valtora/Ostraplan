using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ostraplan.Core;

/// <summary>A palette part singled out for Favorites / Recent: its def name plus whether it is a loose ITEMS-tab
/// entry. The same def name can exist as both a buildable part and a loose item, so the <see cref="Loose"/> flag
/// is what disambiguates the two universes when the reference is resolved back to a palette row.</summary>
public sealed class PartRef
{
    [JsonPropertyName("def")] public string Def { get; set; } = "";
    [JsonPropertyName("loose")] public bool Loose { get; set; }

    public PartRef() { }
    public PartRef(string def, bool loose) { Def = def; Loose = loose; }

    public bool Same(string def, bool loose) => Loose == loose && string.Equals(Def, def, StringComparison.Ordinal);
}

/// <summary>
/// The export wizard's last-used settings, so a repeat export is one click.
///
/// <para>These live here rather than in the <c>.oplan</c> on purpose: a design shared with someone else must not
/// carry local folder paths, save-game names or credit amounts. What belongs to the <i>design</i> — its name and
/// in-game identity — stays in <see cref="OplanMeta"/> and travels with it.</para>
/// </summary>
/// <summary>
/// What the Ship Bundle editor should do again next time: where the mod folder goes, and whether Ostrasort is run
/// afterwards. Everything about the pack <i>itself</i> lives in the <c>.oplanmod</c>; only the machine's answers
/// are here.
/// </summary>
public sealed class LastBundleExport
{
    /// <summary>True to stage into the game's Mods folder; false to write to <see cref="Folder"/>.</summary>
    [JsonPropertyName("stagedIntoMods")] public bool StagedIntoMods { get; set; } = true;

    [JsonPropertyName("folder")] public string? Folder { get; set; }
    [JsonPropertyName("registerWithOstrasort")] public bool RegisterWithOstrasort { get; set; }

    /// <summary>The folder the last pack was opened from or saved to, so the file dialogs start somewhere useful.</summary>
    [JsonPropertyName("lastPackDir")] public string? LastPackDir { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class LastExport
{
    /// <summary>"mod", "newShip" or "update". A name rather than an enum so an unknown value from a newer build
    /// degrades to the default instead of throwing.</summary>
    [JsonPropertyName("destination")] public string? Destination { get; set; }

    /// <summary>The condition for a ship written into a save, the only path where baked wear is all the wear the
    /// ship gets.</summary>
    [JsonPropertyName("wearOn")] public bool WearOn { get; set; } = true;
    [JsonPropertyName("wearTarget")] public double WearTarget { get; set; } = WearModel.VanillaUsedCondition;

    /// <summary>The condition for a mod export, kept apart because the game wears a mod's ships itself. New keys
    /// rather than a reuse of <see cref="WearOn"/>, so a worn answer remembered from when the two were shared does not
    /// carry onto mods.</summary>
    [JsonPropertyName("modWearOn")] public bool ModWearOn { get; set; }
    [JsonPropertyName("modWearTarget")] public double ModWearTarget { get; set; } = 1.0;

    /// <summary>Where the last bare ship file was written, so the next one starts there.</summary>
    [JsonPropertyName("shipFilePath")] public string? ShipFilePath { get; set; }

    [JsonPropertyName("modVersion")] public string ModVersion { get; set; } = "1.0.0";
    [JsonPropertyName("brokerPools")] public List<string> BrokerPools { get; set; } = [];
    [JsonPropertyName("brokerWeight")] public double BrokerWeight { get; set; }
    [JsonPropertyName("specialOfferPools")] public List<string> SpecialOfferPools { get; set; } = [];
    [JsonPropertyName("derelictPools")] public List<string> DerelictPools { get; set; } = [];
    [JsonPropertyName("derelictWeight")] public double DerelictWeight { get; set; }
    [JsonPropertyName("noDeliveryRoute")] public bool NoDeliveryRoute { get; set; }
    [JsonPropertyName("startingShip")] public bool StartingShip { get; set; }
    [JsonPropertyName("startingShipExclusive")] public bool StartingShipExclusive { get; set; }
    [JsonPropertyName("startStation")] public string StartStation { get; set; } = "OKLG";
    [JsonPropertyName("stagedIntoMods")] public bool StagedIntoMods { get; set; } = true;
    [JsonPropertyName("registerWithOstrasort")] public bool RegisterWithOstrasort { get; set; }

    [JsonPropertyName("saveName")] public string? SaveName { get; set; }
    [JsonPropertyName("charge")] public bool Charge { get; set; }
    [JsonPropertyName("price")] public double Price { get; set; }

    /// <summary>Where the new-ship destination writes, kept apart from <see cref="InPlace"/> so adding a ship and
    /// editing one remember their own answers. Adding is the more cautious of the two by nature — it is usually a
    /// try-it-and-see — so this defaults off where the edit destination's does too.</summary>
    [JsonPropertyName("addInPlace")] public bool AddInPlace { get; set; }
    [JsonPropertyName("addBackup")] public bool AddBackup { get; set; } = true;

    [JsonPropertyName("inPlace")] public bool InPlace { get; set; }
    [JsonPropertyName("backup")] public bool Backup { get; set; } = true;
    [JsonPropertyName("deduct")] public bool Deduct { get; set; }
    /// <summary>The edit-cost multipliers, one per side of the edit (see <see cref="EditCost"/>). New keys as of
    /// the split in 0.62: a settings file written before it has neither, so both sliders start at their defaults
    /// rather than inheriting the single <c>costMultiplier</c> that used to cover both.</summary>
    [JsonPropertyName("newCostMultiplier")]
    public double NewCostMultiplier { get; set; } = EditCost.DefaultNewMultiplier;

    [JsonPropertyName("movedCostMultiplier")]
    public double MovedCostMultiplier { get; set; } = EditCost.DefaultMovedMultiplier;

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>Ostraplan's own settings (%APPDATA%\Ostraplan\settings.json) - never the game's.</summary>
public sealed class AppSettings
{
    [JsonPropertyName("gameRootOverride")] public string? GameRootOverride { get; set; }
    /// <summary>An explicit Ostranauts Saves folder, for an install that keeps its saves somewhere other than
    /// LocalLow (the game's own <c>strSaveLocation</c> setting). Null = resolve it automatically, which is what
    /// nearly every install wants — see <see cref="GameEnv.SavesDir"/> for the order.</summary>
    [JsonPropertyName("savesDirOverride")] public string? SavesDirOverride { get; set; }
    [JsonPropertyName("theme")] public string Theme { get; set; } = "system";   // "system" | "light" | "dark"
    /// <summary>Ostraplan's own UI scale, 1.0 = 100%. Everything the app draws scales by this: chrome, dialogs,
    /// reports and the canvas. For a high-DPI monitor run at a low Windows scaling factor, where the app's text
    /// would otherwise be tiny. Clamped to <see cref="UiScaling.Min"/>..<see cref="UiScaling.Max"/> at use, so a
    /// hand-edited settings file can't produce an unusable window.</summary>
    [JsonPropertyName("uiScale")] public double UiScale { get; set; } = UiScaling.Default;

    /// <summary>What the plan is drawn on, and the grid markings over it. Null until the user changes it, so a
    /// settings file written before this existed reads as the default backdrop rather than as a missing one. Read
    /// through <see cref="BackdropOrDefault"/>, which also puts a hand-edited file back in range.</summary>
    [JsonPropertyName("backdrop")] public BackdropSettings? Backdrop { get; set; }

    /// <summary>The backdrop to actually draw: whatever is set, clamped, or the default when nothing is.</summary>
    public BackdropSettings BackdropOrDefault() => (Backdrop ?? BackdropSettings.Default).Clamped();

    /// <summary>Where the main window was and how big, as it was last closed (#69). Null until the first close, and
    /// in a settings file written before this existed, both of which open the window where the app always did.
    /// Checked against the desktop as it now is before being used — see <see cref="WindowPlacement.FitTo"/>.</summary>
    [JsonPropertyName("windowPlacement")] public WindowPlacement? WindowPlacement { get; set; }

    /// <summary>How the main window opens, by <see cref="Core.WindowOpenAs"/> name. Stored by name like the surface
    /// and spawner modes, and read through <see cref="Core.WindowPlacement.ParseOpenAs"/>, which puts an
    /// unrecognised value back to the default.</summary>
    [JsonPropertyName("windowOpenAs")] public string? WindowOpenAs { get; set; }

    /// <summary>Width of the parts palette, in logical pixels, as the user last dragged it. Zero means collapsed;
    /// the width to restore to is <see cref="PaletteRestoreWidth"/>, so collapsing does not lose the size.</summary>
    [JsonPropertyName("paletteWidth")] public double PaletteWidth { get; set; } = 330;

    /// <summary>Width of the inspector. Same rules as <see cref="PaletteWidth"/>.</summary>
    [JsonPropertyName("inspectorWidth")] public double InspectorWidth { get; set; } = 270;

    /// <summary>The width the palette springs back to when it is un-collapsed. Kept apart from
    /// <see cref="PaletteWidth"/> so a design closed while collapsed still reopens at the size it was dragged to,
    /// rather than at whatever default the app happens to ship.</summary>
    [JsonPropertyName("paletteRestoreWidth")] public double PaletteRestoreWidth { get; set; } = 330;

    /// <summary>The inspector's equivalent of <see cref="PaletteRestoreWidth"/>.</summary>
    [JsonPropertyName("inspectorRestoreWidth")] public double InspectorRestoreWidth { get; set; } = 270;
    [JsonPropertyName("recentFiles")] public List<string> RecentFiles { get; set; } = [];
    [JsonPropertyName("exportAuthor")] public string? ExportAuthor { get; set; }
    [JsonPropertyName("lastExportDir")] public string? LastExportDir { get; set; }
    /// <summary>The export wizard's remembered settings. Null until the first export; an older build ignores it.
    /// <see cref="ExportAuthor"/> and <see cref="LastExportDir"/> keep their own keys, so no settings file written
    /// before the wizard needs migrating.</summary>
    [JsonPropertyName("lastExport")] public LastExport? LastExport { get; set; }
    [JsonPropertyName("installPromptDismissed")] public bool InstallPromptDismissed { get; set; }
    [JsonPropertyName("ostrasortPath")] public string? OstrasortPath { get; set; }
    /// <summary>Let modded parts be placed where Ostraplan's core-game placement law says they don't fit (they are
    /// still flagged as warnings). Core parts stay hard-blocked. Off by default — the Law is authoritative for core.</summary>
    [JsonPropertyName("allowModdedOverrides")] public bool AllowModdedOverrides { get; set; }
    /// <summary>Place any part where the placement law says it doesn't fit, core parts included, and let
    /// <c>ProblemScan</c> report it afterwards. This is the deliberate escape hatch for a build the sweep cannot
    /// find an order for: a rack under an overhead bin, or one that needs temporary flooring taken up again
    /// (#67). Off by default. It is remembered between sessions, and the status bar says so in red the whole time
    /// it is on, because a law bypass nobody can see is how an unbuildable ship gets designed by accident.</summary>
    [JsonPropertyName("forcePlace")] public bool ForcePlace { get; set; }
    /// <summary>Draw the nav console's modules with the game's own panel art in the arrange window (read out of
    /// the install's <c>resources.assets</c>, see <c>NavModArt</c>) rather than as flat labelled panels. On by
    /// default; the flat panels are what the window falls back to when the art cannot be read either way.</summary>
    [JsonPropertyName("navModuleArt")] public bool NavModuleArt { get; set; } = true;
    /// <summary>Show each toolbar icon's name beside it. Off by default: the icons alone keep the toolbar on one row
    /// at more window sizes, and every one names itself in its tooltip.</summary>
    [JsonPropertyName("toolbarLabels")] public bool ToolbarLabels { get; set; }
    /// <summary>Light Viz exterior daylight: the parallax location whose sun lights shine on the design (a name
    /// from <c>data/parallax</c>), or empty/null for no sun. The overlay renders game-exact, so there are no
    /// brightness/dimming tuners any more — only the sun location + angle persist.</summary>
    [JsonPropertyName("lightSunParallax")] public string? LightSunParallax { get; set; }
    /// <summary>Light Viz sun-constellation rotation in degrees (the game's world rotation of its far sun
    /// transform). Meaningful only when <see cref="LightSunParallax"/> is set.</summary>
    [JsonPropertyName("lightSunAngle")] public double LightSunAngle { get; set; }
    /// <summary>Surfaces mode: how strongly the non-deck layers (fixtures, conduits, loose items) are ghosted while
    /// the deck is being painted. 0 hides them outright, 1 leaves them at full strength. Default 0.15 — enough to
    /// keep the reactor and the beds as landmarks to paint around without their reading as the subject.</summary>
    [JsonPropertyName("surfaceGhostOpacity")] public double SurfaceGhostOpacity { get; set; } = 0.15;
    /// <summary>Surfaces mode: what a stroke may do to a tile — <c>Replace</c> (re-skin only, the default),
    /// <c>ReplaceAndFill</c>, or <c>Fill</c>. Stored by name; an unrecognised value falls back to the default.</summary>
    [JsonPropertyName("surfacePaintMode")] public string? SurfacePaintMode { get; set; }
    // "surfaceFocus" (the Surfaces bar's SHOW row) was retired in #79 in favour of the Layers panel. A settings file
    // that still carries it loads fine: unknown keys are ignored.
    /// <summary>WalkViz: count tiles that are not part of the ship as walkable, joining zones that only connect by
    /// an EVA route over the hull. The game does count them (<c>Tile.IsWalkable</c> needs no floor), but left on,
    /// almost every design reads as one zone — so this is off by default and the overlay shows interior routes.</summary>
    [JsonPropertyName("walkIncludeExterior")] public bool WalkIncludeExterior { get; set; }
    /// <summary>WalkViz: treat painted Forbid zones as impassable. The game's test is per crew member (a zone
    /// matches a PersonSpec), so this is the "for a crew member the zone binds" reading. On by default.</summary>
    [JsonPropertyName("walkRespectForbidZones")] public bool WalkRespectForbidZones { get; set; } = true;
    /// <summary>Import: bring each container's contents in as cargo. On by default — a ship's contents going
    /// missing because of which menu item was used is what this setting exists to end. Ignored by "your ship, for
    /// editing", which always keeps them (see <see cref="ImportOptions"/>).</summary>
    [JsonPropertyName("importContainerContents")] public bool ImportContainerContents { get; set; } = true;
    /// <summary>Import: bring items lying loose on the deck in as loose objects. On by default.</summary>
    [JsonPropertyName("importLooseItems")] public bool ImportLooseItems { get; set; } = true;
    /// <summary>Import: bring the ship's loot spawners in with their panels. On by default, and separate from
    /// <see cref="ImportLooseItems"/> since #65 — a spawner is an editor object that stands for cargo rather than
    /// cargo itself, and the two used to ride on one checkbox.</summary>
    [JsonPropertyName("importSpawners")] public bool ImportSpawners { get; set; } = true;
    /// <summary>Import ▸ From a ship file: the folder the last ship file was picked from, where the next pick opens.</summary>
    [JsonPropertyName("lastShipFileImportDir")] public string? LastShipFileImportDir { get; set; }
    /// <summary>Spawners view: draw loot spawners on the plan at all. On by default. Off is for editing the ship
    /// itself without the editor objects in the way, which is what #68 asked for first.</summary>
    [JsonPropertyName("showSpawners")] public bool ShowSpawners { get; set; } = true;
    /// <summary>Layers panel: the layers hidden and the layers locked, by <see cref="PlanLayer"/> name. Remembered
    /// between sessions like Force place, with a marker in the status bar while any are off, rather than reset on
    /// launch. The Spawners layer's eye is <see cref="ShowSpawners"/>, which predates the panel, so it is not
    /// listed in <see cref="HiddenLayers"/>.</summary>
    [JsonPropertyName("hiddenLayers")] public List<string> HiddenLayers { get; set; } = [];
    [JsonPropertyName("lockedLayers")] public List<string> LockedLayers { get; set; } = [];
    /// <summary>Layers panel folded down to its header.</summary>
    [JsonPropertyName("layersPanelCollapsed")] public bool LayersPanelCollapsed { get; set; }
    /// <summary>Spawners view: when to draw the scatter square, by <see cref="SpawnerScatterWhen"/> name. Stored
    /// by name like the surface focus, so an unknown value from a newer build reads as the default rather than as
    /// whatever integer happens to land in range.</summary>
    [JsonPropertyName("spawnerScatterWhen")] public string? SpawnerScatterWhen { get; set; }
    /// <summary>Spawners view: how to draw it, by <see cref="SpawnerScatterStyle"/> name.</summary>
    [JsonPropertyName("spawnerScatterStyle")] public string? SpawnerScatterStyle { get; set; }
    /// <summary>Flight Dynamics: the body last flown at, by <c>strName</c>. Null until the report is first used,
    /// and ignored if the body is no longer in the loaded data (a mod was removed).</summary>
    [JsonPropertyName("flightBody")] public string? FlightBody { get; set; }
    /// <summary>Flight Dynamics: altitude above the surface, km. Clamped to the body's authored ceiling at use.</summary>
    [JsonPropertyName("flightAltitudeKm")] public double FlightAltitudeKm { get; set; } = 50;
    /// <summary>Flight Dynamics: airspeed relative to the air, m/s.</summary>
    [JsonPropertyName("flightAirspeed")] public double FlightAirspeed { get; set; } = 100;
    /// <summary>Flight Dynamics: angle of attack, degrees (0 nose-on, 90 broadside).</summary>
    [JsonPropertyName("flightAoA")] public double FlightAngleOfAttack { get; set; }
    /// <summary>Flight Dynamics: the ship's facing against the local horizontal, degrees.</summary>
    [JsonPropertyName("flightAttitude")] public double FlightAttitude { get; set; }
    /// <summary>Flight Dynamics: is the "what these numbers mean" block open? Shut by default. It reads once and
    /// is in the way afterwards, which is the same bargain the container view's "how to use" makes.</summary>
    [JsonPropertyName("flightShowHelp")] public bool FlightShowHelp { get; set; }
    /// <summary>Take a rotating snapshot of the open design every <see cref="AutoSaveMinutes"/> minutes (see
    /// <see cref="AutoSaveStore"/>). Opt-in: off until the user turns it on, since it writes to disk on a timer.
    /// A snapshot never touches the user's own .oplan — Ctrl+S stays the only thing that writes it.</summary>
    [JsonPropertyName("autoSave")] public bool AutoSave { get; set; }
    /// <summary>Minutes between auto-save snapshots. Clamped to
    /// <see cref="AutoSaveStore.MinIntervalMinutes"/>..<see cref="AutoSaveStore.MaxIntervalMinutes"/> at use, so a
    /// hand-edited settings file can't produce a zero-interval timer.</summary>
    [JsonPropertyName("autoSaveMinutes")] public int AutoSaveMinutes { get; set; } = AutoSaveStore.DefaultIntervalMinutes;
    /// <summary>How many snapshots each design keeps; older ones rotate out. Clamped like
    /// <see cref="AutoSaveMinutes"/>.</summary>
    [JsonPropertyName("autoSaveKeep")] public int AutoSaveKeep { get; set; } = AutoSaveStore.DefaultKeep;
    /// <summary>Reopen the designs that were open when the app last closed (#73). On by default: a design with no
    /// unsaved changes is exactly its file, so reopening it can lose nothing, and closing still resolves every unsaved
    /// change first unless <see cref="CloseWithUnsaved"/> says otherwise.</summary>
    [JsonPropertyName("restoreTabs")] public bool RestoreTabs { get; set; } = true;
    /// <summary>Keep a backup of the unsaved changes in every open design, untitled ones included, in the session
    /// store (see <see cref="SessionStore"/>), for recovery after a run that does not close properly. On by default,
    /// unlike <see cref="AutoSave"/>: crash protection nobody has switched on protects nobody, and a backup is written
    /// only for a design that has changed since its last one, never to the design's own file.</summary>
    [JsonPropertyName("sessionBackup")] public bool SessionBackup { get; set; } = true;
    /// <summary>Seconds between backups. Clamped to
    /// <see cref="SessionStore.MinBackupSeconds"/>..<see cref="SessionStore.MaxBackupSeconds"/> at use.</summary>
    [JsonPropertyName("sessionBackupSeconds")] public int SessionBackupSeconds { get; set; } = SessionStore.DefaultBackupSeconds;
    /// <summary>What closing does with unsaved changes, by <see cref="SessionCloseMode"/> name. Read through
    /// <see cref="SessionStore.ParseCloseMode"/>, which reads anything unrecognised as <c>Ask</c>. Only meaningful
    /// while <see cref="SessionBackup"/> is on: with nothing to keep the changes in, closing always asks.</summary>
    [JsonPropertyName("closeWithUnsaved")] public string? CloseWithUnsaved { get; set; }
    /// <summary>Parts the user pinned for quick access (the palette's ★ tab's Favorites group), in pin order.</summary>
    [JsonPropertyName("favorites")] public List<PartRef> Favorites { get; set; } = [];
    /// <summary>The most-recently-placed parts, newest first, capped at <see cref="RecentCap"/> (the ★ tab's Recent group).</summary>
    [JsonPropertyName("recentParts")] public List<PartRef> RecentParts { get; set; } = [];
    /// <summary>The app version that last ran. Compared against the running one to notice an update and show its
    /// release notes once (see <see cref="ReleaseNotes"/>). Null on a fresh install and in a settings file written
    /// before this existed, which both count as "nothing to compare against" — the version is recorded and no
    /// notes are shown, so nobody is handed a wall of changelog for a version they never ran.</summary>
    [JsonPropertyName("lastRunVersion")] public string? LastRunVersion { get; set; }

    /// <summary>Where the Ship Bundle editor writes to, and what it does afterwards. Kept here rather than in the
    /// <c>.oplanmod</c> for the same reason the single-ship export's target is: a pack you share must carry no
    /// folder of yours. Separate from <see cref="LastExport"/> because a pack and a single design are two habits.</summary>
    [JsonPropertyName("bundleExport")] public LastBundleExport? BundleExport { get; set; }

    private TipSettings _tips = new();

    /// <summary>Tips (#39): whether and when they show, which the user turned off, and which they have seen. Never
    /// null: a settings file written before tips existed, or one with the key nulled by hand, reads as the defaults,
    /// which is tips on.</summary>
    [JsonPropertyName("tips")]
    public TipSettings Tips
    {
        get => _tips;
        set => _tips = value ?? new TipSettings();
    }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }

    /// <summary>How many parts the Recent list keeps (the issue asked for "the last 5 or so").</summary>
    public const int RecentCap = 8;

    public bool IsFavorite(string def, bool loose) => Favorites.Any(f => f.Same(def, loose));

    /// <summary>Toggle a part's favorite state. Returns the new state (true = now a favorite). Caller persists.</summary>
    public bool ToggleFavorite(string def, bool loose)
    {
        var existing = Favorites.FirstOrDefault(f => f.Same(def, loose));
        if (existing is not null) { Favorites.Remove(existing); return false; }
        Favorites.Add(new PartRef(def, loose));
        return true;
    }

    /// <summary>Record a part as just-used: move (or insert) it at the front of Recent, drop any duplicate, and cap
    /// the length. Returns true when the list actually changed — a repeat of the current front is a no-op, so a
    /// multi-tile paint stroke of the same part doesn't churn the list or the settings file. Caller persists.</summary>
    public bool PushRecent(string def, bool loose)
    {
        if (RecentParts.Count > 0 && RecentParts[0].Same(def, loose)) return false;
        RecentParts.RemoveAll(r => r.Same(def, loose));
        RecentParts.Insert(0, new PartRef(def, loose));
        if (RecentParts.Count > RecentCap) RecentParts.RemoveRange(RecentCap, RecentParts.Count - RecentCap);
        return true;
    }

    public static string Dir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Ostraplan");

    private static string FilePath => Path.Combine(Dir, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch { /* corrupt settings are replaced on next save */ }
        return new AppSettings();
    }

    public void Save()
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }

    public void Touch(string file)
    {
        RecentFiles.Remove(file);
        RecentFiles.Insert(0, file);
        if (RecentFiles.Count > 10) RecentFiles.RemoveRange(10, RecentFiles.Count - 10);
    }
}
