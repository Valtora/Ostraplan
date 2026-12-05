using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Ostraplan.App.Wizard;
using Ostraplan.Core;

namespace Ostraplan.App;

public partial class MainWindow : Window
{
    private readonly AppSettings _settings = AppSettings.Load();
    private SettingsDialog? _settingsDialog;   // the open Settings window, so a folder change can refresh what it shows
    // Velopack self-update. Null for a copy the installer doesn't manage (dev / dotnet-run /
    // bare exe) — the update affordance simply never appears there. A downloaded, ready-to-apply
    // update is parked in _pendingUpdate until the user clicks Restart (see CheckForUpdateAsync).
    private readonly VeloUpdate? _updater = VeloUpdate.Create();
    private Velopack.UpdateInfo? _pendingUpdate;
    private GameEnv? _env;
    private DataIndex? _index;
    private Catalog? _catalog;
    private SpriteCache? _sprites;   // shared with the canvas; also feeds the inventory viewer
    /// <summary>The nav modules' art, read off-thread after the game data lands (null until then). The problem
    /// half is set when the read could not proceed, and is what the activity log records.</summary>
    private Task<(NavModArtCache? Art, string? Problem)>? _navArt;
    private BackdropBrushes? _backdrops;   // built once the sprites exist; caches each composited locale (#43)
    private List<PartVM> _allParts = [];
    private readonly List<ListBox> _paletteLists = [];
    // The ★ quick-access tab: Favorites (top) + Recent (below), each its own list wired into _paletteLists so
    // selection-sync and arming treat them like any other palette list. Headers/empty-state toggle in RefreshQuickLists.
    private ListBox? _favList, _recentList;
    private TextBlock? _favHeader, _recentHeader, _quickEmpty;
    private bool _syncingPalette;
    private IReadOnlyList<RoomSpecDef>? _roomSpecs;   // lazily loaded once for the Ship Rating / Diagnostics analyses
    private bool _analysing;                          // one gate for both on-demand analyses (each freezes the live doc)
    private FreezeGate _freeze = null!;               // raised while an off-thread read of the LIVE _doc is in flight — see FreezeDoc
    // The clipboard is deliberately app-wide rather than per document: copying in one tab and pasting into another
    // is most of the reason for having more than one open (the container renames on discussion #33 are the case
    // that asked for it).
    // Detached prototypes: real Placement/LooseObject objects that belong to no document, each sitting at its
    // offset from the selection's top-left. Every paste copies them again (Placement.CopyAt), so two pastes share
    // no identity with each other or with what was copied.
    private List<Placement> _clip = [];
    // the loose half of the same copy, relative to the same top-left: a copied room brings the clutter on its deck
    private List<LooseObject> _clipLoose = [];
    // The copied selection's original top-left. Only a last resort for a paste: the canvas answers where the cursor
    // is, and this stands in for the one case it cannot, a canvas that has not been laid out yet.
    private (int X, int Y) _clipOrigin;
    private readonly DispatcherTimer _scanTimer;      // debounces the (now off-thread) problem scan
    private CancellationTokenSource? _scanCts;        // cancels a superseded scan
    private readonly DispatcherTimer _autoSaveTimer;  // opt-in rotating snapshots of the open designs (see RunAutoSave)
    private bool _autoSaveWarned;                     // a failing auto-save says so once, then only logs — see RunAutoSave
    private readonly DispatcherTimer _backupTimer;    // the unsaved-changes backup of every open design (#73, RunSessionBackup)
    private IDisposable? _sessionLock;                // held while this window owns the session store; null otherwise
    private bool _restoringSession;                   // the open designs are not recorded while they are being reopened
    private string? _lastManifest;                    // the manifest as last written, so an unchanged one is not rewritten
    private bool _backupWarned;                       // a failing backup says so once per run, then only logs
    private readonly List<SessionTab> _unrestored = [];   // backups that would not load at launch, kept in the manifest

    // ---- the open documents ----

    /// <summary>Every open design, in tab order. Never empty once the window is constructed: closing the last tab
    /// is refused rather than leaving the editor with nothing in it.</summary>
    private readonly List<DocumentSession> _sessions = [];

    /// <summary>The design the chrome is pointed at. Assigned by <see cref="ActivateSession"/>, whose first call is
    /// in the constructor, before anything below can be read.</summary>
    private DocumentSession _active = null!;

    // Read-only views of the two above, and the tab-management methods below, are internal rather than private so
    // the tab bookkeeping can be tested on the real window (see MainWindowTabsTests). Nothing outside the tests uses
    // them, and neither exposes anything a caller could set.
    internal IReadOnlyList<DocumentSession> OpenSessions => _sessions;
    internal DocumentSession ActiveSession => _active;

    // The per-document state, forwarded to the active session. These were plain fields before tabs, read and
    // written from several hundred places in this file; keeping their names and shapes is what let a second
    // document arrive without touching any of those call sites. See DocumentSession for what lives where.
    private ShipCanvas Board => _active.Board;
    private CommandStack _stack => _active.Stack;
    private ShipDocument? _doc { get => _active.Doc; set => _active.Doc = value; }
    private OplanMeta _meta { get => _active.Meta; set => _active.Meta = value; }
    private SaveShipContext? _saveContext { get => _active.SaveContext; set => _active.SaveContext = value; }
    private bool _stateDirty { get => _active.StateDirty; set => _active.StateDirty = value; }
    private IReadOnlyList<OplanPart> _unresolvedParts { get => _active.UnresolvedParts; set => _active.UnresolvedParts = value; }
    private List<Problem> _lastProblems { get => _active.LastProblems; set => _active.LastProblems = value; }
    private RatingReportWindow? _ratingReport { get => _active.RatingReport; set => _active.RatingReport = value; }
    private DiagnosticsWindow? _diagnosticsReport { get => _active.DiagnosticsReport; set => _active.DiagnosticsReport = value; }
    private FlightWindow? _flightReport { get => _active.FlightReport; set => _active.FlightReport = value; }


    public MainWindow()
    {
        InitializeComponent();

        AuditLog.Session(AppVersion);   // open a new section in the on-disk activity trail

        // The whole editing surface goes dead while an engine reads the live document off-thread (FreezeDoc). An open
        // report window is an edit route too now that it is modeless — its dead-weight box writes to the live
        // document — so it goes dead with the rest of them rather than being left as the one way in. Every open
        // design's reports, not just the analysed one's: the freeze disables the chrome for all of them at once.
        _freeze = new FreezeGate(frozen =>
        {
            Chrome.IsEnabled = !frozen;
            foreach (var s in _sessions)
            {
                if (s.RatingReport is not null) s.RatingReport.IsEnabled = !frozen;
                if (s.DiagnosticsReport is not null) s.DiagnosticsReport.IsEnabled = !frozen;
                if (s.Manifest is not null) s.Manifest.IsEnabled = !frozen;
            }
        });

        _scanTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _scanTimer.Tick += (_, _) => RunScan();

        _autoSaveTimer = new DispatcherTimer();
        _autoSaveTimer.Tick += (_, _) => RunAutoSave();
        RestartAutoSaveTimer();   // off unless the user has opted in

        // Started once the session store is taken (RestoreSession), because a window that does not own it has no
        // business writing into it.
        _backupTimer = new DispatcherTimer();
        _backupTimer.Tick += (_, _) => RunSessionBackup();

        RestoreWindowPlacement();   // the size, position and maximised state the window was last closed at (#69)
        RestorePaneWidths();   // the palette / inspector widths the user last dragged, and whether either is hidden
        ApplyToolbarLabels();   // names beside the toolbar's icons, if Settings asks for them
        BuildLayersPanel();     // the eye and padlock rows; SyncLayersChrome fills their state once a design is up
        BuildToolStrip();       // the tool strip's names and keys; SyncToolStrip lights the tool in use

        // The tab the app opens on, built last because activating it touches the timers and the freeze gate above.
        // Its document arrives with the game data (LoadDataAsync); the session has to exist before that, because
        // every piece of per-document state below is read through it. ActivateSession seeds the toolbar highlights.
        ActivateSession(CreateSession());
        WireTipCard();

        PreviewKeyDown += OnPreviewKeyDown;
        PreviewKeyUp += OnPreviewKeyUp;
        // A key-up we never receive must not leave a view drifting: it goes to another app once the window is
        // deactivated, and to a menu or popup once one of those has the keyboard (#79).
        Deactivated += (_, _) => ReleaseHeldKeys();
        IsKeyboardFocusWithinChanged += (_, e) => { if (e.NewValue is false) ReleaseHeldKeys(); };
        Loaded += async (_, _) => await LoadDataAsync();
        Closing += (_, e) =>
        {
            if (!ConfirmClose()) e.Cancel = true;
            else { CaptureWindowPlacement(); _settings.Save(); EndSession(); }
        };
        // Maximising or restoring the window records it there and then, so a session that ends in a crash or a
        // power cut still reopens the way this one looked rather than the way the one before it ended (#69). Only
        // the state changes are worth a write: a drag would otherwise write settings.json on every pixel, which is
        // the same reason the pane splitters persist on DragCompleted rather than on move.
        StateChanged += (_, _) => { if (CaptureWindowPlacement()) _settings.Save(); };
    }

    // ---- the window's own geometry (#69) ----

    /// <summary>
    /// Open the window where it was last closed, at the size it was, and maximised if it was — or maximised
    /// regardless, when that is what Settings ▸ Open as says.
    ///
    /// <para>Called from the constructor rather than from <see cref="FrameworkElement.Loaded"/>, because by Loaded
    /// the window has already been shown at its declared size and centred on the screen: restoring there is a
    /// visible jump. The geometry is checked against the desktop as it now is first
    /// (<see cref="WindowPlacement.FitTo"/>), so a monitor that has gone away since cannot open the window off the
    /// edge of everything.</para>
    ///
    /// <para>A restored size is a real one and must not be scaled again, hence <see cref="UiScale.KeepSize"/>: the
    /// stored figure was already measured with the UI scale applied. The <b>maximised</b> decision is made whether
    /// or not the geometry was usable, since it needs no coordinates of its own; what it costs is the restore-down
    /// size, which falls back to the size declared in XAML.</para>
    /// </summary>
    private void RestoreWindowPlacement()
    {
        var stored = _settings.WindowPlacement;
        if (stored?.FitTo(
                SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight) is { } fit)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = fit.Left;
            Top = fit.Top;
            Width = fit.Width;
            Height = fit.Height;
            UiScale.KeepSize(this);
        }

        var openAs = WindowPlacement.ParseOpenAs(_settings.WindowOpenAs);
        if (openAs == WindowOpenAs.Maximised || (openAs == WindowOpenAs.Last && stored?.Maximised == true))
            WindowState = WindowState.Maximized;
    }

    /// <summary>
    /// Record where the window is and how big, for the next launch. Returns true when something was recorded, which
    /// is what tells the caller whether the settings file is worth writing.
    ///
    /// <para><see cref="Window.RestoreBounds"/> rather than the live size, because those are the same thing while
    /// the window is Normal and the <i>restore-down</i> bounds while it is maximised — which is the pair worth
    /// keeping, since a maximised window's own size is just the screen's. A window that has never been shown has
    /// no bounds at all (its Left and Top are <see cref="double.NaN"/>), and a minimised one's are not worth
    /// keeping either: both leave the last good placement in place rather than overwriting it with nothing.</para>
    /// </summary>
    private bool CaptureWindowPlacement()
    {
        if (WindowState == WindowState.Minimized) return false;

        var bounds = RestoreBounds;
        if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0) return false;
        if (!double.IsFinite(bounds.Left) || !double.IsFinite(bounds.Top)) return false;

        _settings.WindowPlacement = new WindowPlacement
        {
            Left = bounds.Left,
            Top = bounds.Top,
            Width = bounds.Width,
            Height = bounds.Height,
            Maximised = WindowState == WindowState.Maximized,
        };
        return true;
    }

    /// <summary>Settings ▸ Open as: whether the window opens at the geometry it was closed at or maximised every
    /// time. It reads at launch, so a change here shows up next time — which is what the note in the dialog says.
    /// The geometry itself is remembered either way.</summary>
    private void SetWindowOpenAs(WindowOpenAs openAs)
    {
        _settings.WindowOpenAs = openAs.ToString();
        _settings.Save();
        AuditLog.Setting("Open as", openAs == WindowOpenAs.Maximised ? "maximised" : "last size and position");
    }

    // ---- document tabs ----

    /// <summary>
    /// Build a session and its canvas, and add both to the window. The canvas starts hidden: <see cref="ActivateSession"/>
    /// is what puts one on screen, and it is the only thing that should.
    ///
    /// <para>All of the canvas wiring lives here rather than in the constructor because there is a canvas per open
    /// design now. Every handler is written against <paramref name="board"/> rather than the <see cref="Board"/>
    /// shim, which for input events amounts to the same canvas (a hidden one is not hit-testable, so only the
    /// active one raises them) but says plainly which canvas it means.</para>
    /// </summary>
    internal DocumentSession CreateSession()
    {
        var board = new ShipCanvas
        {
            Visibility = Visibility.Hidden,
            Sprites = _sprites,   // null until the game data lands; LoadDataAsync fills the startup session's in
            // restore the "allow modded parts to break the law" toggle (default off)
            AllowModdedOverrides = _settings.AllowModdedOverrides,
            // …and the harder one, which lifts the law for every part. Remembered like the above, and announced
            // in the status bar the whole time it is on so it is never in force unnoticed (#67).
            ForcePlace = _settings.ForcePlace,
            // Surfaces mode's persisted preferences. Both are visible in the Surfaces bar whenever the mode is on,
            // so a remembered choice explains itself rather than turning up as a brush that won't paint.
            SurfaceGhostOpacity = _settings.SurfaceGhostOpacity,
        };
        if (Enum.TryParse<SurfacePaintMode>(_settings.SurfacePaintMode, out var paintMode)) board.SetPaintMode(paintMode);
        // The spawners view (#68). App-wide like the backdrop rather than per design: it is about the person
        // looking at the plan, so a design handed to somebody else opens on their own preference.
        board.SetLayers(SavedLayers());
        board.SetSpawnerView(
            Enum.TryParse<SpawnerScatterWhen>(_settings.SpawnerScatterWhen, out var scatterWhen)
                ? scatterWhen : SpawnerScatterWhen.Selected,
            Enum.TryParse<SpawnerScatterStyle>(_settings.SpawnerScatterStyle, out var scatterStyle)
                ? scatterStyle : SpawnerScatterStyle.Box);

        board.StrokeCommitted += OnStrokeCommitted;
        board.MoveRequested += OnMoveRequested;
        board.PosesRequested += OnPosesRequested;
        board.SelectionChanged += UpdateInspector;
        board.LooseSelectionChanged += UpdateInspector;
        board.HoverChanged += cell => TxtCell.Text = cell is { } c ? $"tile {c.X}, {c.Y}" : "—";
        board.SelectionSizeChanged += size => TxtSel.Text = size is { } s ? $"{s.W} × {s.H} tiles" : "";
        board.ViewChanged += UpdateZoomText;
        board.Disarmed += ClearPaletteSelection;
        board.ContextMenuRequested += OnContextMenuRequested;
        board.BrushPicked += OnArmFromTile;   // Alt+LMB eyedropper
        board.ArmedChanged += () => { RevealBrushLayer(board); UpdateBrushText(); UpdateSurfaceBar(); SyncToolStrip(); };   // slot A is whatever is in hand, however it got there
        board.ToolChanged += SyncToolStrip;             // the tool strip's hand or pick was picked up or put down
        board.LooseContextMenuRequested += OnLooseContextMenuRequested;
        board.BandFilterRequested += OnBandFilterRequested;
        board.GhostReasonChanged += status => TxtGhost.Text =
            status is { } s ? (s.Advisory ? "⚠ places, but " : s.WillPlace ? "⚠ placing against the rules: " : "⛔ can't place here: ") + s.Reason
            : board.AirSelection.Count > 0 ? AirHint(board.AirSelection.Count)
            : "";
        board.AirSelectionChanged += n => TxtGhost.Text = n > 0 ? AirHint(n) : "";
        board.ZoneStrokeCommitted += OnZoneStrokeCommitted;
        board.ShowZonesChanged += OnShowZonesChanged;   // refresh the toolbar toggle highlight
        board.ShowPowerChanged += OnShowPowerChanged;   // (re)compute the overlay off-thread when toggled on
        board.ShowRoomsChanged += OnShowRoomsChanged;   // same for the room certification
        board.ShowLightChanged += OnShowLightChanged;   // same for the interior-lighting flood
        board.ShowWalkChanged += OnShowWalkChanged;     // same for the crew-access analysis
        board.ShowAccessChanged += OnShowAccessChanged; // the same analysis, read one part at a time
        board.ShowWireChanged += SyncViewToggles;       // keep the toolbar's WireViz button in step
        board.ShowSpawnersChanged += SyncViewToggles;   // and the Spawners button
        board.LayersChanged += SyncLayersChrome;        // the Layers panel rows and the status-bar marker
        board.EraseModeChanged += SyncViewToggles;      // the Erase button
        board.EraseRequested += OnEraseRequested;       // an erase stroke finished: delete what it claimed
        board.WirePickChanged += OnWirePickChanged;     // swap the status hint while a wiring pick runs
        board.SurfaceModeChanged += OnSurfaceModeChanged;   // show/hide the Surfaces bar and swap the status hint
        board.SymmetryChanged += SyncViewToggles;          // M and the axis drag both land on the toolbar button
        board.LinkToggleRequested += OnLinkToggleRequested;   // connect/disconnect two devices via the command stack
        board.ActiveZoneChanged += UpdateZones;   // reflect which zone (if any) is being painted
        board.ActiveZoneChanged += SyncToolStrip;  // painting a zone is a click the strip has no button for
        board.EditRefused += OnEditRefused;        // a locked design (#74) says why the click did nothing

        var session = new DocumentSession { Board = board, UntitledSlot = FreeUntitledSlot() };
        session.Stack.StateChanged += () =>   // before RefreshChrome, which records the session
        {
            session.Revision++;
            // Undone back to clean: the design is its file again, so its backup goes now rather than at the next
            // tick, where a crash in between would bring the undone edits back as unsaved changes.
            if (!session.Dirty) DropBackup(session);
        };
        session.Stack.StateChanged += RefreshChrome;
        session.Stack.Refused += OnEditRefused;   // the backstop behind a locked tab caught an edit (#74)
        // Audit every edit/undo/redo, resolving each part's friendly name so the trail records what/where
        // ("Place Nav Station @(12,7)") rather than a context-free "Place" — the detail a bug report needs.
        session.Stack.Applied += (cmd, action) => AuditLog.Command(action, cmd, DefFriendlyName);

        _sessions.Add(session);
        CanvasHost.Children.Add(board);
        ApplyBackdrop();   // a new tab starts on the same backdrop as every other one (#43)
        return session;
    }

    /// <summary>The lowest untitled auto-save bucket no open design is using. See <see cref="AutoSaveStore.KeyFor"/>
    /// for why an untitled design needs one at all.</summary>
    private int FreeUntitledSlot()
    {
        // A design that has been saved somewhere keys on its path instead, so it is not holding a slot any more.
        for (var slot = 0; ; slot++)
            if (_sessions.All(s => s.Doc?.FilePath is not null || s.UntitledSlot != slot)) return slot;
    }

    /// <summary>
    /// Point the whole window at <paramref name="session"/>: show its canvas, hide the one that was up, and refill
    /// every piece of shared chrome from it. Clicking the tab that is already active falls through to a strip
    /// refresh, which is what puts the toggle back down after WPF's own click toggled it up.
    /// </summary>
    internal void ActivateSession(DocumentSession session)
    {
        if (ReferenceEquals(_active, session)) { RefreshDocTabs(); return; }

        // Hidden rather than Collapsed: a background tab keeps being measured and arranged, so its zoom and pan stay
        // meaningful and it is ready to draw the instant it comes back. WPF skips rendering it either way.
        // Its held pan keys go with it. The key-up for a key held across the switch reaches the new tab's canvas,
        // so the old one went on panning out of sight and was still moving when you came back to it (#79).
        if (_active is not null)
        {
            _active.Board.ClearPanKeys();
            _active.Board.Visibility = Visibility.Hidden;
        }
        _active = session;
        session.Board.Visibility = Visibility.Visible;
        TxtCell.Text = "—";   // the tile readout belonged to the canvas the cursor was over, which is no longer this one
        HideHistoryNote();    // and the undo line to the design that was on screen

        SyncViewToggles();
        SyncLayersChrome();
        UpdateSurfaceBar();
        UpdateBrushText();
        RefreshDocTabs();
        if (_catalog is null) return;   // still loading: LoadDataAsync fills the rest in once there is a document

        UpdateZoomText();
        UpdateZones();
        UpdateInspector();
        UpdateProblems(session.LastProblems);
        RefreshChrome();
        ScheduleScan();   // this design's problems, recomputed rather than trusted from whenever it was last up
        session.Board.Focus();
    }

    /// <summary>
    /// Start the next design in a tab of its own, unless the active tab is an untouched blank — the one the app
    /// opens on, and the one File ▸ New leaves behind. Reusing that is what stops an empty "Untitled ship" tab
    /// accumulating beside every design the user actually opens.
    /// </summary>
    private void BeginDocumentInNewTab()
    {
        if (_active is { IsBlank: true, StateDirty: false } blank && !blank.Stack.Dirty) return;
        ActivateSession(CreateSession());
    }

    /// <summary>
    /// Close one design's tab. Refused for the last one: the editor always has a document in it, and with a single
    /// design open the strip is not even on screen for there to be a ✕ to click.
    ///
    /// <para>The tab is activated before it is asked about, so the unsaved-changes prompt is answered while looking
    /// at the design it names — and so Save writes the right one.</para>
    /// </summary>
    internal void CloseSession(DocumentSession session)
    {
        if (_sessions.Count <= 1) return;
        ActivateSession(session);
        if (!ConfirmDiscardChanges()) return;

        CloseReports(session);
        session.DetachDoc();
        DropBackup(session);   // resolved one way or the other at the prompt, so nothing is left to recover
        var at = _sessions.IndexOf(session);
        _sessions.Remove(session);
        CanvasHost.Children.Remove(session.Board);
        AuditLog.Add($"Closed \"{session.DisplayName}\".");

        _active = null!;
        ActivateSession(_sessions[Math.Min(at, _sessions.Count - 1)]);
    }

    /// <summary>Step to the next or previous tab (Ctrl+Tab / Ctrl+Shift+Tab), wrapping at both ends.</summary>
    internal void CycleSession(int delta)
    {
        if (_sessions.Count <= 1) return;
        var at = _sessions.IndexOf(_active);
        ActivateSession(_sessions[((at + delta) % _sessions.Count + _sessions.Count) % _sessions.Count]);
    }

    /// <summary>Every open design gets its unsaved-changes prompt before the window closes, except those in
    /// <paramref name="kept"/>, whose changes are going with the session rather than being resolved now. Answering
    /// Cancel to any of them cancels the close, leaving that design the one on screen.</summary>
    private bool ConfirmDiscardEverything(IReadOnlySet<DocumentSession>? kept = null)
    {
        foreach (var session in _sessions.ToList())
        {
            if (!session.Dirty || kept?.Contains(session) == true) continue;
            ActivateSession(session);
            if (!ConfirmDiscardChanges()) return false;
        }
        return true;
    }

    // ---- the session: what is open, and a backup of what is unsaved (#73) ----

    /// <summary>True when closing keeps unsaved changes in their backups instead of asking about them. Needs the
    /// store, and needs backups on: with nowhere to keep the changes, closing asks the way it always has.</summary>
    private bool KeepsUnsavedOnClose =>
        _sessionLock is not null && _settings.SessionBackup &&
        SessionStore.ParseCloseMode(_settings.CloseWithUnsaved) == SessionCloseMode.KeepInBackup;

    /// <summary>
    /// Decide whether the window may close, asking about unsaved changes as the close mode says.
    ///
    /// <para>Keeping changes in the backup is decided per design, after a fresh backup of each. A design that could
    /// not be backed up (its mods are missing, or the write failed) is asked about like any other, and its stale
    /// backup is removed afterwards so an older copy of the changes cannot come back in place of the answer.</para>
    /// </summary>
    private bool ConfirmClose()
    {
        var kept = KeepsUnsavedOnClose
            ? _sessions.Where(s => s.Dirty && BackUp(s)).ToHashSet()
            : [];
        if (!ConfirmDiscardEverything(kept)) return false;
        foreach (var s in _sessions)
            if (!kept.Contains(s)) DropBackup(s);
        return true;
    }

    /// <summary>
    /// Record the orderly end of this run and give up the store. The manifest keeps a backup only for a design whose
    /// changes are being kept (<see cref="ConfirmClose"/> has removed every other), and a clean exit is what tells the
    /// next launch there was no crash to recover from.
    /// </summary>
    private void EndSession()
    {
        _backupTimer.Stop();
        if (_sessionLock is null) return;
        WriteManifest(BuildManifest(cleanExit: true));
        _sessionLock.Dispose();
        _sessionLock = null;
    }

    /// <summary>The open designs as the session file records them. A design with neither a file nor a backup is left
    /// out, since a launch would have nothing to bring it back from: the blank tab the app opens on, or an untitled
    /// sketch whose changes were discarded.</summary>
    private SessionManifest BuildManifest(bool cleanExit)
    {
        var manifest = new SessionManifest { CleanExit = cleanExit };
        foreach (var session in _sessions)
        {
            if (session.Doc is not { } doc) continue;
            if (doc.FilePath is null && session.Backup is null) continue;
            if (ReferenceEquals(session, _active)) manifest.Active = manifest.Tabs.Count;
            manifest.Tabs.Add(new SessionTab
            {
                Path = doc.FilePath, Backup = session.Backup, Name = session.DisplayName, ReadOnly = session.ReadOnly,
            });
        }
        return manifest;
    }

    /// <summary>Write down which designs are open, if anything about that has changed. Called on every refresh of
    /// the tab strip, which is every change to the set of tabs, their files and which one is on screen, and after
    /// every round of backups. The comparison with the last write is what keeps that from being a disk write per
    /// edit.</summary>
    private void RecordSession()
    {
        if (_sessionLock is null || _restoringSession) return;
        WriteManifest(BuildManifest(cleanExit: false));
    }

    private void WriteManifest(SessionManifest manifest)
    {
        // Every write goes through here, so this is the one check that keeps a second running copy out of the file.
        if (_sessionLock is null) return;
        foreach (var tab in _unrestored) manifest.Tabs.Add(tab);   // not lost just because they would not load
        var json = SessionStore.Serialize(manifest);
        if (json == _lastManifest) return;
        try
        {
            SessionStore.Default.Save(manifest);
            _lastManifest = json;
        }
        catch (Exception ex) { AuditLog.Add($"Could not record the open designs: {ex.Message}"); }
    }

    /// <summary>
    /// Back up the unsaved changes in every open design (#73), then record the session so the manifest names the
    /// backups. A tick is skipped while an engine reads a design off-thread, the same as auto-save.
    /// </summary>
    private void RunSessionBackup()
    {
        if (_sessionLock is null || _index is null || _freeze.IsFrozen || !_settings.SessionBackup) return;
        foreach (var session in _sessions) BackUp(session);
        RecordSession();
    }

    /// <summary>
    /// Bring one design's backup up to date. Returns true when its unsaved changes are safely in the backup, which is
    /// also true of a design with none.
    ///
    /// <para>A design with nothing unsaved has its backup removed: it is exactly its file now, and a backup left
    /// behind would bring back changes the user has since saved or undone. A design that has not changed since its
    /// last backup is not written again. A design held read-only for missing mods is never backed up, for the reason
    /// auto-save gives: the copy would be the design with those parts dropped.</para>
    /// </summary>
    private bool BackUp(DocumentSession session)
    {
        if (session.Doc is not { } doc || _index is null || _sessionLock is null) return false;
        if (!session.Dirty)
        {
            DropBackup(session);
            return true;
        }
        if (session.UnresolvedParts.Count > 0) return false;
        if (session.Backup is not null && session.BackedUpRevision == session.Revision) return true;

        try
        {
            var file = OplanFile.FromDocument(doc, _index, session.Meta);
            file.ViewRot = session.Board.ViewRot;
            session.Backup = SessionStore.Default.WriteBackup(file, session.BackupId);
            session.BackedUpRevision = session.Revision;
            return true;
        }
        catch (Exception ex)
        {
            AuditLog.Add($"Backup of \"{session.DisplayName}\" failed: {ex.Message}");
            if (!_backupWarned)
            {
                _backupWarned = true;   // said once, then only logged, so a broken folder does not interrupt every tick
                Dlg.Warn(this, "Backup failed",
                    "Ostraplan could not back up your unsaved changes:\n\n" + ex.Message + "\n\n" +
                    "It keeps trying but won't say so again this session. Save your work with Ctrl+S.");
            }
            return false;
        }
    }

    /// <summary>Remove one design's backup, if it has one.</summary>
    private void DropBackup(DocumentSession session)
    {
        if (session.Backup is { } backup) SessionStore.Default.DeleteBackup(backup);
        session.Backup = null;
        session.BackedUpRevision = -1;
    }

    private void RestartBackupTimer()
    {
        _backupTimer.Stop();
        if (_sessionLock is null || !_settings.SessionBackup) return;
        _backupTimer.Interval = TimeSpan.FromSeconds(SessionStore.ClampBackupSeconds(_settings.SessionBackupSeconds));
        _backupTimer.Start();
    }

    /// <summary>
    /// Take the session store for this run and bring back what the last one left (#73): the designs that were open,
    /// when tabs are restored, and the unsaved changes of any design that has a backup, whatever that setting says.
    ///
    /// <para>Runs once, straight after the game data loads and the blank startup design exists, so the first design
    /// reopened takes that tab over rather than leaving an empty one beside it. Nothing is recorded while it runs:
    /// each reopened tab would otherwise write a manifest missing the backups of the tabs still to come, and a crash
    /// part-way would lose them.</para>
    ///
    /// <para>Another copy of the app already running holds the store, so this one restores nothing and records
    /// nothing. It says so in the activity log rather than on screen, because nothing is wrong: the first copy's
    /// designs are still open in the first copy.</para>
    /// </summary>
    private void RestoreSession()
    {
        if (_catalog is not { } catalog) return;
        _sessionLock = SessionStore.Default.TryLock();
        if (_sessionLock is null)
        {
            AuditLog.Add("Another Ostraplan is running, so this window's designs will not be reopened next time.");
            return;
        }

        var store = SessionStore.Default;
        var plan = SessionRestore.Plan(store.Load(), _settings.RestoreTabs, store, File.Exists);

        _restoringSession = true;
        var failed = new List<(string Name, string Why)>();
        var incomplete = new List<(string Name, OplanFile File, List<OplanPart> Missing)>();
        var recovered = new List<string>();
        DocumentSession? active = null;
        try
        {
            for (var i = 0; i < plan.Items.Count; i++)
            {
                var item = plan.Items[i];
                var tab = item.Tab;
                var name = tab.Name ?? (tab.Path is { } p ? Path.GetFileNameWithoutExtension(p) : "Untitled");
                if (!item.FromBackup && tab.Path is { } open && SessionFor(open) is not null) continue;

                OplanFile file;
                List<OplanPart> missing;
                ShipDocument doc;
                try
                {
                    file = OplanFile.Load(item.LoadFrom);
                    (doc, missing) = file.ToDocument(catalog);
                }
                catch (Exception ex)
                {
                    if (item.FromBackup)
                    {
                        // Unsaved work that would not load is still unsaved work. It stays named in the manifest, so
                        // nothing prunes it, and it is tried again next launch; deleting the file is how to let it go.
                        _unrestored.Add(tab);
                        failed.Add((name, $"{ex.Message}\n      Its unsaved changes are kept at {item.LoadFrom} and will be " +
                            "tried again next time. Delete that file to discard them."));
                    }
                    else failed.Add((name, ex.Message));
                    continue;
                }

                AdoptLoadedDocument(file, doc, missing, tab.Path, dirty: item.FromBackup);
                // A locked tab never has a backup, since it cannot have unsaved changes. Checked anyway, because a
                // design that came back with changes has to be editable for them to be saved.
                if (tab.ReadOnly && !item.FromBackup && tab.Path is not null) _active.ReadOnly = true;
                AttachLegacySavedCargoAsync(doc, file.Source);
                if (item.FromBackup)
                {
                    // Keep writing the file it came back from, so the manifest goes on naming it.
                    _active.BackupId = Path.GetFileNameWithoutExtension(tab.Backup!);
                    _active.Backup = tab.Backup;
                    // With backups since switched off, nothing would keep this one up to date, and a stale copy
                    // would come back over newer work after the next crash. The design stays open as unsaved.
                    if (!_settings.SessionBackup) DropBackup(_active);
                    recovered.Add(tab.Path is { } saved ? $"{name} ({Path.GetFileName(saved)})" : $"{name} (never saved)");
                }
                if (missing.Count > 0) incomplete.Add((_meta.Name, file, missing));
                if (i == plan.Active) active = _active;
                AuditLog.Add(item.FromBackup
                    ? $"Reopened \"{name}\" with its unsaved changes from {item.LoadFrom}."
                    : $"Reopened {item.LoadFrom}.");
            }
        }
        finally { _restoringSession = false; }

        if (active is not null) ActivateSession(active);

        // A backup no open design is using can go, except one that would not load, which the manifest goes on naming.
        var keep = _sessions.Select(s => s.Backup).OfType<string>()
            .Concat(_unrestored.Select(t => t.Backup!))
            .ToList();
        store.PruneBackups(keep);
        _lastManifest = null;
        RecordSession();   // this run is under way: an exit from here on that is not a close is a crash
        RestartBackupTimer();

        if (recovered.Count > 0 && plan.ImproperExit)
            Dlg.Info(this, "Unsaved changes recovered",
                "Ostraplan didn't close properly last time. These designs were restored from backup:\n\n" +
                string.Join("\n", recovered.Select(r => "   • " + r)) +
                "\n\nThey are open as unsaved changes. Save the ones you want to keep.");

        var lost = plan.Missing.Select(t => $"   • {t.Name ?? Path.GetFileName(t.Path)}: {t.Path} is no longer there")
            .Concat(failed.Select(f => $"   • {f.Name}: {f.Why}"))
            .ToList();
        if (lost.Count > 0)
            Dlg.Warn(this, "Some designs didn't reopen",
                $"{lost.Count} of the designs open last time could not be reopened:\n\n" + string.Join("\n", lost));

        WarnMissingMods(incomplete);
    }

    /// <summary>
    /// Rebuild the tab strip. Hidden entirely while one design is open, so a single-document session looks exactly
    /// as it did before tabs existed, and rebuilt wholesale on every chrome refresh — it is a handful of buttons,
    /// and the alternative is keeping a parallel list of them in step with the sessions.
    /// </summary>
    private void RefreshDocTabs()
    {
        RecordSession();   // whatever changed the strip may have changed what a launch should reopen
        DocTabBar.Visibility = _sessions.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        DocTabStrip.Children.Clear();
        if (_sessions.Count <= 1) return;

        foreach (var session in _sessions) DocTabStrip.Children.Add(BuildDocTab(session));

        var add = new Button
        {
            Content = "+", Padding = new Thickness(9, 3, 9, 3), Margin = new Thickness(3, 0, 0, 4),
            MinWidth = 0, ToolTip = "Start another design in a new tab (Ctrl+N)",
        };
        add.Click += (_, _) => NewDesign();
        DocTabStrip.Children.Add(add);
    }

    /// <summary>One tab. A ToggleButton on the Fluent chain (see the DocTab style and CONVENTIONS.md): the active
    /// tab wears the theme's own checked accent rather than a hard-set background that Fluent's hover state would
    /// paint over.</summary>
    private ToggleButton BuildDocTab(DocumentSession session)
    {
        // A DockPanel rather than the horizontal StackPanel this was, because a StackPanel measures its children
        // with INFINITE width in the stacking direction: the name's CharacterEllipsis never engaged, the row
        // overran the DocTab style's MaxWidth, and the ✕ — last in the row — was pushed clean off the end of the
        // tab, leaving Ctrl+W and File ▸ Close Design as the only ways to close that design (#35). A DockPanel
        // gives the ✕ its width first and measures the name with what is left, so the name is what gives way at
        // 240 rather than the control the user is reaching for. It also keeps a short tab
        // sized to its content, which a Grid with a * column would not: a * column takes the whole 240 and every
        // tab comes out the same width.
        var row = new DockPanel { LastChildFill = true };

        var close = new TextBlock
        {
            Text = "✕", FontSize = 11, Opacity = 0.55, Cursor = Cursors.Hand,
            Margin = new Thickness(9, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Close this design (Ctrl+W)",
        };
        // PreviewMouseLeftButtonDown, marked handled, so clicking the ✕ closes the tab instead of also selecting it
        // — the same trick the palette's favourite star uses.
        close.PreviewMouseLeftButtonDown += (_, e) => { e.Handled = true; CloseSession(session); };
        DockPanel.SetDock(close, Dock.Right);
        row.Children.Add(close);   // first, so it reserves its width; the fill child is arranged from what remains

        row.Children.Add(new TextBlock
        {
            Text = (session.ReadOnly ? "🔒 " : "") + session.TabName + (session.Dirty ? " *" : ""),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var tab = new ToggleButton
        {
            Style = (Style)FindResource("DocTab"),
            Content = row,
            IsChecked = ReferenceEquals(session, _active),
            // The full name, because the tab shows a trimmed one: an apartment loses its station prefix to
            // TabName, and anything long enough loses its tail to the ellipsis.
            ToolTip = session.DisplayName + "\n" + (session.Doc?.FilePath ?? "Not saved to a file yet"),
        };
        tab.Click += (_, _) => ActivateSession(session);
        return tab;
    }

    // ---- startup ----

    /// <summary>
    /// The blocking gate for a missing or unusable Ostranauts install. Ostraplan draws the game's own sprites and
    /// validates against the game's own rules, so an absent install is not a degraded mode with a warning on it:
    /// there is nothing to plan with, and the planner must not open. Returns true once the user has pointed at a
    /// folder that passes <see cref="GameEnv.InstallProblem"/> (saved as the override, for the caller to retry),
    /// and false when they chose to close, having already closed the window.
    ///
    /// <para>Every route out of here is deliberate. Cancelling the folder picker comes back to this dialog rather
    /// than quitting, so a mis-click never ends the session, and closing is a labelled button instead.</para>
    /// </summary>
    /// <param name="reason">What was checked and what was wrong with it, as the first line of the message.</param>
    private bool ShowInstallGate(string reason)
    {
        while (true)
        {
            var choice = Dlg.Choose(this, DlgKind.Warning, "Ostranauts install required",
                reason + "\n\n" +
                "Ostraplan reads its parts and sprites from your copy of Ostranauts, so it can't run without one.\n\n" +
                "• Install Ostranauts, then start Ostraplan again.\n" +
                "• Or point Ostraplan at the game folder.\n" +
                "… The folder holding " + GameEnv.GameExeName + ", usually steamapps\\common\\Ostranauts.",
                "Locate folder…", "Get the game…", "Close Ostraplan");

            if (choice == MessageDialog.Choice.Cancel)
            {
                AuditLog.Add($"No usable Ostranauts install, closed at the startup gate: {reason}");
                Close();
                return false;
            }

            if (choice == MessageDialog.Choice.Secondary)
            {
                // The game is not going to finish installing inside this session, so the store page is a signpost
                // and not a route onward: come back to the same wall once the browser has it.
                try { OpenUrl(StorePageUrl); }
                catch (Exception ex)
                {
                    Dlg.Info(this, "Ostranauts on Steam",
                        $"Ostraplan couldn't open your browser ({ex.Message}).\n\n" +
                        "The game's page is at:\n" + StorePageUrl);
                }
                continue;
            }

            var dlg = new OpenFolderDialog
            {
                Title = $"Pick the Ostranauts folder (the one holding {GameEnv.GameExeName})",
            };
            if (dlg.ShowDialog(this) != true) continue;

            if (GameEnv.InstallProblem(dlg.FolderName) is { } why)
            {
                reason = why;   // say what is wrong with the folder they just picked, not what was wrong before
                continue;
            }

            _settings.GameRootOverride = dlg.FolderName;
            AuditLog.Setting("Game folder", dlg.FolderName);
            _settings.Save();
            return true;
        }
    }

    private async Task LoadDataAsync()
    {
        GameEnv env;
        DataIndex index;
        Catalog catalog;
        SpriteCache sprites;
        List<PartVM> parts;

        // Hold at the gate until an install resolves AND actually yields parts. Both halves are needed: a folder
        // can pass every on-disk check and still carry no game data (a damaged or half-downloaded copy), and
        // opening an empty palette with nothing said is the failure this loop exists to prevent.
        while (true)
        {
            try
            {
                env = GameEnv.Locate(_settings.GameRootOverride, _settings.SavesDirOverride);
            }
            catch (DirectoryNotFoundException ex)
            {
                if (!ShowInstallGate(ex.Message)) return;
                continue;
            }

            TxtLoading.Text = "Loading game data…";
            try
            {
                var loaded = env;   // the loop's env, pinned for the off-thread closure
                (index, catalog, sprites, parts) = await Ui.OffThread(() =>
                {
                    var idx = DataIndex.Load(loaded);
                    var cat = Catalog.Build(idx);
                    var spr = new SpriteCache();
                    // thumbnails built here so first palette paint is instant (all frozen)
                    var vms = cat.Parts.Select(p => new PartVM(p, spr.Thumb(p))).ToList();
                    // The Items tab: every renderable loose item (the whole loose universe), re-tagged into the synthetic
                    // ItemsCategory so it lands in its own tab. Only DefName is used when one is dropped, so the cloned
                    // category never leaks into placement/export. Skip defs with no sprite on disk (can't be drawn/ghosted).
                    vms.AddRange(cat.LooseItems
                        .Where(p => p.SpriteAbs is not null)
                        .Select(p => new PartVM(p with { Category = ItemsCategory }, spr.Thumb(p), isLoose: true)));
                    // The Special tab: the installed structure the game places but never offers a build job for
                    // (asteroids, signs, station fixtures). Same re-tagging trick as Items, but these are ordinary
                    // installed placements rather than loose drops, so they arm and build like any palette part.
                    vms.AddRange(cat.SpecialItems
                        .Where(p => p.SpriteAbs is not null)
                        .Select(p => new PartVM(p with { Category = SpecialCategory }, spr.Thumb(p))));
                    return (idx, cat, spr, vms);
                });
            }
            catch (Exception ex)
            {
                Dlg.Error(this, "Ostraplan", $"Could not load game data.\n\n{ex.Message}");
                Close();
                return;
            }

            // A folder can pass every on-disk check and still hold none of the game's parts. That used to open the
            // planner on an empty palette with nothing said, which is the whole complaint, so it goes back to the
            // gate rather than through.
            if (catalog.Parts.Count == 0)
            {
                TxtLoading.Text = "Waiting for the Ostranauts install…";
                if (!ShowInstallGate(
                        $"No game parts loaded from '{env.GameRoot}'.\n" +
                        "The copy of the game may be damaged or only partly downloaded.")) return;
                continue;
            }

            _env = env;
            break;
        }

        _index = index;
        _catalog = catalog;
        _sprites = sprites;
        _backdrops = new BackdropBrushes(sprites);
        _allParts = parts;
        foreach (var s in _sessions) s.Board.Sprites = sprites;   // the startup tab; every later one takes it at creation
        ApplyBackdrop();

        BuildPalette();
        NewDocument();
        RestoreSession();   // the designs open last time, and any unsaved changes they had (#73)

        var v = env.InstalledVersion ?? "unknown";
        AuditLog.Add($"Loaded game data (Game {v}).");

        // The nav modules' art comes out of the install's resources.assets, a read of a few seconds that nothing
        // at startup waits for: the Arrange screen window awaits it when it is first opened, and falls back to its
        // flat panels if the read reported a problem. Built whatever the setting says, so switching the art on in
        // Settings does not need a restart.
        var (envForArt, catalogForArt) = (env, catalog);
        _navArt = Ui.OffThread(() =>
        {
            var art = NavModArtCache.Build(envForArt, catalogForArt, out var problem);
            return (art, problem);
        });
        _ = LogNavArtAsync(_navArt);

        // Everything goes to the activity log and into a bug report. Only what the user can act on reaches the
        // toolbar: a defect in the game's own data is permanent and none of their doing (see DataWarning), and
        // standing there as a count it just trains them to ignore the badge that matters.
        var warnings = index.Warnings.Concat(catalog.Warnings).ToList();
        foreach (var w in warnings) AuditLog.Add($"Data warning: {w}");
        foreach (var r in index.Repaired) AuditLog.Add($"Data mended on load: {r}");

        var actionable = warnings.Where(w => !w.Core).ToList();
        if (actionable.Count > 0)
        {
            TxtWarnings.Text = actionable.Count == 1 ? "1 data warning" : $"{actionable.Count} data warnings";
            TxtWarnings.ToolTip = string.Join("\n", actionable.Take(40).Select(w => w.ToString()));
        }

        UpdateZoomText();
        LoadingOverlay.Visibility = Visibility.Collapsed;

        // Last, so a design double-clicked to start Ostraplan opens on top of the ones the session brought back.
        ListenForRequestedFiles();

        // An update landed last restart: say what it brought, once. A tip waits for the next launch rather than
        // stacking a second thing on top of that (#39).
        if (!ShowWhatsNewAfterUpdate()) ShowStartupTip();
        _ = CheckForUpdateAsync();   // quiet check against the latest GitHub release
    }

    /// <summary>
    /// The first run after an update, show that version's changelog entry. An update applies on restart, so this
    /// is the only moment the app can say what it brought; before this it just came back looking identical.
    ///
    /// <para>The version that last ran is recorded either way — including when there are no notes to show — so a
    /// build whose entry is still under <c>Unreleased</c> costs the next release its "what's new" rather than
    /// showing it late. A fresh install has nothing to compare against and shows nothing (see
    /// <see cref="ReleaseNotes.IsUpgrade"/>).</para>
    ///
    /// <para>Returns true when the window was shown, which is what holds the startup tip back.</para>
    /// </summary>
    private bool ShowWhatsNewAfterUpdate()
    {
        var from = _settings.LastRunVersion;
        if (from != AppVersion)
        {
            _settings.LastRunVersion = AppVersion;
            _settings.Save();
        }
        if (!ReleaseNotes.IsUpgrade(from, AppVersion)) return false;

        AuditLog.Add($"Updated to v{AppVersion} (from v{from}).");
        // every version the update crossed, not just the newest: releases here batch several bumps, so a user who
        // has been away a while is arriving at more than one
        var entries = ReleaseNotes.Since(WhatsNewUI.Changelog(), from, AppVersion);
        WhatsNewUI.Show(this, entries, updated: true, OpenUrl);
        return entries.Count > 0;
    }

    /// <summary>Help ▸ View Changelog: this build's own notes when the changelog has them, else straight to the
    /// latest release on GitHub. Either way the release page is one click from here.</summary>
    private void ViewChangelog()
    {
        if (WhatsNewUI.EntryFor(AppVersion) is { } entry) WhatsNewUI.Show(this, [entry], updated: false, OpenUrl);
        else OpenUrl(WhatsNewUI.LatestReleaseUrl);
    }

    private void UpdateZoomText() =>
        TxtZoom.Text = $"zoom {Board.Zoom / 16:0.##}×" + (Board.ViewRot != 0 ? $" · view {Board.ViewRot}°" : "");

    /// <summary>The brush's rotation, in the status bar beside the view's. It is sticky across parts by design (so a
    /// row of consoles can all face the same way), which only works if the angle is readable instead of inferred from
    /// the ghost. Blank when nothing is armed, or when the armed part is a wall or floor, which autotile rather than
    /// turn and so ignore the angle entirely.</summary>
    private void UpdateBrushText() =>
        TxtBrush.Text = Board.ArmedPart is { Item.HasSpriteSheet: false } ? $"brush {Board.ArmedRot}°" : "";

    // ---- palette ----

    /// <summary>The synthetic palette category for loose cargo (the ITEMS tab). Not a game build category — it
    /// exists only to group the loose universe into its own tab and to flag an armed brush as a loose drop. Value is
    /// the uppercase tab header, matching the game's HULL/HVAC/… tabs.</summary>
    private const string ItemsCategory = "ITEMS";

    /// <summary>The synthetic palette category for non-buildable installed structure (the SPECIAL tab) — the
    /// asteroids, signs and station fixtures of <see cref="Catalog.SpecialItems"/>. Like
    /// <see cref="ItemsCategory"/> it is a tab label, not a game build category, and only the def name survives
    /// into a placement.</summary>
    private const string SpecialCategory = "SPECIAL";

    /// <summary>True for the two tabs that are Ostraplan's own rather than the game's build menu. They are kept
    /// out of an <b>unsearched</b> "All", which is the buildable catalogue (see <see cref="RefreshPalette"/>).</summary>
    private static bool IsSyntheticCategory(string category) =>
        category is ItemsCategory or SpecialCategory;

    private void BuildPalette()
    {
        PaletteTabStrip.Children.Clear();
        _paletteLists.Clear();
        _paletteTabs.Clear();

        // ★ Favorites / Recent, always first (see BuildQuickTab).
        AddPaletteTab("FAV/REC", BuildQuickTab());

        foreach (var category in new[] { "All" }.Concat(Catalog.Categories).Append(ItemsCategory).Append(SpecialCategory))
        {
            var list = NewPaletteList(category == "All" ? null : category);
            _paletteLists.Add(list);
            AddPaletteTab(category, list);
        }

        ApplyFavoriteFlags();
        RefreshPalette();

        // Returning users with pins land on ★ (its whole point is the shortcut); first-timers land on the catalog
        // (All) so an empty ★ tab never hides the parts. Index 1 is All (0 is ★).
        SelectPaletteTab(_settings.Favorites.Count > 0 || _settings.RecentParts.Count > 0 ? 0 : 1);
    }

    /// <summary>The category strip's toggles, in the order they were added, which is the order they keep.</summary>
    private readonly List<ToggleButton> _paletteTabs = [];

    /// <summary>Add one category to the strip, with the content it shows when picked.</summary>
    private void AddPaletteTab(string header, UIElement content)
    {
        var toggle = new ToggleButton
        {
            Content = header,
            Style = (Style)FindResource("PaletteTab"),
            Tag = content,
        };
        // Click, not Checked: assigning IsChecked from SelectPaletteTab must not re-enter here, the same rule the
        // toolbar's view toggles follow (CONVENTIONS).
        toggle.Click += (_, _) => SelectPaletteTab(_paletteTabs.IndexOf(toggle));
        _paletteTabs.Add(toggle);
        PaletteTabStrip.Children.Add(toggle);
    }

    /// <summary>Show one category and check its toggle. Clicking the category already showing re-checks it rather
    /// than clearing it, because a strip with nothing selected would show an empty palette.</summary>
    private void SelectPaletteTab(int index)
    {
        if (index < 0 || index >= _paletteTabs.Count) return;
        for (var i = 0; i < _paletteTabs.Count; i++) _paletteTabs[i].IsChecked = i == index;
        PaletteBody.Content = _paletteTabs[index].Tag;
    }

    /// <summary>One palette ListBox. <paramref name="category"/> null = the buildable "All" set; a category name =
    /// that tab; the two ★ lists also pass null and are told apart by reference (see RefreshPalette).</summary>
    private ListBox NewPaletteList(string? category)
    {
        var list = new ListBox
        {
            ItemTemplate = (DataTemplate)FindResource("PartTemplate"),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Tag = category,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            // typeahead runs on TextInput, which fires even when the window
            // handles PreviewKeyDown - pressing R would silently jump the
            // palette to an R-part instead of rotating
            IsTextSearchEnabled = false,
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        list.SelectionChanged += OnPaletteSelection;
        return list;
    }

    /// <summary>The ★ tab: a FAVORITES group over a RECENT group, in one scroll region. Each group's own vertical
    /// scrollbar is disabled so both size to their content and the outer ScrollViewer does the scrolling. Both lists
    /// join <see cref="_paletteLists"/> so arming and cross-tab selection-clearing treat them like any other list.</summary>
    private ScrollViewer BuildQuickTab()
    {
        _favList = NewPaletteList(null);
        _recentList = NewPaletteList(null);
        ScrollViewer.SetVerticalScrollBarVisibility(_favList, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(_recentList, ScrollBarVisibility.Disabled);
        _paletteLists.Add(_favList);
        _paletteLists.Add(_recentList);

        TextBlock Header(string text)
        {
            var tb = new TextBlock
            {
                Text = text, FontSize = 11, FontWeight = FontWeights.Bold,
                Margin = new Thickness(2, 10, 0, 4),
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "Dim");   // stays dim across theme switches
            return tb;
        }

        _favHeader = Header("FAVORITES");
        _recentHeader = Header("RECENT");
        _quickEmpty = new TextBlock
        {
            Text = "Nothing pinned yet.\n\nClick the ☆ on any part to pin it here. "
                 + "Parts you place show up under Recent.",
            TextWrapping = TextWrapping.Wrap, Opacity = 0.6, FontSize = 12, Margin = new Thickness(2, 12, 6, 0),
        };

        var stack = new StackPanel();
        stack.Children.Add(_quickEmpty);
        stack.Children.Add(_favHeader);
        stack.Children.Add(_favList);
        stack.Children.Add(_recentHeader);
        stack.Children.Add(_recentList);

        return new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = stack,
        };
    }

    private void RefreshPalette()
    {
        var search = SearchQuery.Parse(TxtSearch.Text);
        // What "All" means depends on whether the user is searching, and the two answers are both right.
        //
        // Browsing, it is the buildable catalogue: the loose universe is thousands of items and the non-buildable
        // structure hundreds more, and letting either into the list buries the parts a ship is actually built from.
        // That is why they have tabs of their own.
        //
        // Searching, "All" has to mean all of it. Somebody who types "spawner" and gets nothing under All has been
        // told the app does not have one, which is false: it was two tabs away the whole time. A search is already
        // the user narrowing the list, so there is nothing left to drown. A loose form that gets in the way is one
        // "-loose" away, which is why the search takes exclusions rather than All going back to hiding ITEMS.
        var searching = !search.IsEmpty;
        _syncingPalette = true;
        foreach (var list in _paletteLists)
        {
            if (ReferenceEquals(list, _favList) || ReferenceEquals(list, _recentList)) continue;   // ★ lists handled below
            var category = (string?)list.Tag;
            list.ItemsSource = _allParts
                .Where(vm => (category is null
                                 ? searching || !IsSyntheticCategory(vm.Part.Category)
                                 : vm.Part.Category == category)
                             && vm.Matches(search))
                .ToList();
        }
        RefreshQuickLists(search);
        _syncingPalette = false;
    }

    /// <summary>Resolve a saved Favorites/Recent reference back to its single palette-row instance, or null when the
    /// def is no longer present (a mod that defined it was disabled).</summary>
    private PartVM? FindPart(PartRef r) =>
        _allParts.FirstOrDefault(vm => vm.IsLoose == r.Loose && vm.Part.DefName == r.Def);

    /// <summary>Seed each row's star from the saved favorites (called once after the palette is built).</summary>
    private void ApplyFavoriteFlags()
    {
        foreach (var vm in _allParts)
            vm.IsFavorite = _settings.IsFavorite(vm.Part.DefName, vm.IsLoose);
    }

    /// <summary>Repopulate the ★ tab's two groups from the saved lists (order preserved), applying the current
    /// search filter, and hide any empty group's header — showing the onboarding hint only when both are empty.</summary>
    private void RefreshQuickLists(string text) => RefreshQuickLists(SearchQuery.Parse(text));

    /// <inheritdoc cref="RefreshQuickLists(string)"/>
    private void RefreshQuickLists(SearchQuery search)
    {
        if (_favList is null || _recentList is null) return;

        var favs = _settings.Favorites.Select(FindPart).OfType<PartVM>().Where(vm => vm.Matches(search)).ToList();
        // A favorited part already sits (pinned) in the Favorites group, so drop it from Recent to avoid the
        // duplicate — Recent is for the not-yet-pinned things you just used. Unpinning brings it back here.
        var recents = _settings.RecentParts.Select(FindPart).OfType<PartVM>()
            .Where(vm => vm.Matches(search) && !vm.IsFavorite).ToList();

        var wasSync = _syncingPalette;
        _syncingPalette = true;   // reassigning ItemsSource clears selection — don't let that ripple through the sync
        _favList.ItemsSource = favs;
        _recentList.ItemsSource = recents;
        _syncingPalette = wasSync;

        var hasFav = favs.Count > 0;
        var hasRecent = recents.Count > 0;
        _favHeader!.Visibility = _favList.Visibility = hasFav ? Visibility.Visible : Visibility.Collapsed;
        _recentHeader!.Visibility = _recentList.Visibility = hasRecent ? Visibility.Visible : Visibility.Collapsed;
        _quickEmpty!.Visibility = hasFav || hasRecent ? Visibility.Collapsed : Visibility.Visible;
    }

    // ---- favorites / recent ----

    /// <summary>The star on a palette row was clicked: pin/unpin, and swallow the click so the row isn't armed.</summary>
    private void OnFavStarClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: PartVM vm }) return;
        e.Handled = true;
        ToggleFavorite(vm);
    }

    /// <summary>Toggle a palette row's favorite state, persist, and refresh the ★ tab.</summary>
    private void ToggleFavorite(PartVM vm)
    {
        vm.IsFavorite = _settings.ToggleFavorite(vm.Part.DefName, vm.IsLoose);
        _settings.Save();
        AuditLog.Add((vm.IsFavorite ? "Favorited " : "Unfavorited ") + vm.Part.Friendly);
        RefreshQuickLists(TxtSearch.Text.Trim());
    }

    /// <summary>Toggle a favorite by def reference (the right-click-menu route from a placed tile / loose item). Updates
    /// the palette row's star when the part is in the palette; otherwise toggles the saved list directly.</summary>
    private void ToggleFavoriteByRef(string def, bool loose)
    {
        if (FindPart(new PartRef(def, loose)) is { } vm) { ToggleFavorite(vm); return; }
        _settings.ToggleFavorite(def, loose);
        _settings.Save();
        RefreshQuickLists(TxtSearch.Text.Trim());
    }

    /// <summary>A placement just committed: record the armed part as most-recently-used and refresh Recent. A repeat
    /// of the current front is a no-op (PushRecent returns false), so a paint stroke doesn't thrash the settings file.</summary>
    private void RecordRecentUse()
    {
        if (Board.ArmedPart is not { } p) return;
        if (!_settings.PushRecent(p.DefName, Board.ArmedLoose)) return;
        _settings.Save();
        RefreshQuickLists(TxtSearch.Text.Trim());
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (_paletteLists.Count > 0) RefreshPalette();
    }

    private void OnPaletteSelection(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingPalette || sender is not ListBox { SelectedItem: PartVM vm } origin) return;

        if (TryFillSlotB(vm.Part)) { Board.Focus(); return; }

        _syncingPalette = true;
        foreach (var list in _paletteLists.Where(l => !ReferenceEquals(l, origin)))
            list.SelectedItem = null;
        _syncingPalette = false;

        Board.SetArmed(vm.Part, loose: vm.Part.Category == ItemsCategory);
        AuditLog.Tool(BrushLabel(vm.Part));
        Board.Focus();   // keys (R, Del, Esc) belong to the canvas once a part is armed
        UpdateInspector();
    }

    /// <summary>
    /// The activity-log label for the brush: the part, plus the angle it is armed at when that isn't the default.
    /// The brush rotation is sticky across parts (arm a second part and it keeps the angle you set), so an armed
    /// part's angle is part of what the user did and a bug report needs it to explain a part that went down turned.
    /// Sheet items (walls/floors) autotile rather than rotate, so their angle is never meaningful.
    /// </summary>
    private string BrushLabel(PartDef part) =>
        part.Item.HasSpriteSheet || Board.ArmedRot == 0 ? part.Friendly : $"{part.Friendly} r{Board.ArmedRot}";

    private void ClearPaletteSelection()
    {
        _syncingPalette = true;
        foreach (var list in _paletteLists) list.SelectedItem = null;
        _syncingPalette = false;
        UpdateInspector();
    }

    /// <summary>
    /// Arm the brush with a placed part's def and pose (the Alt+click / RMB "Use as brush" action) and keep
    /// drawing. An eyedropper hands back what you pointed at, so the picked part's <paramref name="rot"/> is
    /// adopted as well as its def: without that you get the part at whatever angle the brush was last left at,
    /// which reads as the tile turning itself on the way into the cursor. The rotation is applied first so the
    /// arming is logged at the angle it actually lands on. Selecting its palette entry (when visible) both arms
    /// it and syncs the highlight; if it is filtered out by the search, arm directly. A part with no palette row
    /// at all (the primary airlock, a closed door) is ignored — nothing to paint.
    ///
    /// <para><b>It fills slot B on the same terms the palette does</b>, through the one decision both routes share
    /// (<see cref="TryFillSlotB"/>). Before this it had a second arming path of its own, and that path only reached
    /// the slot logic by side effect: selecting the palette row re-entered <see cref="OnPaletteSelection"/>, so a
    /// pick landed in B when the part happened to be visible in the palette and in A when the search box had
    /// filtered it out. Same click, two answers, decided by a text box on the other side of the window.</para>
    /// </summary>
    private void OnArmFromTile(string defName, int rot)
    {
        var vm = _allParts.FirstOrDefault(v => v.Part.DefName == defName);
        if (vm is null) return;

        // Ahead of the rotation, because a B pick is the pattern's second brush and must not turn what is in hand.
        if (TryFillSlotB(vm.Part)) { Board.Focus(); return; }

        Board.SetArmedRot(rot);
        foreach (var list in _paletteLists)
            if (list.Items.Contains(vm)) { list.SelectedItem = vm; break; }
        if (Board.ArmedPart?.DefName != defName)
            Board.SetArmed(vm.Part);   // visible nowhere (search-filtered) — arm without a palette highlight
        AuditLog.Tool(BrushLabel(vm.Part));   // collapses to nothing when the palette path already logged this brush
        Board.Focus();
    }

    // ---- document lifecycle ----

    /// <summary>Start a blank design in a tab of its own, which is what File ▸ New, Ctrl+N and the strip's + all
    /// mean. There is nothing to discard first: the design that was open stays open in its own tab.</summary>
    private void NewDesign()
    {
        if (_catalog is null) return;
        BeginDocumentInNewTab();
        NewDocument();
        AuditLog.Add("New design.");
    }

    /// <summary>Put a blank design into the active tab. The tab is chosen by the caller (see
    /// <see cref="BeginDocumentInNewTab"/>); at startup it is the one the constructor made.</summary>
    private void NewDocument()
    {
        if (_catalog is null) return;
        CloseReports(_active);
        var doc = new ShipDocument(_catalog);
        // every ship owns exactly one Primary Airlock, fixed at the root - seeded
        // outside the undo stack so it can't be undone into nothing, and locked
        // against move/rotate/delete like the game's own. Before the document is hung on the session, so seeding it
        // is not an edit anything hears about.
        if (_catalog.ByDefName.ContainsKey(Catalog.PrimaryDocksysDef))
            new PlaceCommand(new Placement { DefName = Catalog.PrimaryDocksysDef, X = 0, Y = 0 }).Do(doc);
        AttachDoc(doc);
        _meta = new OplanMeta();
        _stateDirty = false;
        _saveContext = null;
        _unresolvedParts = [];
        _active.IsBlank = true;   // nothing has been done to it yet, so Open/Import may take this tab over
        _stack.Reset();
        Board.SetDocument(_doc!);
        Board.SetViewRot(0);
        OnDocChanged();
        UpdateInspector();
    }

    /// <summary>
    /// Hang <paramref name="doc"/> on the active session, moving its <see cref="ShipDocument.Changed"/> subscription
    /// off whatever was there. The handler is per session rather than one shared method group because it has to know
    /// which design changed: a report window on a background tab writes to that tab's document, and the chrome that
    /// must not be refreshed for it is the one on screen.
    /// </summary>
    private void AttachDoc(ShipDocument doc)
    {
        var session = _active;
        session.DetachDoc();
        session.Doc = doc;
        session.DocChanged ??= () => DocumentChanged(session);
        doc.Changed += session.DocChanged;
        session.IsBlank = false;
    }

    /// <summary>The active design changed. Kept as the no-argument form the editor has always called.</summary>
    private void OnDocChanged() => DocumentChanged(_active);

    /// <summary>
    /// One design changed. The reports measuring it go stale and its canvas drops any leak highlight whichever tab
    /// it is on; the shared chrome below only belongs to the design actually on screen, so a background tab stops
    /// after refreshing the strip (its dirty star is the one thing about it still visible).
    /// </summary>
    private void DocumentChanged(DocumentSession session)
    {
        session.Revision++;   // the backup has not seen this yet (RunSessionBackup)
        // A Ship Rating or docking highlight is stale once the design changes. A problem's is not dropped here: the
        // scan this edit schedules redraws it from fresh cells (UpdateProblems), and clearing it for the beat in
        // between would make it blink on every stroke of a paint.
        if (session.ProblemFocus is null) session.Board.SetLeakCells([]);
        // An open report measured the design as it was a moment ago, so an edit is what makes it out of date. It says
        // so rather than going on showing figures for a ship that no longer exists (see ReportWindow).
        session.RatingReport?.MarkStale();
        session.DiagnosticsReport?.MarkStale();
        session.PowerReport?.MarkStale();
        // The docking check goes stale the same way, and its ghosted ship stays put on purpose: editing to clear
        // a blockage is what it is for, and a pose that moved with every edit would be the target shifting under
        // you. Re-run is what re-measures it (see DockingWindow.MarkStale).
        session.Docking?.MarkStale();
        // The manifest refreshes instead of going stale. It is one walk of the cargo trees rather than a full
        // analysis, and it is a tidying tool: a list that says "an item you just deleted may still be here" would
        // be worse than useless while you are working down it.
        session.Manifest?.Refresh();
        if (!ReferenceEquals(session, _active)) { RefreshDocTabs(); return; }

        var bounds = _doc?.Bounds();
        var dims = bounds is { } b ? $" · {b.MaxX - b.MinX + 1}×{b.MaxY - b.MinY + 1} tiles" : "";
        TxtParts.Text = $"{_doc?.Placements.Count ?? 0} parts{dims}";
        ScheduleScan();
        UpdateZones();
        RefreshChrome();
    }

    /// <summary>Close one design's analysis reports. Their figures, their leak highlight and their dead-weight box
    /// all belong to the document that produced them, so a document swap — or closing its tab — takes them with it
    /// rather than leaving a report describing one ship while writing into another.</summary>
    private static void CloseReports(DocumentSession session)
    {
        session.RatingReport?.Close();
        session.DiagnosticsReport?.Close();
        session.FlightReport?.Close();   // read-only, but a flight profile for a design that is no longer open is noise
        session.PowerReport?.Close();    // the same, for a power budget
        session.Manifest?.Close();
    }

    /// <summary>
    /// Debounce the problem scan and run it off the UI thread. A burst of edits — a paint stroke,
    /// a box-fill, a group move — collapses into one scan that never blocks input; the red tints,
    /// badges and PROBLEMS list settle a beat (~120 ms) after the edits stop. The live armed-ghost
    /// validity stays synchronous (it's computed in the canvas, not here), so placement feedback is
    /// still instant. A superseding edit cancels the in-flight scan.
    /// </summary>
    private void ScheduleScan()
    {
        if (_doc is null || _catalog is null) return;
        _scanTimer.Stop();
        _scanTimer.Start();
    }

    private async void RunScan()
    {
        _scanTimer.Stop();
        if (_doc is null || _catalog is null) return;

        var session = _active;            // whose design this is: the user may switch tabs while it runs

        // Everything below is a pure function of these, so if none of them has moved since the last scan finished,
        // neither has the answer, and the overlays and PROBLEMS list already on screen are the answer. That is not a
        // rare case: renaming, cargo, wiring, z-nudges, deck items and painted condition all leave the analysis
        // reading the same design, and each of them used to run the whole thing again.
        var key = ScanKey.For(_doc, Board, _settings);
        if (key == session.LastScanKey)
        {
            // The analysis has not moved, but the picture may have. Light Viz bakes the ship into its composite and
            // only rebuilds it when a scan hands it a scene, so a spawner placed or deleted, painted wear or a nudge
            // in the draw order would otherwise stay out of the lit view until it was toggled (#79).
            session.Board.RefreshLightComposite();
            return;
        }

        _scanCts?.Cancel();
        var cts = _scanCts = new CancellationTokenSource();
        var token = cts.Token;
        var snapshot = _doc.Snapshot();   // UI thread; immutable while the scan runs
        var catalog = _catalog;
        // Read off the key rather than the live state, so what was tested for a skip and what is actually run
        // cannot drift apart.
        var showPower = key.Power;   // only pay for the power flood when PowerViz is on
        var showLight = key.Light;   // and the interior-lighting flood only when Light Viz is on
        // The walk analysis feeds both WalkViz and the Access overlay, so either one wanting it is enough.
        var showWalk = key.Walk;
        // WalkViz reads the persisted View-menu switches; the Law report always uses the defaults, so the two never
        // disagree about what the ship IS — only about what the overlay is currently asking.
        var walkOpts = key.WalkOptions;
        // RoomViz: only certify while the overlay is on, and only when the data index is up (specs come from it).
        // Loaded here on the UI thread, then handed to the scan as an immutable list.
        var roomSpecs = key.Rooms && _index is { } index ? _roomSpecs ??= RoomCertifier.LoadSpecs(index) : null;

        // Exterior daylight: the persisted parallax location + sun angle, resolved on the scan thread
        var sun = showLight && key.SunLocation is { Length: > 0 } sunName
            ? new SunSettings(sunName, key.SunAngle) : null;

        List<Problem> problems;
        PowerOverlay power;
        RoomOverlay rooms;
        LightScene light;
        WalkOverlay walk;
        try
        {
            (problems, power, rooms, light, walk) = await Ui.OffThread(() =>
            {
                var probs = ProblemScan.Scan(snapshot, catalog);
                var pov = PowerOverlay.Empty;
                var lov = LightScene.Empty;
                var wov = WalkOverlay.Empty;
                // Power, light and walk all flood the same grid — build it once when any overlay is on.
                if (showPower || showLight || showWalk)
                {
                    var grid = ShipGrid.FromDocument(snapshot, catalog);
                    if (showPower) pov = PowerNetwork.ToOverlay(grid, PowerNetwork.Build(grid, catalog));
                    if (showLight) lov = LightNetwork.Build(grid, catalog, sun);
                    if (showWalk)
                        wov = WalkNetwork.ToOverlay(grid, WalkNetwork.Build(
                            grid, catalog, walkOpts, WalkNetwork.ForbiddenTiles(snapshot, grid),
                            WalkNetwork.DoorsOnLoad(snapshot, grid, catalog)));
                }
                var rov = roomSpecs is null ? RoomOverlay.Empty : RoomOverlay.Build(snapshot, catalog, roomSpecs);
                return (probs, pov, rov, lov, wov);
            }, token);
        }
        catch (OperationCanceledException) { return; }
        if (token.IsCancellationRequested || !ReferenceEquals(cts, _scanCts)) return;   // superseded

        // The overlays go on the canvas that was scanned, whichever tab that is now on — they are that design's,
        // and a hidden canvas simply draws them when it comes back. Only the shared PROBLEMS list is guarded on the
        // scan still describing what is on screen; the tab switched to has its own scan already scheduled.
        session.LastScanKey = key;   // recorded here, not at the top: a cancelled scan must not suppress its retry
        session.Board.SetPowerOverlay(power);
        session.Board.SetRoomOverlay(rooms);
        session.Board.SetLightScene(light);
        session.Board.SetWalkOverlay(walk);
        if (ReferenceEquals(session, _active)) UpdateProblems(problems);
        else session.LastProblems = problems;
    }

    /// <summary>
    /// Freeze editing while an engine reads the <b>live</b> document on a pool thread.
    /// <para>
    /// The scan can hand off a <see cref="ShipDocument.Snapshot"/> because it only reads the tile grid. The export,
    /// save-edit and rating engines can't: they also read cargo, zones, loose items and device links, none of which
    /// Snapshot copies. So they take the real <c>_doc</c>, and it must not change under them — a torn read means a
    /// wrong export, or a collection mutated mid-enumeration. Freezing for the run is cheaper and far safer than
    /// deep-copying the whole document.
    /// </para>
    /// <para>
    /// It must close <b>every</b> edit route, so it disables <c>Chrome</c> — the whole editing surface — rather than
    /// picking off individual controls. Gating just the canvas and the keyboard left the toolbar live, and Undo
    /// during a (multi-second) Ship Rating mutates the very list the analysis is walking. Window-level keys don't
    /// route through the disabled tree, so <see cref="OnPreviewKeyDown"/> checks the gate too. The chrome greying
    /// out is honest: the app really is busy, and the rating already has a progress dialog up.
    /// </para>
    /// Nestable (see <see cref="FreezeGate"/>): overlapping runs — an export started while a rating is still going —
    /// thaw on the <b>last</b> scope out, not the first.
    /// </summary>
    private IDisposable FreezeDoc() => _freeze.Enter();

    // ---- Ship Rating (rooms · airtightness · certification · rating) ----

    private async void OnShipRatingClick(object sender, RoutedEventArgs e) => await ShowRatingReport();

    /// <summary>
    /// Run the Ship Rating and show it, or refresh the report already open (the Re-run button on its stale bar comes
    /// back through here). The report is modeless, so the design can move on underneath it; what keeps that honest is
    /// <see cref="ReportWindow.MarkStale"/> from <see cref="OnDocChanged"/> and this path to recompute.
    /// </summary>
    private async Task ShowRatingReport()
    {
        if (_analysing || _doc is null || _catalog is null || _index is null) return;
        if (_doc.Placements.Count == 0)
        {
            Dlg.Show(this, "Place some parts before running the Ship Rating.", "Ship Rating",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _analysing = true;
        BtnRating.IsEnabled = BtnDiagnostics.IsEnabled = false;
        _roomSpecs ??= RoomCertifier.LoadSpecs(_index);
        var (doc, catalog, specs) = (_doc, _catalog, _roomSpecs);
        // The session, not the shim, for everything the report is bound to. The freeze below rules out a tab switch
        // mid-analysis, but the window outlives this method: its Closed handler must clear the field on the session
        // that owns it rather than on whichever one is active whenever the user gets round to closing it.
        var session = _active;

        var progress = new RatingProgressDialog { Owner = this };
        var reporter = new Progress<(string Stage, double Frac)>(p => progress.Update(p.Stage, p.Frac));
        AnalysisReport? report = null;
        progress.Show();
        // AnalyzeDocument is pure computation over the live document (no IO), so it has no failure a user could act
        // on: anything it throws is our bug. Let it reach the app's handler, which logs the stack to error.log —
        // "Analysis failed: <message>" swallowed exactly that. The document is frozen while it reads.
        using (FreezeDoc())
        {
            try
            {
                // allowUiCapture: the analysis lambda captures only doc/catalog/specs/reporter, but `progress` is
                // a local of this same scope that the reporter's lambda captures, so the compiler files them all
                // in ONE closure and the guard sees a UI-owned dialog in it. Nothing here touches the dialog off
                // the UI thread: Progress<T> captures the SynchronizationContext at construction and posts
                // Update back to it, which is the whole point of using it. Without the opt-out the guard throws
                // before Task.Run, so in a Debug build Ship Rating logged an error and rendered nothing.
                report = await Ui.OffThread(
                    () => ShipAnalysis.AnalyzeDocument(doc, catalog, specs, reporter), allowUiCapture: true);
            }
            finally
            {
                progress.Close();
                BtnRating.IsEnabled = BtnDiagnostics.IsEnabled = true;
                _analysing = false;
                SyncDocumentKindChrome();   // Diagnostics stays disabled on a residence
            }
        }

        if (report is null) return;

        var value = ShipValue.Estimate(doc, catalog, specs);
        var snapshot = session.Board.RenderRatingSnapshot(specs);
        var snapshotSvg = session.Board.RenderRatingSnapshotSvg(specs);   // scalable variant for the "Save image…" dialog

        if (session.RatingReport is null)
        {
            // The callbacks are bound to the document that produced the report, which is why CloseReports drops the
            // window on a document swap rather than letting a stale one write into the new design.
            var window = new RatingReportWindow(cells => ShowReportCells(session, cells), kg => SetExtraMass(doc, kg),
                residence: doc.IsResidence)
            {
                Owner = this,
            };
            window.RerunRequested += async () => await ShowRatingReport();
            window.Closed += (_, _) => session.RatingReport = null;
            session.RatingReport = window;
            window.SetReport(report, value, snapshot, snapshotSvg);
            window.Show();
        }
        else
        {
            session.RatingReport.SetReport(report, value, snapshot, snapshotSvg);
            session.RatingReport.Activate();
        }
    }

    // ---- Diagnostics (the game's own nav-console ship checklist) ----

    /// <summary>
    /// Runs <see cref="ShipDiagnostics"/> over the live design and shows the checklist. Same shape as the Ship
    /// Rating action — it certifies rooms for the rating-code row, so it is real work rather than a lookup, and
    /// it takes the same freeze and the same one-at-a-time gate.
    /// </summary>
    private async void OnDiagnosticsClick(object sender, RoutedEventArgs e) => await ShowDiagnosticsReport();

    /// <inheritdoc cref="ShowRatingReport"/>
    private async Task ShowDiagnosticsReport()
    {
        if (_analysing || _doc is null || _catalog is null || _index is null) return;
        if (_doc.Placements.Count == 0)
        {
            Dlg.Show(this, "Place some parts before running the diagnostic.", "Ship Diagnostics",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _analysing = true;
        BtnRating.IsEnabled = BtnDiagnostics.IsEnabled = false;
        _roomSpecs ??= RoomCertifier.LoadSpecs(_index);
        var (doc, catalog, specs) = (_doc, _catalog, _roomSpecs);
        var session = _active;   // see ShowRatingReport: the window outlives this method, the shim does not

        var progress = new DiagnosticsProgressDialog { Owner = this };
        var reporter = new Progress<(string Stage, double Frac)>(p => progress.Update(p.Stage, p.Frac));
        ShipDiagnosticReport? report = null;
        progress.Show();
        // Pure computation over the live document, like the rating: anything it throws is our bug, so it reaches
        // the app handler and the stack lands in error.log. allowUiCapture for the same reason as the rating —
        // the reporter's Progress<T> posts back to the UI thread by design (see OnShipRatingClick).
        using (FreezeDoc())
        {
            try
            {
                report = await Ui.OffThread(
                    () => ShipDiagnostics.Analyze(doc, catalog, specs, reporter), allowUiCapture: true);
            }
            finally
            {
                progress.Close();
                BtnRating.IsEnabled = BtnDiagnostics.IsEnabled = true;
                _analysing = false;
                SyncDocumentKindChrome();   // Diagnostics stays disabled on a residence
            }
        }

        if (report is null) return;

        if (session.DiagnosticsReport is null)
        {
            var window = new DiagnosticsWindow { Owner = this };
            window.RerunRequested += async () => await ShowDiagnosticsReport();
            window.Closed += (_, _) => session.DiagnosticsReport = null;
            session.DiagnosticsReport = window;
            window.SetReport(report, session.Meta.Name);
            window.Show();
        }
        else
        {
            session.DiagnosticsReport.SetReport(report, session.Meta.Name);
            session.DiagnosticsReport.Activate();
        }
    }

    // ---- Flight dynamics ----

    private async void OnFlightClick(object sender, RoutedEventArgs e) => await ShowFlightReport();

    /// <summary>
    /// Measure the design's atmospheric flight profile and show it. Cheap next to the rating (one walk of the
    /// placed parts plus the propulsion scan for the RCS figure), so it takes no progress dialog, but it still
    /// goes off-thread and behind the document freeze like every other engine read.
    /// </summary>
    private async Task ShowFlightReport()
    {
        if (_analysing || _doc is null || _catalog is null || _index is null) return;
        if (_doc.Placements.Count == 0)
        {
            Dlg.Show(this, "Place some parts before running the flight report.", "Flight Dynamics",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _analysing = true;
        // Every value the measurement needs, read HERE on the UI thread, then handed to a static helper. See
        // MeasureFlight for why the Ui.OffThread call cannot live in this method.
        var (doc, catalog, index, designName) = (_doc, _catalog, _index, _meta.Name);
        var session = _active;   // see ShowRatingReport: the window outlives this method, the shim does not
        FlightReport report;
        Mouse.OverrideCursor = Cursors.Wait;
        using (FreezeDoc())
        {
            try
            {
                report = await MeasureFlight(doc, catalog, index, designName);
            }
            finally
            {
                Mouse.OverrideCursor = null;
                _analysing = false;
            }
        }

        if (session.FlightReport is null)
        {
            var window = new FlightWindow(_settings) { Owner = this };
            window.RerunRequested += async () => await ShowFlightReport();
            window.Closed += (_, _) => session.FlightReport = null;
            session.FlightReport = window;
            window.SetReport(report);
            window.Show();
        }
        else
        {
            session.FlightReport.SetReport(report);
            session.FlightReport.Activate();
        }
    }

    /// <summary>
    /// The off-thread half of <see cref="ShowFlightReport"/>, deliberately <b>static</b> and in its own method.
    ///
    /// <para>The C# compiler puts every capture in one method-scope closure object, and
    /// <see cref="Ui.VerifyCaptures"/> walks that object's fields rather than only the ones this lambda reads. So
    /// a second lambda anywhere in the same method that captures <c>this</c> — and
    /// <c>window.RerunRequested += async () =&gt; await ShowFlightReport()</c> does exactly that — puts
    /// <c>&lt;&gt;4__this</c> on the shared closure and the guard rejects a lambda that touches nothing UI-owned.
    /// A static method has no <c>this</c> to capture, so the guard stays on rather than being opted out of.</para>
    /// </summary>
    private static Task<FlightReport> MeasureFlight(
        ShipDocument doc, Catalog catalog, DataIndex index, string designName) =>
        Ui.OffThread(() =>
        {
            var grid = ShipGrid.FromDocument(doc, catalog);
            // The RCS figures come from the propulsion port rather than being re-derived: the game's mixed engine
            // mode fires RCS alongside the rotors, so the flight report needs the same numbers the Ship Rating
            // shows. Both are needed, not just the thrust: the delta-v is what says whether the thrusters have
            // anything to throw, and how long they could hold the ship up if they do.
            var rcs = Propulsion.Estimate(doc, grid, catalog);
            return new FlightReport(
                FlightDynamics.Measure(doc, grid, catalog),
                Atmosphere.LoadBodies(index),
                rcs.RcsThrustNewtons, rcs.RcsDeltaV,
                designName);
        });

    // ---- Power budget ----

    private async void OnPowerClick(object sender, RoutedEventArgs e) => await ShowPowerReport();

    /// <summary>
    /// Measure the design's power budget and show it, or refresh the one already open. One walk of the parts plus
    /// the conduit floods PowerViz already runs, so no progress dialog, but off-thread and behind the document freeze
    /// like every other engine read.
    /// </summary>
    private async Task ShowPowerReport()
    {
        if (_analysing || _doc is null || _catalog is null) return;
        if (_doc.Placements.Count == 0)
        {
            Dlg.Show(this, "Place some parts before running the power budget.", "Power Budget",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _analysing = true;
        var (doc, catalog, designName) = (_doc, _catalog, _meta.Name);
        var session = _active;   // see ShowRatingReport: the window outlives this method, the shim does not
        PowerBudgetReport report;
        Mouse.OverrideCursor = Cursors.Wait;
        using (FreezeDoc())
        {
            try
            {
                report = await MeasurePower(doc, catalog);
            }
            finally
            {
                Mouse.OverrideCursor = null;
                _analysing = false;
            }
        }

        if (session.PowerReport is null)
        {
            var window = new PowerWindow { Owner = this };
            window.RerunRequested += async () => await ShowPowerReport();
            window.Closed += (_, _) => session.PowerReport = null;
            session.PowerReport = window;
            window.SetReport(report, designName);
            window.Show();
        }
        else
        {
            session.PowerReport.SetReport(report, designName);
            session.PowerReport.Activate();
        }
    }

    /// <summary>The off-thread half of <see cref="ShowPowerReport"/>, static for the reason
    /// <see cref="MeasureFlight"/> gives.</summary>
    private static Task<PowerBudgetReport> MeasurePower(ShipDocument doc, Catalog catalog) =>
        Ui.OffThread(() => PowerBudget.Measure(doc, ShipGrid.FromDocument(doc, catalog), catalog));

    // ---- Bill of materials ----

    private void OnMaterialsClick(object sender, RoutedEventArgs e)
    {
        if (_doc is null) return;
        if (_doc.Placements.Count == 0)
        {
            Dlg.Show(this, "Place some parts before opening the bill of materials.", "Bill of Materials",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // Scope to the current selection when one is active, else the whole ship.
        var selection = Board.SelectedPlacements();
        var (parts, scope) = selection.Count > 0
            ? ((IEnumerable<Placement>)selection, $"selection · {selection.Count} part{(selection.Count == 1 ? "" : "s")}")
            : (_doc.Placements, "whole ship");

        var bom = BillOfMaterials.Compute(_doc, parts);
        // The retrofit mode always nets the WHOLE design against the starting ship, so it gets its own bill even
        // when the scoped one is a selection. Computing it up front costs a walk of the placements and keeps the
        // report from needing the document at all.
        var whole = selection.Count > 0 ? BillOfMaterials.ComputeAll(_doc) : bom;
        new MaterialsReportWindow(bom, scope, whole, _catalog is null ? null : PickRetrofitSource) { Owner = this }
            .ShowDialog();
    }

    /// <summary>
    /// Open the item manifest, or bring the one already open back to the front and re-walk it (#36). Modeless and
    /// one per design, like the analysis reports: it lists what the design carries while you work down it, and its
    /// Show buttons point the canvas at a row, which is only worth anything if the canvas is still there.
    /// </summary>
    private void ShowManifest()
    {
        if (_doc is null) return;
        // The session and the document, not the shims: the window outlives this method, so its Closed handler and
        // its reveal callback must act on the design that opened it rather than on whichever tab is active when the
        // user gets round to using them. A document swap closes the window through CloseReports first.
        var session = _active;
        var doc = _doc;

        if (session.Manifest is { } already) { already.Refresh(); already.Activate(); return; }

        void Reveal(RenderItem item)
        {
            session.Board.SelectItem(item);
            session.Board.FocusTiles(ItemManifest.TilesOf(doc, item));
        }

        var window = new ManifestWindow(doc, session.Stack, Reveal) { Owner = this };
        window.Closed += (_, _) => session.Manifest = null;
        session.Manifest = window;
        window.Show();
    }

    /// <summary>
    /// Read a ship in purely to measure it: a saved design, a ship template, or a ship in a save. Nothing is
    /// imported — the document on the canvas is untouched and the ship read here is dropped as soon as its bill
    /// is counted, which is why none of this opens a tab of its own.
    ///
    /// <para>Null when the user backed out, or when the read failed and has already been reported.</para>
    /// </summary>
    private async Task<RetrofitPick?> PickRetrofitSource(Window owner)
    {
        if (_catalog is null) return null;

        var kindDlg = new ShipSourceDialog("Retrofit from which ship?",
            "The ship you'd be converting. Only its parts are counted. Your design is not touched.") { Owner = owner };
        if (kindDlg.ShowDialog() != true || kindDlg.Selected is not { } kind) return null;

        return kind switch
        {
            ShipSourceKind.Design => RetrofitFromDesign(owner),
            ShipSourceKind.Template => RetrofitFromTemplate(owner),
            ShipSourceKind.Save => await RetrofitFromSave(owner),
            _ => null,
        };
    }

    private RetrofitPick? RetrofitFromDesign(Window owner)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Choose the design to retrofit from",
            Filter = DesignFilters.Open,
        };
        if (dlg.ShowDialog(owner) != true) return null;

        try
        {
            var file = OplanFile.Load(dlg.FileName);
            var (doc, missing) = file.ToDocument(_catalog!);
            // A starting ship missing parts would under-count what it carries, which reads as material you need to
            // buy and already own. Say so rather than quietly producing a wrong bill.
            if (missing.Count > 0)
                Dlg.Warn(owner, "That design is missing mods",
                    $"{missing.Count} part(s) in “{DesignName(file, dlg.FileName)}” aren't in your current game and "
                    + "mods, so they can't be counted.\n\n"
                    + "The retrofit bill will over-state what you need by that much.");
            return new RetrofitPick(DesignName(file, dlg.FileName), BillOfMaterials.ComputeAll(doc));
        }
        catch (Exception ex)
        {
            Dlg.Error(owner, "Retrofit", "Couldn't read that design.\n\n" + ex.Message);
            return null;
        }
    }

    /// <summary>The friendliest name for a design read in for comparison: the name it carries, else its filename.</summary>
    private static string DesignName(OplanFile file, string path) =>
        file.Meta.Name is { Length: > 0 } n ? n : Path.GetFileNameWithoutExtension(path);

    private RetrofitPick? RetrofitFromTemplate(Window owner)
    {
        if (_index is null) return null;

        var ships = TemplateImport.ListShipFiles(_index);
        if (ships.Count == 0)
        {
            Dlg.Info(owner, "Retrofit", "No ship templates were found in your game data.");
            return null;
        }

        var browser = new TemplateBrowserDialog(ships) { Title = "Retrofit from which template?", Owner = owner };
        if (browser.ShowDialog() != true || browser.Selected is not { } entry) return null;

        try
        {
            // Structure only: the bill counts placed parts, so reading a hold full of cargo would be work for
            // nothing on what is already the slowest half of picking a starting ship.
            var result = TemplateImport.LoadFile(entry.Path, _catalog!, ImportOptions.LayoutOnly);
            return new RetrofitPick(result.ShipName, BillOfMaterials.ComputeAll(result.Doc));
        }
        catch (Exception ex)
        {
            Dlg.Error(owner, "Retrofit", "Couldn't read that ship template.\n\n" + ex.Message);
            return null;
        }
    }

    private async Task<RetrofitPick?> RetrofitFromSave(Window owner)
    {
        if (_env is null) return null;

        var saves = SaveImport.ListSaves(_env);
        if (saves.Count == 0)
        {
            Dlg.Info(owner, "Retrofit", "No save games found in your Ostranauts Saves folder.");
            return null;
        }

        var picker = new SavePickerDialog(saves, "Retrofit from a ship in which save?",
            "Counts the ship's parts. Nothing is written or imported.",
            "Choose save") { Owner = owner };
        if (picker.ShowDialog() != true || picker.Selected is not { } save) return null;

        var ships = SaveImport.ListPlayerShips(save.ZipPath);
        if (ships.Count == 0)
        {
            Dlg.Warn(owner, "Retrofit",
                "Couldn't find a ship in that save (no owned ships and no current ship on record).");
            return null;
        }

        var shipDlg = new ShipChoiceDialog(save.Name, ships) { Owner = owner };
        if (shipDlg.ShowDialog() != true || shipDlg.Selected is not { } chosen) return null;

        var (catalog, zip, regId) = (_catalog!, save.ZipPath, chosen.RegId);
        try
        {
            var result = await Ui.OffThread(
                () => SaveImport.ImportShipLayout(zip, regId, catalog, ImportOptions.LayoutOnly));
            return new RetrofitPick(chosen.Name, BillOfMaterials.ComputeAll(result.Doc));
        }
        catch (Exception ex)
        {
            Dlg.Error(owner, "Retrofit", "Couldn't read that ship.\n\n" + ex.Message);
            return null;
        }
    }

    private void UpdateProblems(List<Problem> problems)
    {
        _lastProblems = problems;

        // Split into shown vs. dismissed (a warning whose DismissKey the user hid — see ShipDocument.DismissedAlerts).
        var dismissedKeys = _doc?.DismissedAlerts ?? [];
        var shown = problems.Where(p => p.DismissKey is null || !dismissedKeys.Contains(p.DismissKey)).ToList();

        var blocking = shown.Where(p => p.Severity == ProblemSeverity.Blocking).ToList();
        var warnings = shown.Where(p => p.Severity == ProblemSeverity.Warning).ToList();

        // hazard-tint the tiles of every socket-illegal / unconstructible placement (NOT the airtightness leak
        // points — those are a dismissible warning with their own on-demand "Show" highlight, not a red tint).
        Board.SetIllegalCells([.. shown.Where(p => p.Cells is not null && p.DismissKey is null).SelectMany(p => p.Cells!).Distinct()]);

        // Put back whatever the user had on the plan, from the NEW scan's cells: the highlight follows the problem
        // through the edit that re-ran the scan, and goes when the problem does. A place the user was stepping
        // through that no longer exists (they fixed the last one) falls back to the last place that still does.
        if (_active.ProblemFocus is { } focus)
        {
            var showing = shown.FirstOrDefault(p => p.Key == focus.Key);
            if (showing is null || showing.Places.Count == 0)
            {
                _active.ProblemFocus = null;
                Board.SetLeakCells([]);
            }
            else
            {
                var i = focus.IsAll ? ProblemFocus.All : Math.Min(focus.Instance, showing.Places.Count - 1);
                if (i != focus.Instance) _active.ProblemFocus = focus with { Instance = i };
                Board.SetLeakCells(i < 0 ? showing.Cells! : showing.Places[i].Cells);
            }
        }

        BadgeBlocking.Visibility = blocking.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        BadgeBlockingText.Text = $"!  {blocking.Count}";
        BadgeBlocking.ToolTip = blocking.Count > 0 ? string.Join("\n", blocking.Select(p => p.Title)) : null;
        BadgeWarning.Visibility = warnings.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        BadgeWarningText.Text = $"⚠  {warnings.Count}";
        BadgeWarning.ToolTip = warnings.Count > 0 ? string.Join("\n", warnings.Select(p => p.Title)) : null;

        ProblemsPanel.Children.Clear();
        _problemRowRefreshers.Clear();   // the rows they belonged to are gone
        if (shown.Count == 0)
        {
            ProblemsPanel.Children.Add(new TextBlock
            {
                Text = dismissedKeys.Count > 0 ? "None showing." : "None found.",
                Foreground = ThemeManager.Good,
            });
            ProblemsPanel.Children.Add(new TextBlock
            {
                Text = "Placement is checked live. Run Ship Rating for rooms, airtightness and certification.",
                Foreground = ThemeManager.Dim,
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 3, 0, 0),
            });
        }
        else
        {
            foreach (var problem in shown.OrderByDescending(p => p.Severity))
                ProblemsPanel.Children.Add(ProblemRow(problem));
        }

        // "Restore Alerts" appears under the list whenever anything is dismissed (whether or not it currently applies).
        if (dismissedKeys.Count > 0)
        {
            var restore = new Button
            {
                Content = $"Restore Alerts ({dismissedKeys.Count})",
                Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 8, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left, Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = "Bring back the warnings you dismissed.",
            };
            restore.Click += (_, _) => RestoreDismissedAlerts();
            ProblemsPanel.Children.Add(restore);
        }
    }

    /// <summary>
    /// One problem as an expandable row: a coloured title, action buttons (Show, Next when it applies in more than
    /// one place, and Dismiss for a dismissible warning), a line saying what is on the plan while this problem is
    /// showing, and the detail revealed on expand, with the places listed so any one can be jumped to (#78).
    ///
    /// <para><b>Show</b> is a toggle: checked while this problem's highlight is on the plan, so the list says which
    /// entry the cyan on the canvas belongs to, and a second click clears it. <b>Next</b> steps through the places
    /// one at a time, zooming to each, which is how a problem scattered across a big ship gets found without
    /// playing hunt-the-tile over a zoomed-out plan. Show puts every place back on and resets the step.</para>
    ///
    /// <para>The title and the buttons are <b>stacked</b>, not side by side. They used to share a DockPanel with
    /// the buttons docked right, which works until the title is long: the inspector is a narrow column, the two
    /// fixed-width buttons take their share of it first, and the title wraps into whatever is left — three or
    /// four characters per line for "1 sealed-off compartment". Giving the title the full width and putting the
    /// buttons under it costs one row of height and makes every problem legible at any panel width.</para>
    /// </summary>
    private FrameworkElement ProblemRow(Problem problem)
    {
        var color = problem.Severity == ProblemSeverity.Blocking ? ThemeManager.Bad : ThemeManager.Warn;
        var places = problem.Places;
        // Read live, never captured: the row is refreshed in place when the focus moves (see RefreshProblemRows),
        // so a handler has to see the focus as it is at the click, not as it was when the row was built.
        ProblemFocus? OwnFocus() => _active.ProblemFocus is { } f && f.Key == problem.Key ? f : null;

        var header = new StackPanel { Margin = new Thickness(0, 1, 0, 2) };
        header.Children.Add(new TextBlock
        {
            Text = "● " + problem.Title, Foreground = color, TextWrapping = TextWrapping.Wrap,
        });

        // One row under the title, left-aligned and in reading order (Show, Next, then Dismiss).
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal, Margin = new Thickness(11, 4, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
        };

        ToggleButton? show = null;
        if (places.Count > 0)
        {
            // A ToggleButton and its native checked state, never a hand-set background (CONVENTIONS).
            show = new ToggleButton
            {
                Content = "Show", FontSize = 11, MinWidth = 0,
                Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(0, 0, 6, 0),
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = places.Count > 1
                    ? "Highlight every place this applies and zoom to them. Click again to clear."
                    : "Highlight it on the plan and zoom to it. Click again to clear.",
            };
            show.Click += (_, e) =>
            {
                e.Handled = true;
                if (OwnFocus() is not null) ClearProblemFocus();
                else FocusProblem(problem, ProblemFocus.All);
            };
            actions.Children.Add(show);

            if (places.Count > 1)
            {
                var next = ActionButton("Next", "Step through the places one at a time, zooming to each.");
                next.Click += (_, e) =>
                {
                    e.Handled = true;
                    FocusProblem(problem, OwnFocus() is { IsAll: false } at ? (at.Instance + 1) % places.Count : 0);
                };
                actions.Children.Add(next);
            }
        }
        if (problem.DismissKey is { } key)
        {
            var dismiss = ActionButton("Dismiss", "Hide this warning. Restore Alerts brings it back.");
            dismiss.Click += (_, e) => { e.Handled = true; DismissAlert(key); };
            actions.Children.Add(dismiss);
        }
        if (actions.Children.Count > 0) header.Children.Add(actions);

        // What the cyan on the plan is, while it is this problem's: all of it, or which one of how many. Always in
        // the tree and collapsed when not showing, so moving the focus changes text rather than layout.
        var status = new TextBlock
        {
            Foreground = ThemeManager.Dim, FontSize = 11, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(11, 3, 0, 0), Visibility = Visibility.Collapsed,
        };
        header.Children.Add(status);

        var body = new StackPanel { Margin = new Thickness(11, 2, 2, 4) };
        body.Children.Add(new TextBlock
        {
            Text = problem.Detail, Foreground = ThemeManager.Dim, FontSize = 12, TextWrapping = TextWrapping.Wrap,
        });
        var lines = new List<(int Index, TextBlock Line)>();
        if (places.Count > 1)
        {
            // Each place by name, and a click goes straight to it. Capped, because a design can have fifty unpowered
            // lights, and Next walks the whole list anyway.
            const int cap = 12;
            for (var i = 0; i < Math.Min(places.Count, cap); i++)
            {
                var index = i;
                var line = new TextBlock
                {
                    FontSize = 11, TextWrapping = TextWrapping.Wrap, Cursor = System.Windows.Input.Cursors.Hand,
                    Margin = new Thickness(0, i == 0 ? 4 : 1, 0, 0), ToolTip = "Highlight this one and zoom to it.",
                };
                line.MouseLeftButtonDown += (_, e) => { e.Handled = true; FocusProblem(problem, index); };
                body.Children.Add(line);
                lines.Add((index, line));
            }
            if (places.Count > cap)
                body.Children.Add(new TextBlock
                {
                    Text = $"   and {places.Count - cap} more. Next steps through them all.",
                    Foreground = ThemeManager.Dim, FontSize = 11, TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 1, 0, 0),
                });
        }

        var row = new Expander
        {
            Header = header,
            Foreground = color,
            Margin = new Thickness(0, 1, 0, 1),
            Content = body,
            IsExpanded = _active.ExpandedProblems.Contains(problem.Key),   // survives the rebuild after every scan
        };
        row.Expanded += (_, _) => _active.ExpandedProblems.Add(problem.Key);
        row.Collapsed += (_, _) => _active.ExpandedProblems.Remove(problem.Key);

        // Everything about this row that depends on the focus, redone in place when it moves. The row itself is
        // never rebuilt for a focus change: rebuilding re-creates the Expanders, and each one plays its open
        // animation as it arrives, so the whole list folded and unfolded on every click of Next.
        void Refresh()
        {
            var focus = OwnFocus();
            if (show is not null) show.IsChecked = focus is not null;
            status.Visibility = focus is null ? Visibility.Collapsed : Visibility.Visible;
            if (focus is { } showing)
                status.Text = showing.IsAll
                    ? places.Count == 1 ? "Showing on the plan" : $"Showing all {places.Count}"
                    : $"{showing.Instance + 1} of {places.Count}: {places[showing.Instance].Label}";
            foreach (var (i, line) in lines)
            {
                var current = focus is { IsAll: false } at && at.Instance == i;
                line.Text = (current ? "▸ " : "   ") + places[i].Label;
                line.Foreground = current ? ThemeManager.Ink : ThemeManager.Accent;
            }
        }
        _problemRowRefreshers.Add(Refresh);
        Refresh();
        return row;

        // MinWidth 0 because the Fluent default is wide enough that two of them would not fit side by side in a
        // narrow inspector, which is the shape this layout exists to fix.
        static Button ActionButton(string content, string tip) => new()
        {
            Content = content, ToolTip = tip, FontSize = 11, MinWidth = 0,
            Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(0, 0, 6, 0),
            Cursor = System.Windows.Input.Cursors.Hand,
        };
    }

    /// <summary>One per row in the Problems panel: redoes the row's Show state, counter line and place markers from
    /// the session's focus. Filled by <see cref="ProblemRow"/>, emptied by <see cref="UpdateProblems"/>.</summary>
    private readonly List<Action> _problemRowRefreshers = [];

    /// <summary>Bring every row's focus-dependent state up to date without rebuilding the panel.</summary>
    private void RefreshProblemRows()
    {
        foreach (var refresh in _problemRowRefreshers) refresh();
    }

    /// <summary>Put one problem on the plan: every place it applies (<see cref="ProblemFocus.All"/>) or one of
    /// them, highlighted and zoomed to, and remembered on the session so the next scan can put it back. The rows
    /// are refreshed in place for the Show state and the counter line.</summary>
    private void FocusProblem(Problem problem, int instance)
    {
        var places = problem.Places;
        if (places.Count == 0) return;
        if (instance >= places.Count) instance = 0;
        _active.ProblemFocus = new ProblemFocus(problem.Key, instance);
        var cells = instance < 0 ? problem.Cells! : places[instance].Cells;
        Board.SetLeakCells(cells);
        Board.FocusTiles(cells);
        RefreshProblemRows();
    }

    /// <summary>Take the problem highlight off the plan (Show clicked while checked).</summary>
    private void ClearProblemFocus()
    {
        _active.ProblemFocus = null;
        Board.SetLeakCells([]);
        RefreshProblemRows();
    }

    /// <summary>
    /// A report (Ship Rating, the docking check) putting its own tiles on the plan. It draws through the same
    /// highlight the Problems list uses, so whatever problem was showing lets go first: otherwise the next scan
    /// would put the problem's tiles back over the report's.
    /// </summary>
    private void ShowReportCells(DocumentSession session, IReadOnlyList<(int X, int Y)> cells)
    {
        var hadFocus = session.ProblemFocus is not null;
        session.ProblemFocus = null;
        session.Board.SetLeakCells(cells);
        if (hadFocus && ReferenceEquals(session, _active)) RefreshProblemRows();   // un-check its Show
    }

    /// <summary>Dismiss a warning by key (persisted in the .oplan), clear any leak highlight, and re-render the
    /// problems from the last scan — no re-scan needed, since dismissal only filters the display. A problem that
    /// was showing on the plan is let go by UpdateProblems, which no longer finds it among the shown ones.</summary>
    private void DismissAlert(string key)
    {
        if (RefuseIfReadOnly()) return;   // dismissals are saved in the .oplan, so they are an edit
        if (_doc is null || !_doc.DismissAlert(key)) return;
        Board.SetLeakCells([]);   // if the dismissed warning's leak points were showing, drop them
        _stateDirty = true;
        RefreshChrome();
        UpdateProblems(_lastProblems);
    }

    /// <summary>Restore every dismissed warning (the "Restore Alerts" button).</summary>
    private void RestoreDismissedAlerts()
    {
        if (RefuseIfReadOnly()) return;
        if (_doc is null || !_doc.RestoreAlerts()) return;
        _stateDirty = true;
        RefreshChrome();
        UpdateProblems(_lastProblems);
    }

    private void RefreshChrome()
    {
        var locked = _active.ReadOnly;
        BtnUndo.IsEnabled = _stack.CanUndo && !locked;
        BtnRedo.IsEnabled = _stack.CanRedo && !locked;
        BtnLock.Visibility = locked || _doc?.FilePath is not null ? Visibility.Visible : Visibility.Collapsed;
        BtnLock.IsChecked = locked;
        ReadOnlyBadge.Visibility = locked ? Visibility.Visible : Visibility.Collapsed;
        var name = _doc?.FilePath is { } f ? Path.GetFileNameWithoutExtension(f) : _meta.Name;
        var star = _stack.Dirty || _stateDirty ? " *" : "";
        var incomplete = _unresolvedParts.Count > 0 ? "  ⚠ MISSING MODS (read-only)" : "";
        var readOnly = locked ? "  🔒 READ ONLY" : "";
        TxtDoc.Text = name + star + incomplete + readOnly;
        SetDocByline();
        Title = $"Ostraplan v{AppVersion} — {name}{star}{incomplete}{readOnly}";
        SyncDocumentKindChrome();
        RefreshDocTabs();   // the strip carries the same name and the same unsaved star, for every open design
    }

    // ---- workspace panes (palette / inspector): resize, remember, collapse ----

    /// <summary>The narrowest either pane may be <b>dragged</b>. A panel thinner than this shows nothing useful:
    /// the palette loses its part names entirely and the inspector's values wrap to one word a line, so a drag
    /// that goes further is not resizing, it is breaking the panel by accident.</summary>
    private const double PaneMinWidth = 200;

    /// <summary>Narrower than this and a pane counts as collapsed rather than merely thin. Only the deliberate
    /// gesture reaches it (F2 / F3, or a double-click on the divider), because <see cref="PaneMinWidth"/> stops a
    /// drag well above it.</summary>
    private const double PaneCollapsedBelow = 40;

    /// <summary>Put the panes back at the widths the user last left them. Called once the window is up, because a
    /// collapsed pane must also be hidden and not merely zero-wide: a Border of zero width still measures its
    /// content, and the palette's tab strip is not free to measure.</summary>
    private void RestorePaneWidths()
    {
        ApplyPaneWidth(ColPalette, PalettePane, _settings.PaletteWidth);
        ApplyPaneWidth(ColInspector, InspectorPane, _settings.InspectorWidth);
    }

    /// <summary>
    /// Put one pane at a width, or collapse it.
    ///
    /// <para><b>The minimum is applied and removed here rather than declared once in XAML</b>, because the two
    /// things it has to serve pull against each other: a floor that stops a drag making the panel unusable, and a
    /// collapse that takes it to nothing. A column cannot be driven below its own <c>MinWidth</c>, so a fixed one
    /// would make the collapse gesture a no-op. It goes on while the pane is shown and comes off to hide it.</para>
    /// </summary>
    private static void ApplyPaneWidth(ColumnDefinition col, UIElement pane, double width)
    {
        var collapsed = width < PaneCollapsedBelow;
        col.MinWidth = collapsed ? 0 : PaneMinWidth;
        col.Width = new GridLength(collapsed ? 0 : Math.Max(width, PaneMinWidth));
        pane.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Persist both widths once a drag ends, rather than on every pixel of it: the settings file is
    /// written on save, and a drag would otherwise write it a hundred times.</summary>
    private void OnSplitterDragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        StorePaneWidth(ColPalette, PalettePane, w => _settings.PaletteWidth = w, w => _settings.PaletteRestoreWidth = w);
        StorePaneWidth(ColInspector, InspectorPane, w => _settings.InspectorWidth = w, w => _settings.InspectorRestoreWidth = w);
        _settings.Save();
    }

    /// <summary>Record a pane's width, and separately the width to spring back to. A drag that collapses a pane
    /// must not overwrite the restore width with zero, or un-collapsing it would open it at nothing.</summary>
    private static void StorePaneWidth(ColumnDefinition col, UIElement pane, Action<double> width, Action<double> restore)
    {
        var w = col.ActualWidth;
        ApplyPaneWidth(col, pane, w);
        if (w < PaneCollapsedBelow) { width(0); return; }   // the restore width is left alone, or reopening gives nothing
        // Read back what was actually applied rather than what was dragged: pulling a collapsed pane back out
        // starts from zero with no minimum in force, so the drag can end below the floor and be snapped up to it.
        width(col.Width.Value);
        restore(col.Width.Value);
    }

    private void OnPaletteSplitterDoubleClick(object sender, MouseButtonEventArgs e) => TogglePalettePane();
    private void OnInspectorSplitterDoubleClick(object sender, MouseButtonEventArgs e) => ToggleInspectorPane();

    /// <summary>Hide the palette, or bring it back at the width it was last dragged to. F2, and a double-click on
    /// its splitter.</summary>
    private void TogglePalettePane()
    {
        var showing = ColPalette.ActualWidth >= PaneCollapsedBelow;
        ApplyPaneWidth(ColPalette, PalettePane, showing ? 0 : _settings.PaletteRestoreWidth);
        _settings.PaletteWidth = showing ? 0 : _settings.PaletteRestoreWidth;
        _settings.Save();
    }

    /// <summary>The inspector's equivalent of <see cref="TogglePalettePane"/>. F3.</summary>
    private void ToggleInspectorPane()
    {
        var showing = ColInspector.ActualWidth >= PaneCollapsedBelow;
        ApplyPaneWidth(ColInspector, InspectorPane, showing ? 0 : _settings.InspectorRestoreWidth);
        _settings.InspectorWidth = showing ? 0 : _settings.InspectorRestoreWidth;
        _settings.Save();
    }

    /// <summary>How much width the design's name is entitled to before the view toggles are pushed onto a second
    /// row. Not a minimum the name is held to (it trims, and a narrow window may still leave it less than this):
    /// it is the point at which the ribbon stops being worth keeping on one line.</summary>
    private const double RibbonNameFloor = 170;

    /// <summary>Which arrangement is live, so the attached properties are written only when it actually changes.
    /// Null until the first layout pass, which is what makes that first pass apply rather than skip.</summary>
    private bool? _ribbonOneRow;

    private void OnRibbonSizeChanged(object sender, SizeChangedEventArgs e) => RelayoutRibbon();

    /// <summary>
    /// Put the view toggles on their own row only when one row cannot hold everything (#49).
    ///
    /// <para>A permanent second row fixed the vanishing ship name but spent a strip of vertical space on every
    /// window wide enough not to need it, and left the name floating in the middle of a mostly empty row. So the
    /// toggles ride row 0 beside the actions while there is room, and drop to row 1 when there is not.</para>
    ///
    /// <para><b>This must not oscillate</b>, which is the trap with any layout that reacts to its own size. The
    /// decision is made from the three toolbars' <see cref="UIElement.DesiredSize"/>, never from ActualWidth: a
    /// test on ActualWidth flips forever, because dropping the toggles widens the name column, which then says there
    /// is room to bring them back up. The same holds for any number the move itself changes, and the toggles'
    /// leading separator is one. It collapses on row 1, so its 15px vanished from the toggles' desired width, and a
    /// window within 15px of the switch dropped the toggles, found room, raised them and dropped them again about
    /// twice a second (#75). So the separator is counted at its full width whichever row it is on.</para>
    /// </summary>
    internal void RelayoutRibbon()
    {
        var available = RibbonGrid.ActualWidth;
        if (available <= 0) return;

        var sep = RibbonTogglesSep;
        var togglesOnOneRow = RibbonToggles.DesiredSize.Width - sep.DesiredSize.Width
                            + sep.Width + sep.Margin.Left + sep.Margin.Right;
        var needed = RibbonActions.DesiredSize.Width + togglesOnOneRow
                   + RibbonRight.DesiredSize.Width + RibbonNameFloor;
        var oneRow = available >= needed;
        if (_ribbonOneRow == oneRow) return;
        _ribbonOneRow = oneRow;

        Grid.SetRow(RibbonToggles, oneRow ? 0 : 1);
        Grid.SetColumn(RibbonToggles, oneRow ? 1 : 0);
        Grid.SetColumnSpan(RibbonToggles, oneRow ? 1 : 4);
        RibbonToggles.Margin = oneRow ? new Thickness(0) : new Thickness(0, 5, 0, 0);
        // The separator divides the toggles from the actions beside them. On its own row it would be a rule
        // hanging off the left edge with nothing to its left to divide.
        RibbonTogglesSep.Visibility = oneRow ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// The line under the design's name: its in-game identity, as far as it has one. Make, model and designation
    /// are what the Ship Info dialog collects and what the export writes onto the ship, so this is the identity a
    /// player would read off the transponder rather than a second helping of the file name above it.
    ///
    /// <para>Hidden outright when none of the three is set, which is every new design. Reserving an empty line
    /// would push the name off the ribbon's vertical centre and say nothing: the byline is here to use room the
    /// second row had already taken (#49), not to claim room of its own.</para>
    /// </summary>
    private void SetDocByline()
    {
        var line = string.Join(" · ", new[] { _meta.Make, _meta.Model, _meta.Designation }
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => v.Trim()));
        TxtDocByline.Text = line;
        TxtDocByline.Visibility = line.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// Point the vessel-only chrome at what the document actually is. A residence has no drive and no nav
    /// (GAME-INTERNALS §19), so the nav-console checklist has nothing to check and would report a near-total
    /// failure on a design where nothing is wrong; it is disabled with the reason on its tooltip rather than
    /// left to produce that. The Ship Rating button stays live because its report is also the rooms,
    /// certification and airtightness report, all of which apply unchanged — it re-headlines instead (see
    /// <see cref="RatingReportWindow"/>). Flight Dynamics is gated where its menu is built.
    /// </summary>
    private void SyncDocumentKindChrome()
    {
        var residence = _doc?.IsResidence == true;

        BtnRating.Content = residence ? "Residence Report" : "Ship Rating";
        BtnRating.ToolTip = residence
            ? "Analyse rooms, airtightness and certification"
            : "Analyse rooms, airtightness, certification and Ship Rating";

        // Never re-enable mid-analysis: ShowRatingReport/ShowDiagnosticsReport own the button state while a run
        // is in flight, and this method is reached from OnDocChanged, which a completing run can race.
        if (!_analysing) BtnDiagnostics.IsEnabled = !residence;
        BtnDiagnostics.ToolTip = residence
            ? "Not available for a residence, which has no nav console, drive or transponder"
            : "The game's nav-console checklist: transponder, antenna, reactor, thrusters, power and life support";
    }

    private bool ConfirmDiscardChanges()
    {
        if (_doc is null || (!_stack.Dirty && !_stateDirty)) return true;
        var name = _doc.FilePath is { } f ? Path.GetFileNameWithoutExtension(f) : _meta.Name;

        // An incomplete design (missing-mod parts) is saveable too, on confirmation — Save() asks about dropping
        // them, and Cancel there falls back out through here. So it needs no special case: offering a Save that
        // silently failed was the reason this branch existed.
        return Dlg.Choose(this, DlgKind.Info, "Save changes?",
            $"“{name}” has unsaved changes.", "Save", "Don't save") switch
        {
            MessageDialog.Choice.Primary => Save(),
            MessageDialog.Choice.Secondary => true,
            _ => false,
        };
    }

    private bool Save()
    {
        if (_doc is null || _index is null) return false;
        if (_active.ReadOnly) return SaveEditableCopy();
        if (!GuardIncompleteSave()) return false;
        if (_doc.FilePath is null) return SaveAs();
        if (SaveTarget(_doc.FilePath) is not { } path) return false;
        try
        {
            var file = OplanFile.FromDocument(_doc, _index, _meta);
            file.ViewRot = Board.ViewRot;   // reopen in the orientation it was saved in
            file.Save(path);
        }
        catch (Exception ex)
        {
            Dlg.Show(this, ex.Message, "Save failed", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        // Moved onto the converted file only once it has been written, so a save that fails leaves the tab on the
        // file that still holds the design.
        if (path != _doc.FilePath)
        {
            AuditLog.Add($"Converted {_doc.FilePath} to {Path.GetFileName(path)}; the .oplan is left as it was.");
            _settings.RecentFiles.Remove(_doc.FilePath);
            _doc.FilePath = path;
        }
        _stack.MarkSaved();
        _stateDirty = false;
        DropBackup(_active);   // the file is the design now; a backup left until the next tick would outlive a crash
        AuditLog.Add($"Saved {_doc.FilePath}.");
        _settings.Touch(_doc.FilePath);
        _settings.Save();
        return true;
    }

    private bool SaveAs()
    {
        if (_doc is null) return false;
        if (_active.ReadOnly) return SaveEditableCopy();
        if (!GuardIncompleteSave()) return false;
        var dlg = new SaveFileDialog
        {
            Filter = DesignFilters.Save,
            FilterIndex = DesignFilters.SaveIndexFor(_active.KeepPlain),
            FileName = string.Join("_", _meta.Name.Split(Path.GetInvalidFileNameChars())),
        };
        if (dlg.ShowDialog(this) != true) return false;
        // Two tabs on one file both write it (see DesignPath), so a design cannot be saved over one open elsewhere.
        if (SessionFor(dlg.FileName) is { } open && !ReferenceEquals(open, _active))
        {
            Dlg.Warn(this, "Save As", $"{Path.GetFileName(dlg.FileName)} is open in another tab. " +
                "Pick another name, or close that tab first.");
            return false;
        }
        _doc.FilePath = dlg.FileName;
        _meta.Name = Path.GetFileNameWithoutExtension(dlg.FileName);
        // Picking the uncompressed type is an answer in itself, so the save that follows does not ask again.
        _active.KeepPlain = !OplanFile.IsCompressed(dlg.FileName);
        return Save();
    }

    /// <summary>
    /// Where Ctrl+S writes a design whose file is <paramref name="path"/>: that file, or for a plain <c>.oplan</c>
    /// the <c>.oplanz</c> beside it, the format designs are now saved in. Converting is said first rather than done
    /// unannounced, since the design's file changes name. The <c>.oplan</c> is left exactly as it was, so nothing
    /// that points at it breaks and nothing is deleted. Keep .oplan holds for the rest of the tab's life (see
    /// <see cref="DocumentSession.KeepPlain"/>), for anyone who keeps designs as readable JSON. Null when the user
    /// cancels, in which case nothing is saved.
    /// </summary>
    private string? SaveTarget(string path)
    {
        if (_active.KeepPlain || !OplanFile.IsPlain(path)) return path;
        var twin = OplanFile.CompressedTwin(path);
        // Both files are open, each in its own tab. Writing this one over the other would undo that tab's work, so
        // this design stays where it is.
        if (SessionFor(twin) is { } open && !ReferenceEquals(open, _active)) return path;

        var replaces = File.Exists(twin)
            ? $"\n\nThere is already a {Path.GetFileName(twin)} in that folder, which this replaces."
            : "";
        var choice = Dlg.Choose(this, DlgKind.Info, "Save as .oplanz?",
            $"Designs are now saved compressed, at a fraction of the size. “{_active.DisplayName}” will be saved as " +
            $"{Path.GetFileName(twin)}, and {Path.GetFileName(path)} is left as it is.{replaces}",
            "Save as .oplanz", "Keep .oplan");
        if (choice == MessageDialog.Choice.Cancel) return null;
        if (choice == MessageDialog.Choice.Primary) return twin;
        _active.KeepPlain = true;
        return path;
    }

    /// <summary>
    /// Saving a design whose .oplan referenced parts from mods that aren't loaded <b>drops those parts for good</b>
    /// — the file is rewritten from what's on the canvas, and they never made it there. That is only ever a
    /// mistake or a decision, so ask rather than assume either: the design is read-only until the user says which.
    ///
    /// <para>Confirming is a real answer, not a bypass. Dropping the parts is exactly right when the mod is one
    /// the user has deliberately moved off, and refusing outright left them with no way to say so short of hand
    /// editing the file. So the choice sticks: the parts leave <see cref="_unresolvedParts"/>, the design becomes
    /// complete as it now stands, and the standing warning clears.</para>
    ///
    /// <para>Returns true when it's safe to save. See <see cref="_unresolvedParts"/>.</para>
    /// </summary>
    private bool GuardIncompleteSave()
    {
        if (_unresolvedParts.Count == 0) return true;

        var dropped = _unresolvedParts;
        if (!Dlg.Confirm(this, DlgKind.Danger, "Save without the missing-mod parts?",
                $"{dropped.Count} part(s) in this design come from mods that aren't loaded:\n\n" +
                FormatMissingDefs(dropped) +
                "\n\nSaving now drops them for good.\n\n" +
                "To keep them, cancel, enable the mods and reopen this design.",
                "Save without them"))
            return false;

        var names = string.Join(", ", dropped.Select(m => m.Def).Where(d => d.Length > 0).Distinct());
        AuditLog.Add($"Dropped {dropped.Count} missing-mod part(s) from \"{_meta.Name}\" on the user's say-so: {names}");
        _unresolvedParts = [];   // decided: the design is complete as it now stands, so the read-only hold lifts
        RefreshChrome();
        return true;
    }

    // ---- auto-save ----

    /// <summary>
    /// Take a rotating snapshot of the open design (see <see cref="AutoSaveStore"/>). Opt-in, and deliberately not a
    /// save: it writes into <c>%APPDATA%\Ostraplan\autosave</c> and never touches the user's own .oplan, so the
    /// unsaved-changes star stays up and Ctrl+S remains the only thing that writes the file they opened.
    ///
    /// <para>A tick is skipped when there is nothing worth snapshotting, or when taking one would be wrong: no
    /// document, no unsaved changes, a design held read-only because its mods are missing (the .oplan on disk is the
    /// complete one, and a snapshot would be the version with the parts dropped), or an engine reading the live
    /// document off-thread.</para>
    /// </summary>
    private void RunAutoSave()
    {
        if (_index is null || _freeze.IsFrozen) return;
        // Every open design, not only the one on screen. A tab left in the background is exactly the work a crash
        // would be most annoying to lose, and each design keeps its own rotation (see AutoSaveStore).
        foreach (var session in _sessions) RunAutoSave(session);
    }

    /// <inheritdoc cref="RunAutoSave()"/>
    private void RunAutoSave(DocumentSession session)
    {
        if (session.Doc is not { } doc || _index is null) return;
        if (!session.Dirty) return;
        if (session.UnresolvedParts.Count > 0) return;

        var name = doc.FilePath is { } f ? Path.GetFileNameWithoutExtension(f) : session.Meta.Name;
        try
        {
            var file = OplanFile.FromDocument(doc, _index, session.Meta);
            file.ViewRot = session.Board.ViewRot;   // a recovered snapshot reopens in the orientation it was taken in
            var written = AutoSaveStore.Default.Write(
                file, name, doc.FilePath, AutoSaveStore.ClampKeep(_settings.AutoSaveKeep), DateTime.Now,
                session.UntitledSlot);
            AuditLog.Add($"Auto-saved \"{name}\" to {written}.");
        }
        catch (Exception ex)
        {
            AuditLog.Add($"Auto-save of \"{name}\" failed: {ex.Message}");
            if (_autoSaveWarned) return;
            _autoSaveWarned = true;   // said once, then only logged — a broken folder must not interrupt every interval
            Dlg.Warn(this, "Auto-save failed",
                "Ostraplan could not write an auto-save snapshot:\n\n" + ex.Message + "\n\n" +
                "Auto-save keeps trying but won't say so again this session. Save your work with Ctrl+S.");
        }
    }

    /// <summary>Start, stop, or re-interval the auto-save timer from the current settings. Called at startup and
    /// after any change to the switch or the interval.</summary>
    private void RestartAutoSaveTimer()
    {
        _autoSaveTimer.Stop();
        if (!_settings.AutoSave) return;
        _autoSaveTimer.Interval = TimeSpan.FromMinutes(AutoSaveStore.ClampMinutes(_settings.AutoSaveMinutes));
        _autoSaveTimer.Start();
    }

    private void SetAutoSaveEnabled(bool on)
    {
        _settings.AutoSave = on;
        _settings.Save();
        _autoSaveWarned = false;   // a fresh opt-in earns a fresh warning if the store still can't be written
        RestartAutoSaveTimer();
        AuditLog.Setting("Auto-save", on
            ? $"on, every {AutoSaveStore.ClampMinutes(_settings.AutoSaveMinutes)} min, keeping " +
              $"{AutoSaveStore.ClampKeep(_settings.AutoSaveKeep)} per design"
            : "off");
    }

    /// <summary>Persist the auto-save interval and restart the timer on it, so a change takes effect from now rather
    /// than after the interval already running has elapsed.</summary>
    private void SetAutoSaveMinutes(double minutes)
    {
        // AwayFromZero, to match how the row's numeric box formats the same slider value
        var value = AutoSaveStore.ClampMinutes((int)Math.Round(minutes, MidpointRounding.AwayFromZero));
        if (value == _settings.AutoSaveMinutes) return;
        _settings.AutoSaveMinutes = value;
        _settings.Save();
        RestartAutoSaveTimer();
    }

    /// <summary>Persist how many snapshots each design keeps. Lowering it takes effect on that design's next
    /// snapshot, which is when its set is next rotated.</summary>
    private void SetAutoSaveKeep(double keep)
    {
        var value = AutoSaveStore.ClampKeep((int)Math.Round(keep, MidpointRounding.AwayFromZero));
        if (value == _settings.AutoSaveKeep) return;
        _settings.AutoSaveKeep = value;
        _settings.Save();
    }

    /// <summary>
    /// The File ▸ "Auto-save" submenu: the opt-in switch, the interval, how many snapshots each design keeps, and
    /// recovery. Built fresh whenever the File menu opens, so the switch, the slider positions and the snapshot count
    /// are all read live.
    ///
    /// <para>The switch is a real check box reading "Enabled"/"Disabled" rather than a menu tick, because a tick that
    /// is simply absent reads as an unticked <i>option</i> rather than an <i>off feature</i>. Turning it off greys the
    /// interval and keep rows on the spot (the menu stays open through the toggle), so the whole submenu says the
    /// feature is inactive rather than leaving two live-looking sliders that do nothing. Recovery stays available
    /// either way: snapshots already taken are still recoverable once auto-save is switched off.</para>
    /// </summary>
    private MenuItem AutoSaveMenuItem()
    {
        var enabled = _settings.AutoSave;
        var minutes = AutoSaveStore.ClampMinutes(_settings.AutoSaveMinutes);

        // The parent row states the setting too, so the File menu answers "is auto-save on?" without opening this.
        var menu = new MenuItem { Header = enabled ? $"Auto-save (every {minutes} min)" : "Auto-save (off)" };

        var interval = MenuSliderRow("Every", AutoSaveStore.MinIntervalMinutes, AutoSaveStore.MaxIntervalMinutes,
            minutes, "0", SetAutoSaveMinutes, suffix: "min");
        var keep = MenuSliderRow("Keep", AutoSaveStore.MinKeep, AutoSaveStore.MaxKeep,
            AutoSaveStore.ClampKeep(_settings.AutoSaveKeep), "0", SetAutoSaveKeep, suffix: "per design");
        interval.IsEnabled = keep.IsEnabled = enabled;

        // The box is the indicator, not the click target: a menu row swallows a click aimed at a control in its
        // header, so the whole row toggles and the box just reflects the state.
        var box = new CheckBox
        {
            IsChecked = enabled,
            Content = enabled ? "Enabled" : "Disabled",
            IsHitTestVisible = false,
            Focusable = false,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 3, 8, 3),
        };
        var toggle = new MenuItem { Header = box, StaysOpenOnClick = true };
        toggle.Click += (_, _) =>
        {
            var on = !_settings.AutoSave;
            SetAutoSaveEnabled(on);
            box.IsChecked = on;
            box.Content = on ? "Enabled" : "Disabled";
            interval.IsEnabled = keep.IsEnabled = on;
        };

        menu.Items.Add(toggle);
        menu.Items.Add(interval);
        menu.Items.Add(keep);
        menu.Items.Add(new Separator());

        var snapshots = AutoSaveStore.Default.List();
        menu.Items.Add(MenuAction($"Recover auto-save… ({snapshots.Count})", () => RecoverAutoSave(snapshots),
            enabled: snapshots.Count > 0));
        menu.Items.Add(MenuAction("Open auto-save folder", OpenAutoSaveFolder));
        return menu;
    }

    /// <summary>
    /// Recover an auto-save snapshot: pick one, then load it as the active document.
    ///
    /// <para>A snapshot records the design's own file path (<see cref="OplanFile.AutoSaveOf"/>), so a recovered design
    /// goes back onto that file and Ctrl+S writes where the user expects. It arrives with unsaved changes either way,
    /// because what is now on the canvas is not what is on disk: keeping the recovery is the user's call, and nothing
    /// is written until they make it.</para>
    /// </summary>
    private void RecoverAutoSave(IReadOnlyList<AutoSaveEntry> entries)
    {
        if (_catalog is null || entries.Count == 0) return;

        var picker = new AutoSaveRecoveryDialog(entries, DateTime.Now) { Owner = this };
        if (picker.ShowDialog() != true || picker.Selected is not { } entry) return;

        OplanFile file;
        List<OplanPart> missing;
        ShipDocument doc;
        try
        {
            file = OplanFile.Load(entry.Path);
            (doc, missing) = file.ToDocument(_catalog);
        }
        catch (Exception ex)
        {
            Dlg.Show(this, ex.Message, "Recover failed", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        AdoptLoadedDocument(file, doc, missing, file.AutoSaveOf, dirty: true);
        AuditLog.Add($"Recovered the auto-save snapshot {entry.Path}.");

        // Same as reopening a save-derived .oplan: a snapshot written by an older build carries no container
        // contents of its own, so they are re-read once from the save it named.
        AttachLegacySavedCargoAsync(doc, file.Source);

        var onto = file.AutoSaveOf is { } path
            ? $"Saving writes it back to {Path.GetFileName(path)}."
            : "It has never been saved, so saving will ask where to put it.";
        var incomplete = missing.Count > 0
            ? $"\n\nIt uses {missing.Count} part(s) from mods that aren't loaded, so it is read-only until you " +
              "enable them and reopen."
            : "";
        Dlg.Info(this, "Recovered",
            $"Recovered \"{_meta.Name}\" as it stood at {entry.SavedAt:HH:mm} on {entry.SavedAt:ddd d MMM}.\n\n" +
            $"It is open as unsaved changes. {onto}{incomplete}");
    }

    /// <summary>Open the auto-save folder in Explorer, so the snapshots can be inspected, copied or cleared out by
    /// hand (rotation only ever prunes a design that is still being snapshotted).</summary>
    private void OpenAutoSaveFolder()
    {
        try
        {
            Directory.CreateDirectory(AutoSaveStore.Default.Root);
            OpenUrl(AutoSaveStore.Default.Root);
        }
        catch (Exception ex) { Dlg.Error(this, "Auto-save", ex.Message); }
    }

    /// <summary>File ▸ Open, and File ▸ Open read-only (#74). Takes as many designs as the dialog is given, each
    /// into a tab of its own (#70).</summary>
    private void OpenFile(bool readOnly = false)
    {
        if (_catalog is null) return;
        var dlg = new OpenFileDialog
        {
            Title = readOnly ? "Open read-only" : "Open",
            Filter = DesignFilters.Open,
            Multiselect = true,
        };
        if (dlg.ShowDialog(this) != true) return;
        OpenDesigns(dlg.FileNames, readOnly);
    }

    // ---- the tab lock (#74) ----

    /// <summary>True when the design on screen is locked, having said so in the status bar. For the top of an edit
    /// that has a dialog to show first, so nobody fills one in only to be refused at the end.</summary>
    private bool RefuseIfReadOnly()
    {
        if (!_active.ReadOnly) return false;
        OnEditRefused();
        return true;
    }

    /// <summary>An edit was refused because its design is locked: say why nothing happened. The inspector is rebuilt
    /// as well, after the event that asked for the edit has finished, because a device panel's control has already
    /// moved to the value that was refused and would otherwise go on showing it.</summary>
    private void OnEditRefused()
    {
        TxtGhost.Text = "🔒 This design is read only. Click the padlock in the toolbar to unlock it.";
        Dispatcher.BeginInvoke(UpdateInspector, DispatcherPriority.Background);
    }

    private void OnLockClick(object sender, RoutedEventArgs e)
    {
        ToggleLock(_active);
        RefreshChrome();   // put the toggle back where the session says, whatever WPF's own click did to it
    }

    /// <summary>
    /// Lock or unlock one design, asking first either way. Neither is a security measure, so unlocking is always
    /// allowed; both just take a deliberate answer rather than a stray click.
    ///
    /// <para><b>A design with unsaved changes cannot be locked as it stands.</b> A locked design is its file, and
    /// changes it cannot save would be stranded in it. So the user saves them, or discards them, which reloads the
    /// design from its file, and the lock goes on after that. A design with no file at all has nothing to protect
    /// and nothing to reload, and the padlock is not shown for one.</para>
    /// </summary>
    internal void ToggleLock(DocumentSession session)
    {
        if (session.Doc is not { } doc) return;
        ActivateSession(session);

        if (session.ReadOnly)
        {
            if (!Dlg.Confirm(this, DlgKind.Info, "Unlock this design?",
                    $"“{session.DisplayName}” can then be edited, and Ctrl+S will write to {Path.GetFileName(doc.FilePath)} " +
                    "again.", "Unlock"))
                return;
            session.ReadOnly = false;
            AuditLog.Add($"Unlocked \"{session.DisplayName}\".");
            return;
        }

        if (doc.FilePath is null) return;
        if (session.Dirty)
        {
            var choice = Dlg.Choose(this, DlgKind.Warning, "Lock with unsaved changes?",
                $"“{session.DisplayName}” has unsaved changes. Save or discard them before locking.\n\n" +
                "Discarding reloads the design from " +
                $"{Path.GetFileName(doc.FilePath)}.",
                "Save and lock", "Discard and lock");
            if (choice == MessageDialog.Choice.Cancel) return;
            if (choice == MessageDialog.Choice.Primary && !Save()) return;
            if (choice == MessageDialog.Choice.Secondary && !ReloadFromFile(session)) return;
        }
        else if (!Dlg.Confirm(this, DlgKind.Info, "Lock this design?",
                     $"“{session.DisplayName}” can't be changed until you unlock it. Saving offers an editable " +
                     "copy instead.", "Lock"))
            return;

        session.ReadOnly = true;
        AuditLog.Add($"Locked \"{session.DisplayName}\".");
    }

    /// <summary>Throw away a design's unsaved changes by reading its file again, into the same tab. Returns false,
    /// having said why, when the file cannot be read, in which case the design is left exactly as it was.</summary>
    private bool ReloadFromFile(DocumentSession session)
    {
        if (_catalog is not { } catalog || session.Doc?.FilePath is not { } path) return false;
        OplanFile file;
        List<OplanPart> missing;
        ShipDocument doc;
        try
        {
            file = OplanFile.Load(path);
            (doc, missing) = file.ToDocument(catalog);
        }
        catch (Exception ex)
        {
            Dlg.Error(this, "Couldn't reload the design", $"{Path.GetFileName(path)} could not be read:\n\n{ex.Message}");
            return false;
        }

        ActivateSession(session);
        AdoptLoadedDocument(file, doc, missing, path, dirty: false, newTab: false);
        AttachLegacySavedCargoAsync(doc, file.Source);
        DropBackup(session);
        AuditLog.Add($"Discarded the unsaved changes to \"{session.DisplayName}\" and reloaded {path}.");
        return true;
    }

    /// <summary>
    /// Save on a locked design: offer an editable copy rather than writing the file. The copy is written from the
    /// design as it stands, which is its file, and opens in a tab of its own, so the locked original stays open and
    /// untouched beside it. That is the reporter's use: keep a reference design locked and make variations of it.
    /// </summary>
    private bool SaveEditableCopy()
    {
        if (_doc is null || _index is null) return false;
        // A copy is written from the canvas, and a design missing its mods is missing those parts there. Say so, and
        // leave the locked original's own record of them alone: it is still the complete file.
        if (_active.UnresolvedParts.Count > 0
            && !Dlg.Confirm(this, DlgKind.Danger, "Copy without the missing-mod parts?",
                $"{_active.UnresolvedParts.Count} part(s) in this design come from mods that aren't loaded:\n\n" +
                FormatMissingDefs(_active.UnresolvedParts) +
                "\n\nThe copy leaves them out. The locked design's file keeps them.",
                "Copy without them"))
            return false;
        if (!Dlg.Confirm(this, DlgKind.Info, "Save an editable copy?",
                $"“{_active.DisplayName}” is locked. Save a copy instead? It opens in a new tab, ready to edit.",
                "Save a copy…"))
            return false;

        var dlg = new SaveFileDialog
        {
            Filter = DesignFilters.Save,
            FilterIndex = DesignFilters.SaveIndexFor(_active.KeepPlain),
            FileName = _active.DisplayName + " copy",
            InitialDirectory = Path.GetDirectoryName(_doc.FilePath) ?? "",
        };
        if (dlg.ShowDialog(this) != true) return false;
        if (SessionFor(dlg.FileName) is { } open)
        {
            Dlg.Warn(this, "Save a copy", $"{Path.GetFileName(dlg.FileName)} is open in another tab. " +
                "Pick another name, or close that tab first.");
            return false;
        }

        try
        {
            var copy = OplanFile.FromDocument(_doc, _index, _meta);
            copy.ViewRot = Board.ViewRot;
            // The copy is named after its file, as Save As names a design. On a clone of the metadata: the file holds
            // the locked design's own, and renaming that would change the original's name on screen.
            copy.Meta = System.Text.Json.JsonSerializer.Deserialize<OplanMeta>(
                System.Text.Json.JsonSerializer.Serialize(_meta))!;
            copy.Meta.Name = Path.GetFileNameWithoutExtension(dlg.FileName);
            copy.Save(dlg.FileName);
        }
        catch (Exception ex)
        {
            Dlg.Show(this, ex.Message, "Save failed", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        AuditLog.Add($"Saved an editable copy of \"{_active.DisplayName}\" to {dlg.FileName}.");
        OpenDesigns([dlg.FileName]);
        // The copy's tab is on screen now, and a copy saved uncompressed was chosen that way, as in Save As.
        if (DesignPath.Same(_doc?.FilePath, dlg.FileName)) _active.KeepPlain = !OplanFile.IsCompressed(dlg.FileName);
        return true;
    }

    /// <summary>The open tab already holding the design at <paramref name="path"/>, or null. See
    /// <see cref="DesignPath"/> for why a file is only ever open once.</summary>
    private DocumentSession? SessionFor(string path) =>
        _sessions.FirstOrDefault(s => DesignPath.Same(s.Doc?.FilePath, path));

    /// <summary>
    /// The file to open when <paramref name="requested"/> is asked for, or null when the user cancels. An
    /// <c>.oplan</c> that has since been saved as an <c>.oplanz</c> beside it is out of date (see
    /// <see cref="OplanFile.SupersededBy"/>), and editing it would end in a conversion that replaces the newer file,
    /// so the newer one is offered first. An <c>.oplan</c> that is no longer there opens its <c>.oplanz</c> without
    /// asking, since there is nothing to choose between: a Recent entry from before the conversion, say.
    /// </summary>
    private string? CurrentFileFor(string requested)
    {
        if (OplanFile.SupersededBy(requested) is not { } newer) return requested;
        if (File.Exists(requested))
        {
            var choice = Dlg.Choose(this, DlgKind.Warning, "A newer .oplanz is beside this design",
                $"{Path.GetFileName(newer)} was saved after {Path.GetFileName(requested)}, so the .oplan is probably " +
                "out of date.\n\nOpen the .oplanz instead?",
                "Open the .oplanz", "Open the .oplan");
            if (choice == MessageDialog.Choice.Cancel) return null;
            if (choice == MessageDialog.Choice.Secondary) return requested;
        }
        AuditLog.Add($"Opening {newer} in place of {requested}, which it has taken over from.");
        _settings.RecentFiles.Remove(requested);
        return newer;
    }

    /// <summary>
    /// Open each of <paramref name="paths"/> in a tab of its own, in the order given, leaving the last one opened on
    /// screen.
    ///
    /// <para>One file that fails does not stop the rest. What went wrong is gathered and reported once at the end,
    /// and so is the missing-mods warning: a single design still gets the full account of what it is missing, but
    /// several at once get one summary rather than a dialog per file to click through.</para>
    ///
    /// <para>A design that is already open is not opened again. Its tab is brought forward instead when nothing
    /// else was opened, because two tabs on one file both write it and the last save wins. That holds across the
    /// lock too (#74): a file open to edit in one tab is not also opened read-only in another, or the other way
    /// round, since the read-only tab would go on showing a design the other tab has since changed. The user is
    /// told which tab has it and pointed at the padlock, which is how a tab changes between the two.</para>
    /// </summary>
    private void OpenDesigns(IReadOnlyList<string> paths, bool readOnly = false)
    {
        if (_catalog is not { } catalog) return;

        var failed = new List<(string Path, string Why)>();
        var incomplete = new List<(string Name, OplanFile File, List<OplanPart> Missing)>();
        var otherWay = new List<DocumentSession>();
        DocumentSession? alreadyOpen = null;
        var opened = 0;

        foreach (var requested in paths)
        {
            if (CurrentFileFor(requested) is not { } path) continue;
            if (SessionFor(path) is { } open)
            {
                alreadyOpen = open;
                if (open.ReadOnly != readOnly) otherWay.Add(open);
                AuditLog.Add($"{path} is already open; not opened a second time.");
                continue;
            }

            OplanFile file;
            List<OplanPart> missing;
            ShipDocument doc;
            try
            {
                file = OplanFile.Load(path);
                (doc, missing) = file.ToDocument(catalog);
            }
            catch (Exception ex)
            {
                failed.Add((path, ex.Message));
                continue;
            }

            // A .zip is an archive somebody shared, not a design file: saving into it would throw away whatever else
            // it holds. So the design opens untitled, and its first save asks where to put it. Having no file of its
            // own, it has nothing for the lock to protect either, as for any untitled design.
            var own = Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase) ? null : path;
            var locked = readOnly && own is not null;
            AdoptLoadedDocument(file, doc, missing, own, dirty: false);
            if (locked) _active.ReadOnly = true;
            _settings.Touch(path);
            AuditLog.Add(locked ? $"Opened {path} read-only." : $"Opened {path}.");
            opened++;

            // A design written by an older build stored only the layout and left its container contents in the save
            // it named. Re-read them once so the inventory viewer works right away, after which the design owns them
            // and the file stops naming a save at all. Eager, off-thread, and it reports nothing if the save has moved.
            AttachLegacySavedCargoAsync(doc, file.Source);

            if (missing.Count > 0) incomplete.Add((_meta.Name, file, missing));
        }

        if (opened > 0) { _settings.Save(); RefreshChrome(); }
        else if (alreadyOpen is not null) ActivateSession(alreadyOpen);

        if (otherWay.Count > 0)
            Dlg.Info(this, readOnly ? "Already open to edit" : "Already open read-only",
                (otherWay.Count == 1
                    ? $"“{otherWay[0].DisplayName}” is already open {(readOnly ? "to edit" : "read-only")} in a tab of its own."
                    : $"These are already open {(readOnly ? "to edit" : "read-only")}:\n\n" +
                      string.Join("\n", otherWay.Select(s => "   • " + s.DisplayName))) +
                "\n\nA design can only be open one way at a time. " +
                (readOnly
                    ? "To lock it, use the padlock in the toolbar on that tab."
                    : "To edit it, unlock that tab with the padlock in the toolbar."));

        if (failed.Count == 1)
            Dlg.Show(this, failed[0].Why, "Open failed", MessageBoxButton.OK, MessageBoxImage.Error);
        else if (failed.Count > 1)
            Dlg.Error(this, "Open failed",
                $"{failed.Count} of the designs could not be opened:\n\n" +
                string.Join("\n", failed.Select(f => $"   • {Path.GetFileName(f.Path)}: {f.Why}")) +
                (opened > 0 ? $"\n\nThe other {opened} opened." : ""));

        WarnMissingMods(incomplete);
    }

    /// <summary>The missing-mods warning for designs just opened together: the full account for one, a summary for
    /// several, nothing for none.</summary>
    private void WarnMissingMods(IReadOnlyList<(string Name, OplanFile File, List<OplanPart> Missing)> incomplete)
    {
        if (incomplete.Count == 1)
            WarnMissingMods(incomplete[0].Name, incomplete[0].File, incomplete[0].Missing);
        else if (incomplete.Count > 1)
            Dlg.Warn(this, "Some designs are missing mods",
                $"{incomplete.Count} of the designs you opened use parts from mods that aren't loaded. " +
                "Those parts were left out:\n\n" +
                string.Join("\n", incomplete.Select(i =>
                    $"   • {i.Name}: {i.Missing.Count} part(s)" +
                    (i.File.Mods.Count > 0
                        ? ", from " + string.Join(", ", i.File.Mods.Select(m => m.Name.Length > 0 ? m.Name : m.Entry))
                        : ""))) +
                "\n\nEach is read only until you enable those mods and reopen it. " +
                "To drop the missing parts instead, save it and confirm.");
    }

    /// <summary>The full missing-mods account for one design that has just been opened.</summary>
    private void WarnMissingMods(string name, OplanFile file, IReadOnlyList<OplanPart> missing) =>
        Dlg.Warn(this, "This design is missing mods",
            $"{name} uses {missing.Count} part(s) from mods that aren't loaded, so they were left out:\n\n" +
            FormatMissingDefs(missing) +
            "\n\nIt depends on these mods:\n\n" +
            FormatModDeps(file.Mods) +
            "\n\nThe design is read only until you enable those mods and reopen it.\n\n" +
            "To drop the missing parts instead, save and confirm.");

    /// <summary>
    /// Swap a loaded <c>.oplan</c> in as the active document — the shared tail of Open and auto-save recovery.
    ///
    /// <para><paramref name="filePath"/> is the file Ctrl+S will write, or null to leave the design untitled.
    /// <paramref name="dirty"/> starts it with unsaved changes, which a recovered snapshot always has: what is on the
    /// canvas is by definition not what is on disk.</para>
    /// </summary>
    private void AdoptLoadedDocument(OplanFile file, ShipDocument doc, List<OplanPart> missing, string? filePath, bool dirty,
        bool newTab = true)
    {
        if (_catalog is not { } catalog) return;
        if (newTab) BeginDocumentInNewTab();
        CloseReports(_active);

        // Designs saved before the primary-airlock convention gain one at the origin. IsLocked reads the port's
        // CONDITIONS (Catalog.IsPrimaryDocksys), so a ship whose airlock is pried open, damaged or modded already
        // counts as having one; matching the def name alone used to seed a SECOND airlock here, which moved the
        // written grid frame and left the ship unable to dock.
        if (catalog.ByDefName.ContainsKey(Catalog.PrimaryDocksysDef) && !doc.Placements.Any(doc.IsLocked))
            new PlaceCommand(new Placement { DefName = Catalog.PrimaryDocksysDef, X = 0, Y = 0 }).Do(doc);

        AttachDoc(doc);
        doc.FilePath = filePath;
        _meta = file.Meta;
        _stateDirty = dirty;
        _saveContext = null;   // a reopened design is bound to no save; the write-back asks which ship it replaces
        _unresolvedParts = missing;   // a design missing its mods is incomplete: read-only until they're enabled
        _stack.Reset();
        Board.SetDocument(doc);
        Board.SetViewRot(file.ViewRot);   // restore the saved plan-view orientation
        Board.FitContentWhenReady();      // a tab just built has no layout yet; frame it as soon as it has one
        OnDocChanged();
        UpdateInspector();
    }

    /// <summary>
    /// Re-attach the container contents of a design written by a build that did not store them.
    ///
    /// <para>Up to 0.92.x an <c>.oplan</c> imported for editing recorded the save and ship it came from and
    /// nothing of what its containers held, so reopening one meant going and finding that save. A design now
    /// carries its own contents and names no save, but a file already on disk does not, and this is the only
    /// thing that says where they were. So it runs for a legacy <paramref name="src"/> and for nothing else:
    /// re-locate that save off the UI thread, hang each container's contents back on its placement (matched by
    /// <see cref="Placement.OriginStrID"/>), and cache the context so a write-back in the same sitting skips a
    /// second re-locate. Saving the design then writes the contents into the file and drops the source, after
    /// which this never runs for it again.</para>
    ///
    /// <para>A moved or unreadable save just leaves the contents unattached, with no report: the design still
    /// opens, edits and exports, and the write-back is where a save that cannot be found is worth saying so.</para>
    /// </summary>
    private async void AttachLegacySavedCargoAsync(ShipDocument doc, OplanSource? src)
    {
        if (src is null || src.SaveName.Length == 0 || src.RegId.Length == 0) return;
        if (_catalog is null || _env is null) return;
        var (env0, catalog0, save0, reg0) = (_env, _catalog, src.SaveName, src.RegId);
        var session = _active;   // the tab this design is in; the user is free to work in another one meanwhile
        SaveShipContext? ctx;
        try
        {
            ctx = await Ui.OffThread(() =>
            {
                var match = SaveImport.ListSaves(env0).FirstOrDefault(s => string.Equals(s.Name, save0, StringComparison.Ordinal));
                return match is null ? null : SaveEditImport.RelocateContext(match.ZipPath, match.Name, reg0, catalog0);
            });
        }
        catch { return; }   // unreadable ship: leave cargo unattached rather than nag on open

        // Against the session's own document, not the active one: switching tabs while the save is being re-located
        // must not cost this design its cargo. What is checked is that the tab still holds the design that asked.
        if (ctx is null || !ReferenceEquals(session.Doc, doc)) return;   // save gone, or that design was replaced
        foreach (var p in doc.Placements)
            if (p.OriginStrID is { } id && !doc.IsCargoEdited(p) && ctx.CargoByOrigin.TryGetValue(id, out var forest))
                p.Cargo = forest;   // skip edited containers — their .oplan snapshot is authoritative
        session.SaveContext = ctx;
        if (ReferenceEquals(session, _active)) UpdateInspector();
    }

    /// <summary>Up to a dozen distinct missing def names, bulleted, with an "… and N more" tail.</summary>
    private static string FormatMissingDefs(IReadOnlyList<OplanPart> missing)
    {
        var names = missing.Select(m => m.Def).Where(d => d.Length > 0).Distinct().ToList();
        var shown = string.Join("\n", names.Take(12).Select(n => "   • " + n));
        return names.Count > 12 ? shown + $"\n   … and {names.Count - 12} more" : shown;
    }

    /// <summary>The design's recorded mod dependencies (friendly name, else the loading_order entry), bulleted.</summary>
    private static string FormatModDeps(IReadOnlyList<OplanMod> mods) =>
        mods.Count == 0
            ? "   • (none recorded, so it may be a mod you have since removed)"
            : string.Join("\n", mods.Select(m => "   • " + (m.Name.Length > 0 ? m.Name : m.Entry)));

    // ---- edits ----

    private void OnStrokeCommitted(IReadOnlyList<IDocCommand> stroke)
    {
        // the canvas already executed these live during the drag; record as ONE undo step
        if (_doc is null || stroke.Count == 0) return;
        _stack.PushExecuted(stroke.Count == 1 ? stroke[0] : new CompositeCommand(stroke.ToList()));
        RecordRecentUse();   // the armed brush just landed at least one part — it's now "recently used"
    }

    /// <summary>A move drag landed. The two halves of a mixed selection go down as <b>one</b> undo step: dragging a
    /// room across and pressing Ctrl+Z should put the room back, not the structure only and then the clutter on a
    /// second press. <paramref name="loose"/> is null when the deck items would not fit where the drag put them
    /// (see <see cref="LooseTransform"/>); the structure still moves and the status bar says what stayed.</summary>
    private void OnMoveRequested(
        IReadOnlyList<Placement> placements,
        IReadOnlyList<(LooseObject Obj, int X, int Y, int Rot)>? loose,
        int dx, int dy)
    {
        if (_doc is null) return;
        if (loose is null) ReportLooseBlocked();
        if (placements.Count == 0 && (loose is null || loose.Count == 0)) return;
        var cmds = new List<IDocCommand>(2);
        if (placements.Count > 0) cmds.Add(new MoveCommand(placements, dx, dy));
        if (loose is { Count: > 0 }) cmds.Add(new SetLoosePosesCommand(loose));
        _stack.Push(_doc, cmds.Count == 1 ? cmds[0] : new CompositeCommand(cmds));
    }

    /// <summary>A symmetric move: the canvas has already computed each part's mirrored target pose. One undo step.</summary>
    private void OnPosesRequested(IReadOnlyList<(Placement P, int X, int Y, int Rot)> poses)
    {
        if (_doc is null || poses.Count == 0) return;
        _stack.Push(_doc, new SetPosesCommand(poses.Select(t => (t.P, t.X, t.Y, t.Rot)).ToList()));
    }

    /// <summary>
    /// Delete what is selected, of both kinds, as one undo step. A box over a room catches its structure and the
    /// clutter lying on it, and Delete is what the whole loose-item filter exists to reach: narrow the catch to
    /// "Loose items" and this clears a deck without touching a wall.
    ///
    /// <para>Locked structure (the primary airlock) is skipped, except that a ship with more than one may lose all
    /// but the last. Nothing loose is ever locked: it is cargo on the floor, not part of the ship.</para>
    /// </summary>
    private void DeleteSelection()
    {
        if (_doc is null || RefuseIfReadOnly()) return;
        if (!DeleteItems(Board.SelectedPlacements(), Board.SelectedLooseObjects())) return;

        Board.SelectedIds.Clear();
        Board.ClearLooseSelection();
        UpdateInspector();
    }

    /// <summary>
    /// Remove these parts and deck items as one undo step: what Delete does to a selection and what an erase stroke
    /// does to what it crossed. False when nothing could go.
    ///
    /// <para>Locked structure (the primary airlock) is skipped, except that a ship with more than one may lose all
    /// but the last. Nothing loose is ever locked: it is cargo on the floor, not part of the ship.</para>
    /// </summary>
    private bool DeleteItems(IReadOnlyList<Placement> parts, IReadOnlyList<LooseObject> loose)
    {
        if (_doc is null) return false;
        var removing = parts.Where(p => !_doc.IsLocked(p)).ToList();
        // A primary port may go while another stays: the stray an older Ostraplan seeded at (0,0) has to be
        // deletable, and the ship keeps the one it docks by. The last one standing stays locked.
        var primaries = _doc.Placements.Count(_doc.IsLocked);
        removing.AddRange(parts.Where(_doc.IsLocked).Take(Math.Max(0, primaries - 1)));
        if (removing.Count == 0 && loose.Count == 0) return false;

        var cmds = new List<IDocCommand>(loose.Count + 1);
        if (removing.Count > 0) cmds.Add(new RemoveCommand(removing));
        cmds.AddRange(loose.Select(lo => (IDocCommand)new RemoveLooseCommand(lo)));
        _stack.Push(_doc, cmds.Count == 1 ? cmds[0] : new CompositeCommand(cmds));
        return true;
    }

    /// <summary>An erase stroke finished. What it claimed goes in one undo step, and anything it took out of the
    /// selection leaves the selection with it.</summary>
    private void OnEraseRequested(IReadOnlyList<Placement> parts, IReadOnlyList<LooseObject> loose)
    {
        if (_doc is null || RefuseIfReadOnly()) return;
        if (!DeleteItems(parts, loose)) return;
        foreach (var p in parts) Board.SelectedIds.Remove(p.Id);
        foreach (var lo in loose) Board.SelectedLooseIds.Remove(lo.Id);
        UpdateInspector();
    }

    // ---- layers and the eraser ----

    /// <summary>The layer state the settings remember. The Spawners eye is <see cref="AppSettings.ShowSpawners"/>,
    /// which is older than the panel, so it is read from there rather than from the hidden list.</summary>
    private LayerView SavedLayers() =>
        LayerView.Parse(_settings.HiddenLayers, _settings.LockedLayers)
            .WithHidden(PlanLayer.Spawners, !_settings.ShowSpawners);

    /// <summary>
    /// Set the layer state on every open design and remember it. App-wide like Force place and the Spawners view
    /// before it: it is about the person looking at the plan rather than about the ship, so a design handed to
    /// somebody else opens on their own preference.
    /// </summary>
    private void ApplyLayers(LayerView view)
    {
        foreach (var session in _sessions) session.Board.SetLayers(view);
        _settings.ShowSpawners = !view.IsHidden(PlanLayer.Spawners);
        _settings.HiddenLayers = [.. view.Hidden.Where(l => l != PlanLayer.Spawners).Select(l => l.ToString())];
        _settings.LockedLayers = [.. view.Locked.Select(l => l.ToString())];
        _settings.Save();
        SyncLayersChrome();
        SyncViewToggles();
        PutDownHiddenBrushes(view);
    }

    /// <summary>The layer the brush in <paramref name="board"/>'s hand lays its part on, or null with nothing in
    /// hand.</summary>
    private static PlanLayer? BrushLayer(ShipCanvas board) =>
        board.ArmedPart is { } part && board.Doc is { } doc ? LayerView.OfBrush(doc.Catalog, part, board.ArmedLoose) : null;

    /// <summary>
    /// Show the layer a brush just picked up lays its part on (#80). Painting onto a hidden layer was blind: the
    /// part vanished as it landed, and the placement law refused the brush over parts nobody could see while the
    /// status bar named them. The eye flips and the LAYERS marker updates, so the change is in view.
    /// </summary>
    private void RevealBrushLayer(ShipCanvas board)
    {
        if (BrushLayer(board) is { } layer) RevealLayers([layer]);
    }

    /// <summary>Show <paramref name="layers"/> on every open design, and remember it, if any of them is hidden.</summary>
    private void RevealLayers(IEnumerable<PlanLayer> layers)
    {
        var view = Board.Layers.Showing(layers);
        if (!ReferenceEquals(view, Board.Layers)) ApplyLayers(view);
    }

    /// <summary>
    /// Hiding the layer of the brush in hand puts the brush down, the other half of <see cref="RevealBrushLayer"/>:
    /// otherwise the eye would take the layer away under a brush still painting onto it. A brush on a layer that is
    /// only locked stays in hand, since a locked layer is still drawn and painting onto it is not blind.
    /// </summary>
    private void PutDownHiddenBrushes(LayerView view)
    {
        foreach (var session in _sessions)
        {
            if (BrushLayer(session.Board) is not { } layer || !view.IsHidden(layer)) continue;
            session.Board.SetArmed(null);
            if (session.Board == Board) ClearPaletteSelection();
        }
    }

    /// <summary>
    /// What the status-bar marker says is off. Hidden spawners are left out: that is the Spawners view, which has its
    /// own lit toolbar button and was a plain view preference long before the panel, and a marker that never goes
    /// away for somebody who simply keeps spawners off would stop being read.
    /// </summary>
    private static string? LayersMarker(LayerView view) => view.WithHidden(PlanLayer.Spawners, false).Summary();

    /// <summary>Bring the Layers panel and the status-bar marker into line with the active design's layer
    /// state.</summary>
    private void SyncLayersChrome()
    {
        if (_sessions.Count > 0) ShowLayers(Board.Layers);
    }

    /// <summary>Draw <paramref name="view"/> on the panel and the marker. Separate from the sync so the ribbon
    /// smoke render can stage a state without a design open.</summary>
    internal void ShowLayers(LayerView view)
    {
        foreach (var (layer, eye, lockToggle) in _layerRows)
        {
            eye.IsChecked = !view.IsHidden(layer);
            lockToggle.IsChecked = view.IsLocked(layer);
        }
        LnkLayersReset.Visibility = view.IsDefault ? Visibility.Collapsed : Visibility.Visible;
        var marker = LayersMarker(view);
        LayersBadge.Visibility = marker is null ? Visibility.Collapsed : Visibility.Visible;
        TxtLayersBadge.Text = marker is null ? "" : "LAYERS: " + marker.ToUpperInvariant();
    }

    private readonly List<(PlanLayer Layer, ToggleButton Eye, ToggleButton Lock)> _layerRows = [];

    /// <summary>
    /// Build the Layers panel's rows: one per <see cref="PlanLayer"/>, an eye that shows or hides the layer and a
    /// padlock that locks it against the mouse. Built once; <see cref="SyncLayersChrome"/> keeps the toggles in step
    /// with the active design.
    /// </summary>
    private void BuildLayersPanel()
    {
        LayersRows.Children.Clear();
        _layerRows.Clear();
        foreach (var layer in Enum.GetValues<PlanLayer>())
        {
            var name = LayerView.Name(layer);
            var eye = LayerToggle(EyeOpen, EyeShut, stroked: true,
                $"Show or hide {name.ToLowerInvariant()}. Hidden, they are not drawn and the mouse cannot reach them.");
            // The padlocks are the toolbar's, which live in the dictionary merged on the ribbon rather than the window.
            var lockToggle = LayerToggle((Geometry)Ribbon.FindResource("IconLockClosed"), (Geometry)Ribbon.FindResource("IconLockOpen"),
                stroked: false,
                $"Lock {name.ToLowerInvariant()}. Locked, they stay drawn but clicks, boxes and the eraser pass through them.");
            var target = layer;
            eye.Click += (_, _) => ApplyLayers(Board.Layers.WithHidden(target, eye.IsChecked != true));
            lockToggle.Click += (_, _) => ApplyLayers(Board.Layers.WithLocked(target, lockToggle.IsChecked == true));

            var row = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
            DockPanel.SetDock(eye, Dock.Left);
            DockPanel.SetDock(lockToggle, Dock.Left);
            row.Children.Add(eye);
            row.Children.Add(lockToggle);
            var label = new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 4, 0) };
            label.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
            row.Children.Add(label);
            LayersRows.Children.Add(row);
            _layerRows.Add((layer, eye, lockToggle));
        }
        LayersRows.Visibility = _settings.LayersPanelCollapsed ? Visibility.Collapsed : Visibility.Visible;
        TxtLayersChevron.Text = _settings.LayersPanelCollapsed ? "▸" : "▾";
        SyncLayersChrome();
    }

    /// <summary>An eye drawn as an outline: the lid and the iris. Stroked rather than filled like the toolbar icons,
    /// because at row size a filled eye reads as a blob.</summary>
    private static readonly Geometry EyeOpen = Geometry.Parse(
        "M2.5,10 C4.5,6 7,4.8 10,4.8 C13,4.8 15.5,6 17.5,10 C15.5,14 13,15.2 10,15.2 C7,15.2 4.5,14 2.5,10 Z " +
        "M10,7.6 A2.4,2.4 0 1 1 10,12.4 A2.4,2.4 0 1 1 10,7.6 Z");

    /// <summary>The same eye struck through.</summary>
    private static readonly Geometry EyeShut = Geometry.Parse(
        "M2.5,10 C4.5,6 7,4.8 10,4.8 C13,4.8 15.5,6 17.5,10 C15.5,14 13,15.2 10,15.2 C7,15.2 4.5,14 2.5,10 Z " +
        "M3.5,3.5 L16.5,16.5");

    /// <summary>
    /// One of a row's two toggles: the "on" glyph while checked, the "off" glyph, dimmed, otherwise.
    /// <paramref name="stroked"/> draws the outline style the eye uses; the padlocks are the toolbar's own filled
    /// icons.
    /// </summary>
    private ToggleButton LayerToggle(Geometry on, Geometry off, bool stroked, string tip)
    {
        var path = new System.Windows.Shapes.Path { Width = 16, Height = 16, Stretch = Stretch.Uniform };
        path.SetResourceReference(stroked ? System.Windows.Shapes.Shape.StrokeProperty : System.Windows.Shapes.Shape.FillProperty, "Ink");
        if (stroked) path.StrokeThickness = 1.3;
        var toggle = new ToggleButton
        {
            Style = (Style)FindResource("LayerToggle"), Content = path, ToolTip = tip,
        };
        void Sync()
        {
            var c = toggle.IsChecked == true;
            path.Data = c ? on : off;
            path.Opacity = c ? 1 : 0.5;
        }
        toggle.Checked += (_, _) => Sync();
        toggle.Unchecked += (_, _) => Sync();
        Sync();
        return toggle;
    }

    private void OnLayersHeaderClick(object sender, MouseButtonEventArgs e)
    {
        _settings.LayersPanelCollapsed = !_settings.LayersPanelCollapsed;
        _settings.Save();
        LayersRows.Visibility = _settings.LayersPanelCollapsed ? Visibility.Collapsed : Visibility.Visible;
        TxtLayersChevron.Text = _settings.LayersPanelCollapsed ? "▸" : "▾";
        e.Handled = true;
    }

    private void OnLayersResetClick(object sender, RoutedEventArgs e) => ApplyLayers(LayerView.Default);

    /// <summary>Pick the eraser up or put it down. Picking it up drops whatever brush was in hand, the same as
    /// arming a brush puts the eraser down.</summary>
    private void ToggleErase()
    {
        if (_sessions.Count == 0) return;
        if (!Board.EraseMode && RefuseIfReadOnly()) return;
        var on = !Board.EraseMode;
        if (on && Board.ArmedPart is not null) { Board.SetArmed(null); ClearPaletteSelection(); }
        Board.SetEraseMode(on);
        SyncViewToggles();
    }

    // ---- the tool strip (#79) ----

    private readonly List<(PlanTool Tool, ToggleButton Button)> _toolButtons = [];

    /// <summary>Give each of the strip's buttons its name, key and line of help from <see cref="PlanTools"/>, so the
    /// strip, its tests and the docs read the same table. The buttons themselves are in the XAML.</summary>
    private void BuildToolStrip()
    {
        _toolButtons.Clear();
        foreach (var button in new[] { ToolSelect, ToolPlace, ToolPan, ToolPick, ToolErase })
        {
            var tool = Enum.Parse<PlanTool>((string)button.Tag);
            ToolIcon.SetTitle(button, PlanTools.Title(tool));
            button.ToolTip = PlanTools.Tip(tool);
            _toolButtons.Add((tool, button));
        }
    }

    /// <summary>Light the button for the tool a left click uses now, and none while a click belongs to a wiring pick
    /// or zone painting. Assigning IsChecked never raises Click, so this cannot re-enter the strip.</summary>
    private void SyncToolStrip()
    {
        if (_sessions.Count == 0) return;
        var active = PlanTools.Active(Board.EraseMode, Board.PickTool, Board.PanTool, Board.ArmedPart is not null,
            otherMode: Board.WirePickArmed || Board.ActiveZoneId is not null);
        foreach (var (tool, button) in _toolButtons) button.IsChecked = tool == active;
    }

    /// <summary>The lit tool as the strip shows it, for tests.</summary>
    internal PlanTool? LitTool
    {
        get
        {
            foreach (var (tool, button) in _toolButtons)
                if (button.IsChecked == true) return tool;
            return null;
        }
    }

    private void OnToolStripClick(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton { Tag: string tag } && Enum.TryParse<PlanTool>(tag, out var tool)) TakeUpTool(tool);
    }

    /// <summary>
    /// Take up a tool from the strip. Clicking the lit hand, pick or eraser again puts it down. Select puts down
    /// everything a click could be busy with, the way Esc does a step at a time. The keys reach the same states by
    /// their own routes, so the strip only ever has to follow them.
    /// </summary>
    internal void TakeUpTool(PlanTool tool)
    {
        if (_sessions.Count == 0) return;
        switch (tool)
        {
            case PlanTool.Select:
                Board.SetEraseMode(false);
                Board.SetPanTool(false);
                Board.SetPickTool(false);
                Board.ClearWirePick();
                if (Board.ActiveZoneId is not null) Board.SetActiveZone(null);
                if (Board.ArmedPart is not null) { Board.SetArmed(null); ClearPaletteSelection(); }
                break;
            case PlanTool.Place:
                Board.SetPanTool(false);
                Board.SetPickTool(false);
                if (Board.ArmedPart is null) ArmLastPart();
                break;
            case PlanTool.Pan:
                if (Board.PanTool) { Board.SetPanTool(false); break; }
                // A drag is a pan with this in hand, so a brush has nothing left to do and is put down with it.
                if (Board.ArmedPart is not null) { Board.SetArmed(null); ClearPaletteSelection(); }
                Board.SetPanTool(true);
                break;
            case PlanTool.Pick:
                Board.SetPickTool(!Board.PickTool);   // the brush in hand, if any, stays until the pick replaces it
                break;
            case PlanTool.Erase:
                ToggleErase();
                break;
        }
        SyncToolStrip();
        Board.Focus();
    }

    /// <summary>Place with nothing in hand: arm the part placed most recently, the top of FAV/REC's Recent list.</summary>
    private void ArmLastPart()
    {
        if (_settings.RecentParts.Select(FindPart).OfType<PartVM>().FirstOrDefault() is not { } vm)
        {
            FlashHistoryNote("Pick a part in the palette to place it.");
            return;
        }
        // Through the palette where the part is listed, so the row lights and the brush text follows, the same as a
        // click on it; straight onto the canvas where a search has filtered it out.
        foreach (var list in _paletteLists)
            if (list.Items.Contains(vm)) { list.SelectedItem = vm; break; }
        if (Board.ArmedPart?.DefName != vm.Part.DefName) Board.SetArmed(vm.Part, vm.IsLoose);
    }

    // ---- zones ----

    // ---- power (PowerViz) ----

    /// <summary>The zone overlay was toggled: just refresh the toolbar highlight (zones are painted data, nothing to
    /// recompute).</summary>
    private void OnShowZonesChanged() => SyncViewToggles();

    /// <summary>PowerViz was toggled: when turned on, kick a scan so the overlay computes (the network flood only
    /// runs while the overlay is on).</summary>
    private void OnShowPowerChanged()
    {
        SyncViewToggles();
        if (Board.ShowPower) ScheduleScan();
    }

    // ---- rooms (RoomViz) ----

    /// <summary>RoomViz was toggled: when turned on, kick a scan so the compartments certify (the flood fill and
    /// certification only run while the overlay is on).</summary>
    private void OnShowRoomsChanged()
    {
        SyncViewToggles();
        if (Board.ShowRooms) ScheduleScan();
    }

    // ---- crew access (WalkViz) ----

    /// <summary>WalkViz was toggled: when turned on, kick a scan so the walk zones and device reach compute (the
    /// analysis only runs while the overlay is on).</summary>
    private void OnShowWalkChanged()
    {
        SyncViewToggles();
        if (Board.ShowWalk) ScheduleScan();
    }

    /// <summary>The Access overlay was toggled. It reads the same analysis WalkViz does, so it schedules the same
    /// scan; the two are separate views over one result rather than two analyses.</summary>
    private void OnShowAccessChanged()
    {
        SyncViewToggles();
        if (Board.ShowAccess) ScheduleScan();
    }

    // ---- lighting (Light Viz) ----

    /// <summary>Light Viz was toggled: when turned on, kick a scan so the interior lighting computes (the flood only
    /// runs while the overlay is on).</summary>
    private void OnShowLightChanged()
    {
        SyncViewToggles();
        if (Board.ShowLight) ScheduleScan();
    }

    private string? _defaultHint;   // the status-bar hint to restore when no editing mode is on

    /// <summary>A wiring pick was armed or dropped: swap the status-bar hint for the picking instructions (and
    /// back), and re-check the WireViz button, since arming a pick turns the overlay on.</summary>
    private void OnWirePickChanged()
    {
        SyncViewToggles();
        UpdateModeHint();
    }

    /// <summary>The status-bar hint belongs to whichever editing mode is on, so both route through here rather
    /// than each writing the bar and the later toggle winning. A wiring pick takes precedence: its clicks
    /// intercept everything, Surfaces mode only changes what a click lands on.</summary>
    private void UpdateModeHint()
    {
        _defaultHint ??= TxtHint.Text;
        TxtHint.Text =
            Board.WirePickArmed ? "WIRING · click the part to wire this to · click a connected one to disconnect · right-click/Esc to cancel"
            : Board.SurfaceMode ? "SURFACES · drag to paint · Shift+drag box · Ctrl at release = outline · Alt+double-click selects a run"
            : _defaultHint;
    }

    // ---- Surfaces mode (paint the deck) ----

    /// <summary>True while the next palette pick fills the pattern's second brush instead of arming the main one.
    /// Cleared by that pick, by clicking slot A, and by leaving the mode — it is a one-shot, so an accidental slot
    /// click never leaves the palette quietly wired to the wrong place.</summary>
    private bool _slotBArmed;

    /// <summary>
    /// One line of guidance about something that has already happened and leaves no trace in the state the bar is
    /// drawn from. A refused slot B pick is the case: it ends with a brush in hand and an empty B, which on its own
    /// looks exactly like nothing having happened.
    ///
    /// <para>Cleared by the next gesture rather than by the next redraw, and the difference matters: arming a brush
    /// raises <c>ArmedChanged</c>, so a single pick redraws the bar two or three times before it settles and a
    /// message that cleared on read would be gone before the eye reached it. Every gesture that could supersede it
    /// clears it, which is the picks (through <see cref="TryFillSlotB"/>, which they all pass) and the bar's own
    /// controls.</para>
    /// </summary>
    private string? _surfaceNoteOnce;

    private void OnSurfaceModeChanged()
    {
        SyncViewToggles();
        UpdateModeHint();
        if (!Board.SurfaceMode) _slotBArmed = false;
        _surfaceNoteOnce = null;
        // The bar only exists while the mode is on, so the slider takes its value from the setting each time it
        // appears rather than from wherever the last session left the control.
        SldSurfaceGhost.Value = _settings.SurfaceGhostOpacity * 100;
        TxtSurfaceGhost.Text = $"{SldSurfaceGhost.Value:0}%";
        UpdateSurfaceBar();
    }

    /// <summary>
    /// Take a pick for the pattern's second brush, if that is what the Surfaces bar is waiting for. True when the
    /// pick was consumed and the caller should do nothing else with it.
    ///
    /// <para><b>Every route that arms a brush goes through here</b>, the palette and the Alt+click eyedropper
    /// alike, so which slot a pick lands in is decided in one place rather than by which route happened to reach
    /// the slot logic. It is a one-shot: the pending state is spent whether or not the part turned out to be
    /// usable, so a stray slot click never leaves the next pick quietly wired to the wrong place.</para>
    ///
    /// <para>A pattern needs a matching pair (two 1×1 skins of the <b>same</b> layer), since a checkerboard of a
    /// wall and a floor is not a pattern but two different edits. A pick that cannot pair falls through and arms
    /// normally rather than being swallowed, and says so on the bar, because arming silently is what makes a
    /// refused pick read as a dead click.</para>
    /// </summary>
    private bool TryFillSlotB(PartDef part)
    {
        _surfaceNoteOnce = null;   // a new pick supersedes whatever the last one had to say
        if (!_slotBArmed || !Board.SurfaceMode || _catalog is null) return false;
        _slotBArmed = false;

        if (!SurfacePaint.IsSurfaceBrush(_catalog, part))
        {
            _surfaceNoteOnce = $"“{part.Friendly}” is not a wall or floor, so it was armed instead of set as B.";
            return false;
        }
        if (Board.ArmedPart is not { } primary)
        {
            _surfaceNoteOnce = "No brush A to pattern with, so this was armed as A.";
            return false;
        }
        if (_catalog.RenderLayer(primary) != _catalog.RenderLayer(part))
        {
            _surfaceNoteOnce = $"B must be another {LayerWord(primary)}, so "
                             + $"“{part.Friendly}” was armed instead.";
            return false;
        }

        Board.SetPatternB(part);
        SyncPaletteHighlightToArmed();   // the highlight belongs to what is in hand, which hasn't changed
        UpdateSurfaceBar();
        return true;
    }

    private void OnSurfaceToggleClick(object sender, RoutedEventArgs e) => Board.ToggleSurfaceMode();

    /// <summary>Choose which brush slot the next palette pick fills. Slot A is the armed brush itself, so clicking
    /// it just cancels a pending B pick.</summary>
    private void OnSurfaceSlotClick(object sender, RoutedEventArgs e)
    {
        _slotBArmed = ReferenceEquals(sender, SlotB);
        _surfaceNoteOnce = null;
        UpdateSurfaceBar();
    }

    private void OnClearSlotBClick(object sender, RoutedEventArgs e)
    {
        Board.SetPatternB(null);
        Board.SetPattern(SurfacePattern.Solid);   // nothing left to alternate with
        _slotBArmed = false;
        _surfaceNoteOnce = null;
        UpdateSurfaceBar();
    }

    private void OnSurfacePatternClick(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton { Tag: string tag } && Enum.TryParse<SurfacePattern>(tag, out var pattern))
            Board.SetPattern(pattern);
        _surfaceNoteOnce = null;
        UpdateSurfaceBar();
    }

    private void OnSurfaceModeButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton { Tag: string tag } && Enum.TryParse<SurfacePaintMode>(tag, out var mode))
        {
            Board.SetPaintMode(mode);
            _settings.SurfacePaintMode = mode.ToString();
            _settings.Save();
        }
        _surfaceNoteOnce = null;
        UpdateSurfaceBar();
    }

    /// <summary>The palette thumbnail already built for a part, or null when it has no palette row.</summary>
    private ImageSource? ThumbFor(PartDef? part) =>
        part is null ? null : _allParts.FirstOrDefault(v => v.Part.DefName == part.DefName)?.Thumb;

    /// <summary>
    /// Redraw the Surfaces bar from the live state: the two brushes, which slot the next pick fills, the pattern,
    /// and the one line of guidance for whatever is missing. The pattern buttons need a usable pair — two 1×1 skins
    /// of the <b>same</b> layer — because a checkerboard of a wall and a floor is not a pattern, it is two different
    /// edits (the canvas ignores a mismatched pair and paints plain, so this only has to explain it).
    /// </summary>
    private void UpdateSurfaceBar()
    {
        SurfaceBar.Visibility = Board.SurfaceMode ? Visibility.Visible : Visibility.Collapsed;
        if (!Board.SurfaceMode || _catalog is null) return;

        var a = SurfacePaint.IsSurfaceBrush(_catalog, Board.ArmedPart) ? Board.ArmedPart : null;
        var b = Board.PatternB;
        var pairOk = a is not null && b is not null && _catalog.RenderLayer(a) == _catalog.RenderLayer(b);

        SlotA.IsChecked = !_slotBArmed;
        SlotB.IsChecked = _slotBArmed;
        TxtSlotA.Text = "A: " + (a?.Friendly ?? "none");
        TxtSlotB.Text = "B: " + (b?.Friendly ?? "none");
        ImgSlotA.Source = ThumbFor(a);
        ImgSlotB.Source = ThumbFor(b);
        BtnClearSlotB.IsEnabled = b is not null;

        PatChecker.IsEnabled = PatRows.IsEnabled = PatCols.IsEnabled = pairOk;
        PatSolid.IsChecked = Board.Pattern == SurfacePattern.Solid;
        PatChecker.IsChecked = Board.Pattern == SurfacePattern.Checker;
        PatRows.IsChecked = Board.Pattern == SurfacePattern.StripesH;
        PatCols.IsChecked = Board.Pattern == SurfacePattern.StripesV;

        ModeReplace.IsChecked = Board.PaintMode == SurfacePaintMode.Replace;
        ModeBoth.IsChecked = Board.PaintMode == SurfacePaintMode.ReplaceAndFill;
        ModeFill.IsChecked = Board.PaintMode == SurfacePaintMode.Fill;

        // The line answers whatever is most in the way, in the order it would actually block you: something that
        // just happened and left no trace, then no brush, then a half-set pattern, then the mode you are painting
        // in (which is the one that explains a stroke doing nothing at all).
        TxtSurfaceNote.Text =
            _surfaceNoteOnce ?? (
            a is null ? "Arm a wall or floor from the palette to paint with."
            : _slotBArmed ? $"Now pick the second {LayerWord(a)} from the palette."
            : !pairOk && b is not null ? "A and B are different layers. Pick a matching pair."
            : Board.PaintMode == SurfacePaintMode.Replace
                ? $"Re-skinning {LayerWord(a)}s only. Switch to Both or Fill to lay new ones."
            : Board.PaintMode == SurfacePaintMode.Fill
                ? $"Laying new {LayerWord(a)}s on bare tiles only."
            : $"Re-skinning {LayerWord(a)}s and laying new ones on bare tiles.");
    }

    /// <summary>"wall" or "floor", for the Surfaces bar's guidance line.</summary>
    private string LayerWord(PartDef part) =>
        _catalog is not null && _catalog.RenderLayer(part) == Catalog.LayerWall ? "wall" : "floor";

    /// <summary>Put the palette highlight back on the armed brush without re-arming anything — used after a pick
    /// that filled slot B, which must not disturb what is in hand.</summary>
    private void SyncPaletteHighlightToArmed()
    {
        _syncingPalette = true;
        var claimed = false;
        foreach (var list in _paletteLists)
        {
            var match = claimed || Board.ArmedPart is not { } armed
                ? null
                : list.Items.OfType<PartVM>().FirstOrDefault(v => v.Part.DefName == armed.DefName);
            list.SelectedItem = match;
            claimed |= match is not null;
        }
        _syncingPalette = false;
    }

    /// <summary>Persist and apply how far Surfaces mode ghosts the non-deck layers (View ▸ Surfaces).</summary>
    /// <summary>The GHOST slider on the Surfaces bar. Live while dragged, like the menu slider it replaces.</summary>
    private void OnSurfaceGhostSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        SetSurfaceGhostPercent(e.NewValue);
        if (TxtSurfaceGhost is not null) TxtSurfaceGhost.Text = $"{e.NewValue:0}%";
    }

    private void SetSurfaceGhostPercent(double percent)
    {
        var opacity = Math.Clamp(percent / 100.0, 0, 1);
        Board.SurfaceGhostOpacity = opacity;
        _settings.SurfaceGhostOpacity = opacity;
        _settings.Save();
    }

    /// <summary>The Surfaces submenu: how visible the ghosted layers stay while painting the deck. Persisted, because
    /// how much of the clutter you want as a landmark is a matter of taste and of what you are painting.</summary>

    /// <summary>
    /// Connect two devices, or disconnect them if that connection already exists — one undo step. Which of the two
    /// signal channels this is falls out of the source: a breaker box drives over the <c>Electrical</c> graph, a
    /// sensor is followed through the driven device's own panel (see <see cref="WireChannel"/>). The canvas only
    /// offers targets the source can act on, so the add paths are validated as a redundant guard.
    ///
    /// <para>A device follows at most one sensor, so pointing it at a new one <b>displaces</b> the old in the same
    /// undo step — otherwise undoing a re-point would leave the device following nothing rather than following
    /// what it did before.</para>
    ///
    /// <para>Nothing is logged here. The four link commands name their parts themselves, so the stack's own line
    /// for the edit says it, and says it again on an undo, which a line written from here never did.</para>
    /// </summary>
    private void OnLinkToggleRequested(Placement source, Placement target)
    {
        if (_doc is null) return;

        var sensorLink = new SensorLink(source.Id, target.Id);
        if (_doc.SensorLinks.Contains(sensorLink))
        {
            _stack.Push(_doc, new RemoveSensorLinkCommand(sensorLink));
            return;
        }
        if (SensorLinks.CanDrive(_doc, source, target))
        {
            _stack.Push(_doc, new AddSensorLinkCommand(sensorLink, SensorLinks.Replacing(_doc, sensorLink)));
            return;
        }

        var link = new DeviceLink(source.Id, target.Id);
        if (_doc.Links.Contains(link)) _stack.Push(_doc, new RemoveLinkCommand(link));
        else if (DeviceLinks.CanConnect(_doc, source, target)) _stack.Push(_doc, new AddLinkCommand(link));
    }

    /// <summary>
    /// The wiring entries for one part's context menu: one way in, plus what it is already wired to.
    ///
    /// <para><b>Wiring…</b> rather than a label per channel. Which end of a connection the part is settles itself
    /// — a signal box and a sensor drive, a pump or a cooler is driven, and nothing is both — so naming the two
    /// cases in the menu asks the user to classify a part the app has already classified. What they then click is
    /// filtered to what will actually work, which is where that information belongs.</para>
    /// </summary>
    private List<Control> WiringEntries(Placement p)
    {
        var entries = new List<Control>();
        if (_doc is null) return entries;

        // Which end this part is. Driving wins where a part could be both, since that is the connection it can
        // make several of; a driven part has one input and would only ever replace what it had.
        var end = DeviceLinks.CanSource(_doc, p) || SensorLinks.CanSource(_doc, p) ? WireEnd.Driver
                : SensorLinks.CanTarget(_doc, p) ? WireEnd.Driven
                : (WireEnd?)null;

        // Everything this part is already wired to, in both directions and on both channels, as the pair the
        // toggle handler wants. Names come from the OTHER end, since that is what the entry is about.
        string Name(Placement other) => Rename.Display(other, _doc.Part(other));
        var connected = new List<(string Label, Placement Driver, Placement Driven)>();
        foreach (var (_, source, target) in SensorLinks.Resolved(_doc))
        {
            if (ReferenceEquals(target, p)) connected.Add(($"Disconnect from {Name(source)}", source, target));
            else if (ReferenceEquals(source, p)) connected.Add(($"Disconnect {Name(target)}", source, target));
        }
        foreach (var (_, source, target) in DeviceLinks.Resolved(_doc))
        {
            if (ReferenceEquals(source, p)) connected.Add(($"Disconnect {Name(target)}", source, target));
            else if (ReferenceEquals(target, p)) connected.Add(($"Disconnect from {Name(source)}", source, target));
        }

        if (end is { } wireEnd)
            entries.Add(ContextEntry("Wiring…", "",
                wireEnd == WireEnd.Driver
                    ? "Click each device on the plan that this one should control."
                    : "Click the sensor on the plan that this device should follow.",
                (_, _) => Board.BeginWirePick(p, wireEnd)));

        // A signal box can drive a great many things, so past a couple these fold into a submenu rather than
        // burying the rest of the menu under a list of disconnects.
        const string cut = "Remove this link. Wire in the toolbar shows every link on the plan.";
        var disconnects = connected
            .Select(c => (Control)ContextEntry(c.Label, "", cut, (_, _) => OnLinkToggleRequested(c.Driver, c.Driven)))
            .ToList();
        if (disconnects.Count <= 2) entries.AddRange(disconnects);
        else entries.Add(ContextGroup($"Disconnect ({disconnects.Count})", disconnects)!);
        return entries;
    }

    private void OnAddZoneClick(object sender, RoutedEventArgs e)
    {
        if (_doc is null || RefuseIfReadOnly()) return;
        var zone = new ShipZone
        {
            Name = NextZoneName(),
            Color = ZoneEditorDialog.Presets[_doc.Zones.Count % ZoneEditorDialog.Presets.Length],
            TileConds = { ShipZone.CondHaul },   // a sensible default; change it via Edit
            PersonSpec = "ZonePlayer",
            TargetPSpec = "ZoneCaptainAndCrew",
        };
        _stack.Push(_doc, new CreateZoneCommand(zone));   // self-describes to the audit trail ("Create zone …")
        Board.SetActiveZone(zone.Id);   // arm it so the user can paint straight away
    }

    private string NextZoneName()
    {
        for (var n = (_doc?.Zones.Count ?? 0) + 1; ; n++)
            if (_doc!.Zones.All(z => z.Name != $"Zone {n}")) return $"Zone {n}";
    }

    /// <summary>A paint/erase/box/room-fill stroke finished on the canvas — record it as one undo step.</summary>
    private void OnZoneStrokeCommitted(Guid zoneId, IReadOnlyCollection<(int X, int Y)> before, IReadOnlyCollection<(int X, int Y)> after)
    {
        if (_doc?.Zones.FirstOrDefault(z => z.Id == zoneId) is not { } zone) return;
        _stack.Push(_doc, new SetZoneTilesCommand(zone, before, after));
    }

    private void EditZone(ShipZone zone)
    {
        if (_doc is null || RefuseIfReadOnly()) return;
        var before = zone.Meta;
        var dlg = new ZoneEditorDialog(this, "Edit zone", before) { Owner = this };
        if (dlg.ShowDialog() == true && dlg.Result is { } meta)
            _stack.Push(_doc, new SetZoneMetaCommand(zone, before, meta));
    }

    private void DeleteZone(ShipZone zone)
    {
        if (_doc is null || RefuseIfReadOnly()) return;
        if (!Dlg.Confirm(this, DlgKind.Warning, "Delete zone?",
            $"Delete the zone “{zone.Name}” and its painted tiles?", "Delete zone")) return;
        if (Board.ActiveZoneId == zone.Id) Board.SetActiveZone(null);
        _stack.Push(_doc, new DeleteZoneCommand(_doc, zone));
    }

    private static string ZoneTypeLabel(ShipZone z)
    {
        var parts = new List<string>();
        if (z.IsHaul) parts.Add("Haul");
        if (z.IsBarter) parts.Add("Barter");
        if (z.IsForbid) parts.Add("Forbid");
        if (z.IsTrigger) parts.Add("Trigger");
        return parts.Count == 0 ? "—" : string.Join("+", parts);
    }

    private void UpdateZones()
    {
        if (ZonesPanel is null) return;
        ZonesPanel.Children.Clear();
        if (_doc is null || _doc.Zones.Count == 0)
        {
            ZonesPanel.Children.Add(ZoneHint("No zones yet. Click “+ Add” to paint a Haul, Barter or Forbid area."));
            return;
        }
        // Teach the interaction up top: while painting show the paint controls, otherwise how to start.
        ZonesPanel.Children.Add(Board.ActiveZoneId is not null
            ? ZoneHint("Painting · drag add · Ctrl erase · Shift box · double-click fills a room · Esc stops")
            : ZoneHint("Click a zone to paint its tiles. Use Properties to rename or recolour."));
        foreach (var zone in _doc.Zones) ZonesPanel.Children.Add(ZoneRow(zone));
    }

    private static TextBlock ZoneHint(string text) => new()
    {
        Text = text, Foreground = ThemeManager.Dim, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 6),
    };

    private FrameworkElement ZoneRow(ShipZone zone)
    {
        var active = Board.ActiveZoneId == zone.Id;

        // left: a larger colour swatch + the zone name (larger) and its type
        var swatch = new Border
        {
            Width = 22, Height = 22, CornerRadius = new CornerRadius(3), Background = ZoneEditorDialog.SolidOf(zone.Color),
            BorderBrush = ThemeManager.PanelBorder, BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock
        {
            Text = zone.Name, Foreground = active ? ThemeManager.AccentText : ThemeManager.Ink,
            FontSize = 15, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 130,
        });
        text.Children.Add(new TextBlock
        {
            Text = ZoneTypeLabel(zone), Foreground = active ? ThemeManager.AccentText : ThemeManager.Dim, FontSize = 11,
        });
        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(swatch);
        left.Children.Add(text);

        // right: Properties (rename/recolour/type/role) + delete, sharing the uniform ZoneBtn style. Both mark the
        // click handled so they don't ALSO toggle painting on the enclosing row button.
        var btnStyle = (Style)FindResource("ZoneBtn");
        var props = new Button { Content = "Properties", Style = btnStyle, ToolTip = "Rename, recolour, and set the zone's type and role" };
        props.Click += (_, e) => { e.Handled = true; EditZone(zone); };
        var del = new Button { Content = "✕", Style = btnStyle, ToolTip = "Delete zone" };
        del.Click += (_, e) => { e.Handled = true; DeleteZone(zone); };
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(props);
        right.Children.Add(del);

        var dock = new DockPanel();
        DockPanel.SetDock(right, Dock.Right);
        dock.Children.Add(right);
        dock.Children.Add(left);   // fills the remaining width

        // The WHOLE row is the click-to-paint target (a filled chip with a hand cursor) — clicking anywhere on it
        // starts/stops painting, so resizing a zone is discoverable without hunting for a button.
        var row = new Button
        {
            Content = dock,
            Background = active ? ThemeManager.AccentBg : ThemeManager.FieldBg,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(6, 5, 6, 5),
            Margin = new Thickness(0, 3, 0, 0),
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = active ? "Click to stop painting this zone" : "Click to paint this zone's tiles",
        };
        row.Click += (_, _) => Board.SetActiveZone(active ? (Guid?)null : zone.Id);
        return row;
    }

    private void RotateSelection(int delta)
    {
        if (_doc is null || RefuseIfReadOnly()) return;
        var parts = Board.SelectedPlacements().Where(p => !_doc.IsLocked(p)).ToList();
        var loose = Board.SelectedLooseObjects();
        if (parts.Count + loose.Count == 0) return;

        // With symmetry on AND the selection a genuine mirror set, the selection holds mirror partners
        // (auto-selected together): rotate the primary side and reflect it onto its partners so the group stays
        // symmetric, rather than spinning the combined bounds. An arbitrary selection (e.g. a fresh paste on one
        // side) is not a partner set — it falls through to the plain group rotate so it turns about its own centre.
        if (Board.SymMode != SymmetryMode.Off && Board.SelectionIsSymmetric())
        {
            var symItems = parts
                .Select(p =>
                {
                    var (w, h) = _doc.FootprintOf(p);
                    return new SymmetryOps.Item(p.DefName, p.X, p.Y, w, h, p.Rot, _doc.Part(p)?.Item.HasSpriteSheet == true);
                })
                .ToList();
            var symPoses = SymmetryOps.RotateGroup(symItems, delta, Board.SymCenter,
                Board.SymMode is SymmetryMode.Vertical or SymmetryMode.Both,
                Board.SymMode is SymmetryMode.Horizontal or SymmetryMode.Both);
            var symBatch = new List<(Placement, int, int, int)>(parts.Count);
            for (var i = 0; i < parts.Count; i++)
                symBatch.Add((parts[i], symPoses[i].X, symPoses[i].Y, symPoses[i].Rot));
            _stack.Push(_doc, new SetPosesCommand(symBatch));
            return;
        }

        if (parts.Count == 1 && loose.Count == 0)
        {
            // a single part turns in place — but sheet items (walls/floors) auto-tile, they don't rotate
            var p = parts[0];
            if (_doc.Part(p)?.Item.HasSpriteSheet == true) return;
            _stack.Push(_doc, new RotateCommand(_doc, p, delta));
            return;
        }

        if (parts.Count == 0 && loose.Count == 1)
        {
            // a lone deck item turns in place, on the tile it is already on: nothing to collide with, and no
            // bounding box worth turning about
            var lo = loose[0];
            _stack.Push(_doc, new SetLoosePosesCommand([(lo, lo.X, lo.Y, lo.Rot + delta)]));
            return;
        }

        // several parts rotate as a group: the whole arrangement turns about its centre,
        // each part both moving and (unless it auto-tiles) turning — GridMath-exact geometry
        var items = parts
            .Select(p =>
            {
                var (w, h) = _doc.FootprintOf(p);
                return new GroupRotate.Item(p.X, p.Y, w, h, p.Rot, _doc.Part(p)?.Item.HasSpriteSheet == true);
            })
            .ToList();
        items.AddRange(LooseAsItems(loose));   // one bounding box over both halves, so the whole catch turns as one
        var poses = GroupRotate.Rotate(items, delta);
        PushGroupTransform(parts, loose, poses);
    }

    /// <summary>
    /// The loose half of a selection as group-transform inputs, in <see cref="ShipCanvas.SelectedLooseObjects"/>
    /// order so the poses coming back line up with it. Appended after the parts, which is what puts both halves
    /// inside the one bounding box: rotating a room and its clutter about two different centres would tear the
    /// arrangement apart, which is the whole reason they are transformed together.
    /// </summary>
    private List<GroupRotate.Item> LooseAsItems(IReadOnlyList<LooseObject> loose) =>
        loose.Select(o =>
        {
            var def = _catalog!.Lookup(o.DefName);
            var (w, h) = def is null ? (1, 1) : GridMath.Size(def.Item.Width, def.Item.Height, o.Rot);
            return new GroupRotate.Item(o.X, o.Y, w, h, o.Rot, def?.Item.HasSpriteSheet == true);
        }).ToList();

    /// <summary>
    /// Commit a group rotate or flip: the poses array covers the parts first and the loose items after (see
    /// <see cref="LooseAsItems"/>), and the two halves go down as one undo step.
    ///
    /// <para>One loose item per tile is the only thing that can refuse a transform. When it does, the structure
    /// still turns and the status bar says the deck items stayed — the alternative, refusing the whole thing
    /// because one crate is in the way, makes a rotate fail for a reason that is not about the ship.</para>
    /// </summary>
    private void PushGroupTransform(
        IReadOnlyList<Placement> parts, IReadOnlyList<LooseObject> loose, (int X, int Y, int Rot)[] poses)
    {
        if (_doc is null) return;
        var cmds = new List<IDocCommand>(2);
        if (parts.Count > 0)
        {
            var batch = new List<(Placement, int, int, int)>(parts.Count);
            for (var i = 0; i < parts.Count; i++)
                batch.Add((parts[i], poses[i].X, poses[i].Y, poses[i].Rot));
            cmds.Add(new SetPosesCommand(batch));
        }
        if (loose.Count > 0)
        {
            var byId = new Dictionary<Guid, (int X, int Y, int Rot)>(loose.Count);
            for (var i = 0; i < loose.Count; i++) byId[loose[i].Id] = poses[parts.Count + i];
            var loosePoses = LooseTransform.Poses(_doc, loose, o => byId[o.Id]);
            if (loosePoses is null) ReportLooseBlocked();
            else cmds.Add(new SetLoosePosesCommand(loosePoses));
        }
        if (cmds.Count > 0) _stack.Push(_doc, cmds.Count == 1 ? cmds[0] : new CompositeCommand(cmds));
    }

    /// <summary>Say in the status bar that the loose half of a transform could not be honoured. Not a dialog: the
    /// action still did what it could, and this is the line that explains what it left alone.</summary>
    private void ReportLooseBlocked() => TxtGhost.Text = "⛔ " + LooseTransform.Blocked;

    /// <summary>
    /// Mirror the current selection about its bounding-box centre — <paramref name="horizontal"/> flips
    /// left↔right, otherwise up↔down. Every unlocked part reflects its position and remaps its rotation to a
    /// real 0/90/180/270 (<see cref="GroupFlip"/>), so the result is always buildable. A lone part reflects in
    /// place; sheet walls/floors keep rot 0 but still move. Committed as one undo step (place-and-flag, like a
    /// group rotate — an illegal landing is allowed but flagged by the problem scan).
    /// </summary>
    private void FlipSelection(bool horizontal)
    {
        if (_doc is null) return;
        var parts = Board.SelectedPlacements().Where(p => !_doc.IsLocked(p)).ToList();
        var loose = Board.SelectedLooseObjects();
        if (parts.Count + loose.Count == 0) return;

        var items = parts
            .Select(p =>
            {
                var (w, h) = _doc.FootprintOf(p);
                return new GroupRotate.Item(p.X, p.Y, w, h, p.Rot, _doc.Part(p)?.Item.HasSpriteSheet == true);
            })
            .ToList();
        items.AddRange(LooseAsItems(loose));   // mirrored about the same centre as the structure (see LooseAsItems)
        var poses = GroupFlip.Flip(items, horizontal);
        PushGroupTransform(parts, loose, poses);
    }

    private void DuplicateSelection()
    {
        if (_doc is null || RefuseIfReadOnly()) return;
        var selected = Board.SelectedPlacements().Where(p => !_doc.IsLocked(p)).ToList();
        // A primary port may go while another stays: the stray an older Ostraplan seeded at (0,0) has to be
        // deletable, and the ship keeps the one it docks by. The last one standing stays locked.
        var primaries = _doc.Placements.Count(_doc.IsLocked);
        selected.AddRange(Board.SelectedPlacements().Where(_doc.IsLocked).Take(Math.Max(0, primaries - 1)));
        var loose = Board.SelectedLooseObjects();
        if (selected.Count == 0 && loose.Count == 0) return;
        // A duplicate is a paste at a one-tile offset, so it carries exactly what a paste carries: contents, name,
        // fill, painted condition, device settings, stacking bias, nav layout (see Placement.CopyAt).
        var clones = selected.Select(p => p.CopyAt(p.X + 1, p.Y + 1)).ToList();
        // the loose half offsets by the same tile; one whose copy has nowhere to lie is left out (as a paste)
        var skipped = 0;
        var claimed = new HashSet<(int, int)>();
        var looseClones = new List<LooseObject>(loose.Count);
        foreach (var o in loose)
        {
            if (!LooseCloneFits(o.DefName, o.X + 1, o.Y + 1, o.Rot, claimed)) { skipped++; continue; }
            looseClones.Add(o.CopyAt(o.X + 1, o.Y + 1));
        }

        var cmds = clones.Select(c => (IDocCommand)new PlaceCommand(c)).ToList();
        cmds.AddRange(looseClones.Select(c => (IDocCommand)new PlaceLooseCommand(c)));
        if (cmds.Count == 0) { ReportLooseSkipped(skipped); return; }
        _stack.Push(_doc, new CompositeCommand(cmds));
        Board.SetSelection(clones, looseClones);   // hand the copies to the user's cursor
        ReportLooseSkipped(skipped);
        UpdateInspector();
    }

    /// <summary>
    /// Swap each door in the set between its open and closed state (Open ↔ Closed def),
    /// preserving tile and rotation. Purely cosmetic to the law — the game rooms an open
    /// and a closed door identically — but it lets a design record which doors are shut,
    /// e.g. to picture a multi-compartment ship. Implemented as remove-old + place-new so
    /// it rides the normal undo stack; the new placements become the selection.
    ///
    /// <para>A state change, not an identity change, so it goes through <see cref="Placement.Restate"/>: on a save
    /// edit the door is one the player already owns, and shutting it must not be billed as a new door.</para>
    /// </summary>
    private void ToggleDoors(IReadOnlyList<Placement> doors) => RestateAll(doors, d => _catalog!.DoorToggle(d));

    /// <summary>
    /// Switch each device in the set between its off and on state, keeping tile, rotation and cargo. The game
    /// installs powered fixtures Off and the palette builds the On form instead where it can name one, but a device
    /// whose on-state is a colour variant (the Transponder) falls through and is placed Off with no way to switch it
    /// on. This is that way, and it also covers turning something deliberately off.
    ///
    /// <para>Switching on always lands on the <b>nominal</b> state, never an alarm's alert colour (see
    /// <see cref="Catalog.PowerToggle"/>). It matters to the analysis rather than being cosmetic: the Ship Rating
    /// and the diagnostics both forbid <c>IsOff</c>, so a switched-off transponder really does read as a fault.</para>
    /// </summary>
    private void TogglePower(IReadOnlyList<Placement> devices) => RestateAll(devices, d => _catalog!.PowerToggle(d));

    /// <summary>
    /// Move the selected part or loose item one step down (or up) the pile of things sharing its tile — the manual
    /// override over the automatic draw order (see <see cref="ZOrder"/>). No-op at the end of the pile, so holding
    /// the shortcut down settles rather than cycling.
    /// </summary>
    private void Restack(bool forward, (int X, int Y)? cell = null)
    {
        if (_doc is null || Board.RestackTarget(cell) is not { } t) return;
        var changes = ZOrder.Nudge(_doc, t.Item, t.X, t.Y, forward);
        if (changes.Count == 0) return;
        _stack.Push(_doc, new SetZOrderCommand(t.Item, changes, forward ? ZOrderStep.Forward : ZOrderStep.Back));
        Board.InvalidateVisual();
    }

    /// <summary>Put the whole pile on a tile back under the automatic draw order, clearing the biases a nudge
    /// wrote across it (see <see cref="ZOrder.Reset"/>).</summary>
    private void ResetStackOrder((int X, int Y) cell)
    {
        if (_doc is null || Board.RestackTarget(cell) is not { } t) return;
        var changes = ZOrder.Reset(_doc, t.Item, t.X, t.Y);
        if (changes.Count == 0) return;
        _stack.Push(_doc, new SetZOrderCommand(t.Item, changes, ZOrderStep.Reset));
        Board.InvalidateVisual();
    }

    /// <summary>The Draw order submenu for a tile: Move Back, Move Forward and Reset order. Both context menus offer
    /// it, because a canister and the regulator it leans on are one pile whether the canister is installed or lying
    /// on the deck. Null when only one thing is drawn on the tile.</summary>
    private MenuItem? DrawOrderGroup((int X, int Y) cell)
    {
        if (_doc is null || Board.RestackTarget(cell) is not { } t) return null;
        var pile = ZOrder.StackAt(_doc, t.X, t.Y, t.Item);
        if (pile.Count < 2) return null;

        var at = pile.ToList().FindIndex(i => i.Id == t.Item.Id);
        return ContextGroup("Draw order",
        [
            ContextEntry("Move Back", "Ctrl+[", "Draw it under the next thing on this tile.",
                (_, _) => Restack(false, cell), at > 0),
            ContextEntry("Move Forward", "Ctrl+]", "Draw it over the next thing on this tile.",
                (_, _) => Restack(true, cell), at < pile.Count - 1),
            ContextEntry("Reset order", "", "Put this tile's pile back in its usual order.",
                (_, _) => ResetStackOrder(cell), pile.Any(i => i.ZBias != 0)),
        ]);
    }

    /// <summary>One entry on a plan's right-click menu. Every entry carries a tooltip saying what it does, shown
    /// even while it is greyed out, because the menu is where a player meets a feature they have not used.</summary>
    private static MenuItem ContextEntry(string header, string gesture, string tip, RoutedEventHandler onClick, bool enabled = true)
    {
        var item = new MenuItem { Header = header, InputGestureText = gesture, IsEnabled = enabled, ToolTip = tip };
        ToolTipService.SetShowOnDisabled(item, true);
        item.Click += onClick;
        return item;
    }

    /// <summary>A submenu on a plan's right-click menu, or null when there is nothing to put in it. Greyed out when
    /// every entry in it is, so a submenu that can do nothing does not open onto a column of grey.</summary>
    private static MenuItem? ContextGroup(string header, IReadOnlyList<Control> entries)
    {
        if (entries.Count == 0) return null;
        var group = new MenuItem { Header = header, IsEnabled = entries.OfType<MenuItem>().Any(m => m.IsEnabled) };
        foreach (var e in entries) group.Items.Add(e);
        return group;
    }

    /// <summary>
    /// Give a placed part a name of its own, the way the game's own rename box does — so a hold of
    /// identical racks can read "spare tool storage" and "spare reactor parts" instead of five identical rows. The
    /// name travels into the game on export and on a save write-back, and comes back on import (see
    /// <see cref="Rename"/>).
    ///
    /// <para>The primary airlock is included, locked though it is: the lock is about geometry, and the game lets a
    /// player rename that port like any other object.</para>
    /// </summary>
    private void RenamePart(Placement p)
    {
        if (_doc is null || _catalog is null || RefuseIfReadOnly()) return;
        var part = _doc.Part(p);
        if (!Rename.CanRename(part)) return;

        var dlg = new RenameDialog(part!.Friendly, p.CustomName) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        var chosen = Rename.Typed(dlg.ChosenName, part);   // the stock name typed back means the same as an empty box
        if (chosen == p.CustomName) return;

        _stack.Push(_doc, new SetCustomNameCommand(p, p.CustomName, chosen));
        Board.InvalidateVisual();
        UpdateInspector();
    }

    /// <summary>
    /// The same for a loose deck item (#38). The game renames anything that is not a person, a tool on the floor
    /// included, and a design can mean it: a SuperHandy labelled with the section it belongs to, a crate labelled
    /// with what goes in it. The name travels with the item through export and save write-back, and comes back on
    /// import, exactly as a placed part's does.
    /// </summary>
    private void RenameLoose(LooseObject lo, PartDef part)
    {
        if (_doc is null || RefuseIfReadOnly()) return;
        var dlg = new RenameDialog(part.Friendly, lo.CustomName, "item") { Owner = this };
        if (dlg.ShowDialog() != true) return;
        var chosen = Rename.Typed(dlg.ChosenName, part);   // the stock name typed back means the same as an empty box
        if (chosen == lo.CustomName) return;

        _stack.Push(_doc, new SetLooseCustomNameCommand(lo, lo.CustomName, chosen));
        Board.InvalidateVisual();
        UpdateInspector();
    }

    /// <summary>
    /// Re-state each part to the def <paramref name="peer"/> maps it to, at the same tile and rotation, as one undo
    /// step; the swapped-in parts become the selection. Shared by the door and power toggles, which differ only in
    /// the mapping.
    ///
    /// <para>A state change, not an identity change, so it goes through <see cref="Placement.Restate"/>: on a save
    /// edit the part is one the player already owns, and switching it must not be billed as a new one.</para>
    /// </summary>
    private void RestateAll(IReadOnlyList<Placement> parts, Func<string, string?> peer)
    {
        if (_doc is null || _catalog is null || parts.Count == 0 || RefuseIfReadOnly()) return;
        var commands = new List<IDocCommand>();
        var newIds = new List<Guid>();
        foreach (var p in parts)
        {
            if (_doc.IsLocked(p) || peer(p.DefName) is not { } target) continue;
            var swapped = p.Restate(target, p.Rot);
            commands.Add(new RemoveCommand([p]));
            commands.Add(new PlaceCommand(swapped));
            newIds.Add(swapped.Id);
        }
        if (commands.Count == 0) return;
        _stack.Push(_doc, new CompositeCommand(commands));
        Board.SelectedIds.Clear();
        foreach (var id in newIds) Board.SelectedIds.Add(id);
        Board.InvalidateVisual();
        UpdateInspector();
    }

    /// <summary>
    /// Swap each part for the def it maps to, as one undo step, keeping tile/rotation and carrying any cargo; the
    /// swapped-in parts become the selection. Shared by every mapping that changes a part's <b>state</b> rather than
    /// its identity: "Make Loose Item" / "Install item" (<see cref="FormSwap"/>) and "Repair" /
    /// "Repair All" (<see cref="Repair"/>). A result that no longer fits isn't blocked, just flagged by the live
    /// problem scan, consistent with moves and replaces landing in an illegal spot.
    /// </summary>
    private void SwapForms(IReadOnlyList<(Placement Part, string Target)> swaps)
    {
        if (_doc is null || RefuseIfReadOnly() || FormSwap.BuildSwap(_doc, swaps) is not { } swap) return;
        _stack.Push(_doc, swap.Cmd);
        Board.SelectedIds.Clear();
        foreach (var p in swap.New) Board.SelectedIds.Add(p.Id);
        Board.InvalidateVisual();
        UpdateInspector();
    }

    /// <summary>
    /// "Repair All": swap every broken part on the ship for the working part the game's own repair job yields
    /// (see <see cref="Repair"/>), as one undo step. It rewrites the whole design rather than a selection, so it
    /// says what it is about to do and how much of it first — and, when nothing is broken, explains where the
    /// <i>other</i> kind of damage lives, since "everything is at 100%" is exactly what someone reaching for this
    /// is after.
    /// </summary>
    private void RepairAll()
    {
        if (_doc is null) return;
        var broken = Repair.RepairableAll(_doc);
        if (broken.Count == 0)
        {
            Dlg.Info(this, "Repair All",
                "Nothing on this ship is broken.\n\n" +
                "To clear wear, choose \"Repair everything\" when you write back with File ▸ Update Ship in Save.");
            return;
        }

        var n = broken.Count;
        var distinct = broken.Select(b => b.Part.DefName).Distinct(StringComparer.Ordinal).Count();
        if (!Dlg.Confirm(this, DlgKind.Info, "Repair All",
                $"Repair {n} broken part{(n == 1 ? "" : "s")} ({distinct} kind{(distinct == 1 ? "" : "s")})?\n\n" +
                "Repaired devices come back switched on. Wear is not changed. This is one undo step.",
                $"Repair {n}"))
            return;

        SwapForms(broken);
    }

    /// <summary>
    /// Clear every loose item off the whole ship, in one undo step. The whole-ship counterpart of selecting them
    /// and pressing Delete, and the answer to the commonest reason anyone wants that: a template or save import
    /// brought a deck's worth of clutter in, and the decision to keep it is one you only make once you have seen
    /// the ship. The import dialog's "Items lying on the deck" option is the same choice taken beforehand.
    ///
    /// <para>Only items lying on the floor go. Cargo inside containers is not loose, it is contents, and it stays
    /// with the container that holds it.</para>
    /// </summary>
    private void RemoveAllLooseItems()
    {
        if (_doc is null || RefuseIfReadOnly()) return;
        var loose = _doc.LooseObjects.ToList();
        if (loose.Count == 0)
        {
            Dlg.Info(this, "Remove All Loose Items",
                "There is nothing lying on this ship's decks.\n\n" +
                "This clears items on the floor only. Cargo inside containers stays.");
            return;
        }

        var n = loose.Count;
        var kinds = loose.Select(o => o.DefName).Distinct(StringComparer.Ordinal).Count();
        var stacked = loose.Sum(o => o.Quantity);
        var stackNote = stacked > n ? $", {stacked} counting stacks" : "";
        if (!Dlg.Confirm(this, DlgKind.Warning, "Remove All Loose Items",
                $"Remove {n} item{(n == 1 ? "" : "s")} lying on the decks ({kinds} kind{(kinds == 1 ? "" : "s")}{stackNote}).\n\n" +
                "Cargo inside containers stays. This is one undo step.",
                $"Remove {n}"))
            return;

        _stack.Push(_doc, new CompositeCommand(loose.Select(o => (IDocCommand)new RemoveLooseCommand(o)).ToList()));
        Board.ClearLooseSelection();
        UpdateInspector();
    }

    /// <summary>
    /// Replace the (unlocked) selection with a compatible buildable part — same render layer and body
    /// size — chosen from a picker, keeping each part's tile and rotation. One undo step; the
    /// swapped-in parts become the selection. Illegal results aren't blocked, just flagged by the
    /// live problem scan, consistent with moves/rotations into illegal spots.
    /// </summary>
    private void ReplaceSelection()
    {
        if (_doc is null || _catalog is null || RefuseIfReadOnly()) return;
        var parts = Board.SelectedPlacements().Where(p => !_doc.IsLocked(p)).ToList();
        if (parts.Count == 0 || ReplaceOps.CommonClass(_doc, parts) is not { } cls) return;

        var targetDefs = ReplaceOps.CompatibleTargets(_catalog, cls).Select(t => t.DefName).ToHashSet(StringComparer.Ordinal);
        var vms = _allParts.Where(v => targetDefs.Contains(v.Part.DefName)).ToList();
        if (vms.Count == 0) return;

        var what = parts.Count == 1 ? $"\"{_doc.Part(parts[0])?.Friendly ?? parts[0].DefName}\"" : $"{parts.Count} parts";
        var dlg = new ReplacePickerDialog(vms, what) { Owner = this };
        if (dlg.ShowDialog() != true || dlg.Selected is not { } target) return;
        if (ReplaceOps.BuildSwap(_doc, parts, target.DefName) is not { } swap) return;

        _stack.Push(_doc, swap.Cmd);
        Board.SelectedIds.Clear();
        foreach (var p in swap.New) Board.SelectedIds.Add(p.Id);
        Board.InvalidateVisual();
        UpdateInspector();
    }

    /// <summary>
    /// "Find and Replace All…": like <see cref="ReplaceSelection"/> but scoped to every copy of the selected
    /// part anywhere in the ship, not just the current selection — the selection must be one or more copies
    /// of the exact same part (<see cref="ReplaceOps.SoleDef"/>). Locked matches are found (for the count)
    /// but skipped by the swap itself, same as "Replace with…". One undo step; the swapped-in parts become
    /// the selection.
    /// </summary>
    private void FindAndReplace()
    {
        if (_doc is null || _catalog is null || RefuseIfReadOnly()) return;
        var selected = Board.SelectedPlacements();
        if (ReplaceOps.SoleDef(selected) is not { } defName) return;
        if (ReplaceOps.CommonClass(_doc, [selected[0]]) is not { } cls) return;

        var found = ReplaceOps.FindAll(_doc, defName);
        var lockedCount = found.Count(p => _doc.IsLocked(p));
        if (found.Count == lockedCount) return;

        var targetDefs = ReplaceOps.CompatibleTargets(_catalog, cls).Select(t => t.DefName).ToHashSet(StringComparer.Ordinal);
        var vms = _allParts.Where(v => targetDefs.Contains(v.Part.DefName)).ToList();
        if (vms.Count == 0) return;

        var friendly = _doc.Part(selected[0])?.Friendly ?? defName;
        var what = $"{found.Count} instance{(found.Count > 1 ? "s" : "")} of \"{friendly}\""
                   + (lockedCount > 0 ? $" ({lockedCount} fixed to the ship, skipped)" : "");
        var dlg = new ReplacePickerDialog(vms, what) { Owner = this };
        if (dlg.ShowDialog() != true || dlg.Selected is not { } target) return;
        if (ReplaceOps.BuildSwap(_doc, found, target.DefName) is not { } swap) return;

        _stack.Push(_doc, swap.Cmd);
        Board.SelectedIds.Clear();
        foreach (var p in swap.New) Board.SelectedIds.Add(p.Id);
        Board.InvalidateVisual();
        UpdateInspector();
    }

    /// <summary>
    /// "Theme…": re-skin every wall and every floor on the ship to a chosen cooverlay style, one undo
    /// step (<see cref="ThemeOps"/>). Only sprites/names change; rooms/airtightness/rating are untouched.
    /// </summary>
    private void OnThemeClick(object sender, RoutedEventArgs e)
    {
        if (_doc is null || _catalog is null || RefuseIfReadOnly()) return;

        // Wall and floor skins are the buildable variants over the 1×1 wall / floor base (the only
        // footprint they come in). Present each as a palette thumbnail (reusing the built VMs).
        List<PartVM> Skins((int, int, int) cls)
        {
            var defs = ReplaceOps.CompatibleTargets(_catalog, cls).Select(t => t.DefName).ToHashSet(StringComparer.Ordinal);
            return _allParts.Where(v => defs.Contains(v.Part.DefName)).ToList();
        }

        // Placed count + the ship's current skin for a class (non-null only if every such part shares one).
        (int Count, string? Current) State((int Layer, int W, int H) cls)
        {
            var placed = _doc.Placements
                .Where(p => !_doc.IsLocked(p) && _doc.Part(p) is { } part && _catalog.SwapClass(part) == cls)
                .ToList();
            var defs = placed.Select(p => p.DefName).Distinct(StringComparer.Ordinal).ToList();
            return (placed.Count, defs.Count == 1 ? defs[0] : null);
        }

        var wallCls = (Catalog.LayerWall, 1, 1);
        var floorCls = (Catalog.LayerFloor, 1, 1);
        var wallSkins = Skins(wallCls);
        var floorSkins = Skins(floorCls);
        if (wallSkins.Count == 0 && floorSkins.Count == 0) return;
        var (wallCount, wallCurrent) = State(wallCls);
        var (floorCount, floorCurrent) = State(floorCls);
        if (wallCount == 0 && floorCount == 0)
        {
            Dlg.Show(this, "Place some walls or floors before applying a theme.", "Apply theme",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dlg = new ThemePickerDialog(wallSkins, wallCurrent, wallCount, floorSkins, floorCurrent, floorCount) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        if (ThemeOps.BuildReskin(_doc, dlg.SelectedWall?.DefName, dlg.SelectedFloor?.DefName) is not { } reskin) return;

        _stack.Push(_doc, reskin.Cmd);
        Board.SelectedIds.Clear();
        foreach (var p in reskin.New) Board.SelectedIds.Add(p.Id);
        Board.InvalidateVisual();
        UpdateInspector();
    }

    /// <summary>Copy the selection to an in-memory clipboard, stored relative to its top-left tile.</summary>
    private void CopySelection()
    {
        if (_doc is null) return;
        var selected = Board.SelectedPlacements().Where(p => !_doc.IsLocked(p)).ToList();
        var loose = Board.SelectedLooseObjects();
        if (selected.Count == 0 && loose.Count == 0) return;
        // One origin over both halves, so a paste puts the clutter back where it sat relative to the structure
        // rather than re-anchoring the two independently.
        var minX = Math.Min(selected.Count > 0 ? selected.Min(p => p.X) : int.MaxValue,
                            loose.Count > 0 ? loose.Min(o => o.X) : int.MaxValue);
        var minY = Math.Min(selected.Count > 0 ? selected.Min(p => p.Y) : int.MaxValue,
                            loose.Count > 0 ? loose.Min(o => o.Y) : int.MaxValue);
        _clipOrigin = (minX, minY);
        // Each entry is a full copy of the part at its relative tile, so a copied container carries its contents
        // and everything else the designer authored — and a paste copies again from there. See Placement.CopyAt
        // for what a copy deliberately cannot take.
        _clip = selected.Select(p => p.CopyAt(p.X - minX, p.Y - minY)).ToList();
        _clipLoose = loose.Select(o => o.CopyAt(o.X - minX, o.Y - minY)).ToList();
    }

    /// <summary>
    /// The clipboard's parts as fresh placements anchored at <paramref name="anchor"/>.
    ///
    /// <para>Static, and taking the payload rather than reading the field, because <b>the clipboard is shared by
    /// every open design</b> — copying in one tab and pasting into another is most of the point of having tabs. This
    /// is the step that has to carry nothing of the design it was copied from: it builds new
    /// <see cref="Placement"/>s and deep-clones the cargo with fresh ids, so the same clipboard pasted into two
    /// designs gives each an entirely independent set rather than two ships sharing item identity.</para>
    /// </summary>
    internal static List<Placement> ClipboardClones(IReadOnlyList<Placement> clip, (int X, int Y) anchor) =>
        clip.Select(c => c.CopyAt(anchor.X + c.X, anchor.Y + c.Y)).ToList();

    /// <summary>
    /// Whether a loose clone may lie at a pose during a paste or a duplicate: the placement law
    /// (<see cref="LoosePlacement.Check"/>) over its whole footprint, plus the tiles the clones already accepted
    /// in this batch have claimed. The batch has to be tracked by hand because none of it is in the document yet,
    /// so the law cannot see one clone landing on the next.
    ///
    /// <para>Accepting a pose claims its tiles, so this is called once per candidate and in order.</para>
    /// </summary>
    private bool LooseCloneFits(string def, int x, int y, int rot, HashSet<(int, int)> claimed)
    {
        if (_doc?.Catalog.Lookup(def) is not { } part) return false;
        if (!LoosePlacement.Check(_doc, part, x, y, rot).Ok) return false;
        var tiles = ShipDocument.LooseTiles(part, x, y, rot).ToList();
        if (tiles.Any(claimed.Contains)) return false;
        foreach (var t in tiles) claimed.Add(t);
        return true;
    }

    /// <summary>
    /// The clipboard's loose items as fresh <see cref="LooseObject"/>s anchored at <paramref name="anchor"/>, with
    /// the ones that have nowhere to go left out: a copy has to satisfy the same placement law as a fresh drop, and
    /// it is not entitled to displace what is already there.
    ///
    /// <para>Unlike a group move, this places what fits rather than refusing outright. A move has to be all or
    /// nothing because it relocates the items themselves, and a half-done one strands them; a paste creates new
    /// ones, so the ones that land are simply the ones that landed, and the caller reports the rest.</para>
    /// </summary>
    private List<LooseObject> ClipboardLooseClones((int X, int Y) anchor, out int skipped)
    {
        var clones = new List<LooseObject>(_clipLoose.Count);
        var claimed = new HashSet<(int, int)>();
        skipped = 0;
        foreach (var c in _clipLoose)
        {
            var (x, y) = (anchor.X + c.X, anchor.Y + c.Y);
            if (!LooseCloneFits(c.DefName, x, y, c.Rot, claimed)) { skipped++; continue; }
            clones.Add(c.CopyAt(x, y));
        }
        return clones;
    }

    /// <summary>
    /// Paste the clipboard at the cursor, selecting the copies. Pastes into whichever design is on screen, which
    /// need not be the one it was copied from, and lands in the same place either way: where you are pointing.
    ///
    /// <para><paramref name="at"/> is the tile a caller already knows the user meant — the right-click menu's Paste,
    /// where the cursor is over the menu popup by the time it is clicked rather than over the tile it was opened on.
    /// Left null, the canvas is asked where the cursor is (see <see cref="ShipCanvas.PasteCell"/>), which also
    /// covers the cursor being off the canvas entirely: over the palette, or another window.</para>
    /// </summary>
    private void PasteClipboard((int X, int Y)? at = null)
    {
        if (_doc is null || _clip.Count + _clipLoose.Count == 0 || RefuseIfReadOnly()) return;
        var anchor = at ?? Board.PasteCell ?? _clipOrigin;
        var clones = ClipboardClones(_clip, anchor);
        var looseClones = ClipboardLooseClones(anchor, out var skipped);

        var cmds = clones.Select(c => (IDocCommand)new PlaceCommand(c)).ToList();
        cmds.AddRange(looseClones.Select(c => (IDocCommand)new PlaceLooseCommand(c)));
        if (cmds.Count == 0) { ReportLooseSkipped(skipped); return; }
        _stack.Push(_doc, new CompositeCommand(cmds));

        // A paste onto a hidden layer would land out of sight and out of reach of the selection below, so the layers
        // it lands on come back into view first (#80). The clipboard outlives a layer being hidden, which is how it
        // can hold one.
        RevealLayers(clones.Select(c => LayerView.Of(_doc.Catalog, c)).Concat(looseClones.Select(LayerView.Of)));

        // hand the copies to the user's cursor, both halves, so the paste can be dragged into place as one thing
        Board.SetSelection(clones, looseClones);
        if (skipped > 0) ReportLooseSkipped(skipped);
        UpdateInspector();
    }

    /// <summary>Say in the status bar how many deck items a paste or duplicate had nowhere to put. Silence would
    /// read as "everything came through", and the count is the difference between a copy and most of one.</summary>
    private void ReportLooseSkipped(int skipped)
    {
        if (skipped <= 0) return;
        TxtGhost.Text = skipped == 1
            ? "⛔ 1 deck item left out: that tile already holds one"
            : $"⛔ {skipped} deck items left out: those tiles already hold one";
    }

    /// <summary>
    /// The plan's right-click menu, in four parts: what is under the cursor (the selection, or the pile on the
    /// tile), what this part does (its door, power, wiring, contents and name), the everyday edits, and everything
    /// else folded into submenus by kind.
    ///
    /// <para>It used to be one flat list that grew an entry with every feature, past twenty on a single device, and
    /// players read it as a wall. The part's own entries come first because they are why somebody right-clicks a
    /// part rather than pressing a key, and the edits stay one click away because they are the ones used most. The
    /// submenus keep their names and their places whichever entries they hold, so a tip can name a path through
    /// them ("Right-click ▸ Condition ▸ Repair") and have it still be right.</para>
    /// </summary>
    private void OnContextMenuRequested((int X, int Y) cell)
    {
        if (_doc is null) return;
        // Both piles leave out the layers the Layers panel has hidden or locked, the same rule the canvas picks by,
        // so the picker never offers a part a click could not have reached.
        var stack = Board.PickPlacementsAt(cell.X, cell.Y);   // topmost first, placements only (what the actions act on)
        var drawn = Board.PickStackAt(cell.X, cell.Y);        // the same pile as drawn, loose items included
        if (stack.Count == 0) return;

        var menu = new ContextMenu { PlacementTarget = Board };

        var selected = Board.SelectedPlacements();
        var selectedLoose = Board.SelectedLooseObjects();
        var unlocked = selected.Where(p => !_doc.IsLocked(p)).ToList();
        var multi = Board.SelectionCount > 1;

        if (multi)
        {
            // a box selection: header + a layer filter to narrow it to one kind, so you can
            // (e.g.) drag a section, "Select only ▸ Walls & doors", then delete just those.
            // The per-tile stacked picker is skipped here — it would collapse the whole
            // selection to a single tile (the earlier bug).
            menu.Items.Add(new MenuItem
            {
                Header = SelectionSummary(selected.Count, selectedLoose.Count) + " selected",
                IsEnabled = false,
                FontWeight = FontWeights.SemiBold,
            });
            // The rows: one per render layer in the catch, then the loose items as a row of their own. Loose items
            // are not a render layer (they are an overlay that shares the one draw order), but they are exactly the
            // kind of thing a catch wants narrowing to — clearing an imported deck's clutter without touching the
            // deck is the whole point — so they get a row alongside the layers.
            var rows = selected
                .GroupBy(p => _catalog!.RenderLayer(_doc.Part(p)))
                .OrderBy(g => g.Key)
                .Select(g => (Label: LayerName(g.Key), Parts: g.ToList(), Loose: new List<LooseObject>()))
                .ToList();
            // Spawners come out of that row rather than sharing it (#65). A spawner is an editor object standing
            // for cargo rather than cargo itself, invisible in play, so "everything except the machinery" is a
            // narrowing worth offering. The two kinds of spawner split again where both are in the catch: a
            // boarding point and thirty loot spawners are not the same job.
            var cargo = selectedLoose.Where(o => o.Spawner is null).ToList();
            var lootSpawners = selectedLoose.Where(o => o.Spawner is { IsPersonSpawn: false }).ToList();
            var personSpawns = selectedLoose.Where(o => o.Spawner is { IsPersonSpawn: true }).ToList();
            if (cargo.Count > 0) rows.Add(("Loose items", [], cargo));
            if (lootSpawners.Count > 0) rows.Add(("Loot spawners", [], lootSpawners));
            if (personSpawns.Count > 0) rows.Add(("Person spawns", [], personSpawns));
            // a row that IS the whole selection changes nothing, so it is not offered
            rows = rows.Where(r => r.Parts.Count + r.Loose.Count < Board.SelectionCount).ToList();
            if (rows.Count > 1)
            {
                var pick = new MenuItem { Header = "Select only" };
                foreach (var row in rows)
                {
                    var (label, parts, loose) = row;
                    pick.Items.Add(ContextEntry($"{label} ({parts.Count + loose.Count})", "",
                        "Narrow the selection to these alone.", (_, _) => Board.SetSelection(parts, loose)));
                }
                menu.Items.Add(pick);
            }
        }
        else if (drawn.Count > 1)
        {
            // one tile with things stacked: floors sit under what's on them, and a canister can sit under the
            // regulator it feeds, so this is how you reach what is underneath. Click a row to select just it
            // (● = current). Loose items are listed too — they share the one draw order, so a dropped item pushed
            // under a fixture has to be reachable from the same place as everything else. ` steps down the list.
            menu.Items.Add(new MenuItem
            {
                Header = $"{drawn.Count} stacked here, click to select (`):",
                IsEnabled = false,
                FontWeight = FontWeights.SemiBold,
            });
            foreach (var d in drawn)
            {
                var target = d;
                var isSel = d.IsLoose
                    ? Board.SelectedLoose is { } sel && sel.Id == d.Id
                    : Board.SelectedIds.Count == 1 && Board.SelectedIds.Contains(d.Id);
                var name = d.Placement is { } dp
                    ? Rename.Display(dp, _doc.Part(dp)) + (_doc.IsLocked(dp) ? "   · fixed" : "")
                    : Rename.Display(d.Loose!, _catalog!.Lookup(d.DefName)) + "   · loose";
                menu.Items.Add(ContextEntry((isSel ? "●  " : "○  ") + name, "", "Select this one out of the pile.",
                    (_, _) => Board.SelectItem(target)));
            }
        }
        else
        {
            var only = stack[0];
            menu.Items.Add(new MenuItem
            {
                Header = Rename.Display(only, _doc.Part(only)) + (_doc.IsLocked(only) ? "  · fixed to the ship" : ""),
                IsEnabled = false,
                FontWeight = FontWeights.SemiBold,
            });
        }

        // actions on the current selection. Loose items count towards every one of them: nothing loose is ever
        // locked (it is cargo on the floor rather than part of the ship), so each one is always actionable.
        var movable = unlocked.Count + selectedLoose.Count;
        var canAct = movable > 0;
        // a multi-selection always rotates as a group (even sheet walls/floors move); a lone
        // part rotates in place only if it isn't a sheet item (walls/floors auto-tile instead)
        var canRotate = movable > 1 || unlocked.Any(p => _doc.Part(p)?.Item.HasSpriteSheet != true)
                        || (unlocked.Count == 0 && selectedLoose.Count == 1);
        var suffix = movable > 1 ? $" ({movable})" : "";

        // "Use as brush" (the eyedropper — formerly double-click): arm the part this menu is about, at its own
        // rotation, if it is buildable. Uses the lone selected part, else the topmost part on the tile.
        var brushPart = selected.Count == 1 ? selected[0] : stack[0];   // stack is non-empty: the menu returned early otherwise
        var brushDef = _allParts.Any(v => v.Part.DefName == brushPart.DefName) ? brushPart.DefName : null;
        var brushRot = brushPart.Rot;

        // "Replace with…": enabled when the whole (unlocked) selection shares one swap class (render
        // layer + body size) and at least one buildable part of that same kind exists to swap in.
        var canReplace = unlocked.Count > 0
            && ReplaceOps.CommonClass(_doc, unlocked) is { } rcls
            && ReplaceOps.CompatibleTargets(_catalog!, rcls).Count > 0;

        // "Find and Replace All…": the selection must be one or more copies of the exact same part (the
        // "block"), with at least one unlocked copy of it anywhere in the ship and a buildable part of the
        // same kind to swap in. Stricter source check than "Replace with…" (exact def, not just class), but
        // scoped to the whole ship rather than just the selection.
        var findDef = ReplaceOps.SoleDef(selected);
        var findMatches = findDef is not null ? ReplaceOps.FindAll(_doc, findDef) : [];
        var canFindReplace = findDef is not null
            && findMatches.Any(p => !_doc.IsLocked(p))
            && ReplaceOps.CommonClass(_doc, [selected[0]]) is { } fcls
            && ReplaceOps.CompatibleTargets(_catalog!, fcls).Count > 0;

        static string Count(int n) => n > 1 ? $" ({n})" : "";
        // A lone part's own entries (name, wiring, contents) use the selected part, else the topmost on the tile. A
        // multi-selection has none of them: each is about one part.
        var single = multi ? null : (selected.Count == 1 ? selected[0] : stack[0]);

        // ---- what this part does ----
        var own = new List<Control>();

        // door state: flip the selected doors between open and closed
        var toClose = unlocked.Where(p => _catalog!.DoorToggle(p.DefName) is not null && p.DefName.Contains("Open")).ToList();
        var toOpen = unlocked.Where(p => _catalog!.DoorToggle(p.DefName) is not null && p.DefName.Contains("Closed")).ToList();
        if (toClose.Count > 0)
            own.Add(ContextEntry("Close door" + Count(toClose.Count), "", "The ship spawns with this door shut.",
                (_, _) => ToggleDoors(toClose)));
        if (toOpen.Count > 0)
            own.Add(ContextEntry("Open door" + Count(toOpen.Count), "", "The ship spawns with this door open.",
                (_, _) => ToggleDoors(toOpen)));

        // power state: switch the selected devices on or off. Split by which way each one can go, so a mixed
        // selection offers both and each entry does exactly what it says.
        var switchable = unlocked.Where(p => _catalog!.PowerToggle(p.DefName) is not null).ToList();
        var toSwitchOn = switchable.Where(p => _catalog!.Lookup(p.DefName)?.StartingConds.Contains("IsOff") == true).ToList();
        var toSwitchOff = switchable.Except(toSwitchOn).ToList();
        if (toSwitchOn.Count > 0)
            own.Add(ContextEntry("Switch on" + Count(toSwitchOn.Count), "",
                "The ship spawns with this switched on. The rating and Diagnostics ignore anything switched off.",
                (_, _) => TogglePower(toSwitchOn)));
        if (toSwitchOff.Count > 0)
            own.Add(ContextEntry("Switch off" + Count(toSwitchOff.Count), "",
                "The ship spawns with this switched off, and the rating and Diagnostics ignore it.",
                (_, _) => TogglePower(toSwitchOff)));

        // wiring: a single part that takes part in a signal connection. Starting a wire is a two-step gesture (arm
        // here, then click the partner in the plan), so it belongs on the part rather than on a mode: the menu is
        // where you already are when you decide a pump should follow that alarm. The Wire toolbar button only shows
        // the wiring, the way the other overlay toggles only show their own thing.
        if (single is { } wireOn) own.AddRange(WiringEntries(wireOn));

        // "View contents…": a single container/console/crate, shown even when empty (so an imported empty
        // container isn't "locked").
        if (single is { } ct && CanViewContents(ct))
        {
            var n = ct.Cargo.Count;
            own.Add(ContextEntry("View contents" + (n > 0 ? $" ({n})" : "") + "…", "",
                "See and change what's inside. It goes into the game with the ship.", (_, _) => OpenInventory(ct)));
            // a nav console's screens are its modules, and where each one sits is the console's own arrangement
            if (NavConsole.IsConsole(_doc.Part(ct)))
                own.Add(ContextEntry("Arrange screen…", "", "Lay out the console's modules as they sit on its screen.",
                    (_, _) => OpenNavArrange(ct)));
        }

        // "Fill…": how much gas or fuel a canister or tank holds. A different question from "View contents" (that
        // is a container's inventory of items, this is the payload the part itself carries), but they sit together
        // because both are "what is inside this thing".
        if (single is { } ft && ContainerFill.Describe(_doc.Part(ft), _catalog!) is not null)
            own.Add(ContextEntry(ft.Fill is null ? "Fill…" : "Fill (changed)…", "",
                "Set how much gas or fuel it holds.", (_, _) => OpenFill(ft)));

        // rename: one part at a time by nature, since a name is what tells two otherwise-identical racks apart (the
        // game renames anything that is not a person, the primary airlock included: its lock is about geometry, not
        // about what it is called)
        if (single is { } rt && Rename.CanRename(_doc.Part(rt)))
            own.Add(ContextEntry(rt.CustomName is null ? "Rename…" : "Rename or clear…", "",
                "Give it a name of its own. The name goes into the game with it.", (_, _) => RenamePart(rt)));

        if (own.Count > 0)
        {
            menu.Items.Add(new Separator());
            foreach (var e in own) menu.Items.Add(e);
        }

        // ---- the everyday edits ----
        menu.Items.Add(new Separator());
        menu.Items.Add(ContextEntry("Duplicate" + suffix, "Ctrl+D",
            "Copy the selection just beside the original, with its names, contents and device settings.",
            (_, _) => DuplicateSelection(), canAct));
        menu.Items.Add(ContextEntry("Copy" + suffix, "Ctrl+C", "Copy the selection, to paste here or in another tab.",
            (_, _) => CopySelection(), canAct));
        // The tile the menu was opened on, not wherever the cursor is by the time the item is clicked: by then it is
        // over the menu popup, which is a window of its own and not the canvas.
        menu.Items.Add(ContextEntry("Paste", "Ctrl+V", "Paste at the tile you right-clicked.",
            (_, _) => PasteClipboard(cell), _clip.Count > 0));
        menu.Items.Add(ContextEntry("Delete" + suffix, "Del", "Take the selection off the plan. Undo brings it back.",
            (_, _) => DeleteSelection(), canAct));

        // ---- the rest, folded by kind ----
        var groups = new List<MenuItem?>
        {
            ContextGroup("Rotate and flip",
            [
                ContextEntry("Rotate CW" + suffix, "R", "Turn the selection 90° clockwise.", (_, _) => RotateSelection(90), canRotate),
                ContextEntry("Rotate CCW" + suffix, "Shift+R", "Turn the selection 90° anticlockwise.",
                    (_, _) => RotateSelection(-90), canRotate),
                ContextEntry("Flip Horizontal" + suffix, "H", "Mirror the selection left to right.",
                    (_, _) => FlipSelection(horizontal: true), canRotate),
                ContextEntry("Flip Vertical" + suffix, "Shift+H", "Mirror the selection top to bottom.",
                    (_, _) => FlipSelection(horizontal: false), canRotate),
            ]),
        };

        var replace = new List<Control>();
        if (canReplace)
            replace.Add(ContextEntry("Replace with…" + suffix, "Ctrl+R",
                "Swap the selection for another part of the same layer and size.", (_, _) => ReplaceSelection()));
        if (canFindReplace)
            replace.Add(ContextEntry("Find and Replace All…" + Count(findMatches.Count), "",
                "Swap every copy of this part in the ship.", (_, _) => FindAndReplace()));
        groups.Add(ContextGroup("Replace", replace));

        if (!multi) groups.Add(DrawOrderGroup(cell));

        // repair: a part that is broken as a def (a damaged wall, a wrecked alarm) swapped for its working form. Only
        // offered when the selection contains one, so an intact ship never shows it; the whole-ship version is
        // Design ▸ Repair All.
        var condition = new List<Control>();
        var toRepair = Repair.Repairable(_doc, unlocked);
        if (toRepair.Count > 0)
            condition.Add(ContextEntry("Repair" + Count(toRepair.Count), "", "Swap each broken part for its working form.",
                (_, _) => SwapForms(toRepair)));
        // The Damage Brush paints; this is the only way to unpaint, so it is offered wherever the selection carries a
        // painted condition and nowhere else. It clears the authored value rather than setting 100%: the two differ
        // at the export, where cleared means "whatever the wear setting decides" and 100% means "pristine, whatever
        // the wear setting says".
        var toUnpaint = unlocked.Where(p => p.Condition is not null).ToList();
        var looseUnpaint = selectedLoose.Where(o => o.Condition is not null).ToList();
        if (toUnpaint.Count + looseUnpaint.Count > 0)
            condition.Add(ContextEntry("Clear painted condition" + Count(toUnpaint.Count + looseUnpaint.Count), "",
                "Take off the wear the Damage Brush painted on it.",
                (_, _) => ClearPaintedCondition(toUnpaint, looseUnpaint)));
        groups.Add(ContextGroup("Condition", condition));

        var more = new List<Control>();
        // installed ⇄ loose form: uninstall a placed fixture to its packaged (loose) form on the tile, or re-install
        // a loose one. Eligibility is the game's own uninstall/install jobs, so only real fixtures qualify (raw hull,
        // walls and the fixed airlock have no such job and never appear).
        var toLoosen = FormSwap.Loosenable(_doc, unlocked);
        var toInstall = FormSwap.Installable(_doc, unlocked);
        if (toLoosen.Count > 0)
            more.Add(ContextEntry("Make Loose Item" + Count(toLoosen.Count), "",
                "Uninstall it where it stands, as a loose item on the deck.", (_, _) => SwapForms(toLoosen)));
        if (toInstall.Count > 0)
            more.Add(ContextEntry("Install item" + Count(toInstall.Count), "", "Install it where it stands.",
                (_, _) => SwapForms(toInstall)));
        if (brushDef is not null)
        {
            more.Add(ContextEntry("Use as brush", "Alt+Click", "Arm this part at its own rotation and carry on placing it.",
                (_, _) => OnArmFromTile(brushDef, brushRot)));
            var favourite = _settings.IsFavorite(brushDef, false);
            more.Add(ContextEntry(favourite ? "Remove from Favorites" : "Add to Favorites", "",
                favourite ? "Unpin it from the palette's FAV/REC tab." : "Pin it to the palette's FAV/REC tab.",
                (_, _) => ToggleFavoriteByRef(brushDef, false)));
        }
        // "Build last": the ordering escape hatch (#67). Unlocked parts only, because the build-order sweep does not
        // judge given or locked structure at all, so moving one through the list would change nothing.
        if (unlocked.Count > 0)
            more.Add(ContextEntry("Build last" + Count(unlocked.Count), "",
                "Build the selection after everything else, for a part that only fits once another is up.",
                (_, _) => BuildLast(unlocked)));
        // "Run loot spawners…": offered whenever the design has any, since the dialog can widen the scope from the
        // catch to the whole ship (#65).
        if (SpawnerRun.Runnable(_doc).Count > 0)
        {
            var caught = selectedLoose.Count(SpawnerRun.IsRunnable);
            more.Add(ContextEntry("Run loot spawners…" + Count(caught), "",
                "Roll what the loot spawners would make and lay it on the deck.",
                (_, _) => RunSpawners(selectedLoose.Where(SpawnerRun.IsRunnable).ToList())));
        }
        groups.Add(ContextGroup("More", more));

        menu.Items.Add(new Separator());
        foreach (var g in groups.OfType<MenuItem>()) menu.Items.Add(g);
        menu.IsOpen = true;
    }

    /// <summary>
    /// Send parts to the end of the build order, for a sequence <see cref="ProblemScan"/>'s sweep cannot find on
    /// its own: a rack that is only legal once the overhead bin above it is already up, which the sweep meets the
    /// wrong way round and reports as unbuildable (#67).
    ///
    /// <para>Nothing about the part moves. This is document order, which is what the sweep breaks ties on within a
    /// build rank and what the export writes <c>aItems</c> in, so it travels into the game and into the
    /// <c>.oplan</c> with everything else. The draw order is a separate thing and is left alone.</para>
    /// </summary>
    private void BuildLast(IReadOnlyList<Placement> parts)
    {
        if (_doc is null || parts.Count == 0 || RefuseIfReadOnly()) return;
        // The push raises Changed, which re-runs the scan — the point of the change is what the checker then says.
        _stack.Push(_doc, new BuildLastCommand([.. parts]));
    }

    /// <summary>
    /// Roll a set of loot spawners into the cargo they stand for, and say what happened (#65).
    ///
    /// <para>The whole run is one undo step, so a deck that came out wrong is one Ctrl+Z away from the spawners
    /// that made it. The seed is reported whether or not the user chose it: a run is random, and a result nobody
    /// can get back again is not something a design can be built on.</para>
    /// </summary>
    private void RunSpawners(IReadOnlyList<LooseObject> caught)
    {
        if (_doc is null || _catalog is null || RefuseIfReadOnly()) return;
        var all = SpawnerRun.Runnable(_doc);
        if (all.Count == 0) return;

        var dlg = new RunSpawnersDialog(caught.Count, all.Count) { Owner = this };
        if (dlg.ShowDialog() != true) return;

        var scope = dlg.SelectionOnly && caught.Count > 0 ? caught : all;
        var plan = SpawnerRun.Plan(_doc, _catalog, scope, dlg.Condition, dlg.Seed);
        if (plan.IsEmpty)
        {
            Dlg.Info(this, "Nothing spawned", Describe(plan, scope.Count));
            return;
        }

        _stack.Push(_doc, plan.ToCommand());
        Board.SetSelection([], []);   // the spawners it pointed at are gone
        Dlg.Success(this, "Spawners run", Describe(plan, scope.Count));

        static string Describe(SpawnerRunPlan plan, int asked)
        {
            var lines = new List<string>();
            if (plan.Consumed.Count == 0)
                lines.Add($"None of the {asked} spawner(s) fired.");
            else
                lines.Add($"{plan.Consumed.Count} spawner(s) rolled {plan.Rolled} item(s) and "
                          + $"{plan.Delivered} of them landed on the deck.");
            if (plan.Unfired.Count > 0)
                lines.Add($"{plan.Unfired.Count} spawner(s) don't fire on this kind of ship and were left in "
                          + "place. See their flags on the SPAWNER panel.");
            if (plan.NoRoom > 0)
                lines.Add($"{plan.NoRoom} item(s) found no free tile in the scatter square and were lost, as in game. "
                          + "Widen \"Scatter\" on the spawner for more room.");
            if (plan.MissingTables.Count > 0)
                lines.Add("Loot tables not in your loaded data, so they made nothing:\n   • "
                          + string.Join("\n   • ", plan.MissingTables.Take(8)));
            if (plan.MissingItems.Count > 0)
                lines.Add("Items not in your loaded data, so they could not be laid:\n   • "
                          + string.Join("\n   • ", plan.MissingItems.Take(8)));
            if (plan.Truncated)
                lines.Add("The roll was cut short because a loot table refers back to itself.");
            lines.Add($"Seed {plan.Seed.ToString(System.Globalization.CultureInfo.InvariantCulture)}. "
                      + "Enter it next time to get the same result.");
            return string.Join("\n\n", lines);
        }
    }

    /// <summary>Context menu for a loose floor item (the Items palette), laid out like a placed part's: what the item
    /// does, Delete, then Draw order and More folded away. Fired by a right-click on the item, which has already
    /// selected it.</summary>
    private void OnLooseContextMenuRequested((int X, int Y) cell)
    {
        if (_doc is null || _catalog is null || Board.SelectedLoose is not { } lo) return;
        var part = _catalog.Lookup(lo.DefName);
        if (part is null) return;

        var menu = new ContextMenu { PlacementTarget = Board };
        menu.Items.Add(new MenuItem
        {
            Header = Rename.Display(lo, part) + (lo.Quantity > 1 ? $"  · ×{lo.Quantity}" : ""),
            IsEnabled = false, FontWeight = FontWeights.SemiBold,
        });
        menu.Items.Add(new Separator());

        // "View contents…": a deck item that can hold things — a crate or toolbox, or a garment, backpack or EVA
        // suit, which store in their own pockets rather than a grid. Shown even when empty, like a placed
        // container, so an item you have not filled yet is not unreachable.
        if (Cargo.CanHoldCargo(part, _catalog))
        {
            var held = lo.Cargo.Sum(c => c.SubtreeCount);
            menu.Items.Add(ContextEntry("View contents" + (held > 0 ? $" ({held})" : "") + "…", "",
                "See and change what's inside. It goes into the game with the ship.", (_, _) => OpenLooseInventory(lo, part)));
        }

        // "Run spawner…": roll what it would make and lay that on the deck instead (#65). Offered on the item
        // itself, because that is where the question comes up.
        if (SpawnerRun.IsRunnable(lo))
            menu.Items.Add(ContextEntry("Run spawner…", "", "Roll what this spawner would make and lay it on the deck.",
                (_, _) => RunSpawners([lo])));

        var stackable = part.StackLimit > 1;
        menu.Items.Add(ContextEntry(stackable ? "Change Quantity…" : "Change Quantity (not stackable)", "",
            stackable ? "Set how many are in the stack." : "This item does not stack.",
            (_, _) => ChangeLooseQuantity(lo, part), stackable));

        // rename — the same entry a placed part gets, because the game draws no line between the two (#38). One
        // item at a time, for the same reason: a name is what tells two otherwise-identical crates apart.
        menu.Items.Add(ContextEntry(lo.CustomName is null ? "Rename…" : "Rename or clear…", "",
            "Give it a name of its own. The name goes into the game with it.", (_, _) => RenameLoose(lo, part)));

        menu.Items.Add(new Separator());
        menu.Items.Add(ContextEntry("Delete", "Del", "Take the selection off the plan. Undo brings it back.",
            (_, _) => DeleteSelection()));

        var favourite = _settings.IsFavorite(lo.DefName, true);
        var groups = new[]
        {
            DrawOrderGroup(cell),
            ContextGroup("More",
            [
                ContextEntry(favourite ? "Remove from Favorites" : "Add to Favorites", "",
                    favourite ? "Unpin it from the palette's FAV/REC tab." : "Pin it to the palette's FAV/REC tab.",
                    (_, _) => ToggleFavoriteByRef(lo.DefName, true)),
            ]),
        };
        menu.Items.Add(new Separator());
        foreach (var g in groups.OfType<MenuItem>()) menu.Items.Add(g);
        menu.IsOpen = true;
    }

    /// <summary>Open the inventory viewer/editor on a deck item's contents — the loose-item counterpart of
    /// <see cref="OpenInventory(Placement)"/>. Edits are undoable through the same command stack.</summary>
    private void OpenLooseInventory(LooseObject lo, PartDef part)
    {
        if (_doc is null || _catalog is null || _sprites is null) return;
        // A locked design's contents open to look at: without the document and stack the window is a viewer.
        var window = _active.ReadOnly
            ? new InventoryWindow(_catalog, _sprites, lo.DefName, Rename.Display(lo, part), lo.Cargo)
            : new InventoryWindow(_catalog, _sprites, lo.DefName, Rename.Display(lo, part), lo.Cargo, _doc, _stack, rootLoose: lo);
        window.Owner = this;
        window.ShowDialog();
    }

    /// <summary>Prompt for a new stacked quantity (1..stack limit) and apply it as one undo step.</summary>
    private void ChangeLooseQuantity(LooseObject lo, PartDef part)
    {
        if (_doc is null || RefuseIfReadOnly()) return;
        var max = Math.Max(1, part.StackLimit);
        var dlg = new LooseQuantityDialog(Rename.Display(lo, part), lo.Quantity, max) { Owner = this };
        if (dlg.ShowDialog() != true || dlg.Quantity == lo.Quantity) return;
        _stack.Push(_doc, new SetLooseQuantityCommand(lo, lo.Quantity, dlg.Quantity));
        UpdateInspector();
    }

    /// <summary>A part can show an inventory view when it holds cargo, or is a container / equipment-slot host —
    /// even when empty, so an imported empty container isn't unreachable from the viewer.</summary>
    private bool CanViewContents(Placement p)
    {
        if (p.Cargo.Count > 0) return true;
        var part = _doc?.Part(p);
        return part?.IsContainer == true || part?.SlotsWeHave.Length > 0;
    }

    /// <summary>Open the inventory viewer/editor on a placed container's contents (empty is fine — shows the
    /// grid). Passing the document + command stack + placement enables add/remove of loose cargo, undoable.</summary>
    private void OpenInventory(Placement p)
    {
        if (_doc is null || _catalog is null || _sprites is null) return;
        var friendly = Rename.Display(p, _doc.Part(p));
        var window = _active.ReadOnly
            ? new InventoryWindow(_catalog, _sprites, p.DefName, friendly, p.Cargo)   // a viewer, on a locked design
            : new InventoryWindow(_catalog, _sprites, p.DefName, friendly, p.Cargo, _doc, _stack, p);
        window.Owner = this;
        window.ShowDialog();
    }

    /// <summary>Open the nav console's screen arrangement — the planner's stand-in for the console's own edit
    /// menu in game (see <see cref="NavArrangeWindow"/>). A console with no modules aboard has nothing to
    /// arrange, and says so rather than opening an empty board.</summary>
    private async void OpenNavArrange(Placement p)
    {
        if (_doc is null || _catalog is null || RefuseIfReadOnly()) return;
        if (NavConsole.NeedsModules(p.Cargo))
        {
            Dlg.Info(this, "Arrange screen",
                "This console has no modules to arrange. Add some under \"View contents\".");
            return;
        }
        // The design this was asked for, pinned before the await: the shims follow the active tab (CONVENTIONS).
        var (catalog, doc, stack, sprites) = (_catalog, _doc, _stack, _sprites);
        var art = _settings.NavModuleArt && _navArt is { } pending ? (await pending).Art : null;
        new NavArrangeWindow(catalog, doc, stack, p, Rename.Display(p, doc.Part(p)), sprites, art) { Owner = this }.ShowDialog();
    }

    /// <summary>Record how the art read went, once it has. A problem is logged as information rather than shown:
    /// the window works without the art, and nothing about the reason is the user's to fix.</summary>
    private static async Task LogNavArtAsync(Task<(NavModArtCache? Art, string? Problem)> read)
    {
        var (art, problem) = await read;
        AuditLog.Add(art is { } a
            ? $"Nav module art: {a.ModuleCount} modules read from resources.assets (Unity {a.UnityVersion})"
              + (a.Notes.Count > 0 ? $", {a.Notes.Count} piece(s) skipped." : ".")
            : $"Nav module art unavailable, the Arrange screen uses flat panels: {problem}");
    }

    /// <summary>Set how much gas or fuel a canister or tank holds. The result goes through the undo stack like any
    /// other edit, and changes the ship's value, its reaction mass and (on a torch tank) its burn time, so the
    /// rating report is refreshed with it.</summary>
    private void OpenFill(Placement p)
    {
        if (_doc is null || _catalog is null || RefuseIfReadOnly()) return;
        if (ContainerFill.Describe(_doc.Part(p), _catalog) is not { } spec) return;

        var dlg = new FillDialog(Rename.Display(p, _doc.Part(p)), spec, p.Fill, _catalog) { Owner = this };
        if (dlg.ShowDialog() != true || SameFill(p.Fill, dlg.Fill)) return;

        _stack.Push(_doc, new SetFillCommand(p, p.Fill, dlg.Fill));
        UpdateInspector();
    }

    /// <summary>True when two fills say the same thing, so closing the dialog on an unchanged tank pushes nothing
    /// onto the undo stack. Null (stock) and a map that happens to hold the stock amounts are already collapsed to
    /// null by the dialog, so a plain key/value comparison is enough here.</summary>
    private static bool SameFill(IReadOnlyDictionary<string, double>? a, IReadOnlyDictionary<string, double>? b)
    {
        if (a is null || b is null) return a is null && b is null;
        return a.Count == b.Count
               && a.All(kv => b.TryGetValue(kv.Key, out var v) && Math.Abs(v - kv.Value) <= ContainerFill.Epsilon);
    }

    /// <summary>
    /// Filter chips after a Shift+drag rectangle select: one checkable row per render layer in the
    /// catch, plus one for the loose items lying in it, toggled live against the full band result —
    /// so a drag over a hull section can keep, say, just the walls without the floors beneath them,
    /// or just the clutter without any of the ship. Skipped when the catch is one kind (nothing to
    /// filter). Unlike the right-click "Select only", chips combine (walls + conduits).
    /// </summary>
    private void OnBandFilterRequested()
    {
        if (_doc is null || _catalog is null) return;
        var all = Board.SelectedPlacements();
        var allLoose = Board.SelectedLooseObjects();
        var byLayer = all
            .GroupBy(p => _catalog.RenderLayer(_doc.Part(p)))
            .OrderBy(g => g.Key)
            .ToList();
        // The loose items ride as one more chip, keyed off the end of the layer numbering so the same
        // include-set drives both halves. They are not a render layer (see the "Select only" filter), but they
        // filter like one, and a deck's worth of imported clutter is the commonest thing a catch wants rid of.
        var looseKey = int.MaxValue;
        var chips = byLayer.Select(g => (Key: g.Key, Label: LayerName(g.Key), Count: g.Count())).ToList();
        if (allLoose.Count > 0) chips.Add((looseKey, "Loose items", allLoose.Count));
        if (chips.Count < 2) return;

        var menu = new ContextMenu { PlacementTarget = Board };
        menu.Items.Add(new MenuItem
        {
            Header = SelectionSummary(all.Count, allLoose.Count) + " selected. Keep:",
            IsEnabled = false,
            FontWeight = FontWeights.SemiBold,
        });
        var included = chips.Select(c => c.Key).ToHashSet();
        foreach (var c in chips)
        {
            var key = c.Key;
            var chip = new MenuItem
            {
                Header = $"{c.Label} ({c.Count})",
                IsCheckable = true,
                IsChecked = true,
                StaysOpenOnClick = true,   // toggle several chips before dismissing (Esc / click away)
            };
            chip.Click += (_, _) =>
            {
                if (chip.IsChecked) included.Add(key); else included.Remove(key);
                Board.SetSelection(
                    all.Where(p => included.Contains(_catalog.RenderLayer(_doc.Part(p)))),
                    included.Contains(looseKey) ? allLoose : []);
            };
            menu.Items.Add(chip);
        }
        menu.IsOpen = true;
    }

    /// <summary>How a mixed selection reads in a header: "12 parts", "5 loose items", or both. The two halves are
    /// named apart because they are not the same kind of thing — one is the ship, the other is what is lying on
    /// it — and the count is what tells you whether the filter you just applied did what you meant.</summary>
    private static string SelectionSummary(int parts, int loose)
    {
        var partText = parts == 1 ? "1 part" : $"{parts} parts";
        var looseText = loose == 1 ? "1 loose item" : $"{loose} loose items";
        if (parts == 0) return looseText;
        if (loose == 0) return partText;
        return $"{partText}, {looseText}";
    }

    /// <summary>Friendly name for a render layer, for the context-menu layer filter.</summary>
    private static string LayerName(int layer) => layer switch
    {
        Catalog.LayerFloor => "Floors",
        Catalog.LayerWall => "Walls & doors",
        Catalog.LayerConduit => "Conduits",
        _ => "Fixtures",
    };

    // ---- input ----

    /// <summary>Status-bar hint shown while an enclosed air region is selected for a fill.</summary>
    private static string AirHint(int n) =>
        $"🪣 {n}-tile compartment selected. Arm a part and press Enter to fill (Esc to cancel).";

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBoxBase) return;
        if (_freeze.IsFrozen) return;   // an engine is reading the live document off-thread; no edits until it lands
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);

        // Alt+Shift+O: open read-only (#74). WPF reports a key held with Alt as Key.System and puts the real key in
        // SystemKey, which is why this cannot be one more case in the switch below.
        if (e.Key == Key.System && e.SystemKey == Key.O && shift && !ctrl && !e.IsRepeat
            && Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
        {
            OpenFile(readOnly: true);
            e.Handled = true;
            return;
        }

        switch (e.Key)
        {
            case Key.R when ctrl && !e.IsRepeat:   // Replace the selection with a compatible part (no-op if none)
                ReplaceSelection();
                e.Handled = true;
                break;
            // same key as the game's build mode. Not on auto-repeat: a key held a beat too long would otherwise
            // spin the brush through several 90° steps, and the angle it settles on then follows you onto the
            // next part you arm.
            case Key.R when !ctrl && !e.IsRepeat:
                if (Board.ArmedPart is { } armed)
                {
                    Board.RotateArmed(shift ? -90 : 90);
                    AuditLog.Tool(BrushLabel(armed));   // the brush's angle is part of what the user did
                }
                else RotateSelection(shift ? -90 : 90);
                e.Handled = true;
                break;
            case Key.H when !ctrl && !e.IsRepeat:   // flip the selection: H = horizontal (left↔right), Shift+H = vertical
                FlipSelection(horizontal: !shift);
                e.Handled = true;
                break;
            // re-stack what shares a tile, the usual bracket shortcuts for it. Auto-repeat is allowed: holding one
            // walks the selection down (or up) the pile a step at a time, which is what a nudge is for.
            case Key.OemOpenBrackets when ctrl:
                Restack(forward: false);
                e.Handled = true;
                break;
            case Key.OemCloseBrackets when ctrl:
                Restack(forward: true);
                e.Handled = true;
                break;
            // step down the pile under the cursor. The list in the right-click menu is the exhaustive way through a
            // stack; this is the fast one, and it is what keeps a part drawn underneath one click away.
            //
            // Both OEM keys, because the backtick is not on the same virtual key on every layout: VK_OEM_3 on a US
            // keyboard, VK_OEM_8 on a UK one (where OEM_3 is the apostrophe). Taking both means the key marked `
            // works either way, at the cost of the UK apostrophe key doing it too — and nothing on the canvas
            // takes typed text, so there is nothing for that to collide with.
            case Key.Oem3 or Key.Oem8 when !ctrl && !e.IsRepeat:
                Board.CycleSelectionUnderCursor();
                e.Handled = true;
                break;
            case Key.X when !ctrl && !e.IsRepeat:   // pick the eraser up, or put it down
                ToggleErase();
                e.Handled = true;
                break;
            case Key.Delete:
                DeleteSelection();
                e.Handled = true;
                break;
            case Key.D when ctrl && !e.IsRepeat:   // duplicate in place, just off the original
                DuplicateSelection();
                e.Handled = true;
                break;
            case Key.C when ctrl && !e.IsRepeat:
                CopySelection();
                e.Handled = true;
                break;
            case Key.V when ctrl && !e.IsRepeat:
                PasteClipboard();
                e.Handled = true;
                break;
            case Key.Enter when !ctrl && Board.AirSelection.Count > 0:   // fill the selected air region with the armed part
                Board.FillAirSelection();
                e.Handled = true;
                break;
            // Open whatever is selected, if it opens. Second in line behind the air fill, which is the more
            // specific thing to be doing with a selection and was here first. Only claims the key when something
            // actually opened, so Enter still reaches a focused button when the selection holds nothing.
            case Key.Enter when !ctrl:
                e.Handled = OpenSelectedContents();
                break;
            case Key.Escape:
                // Put the eraser, or the tool strip's hand or pick, down before anything else goes.
                if (Board.EraseMode || Board.PanTool || Board.PickTool)
                {
                    Board.SetEraseMode(false);
                    Board.SetPanTool(false);
                    Board.SetPickTool(false);
                }
                else if (Board.WirePickArmed)
                {
                    // A wiring pick is the most transient thing on screen, so Escape drops it before anything
                    // else — except a held brush, which is more transient still. WireViz stays on: it is a view,
                    // and Escape has never turned a view off.
                    if (Board.ArmedPart is not null) { Board.SetArmed(null); ClearPaletteSelection(); }
                    else Board.ClearWirePick();
                }
                else if (Board.AirSelection.Count > 0)
                {
                    Board.ClearAirSelection();   // drop the fill highlight first
                }
                else if (Board.ActiveZoneId is not null)
                {
                    Board.SetActiveZone(null);   // stop painting the zone
                }
                else if (Board.ArmedPart is not null)
                {
                    Board.SetArmed(null);
                    ClearPaletteSelection();
                }
                else if (TipCard.IsOpen)
                {
                    // After the brush, so a tip on screen at startup never costs anyone the part they armed, and
                    // before the selection, which is more work to get back than a tip is.
                    TipCard.Close();
                }
                else
                {
                    Board.SelectedIds.Clear();
                    Board.ClearLooseSelection();
                    Board.InvalidateVisual();
                    UpdateInspector();
                }
                e.Handled = true;
                break;
            case Key.Z when ctrl && shift:   // Ctrl+Shift+Z: redo (the common alias for Ctrl+Y)
                Redo();
                e.Handled = true;
                break;
            case Key.Z when ctrl:
                Undo();
                e.Handled = true;
                break;
            case Key.Y when ctrl:
                Redo();
                e.Handled = true;
                break;
            case Key.A when ctrl && !e.IsRepeat:   // select every part
                if (_doc is not null) { Board.SetSelection(_doc.Placements.Where(Board.IsPickable)); UpdateInspector(); }
                e.Handled = true;
                break;
            case Key.S when ctrl && !e.IsRepeat:
                if (shift) SaveAs();
                else Save();
                e.Handled = true;
                break;
            case Key.O when ctrl && !e.IsRepeat:
                OpenFile();
                e.Handled = true;
                break;
            case Key.N when ctrl && !e.IsRepeat:
                NewDesign();
                e.Handled = true;
                break;
            // Tab management. Ctrl+W is free of the pan keys below because those are all guarded on !ctrl, and
            // taking Ctrl+Tab here stops the palette's own TabControl treating it as a tab-strip gesture.
            case Key.W when ctrl && !e.IsRepeat:
                CloseSession(_active);
                e.Handled = true;
                break;
            case Key.Tab when ctrl && !e.IsRepeat:
                CycleSession(shift ? -1 : 1);
                e.Handled = true;
                break;
            case Key.E when ctrl && !e.IsRepeat:   // export as a spawnable mod
                OnExportClick(this, e);
                e.Handled = true;
                break;
            case Key.I when ctrl && !e.IsRepeat:   // ship info (in-game identity)
                OnShipInfoClick(this, e);
                e.Handled = true;
                break;
            case Key.B when ctrl && !e.IsRepeat:   // bill of materials
                OnMaterialsClick(this, e);
                e.Handled = true;
                break;
            case Key.OemComma when ctrl && !e.IsRepeat:   // settings (the usual shortcut for it)
                OnSettingsClick(this, e);
                e.Handled = true;
                break;
            case Key.OemPlus or Key.Add when !ctrl:   // keyboard zoom in (anchored at the view centre)
                Board.ZoomStep(+1);
                e.Handled = true;
                break;
            case Key.OemMinus or Key.Subtract when !ctrl:   // keyboard zoom out
                Board.ZoomStep(-1);
                e.Handled = true;
                break;
            case Key.F when !ctrl:
                Board.FitContent();
                e.Handled = true;
                break;
            case Key.F2:
                TogglePalettePane();
                e.Handled = true;
                break;
            case Key.F3:
                ToggleInspectorPane();
                e.Handled = true;
                break;
            case Key.M when !ctrl && !e.IsRepeat:
                Board.CycleSymmetry();
                e.Handled = true;
                break;
            case Key.Z when !ctrl && !e.IsRepeat:
                Board.ToggleZones();
                e.Handled = true;
                break;
            case Key.P when !ctrl && !e.IsRepeat:
                Board.TogglePower();
                e.Handled = true;
                break;
            case Key.C when !ctrl && !e.IsRepeat:   // compartments (the game's own term for rooms)
                Board.ToggleRooms();
                e.Handled = true;
                break;
            case Key.L when !ctrl && !e.IsRepeat:   // Light Viz interior lighting
                Board.ToggleLight();
                e.Handled = true;
                break;
            case Key.T when !ctrl && !e.IsRepeat:   // Surfaces mode: paint the deck (T for tiles)
                Board.ToggleSurfaceMode();
                e.Handled = true;
                break;
            case Key.K when !ctrl && !e.IsRepeat:   // WalKViz crew access (W is the pan key)
                Board.ToggleWalk();
                e.Handled = true;
                break;
            case Key.J when !ctrl && !e.IsRepeat:   // access points for the part under the cursor
                Board.ToggleAccess();
                e.Handled = true;
                break;
            case Key.W or Key.A or Key.S or Key.D when !ctrl:
                Board.SetPanKey(e.Key, true);   // smooth per-frame pan until KeyUp
                e.Handled = true;
                break;
            case Key.E when !ctrl && !e.IsRepeat:   // rotate the view, like in-game
                Board.RotateView(90);
                MarkViewOrientationChanged();
                e.Handled = true;
                break;
            case Key.Q when !ctrl && !e.IsRepeat:
                Board.RotateView(-90);
                MarkViewOrientationChanged();
                e.Handled = true;
                break;
            case Key.F1 when !e.IsRepeat:
                ShowHelp();
                e.Handled = true;
                break;
        }
    }

    private void OnPreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.W or Key.A or Key.S or Key.D) Board.SetPanKey(e.Key, false);
    }

    /// <summary>Let go of the pan keys held on every open design, not only the one on screen: a canvas left behind
    /// by a tab switch can still be holding one.</summary>
    internal void ReleaseHeldKeys()
    {
        foreach (var s in _sessions) s.Board.ClearPanKeys();
    }

    // ---- inspector ----

    private void UpdateInspector()
    {
        var selected = Board.SelectedPlacements();
        // One selected thing gets the full PART block; anything more gets the count line below. The test is the
        // whole selection, not one half of it: a wall plus the crate lying against it is two things selected, and
        // showing the wall's stats there would describe half of what is about to be deleted.
        var lone = Board.SelectionCount == 1;
        var part = Board.ArmedPart
                   ?? (lone && selected.Count == 1 ? _doc?.Part(selected[0]) : null)
                   // a selected loose floor item, resolved through the DESIGN's own catalog like the placement
                   // above it: the window's is the same one in practice, but the document is what owns the def
                   ?? (lone && Board.SelectedLoose is { } lo ? _doc?.Catalog.Lookup(lo.DefName) : null);

        // With nothing selected and nothing armed the whole block goes, rather than standing there as five
        // headings over a row of dashes. A multi-selection still shows it: the PART row carries the count.
        SelectionBlock.Visibility = part is not null || Board.SelectionCount > 0
            ? Visibility.Visible : Visibility.Collapsed;

        if (part is null)
        {
            SetPartNameRow(Board.SelectionCount > 1
                ? SelectionSummary(selected.Count, Board.SelectedLooseIds.Count) + " selected"
                : "—", null, null);
            InsInternal.Text = "";
            DescBlock.Visibility = Visibility.Collapsed;
            InsCategory.Text = "";
            InsSize.Text = "";
            PriceBlock.Visibility = Visibility.Collapsed;
            InsOrigin.Text = "";
            InsInputs.Text = "";
            StatsBlock.Visibility = Visibility.Collapsed;
            RawExpander.Visibility = Visibility.Collapsed;
            FlagsExpander.Visibility = Visibility.Collapsed;
            BtnContents.Visibility = Visibility.Collapsed;
            return;
        }

        // The lone selected placement, when that is what this is: an armed palette part is a def rather than a
        // placement of one, and a multi-selection has no single one. Everything per-placement below keys off it.
        var lonePart = Board.ArmedPart is null && lone && selected.Count == 1 ? selected[0] : null;
        var lockedNote = lonePart is not null && _doc?.IsLocked(lonePart) == true ? "  · fixed to the ship" : "";
        // a selected loose floor item shows its stacked count
        var looseNote = Board.ArmedPart is null && lone && Board.SelectedLoose is { Quantity: > 1 } sl ? $"  · ×{sl.Quantity}" : "";
        // A named part leads with its own name; the stock one moves alongside so the row still says what the thing
        // actually is. The name row is the rename box (#30), so both notes ride on the dim line under it rather
        // than inside the text the user is about to type over.
        // What the name row is about: the lone part, or the lone deck item, both of which carry a name (#38).
        var nameTarget = LoneNameTarget();
        var named = nameTarget?.CustomName;
        SetPartNameRow(named ?? part.Friendly, nameTarget, part);
        InsInternal.Text = (named is null ? part.DefName : $"{part.Friendly}  ·  {part.DefName}") + lockedNote + looseNote;
        if (part.Desc is { Length: > 0 } desc)
        {
            InsDesc.Text = desc;
            DescBlock.Visibility = Visibility.Visible;
        }
        else DescBlock.Visibility = Visibility.Collapsed;
        InsCategory.Text = part.Category;
        InsSize.Text = $"{part.Item.Width} × {part.Item.Height} tiles"
                       + (part.Item.HasSpriteSheet ? "  (auto-tiling)" : "");
        if (part.BasePrice > 0)
        {
            InsPrice.Text = "$" + part.BasePrice.ToString("#,##0.##", System.Globalization.CultureInfo.InvariantCulture);
            PriceBlock.Visibility = Visibility.Visible;
        }
        else PriceBlock.Visibility = Visibility.Collapsed;
        InsOrigin.Text = part.Origin;
        InsInputs.Text = part.Inputs.Length == 0 ? "none" : string.Join("\n", part.Inputs);
        // A tank's contents belong to the placed part, not the def, so only a lone selected placement has any
        // (an armed palette part is a def and holds whatever the def holds).
        // A condition the Damage Brush painted, from whichever half of the selection is the lone thing. Read here
        // rather than inside PopulateStats because a deck item carries one too and that method only knows about
        // placements.
        var painted = lonePart?.Condition
                      ?? (Board.ArmedPart is null && lone ? Board.SelectedLoose?.Condition : null);
        PopulateStats(part, lonePart, painted);
        PopulateDeviceBlock(part, lonePart);
        PopulateReactorBlock(part, lonePart);
        PopulateWeaponBlock(part, lonePart);
        PopulateSpawnerBlock(Board.ArmedPart is null && lone ? Board.SelectedLoose : null);
        PopulateContentsButton(part, lonePart);
    }

    // ---- the SPAWNER block: what a loot spawner makes when the ship spawns (#55) ----

    /// <summary>True while <see cref="PopulateSpawnerBlock"/> is writing the controls, so the change handlers can
    /// tell a user edit from the refresh that follows one. Same guard, and same reason, as the DEVICE block's.</summary>
    private bool _spawnerBlockLoading;

    /// <summary>The deck item the SPAWNER block is editing, captured while it is populated. A spawner is a
    /// <see cref="LooseObject"/> rather than a <see cref="Placement"/>, so it is not reachable through the
    /// lone-placement path everything else in the inspector uses.</summary>
    private LooseObject? _spawnerTarget;

    /// <summary>
    /// Fill the SPAWNER block for a lone selected loot spawner. Hidden for everything else on the deck.
    ///
    /// <para>Unlike the DEVICE block this shows even at the defaults, because a spawner's panel is the whole of
    /// what it is: an unconfigured one points at the game's empty "Blank" table and makes nothing, and that is a
    /// state the designer needs to see rather than one to hide as "nothing set".</para>
    /// </summary>
    private void PopulateSpawnerBlock(LooseObject? loose)
    {
        if (_doc is null || loose?.Spawner is not { } settings)
        {
            SpawnerBlock.Visibility = Visibility.Collapsed;
            _spawnerTarget = null;
            return;
        }

        _spawnerBlockLoading = true;
        try
        {
            _spawnerTarget = loose;
            SpawnerBlock.Visibility = Visibility.Visible;

            if (InsSpawnerType.Items.Count == 0)
            {
                InsSpawnerType.Items.Add("Objects (loot)");
                InsSpawnerType.Items.Add("A person (person spec)");
                InsSpawnerType.Items.Add("A person (from a loot table)");
            }
            InsSpawnerType.SelectedIndex = (int)settings.Type;

            BtnSpawnerTarget.Content = settings.Target;
            BtnSpawnerTarget.ToolTip = $"{settings.Target}. Click to choose what this spawns.";
            InsSpawnerRange.Text = settings.Range.ToString(System.Globalization.CultureInfo.InvariantCulture);
            InsSpawnerCount.Text = settings.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
            InsSpawnerNew.IsChecked = settings.WhenNew;
            InsSpawnerDamaged.IsChecked = settings.WhenDamaged;
            InsSpawnerDerelict.IsChecked = settings.WhenDerelict;

            // A warning rather than a block. The game's own ships name three person specs and one loot that
            // nothing in the data declares, so a design reproducing a stock ship would be refused by a rule that
            // insisted the target resolve.
            var unresolved = !SpawnerCatalog.Resolves(_doc.Catalog, settings.Type, settings.Target);
            InsSpawnerWarn.Text = settings.Target == SpawnerSettings.DefaultTarget
                ? "Points at the game's empty table, so it spawns nothing."
                : unresolved
                    ? $"'{settings.Target}' isn't in your game or mods, so it spawns nothing."
                    : "";
            InsSpawnerWarn.Visibility = InsSpawnerWarn.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

            // A person spawn leaves by aShallowPSpecs and has no scatter or count in any ship the game ships.
            var objectSpawn = !settings.IsPersonSpawn;
            InsSpawnerRange.IsEnabled = objectSpawn;
            InsSpawnerCount.IsEnabled = objectSpawn;
        }
        finally { _spawnerBlockLoading = false; }
    }

    private void OnSpawnerTypeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_spawnerBlockLoading || InsSpawnerType.SelectedIndex < 0) return;
        var type = (SpawnerType)InsSpawnerType.SelectedIndex;
        var current = _spawnerTarget?.Spawner ?? SpawnerSettings.Default;
        // The target list is per type, so a name carried across almost never resolves in the new one. Reset to the
        // empty table rather than leave a target that silently spawns nothing.
        CommitSpawner(current with
        {
            Type = type,
            Target = type == current.Type ? current.Target : SpawnerSettings.DefaultTarget,
        });
    }

    private void OnSpawnerFlagChanged(object sender, RoutedEventArgs e)
    {
        if (_spawnerBlockLoading || _spawnerTarget?.Spawner is not { } current) return;
        CommitSpawner(current with
        {
            WhenNew = InsSpawnerNew.IsChecked == true,
            WhenDamaged = InsSpawnerDamaged.IsChecked == true,
            WhenDerelict = InsSpawnerDerelict.IsChecked == true,
        });
    }

    /// <summary>Enter commits a typed number without waiting for focus to leave, which is what a numeric box in
    /// this app does everywhere else.</summary>
    private void OnSpawnerNumberKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        OnSpawnerNumberChanged(sender, e);
        e.Handled = true;
    }

    private void OnSpawnerNumberChanged(object sender, RoutedEventArgs e)
    {
        if (_spawnerBlockLoading || _spawnerTarget?.Spawner is not { } current) return;
        // An unreadable box keeps what the spawner already had, and the refresh below puts the text back, so a
        // half-typed "-" cannot commit a nonsense figure.
        var range = int.TryParse(InsSpawnerRange.Text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var r) ? r : current.Range;
        var count = int.TryParse(InsSpawnerCount.Text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var c) ? c : current.Count;
        CommitSpawner(current with { Range = range, Count = count });
    }

    private void OnSpawnerTargetClick(object sender, RoutedEventArgs e)
    {
        if (_doc is null || _spawnerTarget?.Spawner is not { } current) return;
        var dlg = new SpawnerTargetDialog(_doc.Catalog, current.Type, current.Target) { Owner = this };
        if (dlg.ShowDialog() == true && dlg.Chosen is { } chosen)
            CommitSpawner(current with { Target = chosen });
    }

    /// <summary>Push a retuned panel onto the selected spawner as one undo step. A no-op change pushes nothing, so
    /// the stack holds one entry per real edit.</summary>
    private void CommitSpawner(SpawnerSettings next)
    {
        if (_doc is null || _spawnerTarget is not { } obj) return;
        var before = obj.Spawner;
        var after = next.Clamped();
        if (Equals(before, after)) { PopulateSpawnerBlock(obj); return; }
        _stack.Push(_doc, new SetSpawnerCommand(obj, before, after));
        PopulateSpawnerBlock(obj);
    }

    /// <summary>
    /// Show the PART block's "Contents" button when the thing it describes can hold something.
    ///
    /// <para>Opening a container was reachable only from the right-click menu, which is a hard affordance to find
    /// if nobody tells you it is there ("can containers have a dedicated button to open instead of being right
    /// click menu only?"). The menu entry stays: this is a second way in, not a replacement, and both go through
    /// the same two methods so they cannot disagree about what is openable.</para>
    ///
    /// <para>Covers a deck item as well as a placed part, because the PART block describes either one and a crate
    /// on the floor holds things exactly as a bolted-down bin does.</para>
    /// </summary>
    private void PopulateContentsButton(PartDef part, Placement? lonePart)
    {
        var loose = Board.ArmedPart is null && Board.SelectionCount == 1 ? Board.SelectedLoose : null;
        var count =
            lonePart is not null && CanViewContents(lonePart) ? lonePart.Cargo.Count :
            loose is not null && _catalog is not null && Cargo.CanHoldCargo(part, _catalog)
                ? loose.Cargo.Sum(c => c.SubtreeCount)
                : -1;

        if (count < 0)
        {
            BtnContents.Visibility = Visibility.Collapsed;
            return;
        }
        BtnContents.Content = count > 0 ? $"Contents ({count})…" : "Contents…";
        BtnContents.Visibility = Visibility.Visible;
    }

    /// <summary>The PART block's Contents button, and the Enter key that does the same thing.</summary>
    private void OnContentsClick(object sender, RoutedEventArgs e) => OpenSelectedContents();

    /// <summary>Open the contents of whatever the inspector is describing, and say whether anything opened. No-op
    /// when the selection holds nothing openable, so a stray Enter on a wall does nothing rather than
    /// complaining.</summary>
    private bool OpenSelectedContents()
    {
        if (Board.ArmedPart is not null || Board.SelectionCount != 1) return false;
        if (Board.SelectedPlacements() is [var p] && CanViewContents(p)) { OpenInventory(p); return true; }
        if (Board.SelectedLoose is { } lo && _doc?.Catalog.Lookup(lo.DefName) is { } part
            && _catalog is not null && Cargo.CanHoldCargo(part, _catalog))
        {
            OpenLooseInventory(lo, part);
            return true;
        }
        return false;
    }

    /// <summary>True while <see cref="PopulateDeviceBlock"/> is writing the controls, so the change handlers can
    /// tell the user's own edits from the refresh that follows one. Every populate-then-handle pair in this window
    /// needs this; without it, setting the combo below pushes a command that re-enters here.</summary>
    private bool _deviceBlockLoading;

    /// <summary>
    /// Fill the DEVICE block: which sensor this device follows and the switches its own panel offers. Shown only
    /// for a lone selected placement whose def declares a sensor-input panel — a pump, either scrubber, a heater
    /// or a cooler. An armed palette part gets nothing, because these are properties of a placed device rather
    /// than of a def.
    ///
    /// <para>Each mode checkbox appears only where the def declares the matching condition, which is exactly how
    /// the game gates its own panel, and matters more than tidiness: a turbo flag on a def with no
    /// <c>IsTurbo</c> zeroes the pump's rate rather than doing nothing (see <see cref="DeviceSettings"/>).</para>
    /// </summary>
    private void PopulateDeviceBlock(PartDef part, Placement? lonePart)
    {
        if (_doc is null || lonePart is null || DevicePanels.SensorPanel(_doc.Catalog, part) is null)
        {
            DeviceBlock.Visibility = Visibility.Collapsed;
            return;
        }

        _deviceBlockLoading = true;
        try
        {
            DeviceBlock.Visibility = Visibility.Visible;
            var settings = (lonePart.Device ?? DeviceSettings.Default).ClampTo(part);

            var driver = SensorLinks.Driving(_doc, lonePart) is { } link ? _doc.ById(link.Source) : null;
            InsSensor.Text = driver is not null
                ? $"Follows {Rename.Display(driver, _doc.Part(driver))}."
                : settings.Bus == DeviceBusMode.On
                    ? "No sensor. Forced on, so it runs regardless."
                    : "No sensor, so it never runs. Wire it to an alarm, or force it on below.";
            InsSensor.Opacity = driver is null && settings.Bus != DeviceBusMode.On ? 1.0 : 0.75;

            if (InsDeviceBus.Items.Count == 0)
            {
                InsDeviceBus.Items.Add("Off");
                InsDeviceBus.Items.Add("Auto (follow the sensor)");
                InsDeviceBus.Items.Add("On");
            }
            InsDeviceBus.SelectedIndex = (int)settings.Bus;

            SetMode(InsDeviceTurbo, DevicePanels.TurboCond, settings.Turbo);
            SetMode(InsDeviceReverse, DevicePanels.ReverseCond, settings.Reverse);
            SetMode(InsDeviceSlow, DevicePanels.SlowCond, settings.Slow);

            void SetMode(System.Windows.Controls.CheckBox box, string cond, bool value)
            {
                var offered = DeviceSettings.Applicable(part, cond);
                box.Visibility = offered ? Visibility.Visible : Visibility.Collapsed;
                box.IsChecked = value;
            }
        }
        finally { _deviceBlockLoading = false; }
    }

    private void OnDeviceBusChanged(object sender, SelectionChangedEventArgs e) => CommitDeviceSettings();

    private void OnDeviceModeChanged(object sender, RoutedEventArgs e) => CommitDeviceSettings();

    /// <summary>Push whatever the DEVICE block now reads onto the selected part, as one undo step. A no-op change
    /// (the refresh that follows the last one) pushes nothing, so the undo stack holds one entry per real edit.</summary>
    private void CommitDeviceSettings()
    {
        if (_deviceBlockLoading || _doc is null) return;
        if (Board.ArmedPart is not null || Board.SelectionCount != 1) return;
        if (Board.SelectedPlacements() is not [var p]) return;
        if (_doc.Part(p) is not { } part) return;

        var before = p.Device;
        var after = new DeviceSettings
        {
            Bus = InsDeviceBus.SelectedIndex >= 0 ? (DeviceBusMode)InsDeviceBus.SelectedIndex : DeviceBusMode.Auto,
            Turbo = InsDeviceTurbo.IsChecked == true,
            Reverse = InsDeviceReverse.IsChecked == true,
            Slow = InsDeviceSlow.IsChecked == true,
        }.ClampTo(part).OrNull();

        if (Equals(before, after)) return;
        _stack.Push(_doc, new SetDeviceSettingsCommand(p, before, after));
    }

    // ---- the REACTOR block: a fusion core's own control panel (#56) ----

    /// <summary>True while <see cref="PopulateReactorBlock"/> is writing the controls, so the change handlers can
    /// tell the user's own edits from the refresh that follows one.</summary>
    private bool _reactorBlockLoading;

    /// <summary>
    /// Fill the REACTOR block: the two knobs, the ignition-sequence switches and the two sliders a fusion core's
    /// own panel carries. Shown for a lone selected placement whose def declares a <c>GUIReactor</c> panel, and
    /// also for one that merely <i>carries</i> reactor settings — a stock station authors the panel on
    /// <c>ItmReactorIC02Ignition</c>, whose condowner does not declare it, and settings the design holds but
    /// cannot show would be settings nobody could correct.
    ///
    /// <para>Nothing here is gated on the def, unlike the DEVICE block's modes. The game's own panel greys a
    /// switch out on what is attached to the core at runtime, which a design cannot know and which
    /// <c>FusionIC</c> re-checks itself every tick (see <see cref="ReactorSettings"/>).</para>
    /// </summary>
    private void PopulateReactorBlock(PartDef part, Placement? lonePart)
    {
        if (_doc is null || lonePart is null
            || (DevicePanels.ReactorPanel(_doc.Catalog, part) is null && lonePart.Reactor is null))
        {
            ReactorBlock.Visibility = Visibility.Collapsed;
            return;
        }

        _reactorBlockLoading = true;
        try
        {
            ReactorBlock.Visibility = Visibility.Visible;
            var r = lonePart.Reactor ?? ReactorSettings.Default;

            // What the ship will spawn as, in the terms the panel's own ignition sequence uses: a core is lit only
            // with the bus on and ignition thrown, and ignition itself needs the pellet feeder, the fuel regulator
            // and laser alignment (GUI_REACTOR_IGNITION lists exactly those three).
            var lit = r.Bus != ReactorPowerBus.Off && r.Ignition;
            var missing = new List<string>();
            if (!r.PelletFeed) missing.Add("pellet feeder");
            if (!r.FuelRegulator) missing.Add("fuel regulator");
            if (!r.LaserAlign) missing.Add("laser alignment");
            InsReactorState.Text =
                !lit ? "Spawns cold. The crew start it by hand."
                : missing.Count == 0 ? "Spawns running."
                : "Ignition is on but " + string.Join(", ", missing) + " is not.";
            InsReactorState.Opacity = lit && missing.Count > 0 ? 1.0 : 0.75;

            if (InsReactorBus.Items.Count == 0)
            {
                // The game's own knob labels, from GUI_REACTOR_PWRBUS.
                InsReactorBus.Items.Add("OFF (ignore the batteries)");
                InsReactorBus.Items.Add("BATT (draw starter power)");
                InsReactorBus.Items.Add("CHRG (charge the batteries)");
                InsReactorPurge.Items.Add("OFF");
                InsReactorPurge.Items.Add("RGH (rough purge)");
                InsReactorPurge.Items.Add("TRB (turbo purge)");
            }
            InsReactorBus.SelectedIndex = (int)r.Bus;
            InsReactorPurge.SelectedIndex = (int)r.Purge;

            InsReactorPellet.IsChecked = r.PelletFeed;
            InsReactorFuelReg.IsChecked = r.FuelRegulator;
            InsReactorAlign.IsChecked = r.LaserAlign;
            InsReactorCryo.IsChecked = r.Cryo;
            InsReactorCoilFwd.IsChecked = r.CoilForward;
            InsReactorCoilRear.IsChecked = r.CoilRear;
            InsReactorMhd.IsChecked = r.Mhd;
            InsReactorIgnition.IsChecked = r.Ignition;
            InsReactorTorch.IsChecked = r.TorchThrust;
            InsReactorCycle.Text = Num(r.Cycle);
            InsReactorFlow.Text = Num(r.Flow);
        }
        finally { _reactorBlockLoading = false; }

        static string Num(double v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
    }

    private void OnReactorKnobChanged(object sender, SelectionChangedEventArgs e) => CommitReactorSettings();

    private void OnReactorSwitchChanged(object sender, RoutedEventArgs e) => CommitReactorSettings();

    /// <summary>Enter commits a typed slider value without waiting for focus to leave, the same as every other
    /// numeric box in this window.</summary>
    private void OnReactorNumberKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        CommitReactorSettings();
        e.Handled = true;
    }

    private void OnReactorNumberChanged(object sender, RoutedEventArgs e) => CommitReactorSettings();

    /// <summary>Push whatever the REACTOR block now reads onto the selected part, as one undo step. A no-op change
    /// (the refresh that follows the last one) pushes nothing, so the undo stack holds one entry per real edit.</summary>
    private void CommitReactorSettings()
    {
        if (_reactorBlockLoading || _doc is null) return;
        if (Board.ArmedPart is not null || Board.SelectionCount != 1) return;
        if (Board.SelectedPlacements() is not [var p]) return;
        if (_doc.Part(p) is not { } part) return;

        var before = p.Reactor;
        var current = before ?? ReactorSettings.Default;
        var after = new ReactorSettings
        {
            Bus = InsReactorBus.SelectedIndex >= 0 ? (ReactorPowerBus)InsReactorBus.SelectedIndex : ReactorPowerBus.Off,
            Purge = InsReactorPurge.SelectedIndex >= 0 ? (ReactorCorePurge)InsReactorPurge.SelectedIndex : ReactorCorePurge.Off,
            TorchThrust = InsReactorTorch.IsChecked == true,
            LaserAlign = InsReactorAlign.IsChecked == true,
            CoilForward = InsReactorCoilFwd.IsChecked == true,
            CoilRear = InsReactorCoilRear.IsChecked == true,
            Cryo = InsReactorCryo.IsChecked == true,
            FuelRegulator = InsReactorFuelReg.IsChecked == true,
            Ignition = InsReactorIgnition.IsChecked == true,
            Mhd = InsReactorMhd.IsChecked == true,
            PelletFeed = InsReactorPellet.IsChecked == true,
            // An unreadable box keeps what the reactor already had, and the refresh below puts the text back, so a
            // half-typed "0." cannot commit a nonsense figure.
            Cycle = Slider(InsReactorCycle.Text, current.Cycle),
            Flow = Slider(InsReactorFlow.Text, current.Flow),
        }.Clamped().OrNull();

        if (Equals(before, after)) { PopulateReactorBlock(part, p); return; }
        _stack.Push(_doc, new SetReactorSettingsCommand(p, before, after));
        PopulateReactorBlock(part, p);

        static double Slider(string text, double fallback) =>
            double.TryParse(text, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : fallback;
    }

    // ---- the WEAPON block: a weapon's page of the Weapons MFD (#51) ----

    /// <summary>True while <see cref="PopulateWeaponBlock"/> is writing the controls, so the change handler can
    /// tell the user's own edits from the refresh that follows one.</summary>
    private bool _weaponBlockLoading;

    /// <summary>
    /// Fill the WEAPON block: the firing group this weapon answers to, whether it waits to be fired by hand, and —
    /// on a cannon — what it will engage. Shown for a lone selected placement that is a ship weapon.
    ///
    /// <para>The group list is labelled 1 to 9, the way the game shows it and the way the keys are bound, with the
    /// def's own group marked so it is clear what "unchanged" means. Target select is hidden on anything but a
    /// cannon, exactly as the game's own page hides it: those conds are only read down paths a cannon reaches.</para>
    /// </summary>
    private void PopulateWeaponBlock(PartDef part, Placement? lonePart)
    {
        if (_doc is null || lonePart is null || !WeaponPanel.IsWeapon(part))
        {
            WeaponBlock.Visibility = Visibility.Collapsed;
            return;
        }

        _weaponBlockLoading = true;
        try
        {
            WeaponBlock.Visibility = Visibility.Visible;
            var settings = WeaponPanel.Effective(lonePart.Weapon, part);

            InsWeaponArc.Text = WeaponSummary(part, lonePart.Rot);

            InsWeaponGroup.Items.Clear();
            var stock = WeaponPanel.DefaultGroup(part);
            foreach (var g in WeaponPanel.AllGroups)
                InsWeaponGroup.Items.Add(
                    g == stock ? $"{WeaponPanel.ToDisplay(g)} (stock)" : WeaponPanel.ToDisplay(g).ToString());
            InsWeaponGroup.SelectedIndex = settings.Group ?? stock;

            if (InsWeaponMode.Items.Count == 0)
            {
                InsWeaponMode.Items.Add("Automatic");
                InsWeaponMode.Items.Add("Manual (group key only)");
            }
            InsWeaponMode.SelectedIndex = settings.Manual ? 1 : 0;

            var offersTarget = WeaponPanel.OffersTargetMode(part);
            InsWeaponTargetRow.Visibility = offersTarget ? Visibility.Visible : Visibility.Collapsed;
            if (InsWeaponTarget.Items.Count == 0)
            {
                InsWeaponTarget.Items.Add("Anything");
                InsWeaponTarget.Items.Add("Missiles and meteoroids only");
                InsWeaponTarget.Items.Add("Ships only");
            }
            InsWeaponTarget.SelectedIndex = (int)settings.TargetMode;
        }
        finally { _weaponBlockLoading = false; }
    }

    /// <summary>The read-only half of the weapon block: what this weapon is, where it points and how far it
    /// reaches. Worth stating next to the group, because a group that mixes a fore beam with an aft one can only
    /// ever half-fire at anything.</summary>
    private static string WeaponSummary(PartDef part, int rot)
    {
        var cls = WeaponPanel.ClassLabel(WeaponPanel.Classify(part));
        if (WeaponPanel.IsOmnidirectional(part)) return $"{cls}. Fires on any bearing.";

        var facing = WeaponPanel.FacingLabel(WeaponPanel.Facing(part, rot)).ToLowerInvariant();
        var arc = WeaponPanel.ArcAngle(part).ToString("0.#", System.Globalization.CultureInfo.CurrentCulture);
        var range = WeaponPanel.ArcRange(part);
        var reach = range > 0
            ? $", out to {(range / 1000).ToString("0.#", System.Globalization.CultureInfo.CurrentCulture)} km"
            : "";
        return $"{cls}. Bears {facing}, {arc}° arc{reach}.";
    }

    private void OnWeaponGroupChanged(object sender, SelectionChangedEventArgs e) => CommitWeaponSettings();

    /// <summary>Push whatever the WEAPON block now reads onto the selected part, as one undo step. A page that
    /// only restates what the def ships with is stored as nothing, so returning a weapon to its stock group
    /// genuinely un-authors it (see <see cref="WeaponPanel.Authored"/>).</summary>
    private void CommitWeaponSettings()
    {
        if (_weaponBlockLoading || _doc is null) return;
        if (Board.ArmedPart is not null || Board.SelectionCount != 1) return;
        if (Board.SelectedPlacements() is not [var p]) return;
        if (_doc.Part(p) is not { } part || !WeaponPanel.IsWeapon(part)) return;

        var before = p.Weapon;
        var after = WeaponPanel.Authored(new WeaponSettings
        {
            Group = InsWeaponGroup.SelectedIndex >= 0 ? InsWeaponGroup.SelectedIndex : null,
            Manual = InsWeaponMode.SelectedIndex == 1,
            TargetMode = InsWeaponTarget.SelectedIndex >= 0
                ? (PdcTargetMode)InsWeaponTarget.SelectedIndex : PdcTargetMode.All,
        }, part);

        if (Equals(before, after)) return;
        _stack.Push(_doc, new SetWeaponSettingsCommand(p, before, after));
    }

    private void OnFiringGroupsClick(object sender, RoutedEventArgs e) => OpenFiringGroups();

    /// <summary>
    /// Open the ship-wide Firing Groups editor — every weapon in the design at once, which is the thing the game's
    /// own one-weapon-at-a-time page cannot do (see <see cref="WeaponsWindow"/>). A design with no weapons gets a
    /// sentence rather than an empty board, the way the nav arranger does for a console with no modules.
    /// </summary>
    private void OpenFiringGroups()
    {
        if (_doc is null || _catalog is null) return;
        if (!WeaponsWindow.HasWeapons(_doc, _catalog))
        {
            Dlg.Info(this, "Firing groups",
                "This design has no weapons to group. Ship weapons are in the APPS section of the palette.");
            return;
        }
        if (RefuseIfReadOnly()) return;
        new WeaponsWindow(_catalog, _doc, _stack) { Owner = this }.ShowDialog();
    }

    // ---- the PART name row: renaming in place, the way the game's own object panel does (#30) ----

    /// <summary>What the name row is editing: the thing being named, the design it belongs to, and the text the box
    /// held when focus arrived (what Escape puts back). Captured on focus rather than read at the commit, because
    /// LostFocus arrives after the click that caused it, by which point the selection, or the active tab, has
    /// already moved on. The name has to land on the part that was typed into (see the session rule in
    /// CONVENTIONS.md).</summary>
    private (DocumentSession Session, RenderItem Target, string Was)? _nameEdit;

    /// <summary>
    /// What the name row is about: the lone selected placement, or the lone selected loose deck item, since both
    /// carry a name of their own (#38). Null for an armed palette part (a def has no name) and for a
    /// multi-selection (nothing single to name). <see cref="RenderItem"/> is the pair the document already uses for
    /// "a part or a deck item", so the row is written once against it rather than twice.
    /// </summary>
    private RenderItem? LoneNameTarget()
    {
        if (Board.ArmedPart is not null || Board.SelectionCount != 1) return null;
        var selected = Board.SelectedPlacements();
        if (selected.Count == 1) return new RenderItem(selected[0], null);
        return Board.SelectedLoose is { } lo ? new RenderItem(null, lo) : null;
    }

    /// <summary>
    /// Fill the PART name row and say whether it can be typed into. Editable for whatever
    /// <see cref="LoneNameTarget"/> resolves to. The right-click <b>Rename…</b> dialog remains the other way in,
    /// and both push the same command.
    /// </summary>
    private void SetPartNameRow(string text, RenderItem? target, PartDef? part)
    {
        // Never overwrite what is being typed. This runs on every document change, and the rename itself is one.
        if (!InsFriendly.IsKeyboardFocusWithin) InsFriendly.Text = text;

        var editable = target is not null && Rename.CanRename(part) && !_active.ReadOnly;   // a locked design (#74)
        InsFriendly.IsReadOnly = !editable;
        InsFriendly.Focusable = editable;
        InsFriendly.MaxLength = Rename.MaxLength;
        InsFriendly.Cursor = editable ? Cursors.IBeam : Cursors.Arrow;
        InsFriendly.ToolTip = editable
            ? $"The name this {(target?.IsLoose == true ? "item" : "part")} goes by in game. Clear it to restore the stock name."
            : null;
    }

    /// <summary>Take the whole name on the first click into the row, so click-and-type replaces the stock name
    /// rather than typing into the middle of it. A click inside a row that already has focus places the caret as
    /// usual.</summary>
    private void OnPartNamePreviewClick(object sender, MouseButtonEventArgs e)
    {
        if (!InsFriendly.Focusable || InsFriendly.IsKeyboardFocusWithin) return;
        InsFriendly.Focus();
        InsFriendly.SelectAll();
        e.Handled = true;
    }

    private void OnPartNameFocused(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_doc is null || LoneNameTarget() is not { } target) return;
        _nameEdit = (_active, target, InsFriendly.Text);
        InsFriendly.SelectAll();
    }

    private void OnPartNameLostFocus(object sender, RoutedEventArgs e) => CommitPartName();

    /// <summary>Enter commits, Escape puts the row back as it was. Both hand the keyboard to the canvas, where the
    /// editor's own keys live — and going out that way is what commits, through <see cref="CommitPartName"/> on the
    /// way.</summary>
    private void OnPartNameKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape)) return;
        if (e.Key == Key.Escape && _nameEdit is { } edit) InsFriendly.Text = edit.Was;
        Board.Focus();
        e.Handled = true;
    }

    /// <summary>
    /// Land what was typed on the part it was typed for, as one undo step — the same command the right-click
    /// dialog pushes. Clearing the box <b>or</b> typing the stock name back into it clears the rename: a part
    /// called what its def calls it carries no name at all, which is how the game stores it (see
    /// <see cref="Rename"/>).
    /// </summary>
    private void CommitPartName()
    {
        if (_nameEdit is not { } edit) return;
        _nameEdit = null;   // whichever route gets here first commits; the rest are no-ops
        var (session, target, _) = edit;

        // Still there? The thing being named can have been deleted, or undone away, while the box held focus.
        static bool StillInDesign(ShipDocument doc, RenderItem item) =>
            item.Placement is { } p ? doc.Placements.Contains(p) : doc.LooseObjects.Contains(item.Loose!);

        // A freeze is an engine reading this very document off-thread, and it disables the chrome under the box,
        // which is one of the ways focus leaves. The design is held read-only until it lands, this edit included.
        if (session.Doc is not { } doc || _freeze.IsFrozen || !StillInDesign(doc, target))
        {
            UpdateInspector();
            return;
        }

        var def = target.Placement is { } part ? doc.Part(part) : doc.Catalog.Lookup(target.DefName);
        var typed = Rename.Typed(InsFriendly.Text, def);
        if (typed != target.CustomName)
        {
            session.Stack.Push(doc, target.Placement is { } p
                ? (IDocCommand)new SetCustomNameCommand(p, target.CustomName, typed)
                : new SetLooseCustomNameCommand(target.Loose!, target.CustomName, typed));
            session.Board.InvalidateVisual();
        }
        if (ReferenceEquals(session, _active)) UpdateInspector();
    }

    /// <summary>The curated key figures the inspector surfaces (in this order, only when present) — the raw game
    /// data values the game never shows as numbers. Mass is kilograms; Health is the durability pool
    /// (<c>StatDamageMax</c>); the "work" figures are install/dismantle/repair effort.</summary>
    private static readonly (string Key, string Label, string Unit)[] KeyStats =
    [
        ("StatMass", "Mass", "kg"),
        ("StatDamageMax", "Health", ""),
        ("StatPowerMax", "Power capacity", ""),
        ("StatPower", "Power draw", ""),
        ("StatInstallProgressMax", "Install work", ""),
        ("StatUninstallProgressMax", "Uninstall work", ""),
        ("StatDismantleProgressMax", "Dismantle work", ""),
        ("StatRepairProgressMax", "Repair work", ""),
        ("StatVolume", "Volume", "m³"),
        ("StatGasPressureMax", "Max pressure", ""),
        ("StatThrustStrength", "Thrust", ""),
        ("StatArmorBlunt", "Armor (blunt)", ""),
        ("StatArmorCut", "Armor (cut)", ""),
    ];

    /// <summary>Fill the STATS block (curated key figures), the "All game data (raw)" list (every numeric
    /// <c>Stat*</c> cond verbatim), and the "Conditions (flags)" list (every non-<c>Stat</c> starting cond) for the
    /// selected part — the true, raw figures the game keeps hidden. All three read <see cref="PartDef"/> data
    /// already in memory (the same source as Base Value), so this adds no data loading.</summary>
    private void PopulateStats(PartDef part, Placement? placed, double? paintedCondition = null)
    {
        var vals = part.StartingCondValues;

        StatsList.Children.Clear();
        foreach (var (key, label, unit) in KeyStats)
            if (vals.TryGetValue(key, out var v))
                StatsList.Children.Add(StatRow(label, FormatStat(v) + (unit.Length > 0 ? " " + unit : ""), raw: false));

        // What the Damage Brush left on this one thing. Shown among the curated figures rather than in the raw
        // list, for the same reason a tank's fill is: the raw list is the def's own data verbatim, and this
        // belongs to the placement. A part nobody painted shows nothing, so the row's presence is the answer to
        // "did I paint this".
        if (paintedCondition is { } cond)
            StatsList.Children.Add(StatRow(
                "Condition",
                $"{cond * 100:0}%" + (1.0 - cond < WearShader.Threshold ? "  (too healthy to show wear)" : ""),
                raw: false));

        // What this particular tank holds, when it is not simply what the def ships with. Shown against the
        // curated figures rather than in the raw list, which is deliberately the def's own data verbatim.
        if (_catalog is { } cat && ContainerFill.Describe(part, cat) is { } spec)
        {
            var fill = placed?.Fill ?? spec.Stock;
            foreach (var line in spec.Lines)
            {
                var amount = fill.GetValueOrDefault(line.Cond);
                if (amount <= 0) continue;
                StatsList.Children.Add(StatRow(line.Label,
                    FormatStat(amount) + (line.IsGas ? " mol" : " kg"), raw: false));
            }
            if (spec.HasGas)
                StatsList.Children.Add(StatRow("Pressure",
                    FormatStat(spec.PressureFor(ContainerFill.TotalMols(fill))) + " kPa", raw: false));
        }

        StatsBlock.Visibility = StatsList.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        RawList.Children.Clear();
        foreach (var kv in vals.Where(kv => kv.Key.StartsWith("Stat", StringComparison.Ordinal))
                                .OrderBy(kv => kv.Key, StringComparer.Ordinal))
            RawList.Children.Add(StatRow(kv.Key, FormatStat(kv.Value), raw: true));
        RawExpander.Visibility = RawList.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        var flags = part.StartingConds.Where(c => !c.StartsWith("Stat", StringComparison.Ordinal))
                                      .OrderBy(c => c, StringComparer.Ordinal).ToList();
        FlagsList.Text = string.Join(", ", flags);
        FlagsExpander.Visibility = flags.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string FormatStat(double v) => v.ToString("#,##0.####", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A two-column inspector row: dim label on the left, right-aligned value on the right.</summary>
    private static FrameworkElement StatRow(string label, string value, bool raw)
    {
        var size = raw ? 11.0 : 12.0;
        var row = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
        var val = new TextBlock { Text = value, Foreground = ThemeManager.Ink, FontSize = size };
        DockPanel.SetDock(val, Dock.Right);
        row.Children.Add(val);
        row.Children.Add(new TextBlock
        {
            Text = label, Foreground = ThemeManager.Dim, FontSize = size,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 8, 0),
        });
        return row;
    }

    // ---- toolbar ----

    private void OnNewClick(object sender, RoutedEventArgs e) => NewDesign();

    private void OnOpenClick(object sender, RoutedEventArgs e) => OpenFile();
    private void OnSaveClick(object sender, RoutedEventArgs e) => Save();
    private void OnSaveAsClick(object sender, RoutedEventArgs e) => SaveAs();

    /// <summary>
    /// Export the current design as a spawnable local data mod. Runs the P2 engine to bake
    /// <c>aRooms</c>/<c>aRating</c>, reverse-maps every part to the game's centre/CCW coordinates,
    /// and writes a mod folder — never <c>loading_order.json</c> (registration stays with
    /// Ostrasort/ModTools; the dialog and confirmation both say so).
    /// </summary>
    /// <summary>Edit the ship's in-game identity (name/make/model/year/designation/description) and its
    /// <see cref="DocumentKind"/>. The identity values live on <see cref="_meta"/> and the kind on the document;
    /// both persist in the .oplan, and the identity pre-fills the export dialog.</summary>
    private void OnShipInfoClick(object sender, RoutedEventArgs e)
    {
        if (_doc is null || RefuseIfReadOnly()) return;
        var dlg = new ShipInfoDialog(_meta, _doc.Kind) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        if (dlg.PublicName == _meta.PublicName && dlg.Make == _meta.Make && dlg.Model == _meta.Model
            && dlg.Year == _meta.Year && dlg.Designation == _meta.Designation && dlg.Description == _meta.Description
            && dlg.Kind == _doc.Kind)
            return;   // nothing changed — don't dirty the document
        dlg.ApplyTo(_meta);
        // A kind switch retires whichever analysis no longer applies, so any open report is describing the design
        // under the old reading of it. Close rather than mark stale: a re-run would rebuild the same window with
        // the wrong headline (the window is told which it is at construction).
        if (dlg.Kind != _doc.Kind) { _doc.Kind = dlg.Kind; CloseReports(_active); }
        _stateDirty = true;
        RefreshChrome();
    }

    /// <summary>The Ship Rating report's towed-mass box writes a persisted design property (see
    /// <see cref="ShipDocument.ExtraMassKg"/>). It moves no part, so it goes through the same non-command
    /// unsaved-state path as ship identity and view orientation rather than the layout-changed event.</summary>
    private void SetExtraMass(ShipDocument doc, double kg)
    {
        if (kg.Equals(doc.ExtraMassKg)) return;
        // The design this box measures, which need not be the one on screen: a report stays open beside its tab.
        var owner = _sessions.FirstOrDefault(s => ReferenceEquals(s.Doc, doc));
        if (owner is { ReadOnly: true })
        {
            OnEditRefused();
            return;
        }
        doc.ExtraMassKg = kg;
        // The owner is marked, not the tab on screen: marking the active one left the edited design looking saved,
        // so closing it lost the change without a prompt, and it was never backed up.
        if (owner is not null) owner.StateDirty = true;
        if (owner is null || ReferenceEquals(owner, _active)) RefreshChrome();
        else RefreshDocTabs();
    }

    /// <summary>A Q/E view rotation changes persisted state now (the .oplan stores the orientation), so flag the
    /// design as having unsaved changes — but only for a real document (not the empty startup state).</summary>
    private void MarkViewOrientationChanged()
    {
        // A locked design still turns, because turning is how you look at it. It just isn't a change to save.
        if (_doc is null || _active.ReadOnly) return;
        if (_stateDirty)
        {
            _active.Revision++;   // already unsaved, but the backup still holds the old orientation
            return;
        }
        _stateDirty = true;
        RefreshChrome();
    }

    /// <summary>
    /// Open the export wizard (see <see cref="ExportWizard"/>). Everything the export does now lives behind it: the
    /// destination's own steps, the Review that builds before anything is written, and the Done pane that reports
    /// what happened.
    /// </summary>
    private void OnExportClick(object sender, RoutedEventArgs e) => OpenExportWizard(null);

    /// <summary>Build the wizard's session from the live document and show it. <paramref name="preselect"/> picks a
    /// destination up front, which is what <c>Analyse ▸ Update Ship in Save…</c> does.</summary>
    private void OpenExportWizard(ExportDestination? preselect, SaveSourceRef? updateTarget = null)
    {
        if (_doc is null || _catalog is null || _index is null || _env is null) return;
        // Exporting writes back into the design: stand-in parts for anything the game cannot take, and the name and
        // identity typed into the wizard. So it waits for the lock to come off, or for an editable copy.
        if (_active.ReadOnly)
        {
            Dlg.Info(this, "Export",
                "This design is locked, and exporting can change it.\n\n" +
                "Unlock it with the padlock in the toolbar, or save an editable copy (Ctrl+S) and export that.");
            return;
        }
        if (_doc.Placements.Count == 0)
        {
            Dlg.Show(this, "Place some parts before exporting.", "Export",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // specs + a value estimate are needed before the wizard: the estimate pre-fills the starting-ship mortgage
        _roomSpecs ??= RoomCertifier.LoadSpecs(_index);
        // Whatever this design is bound to in this sitting: the import stamps SourceSave, and a design written by
        // an older build has only the context its legacy source was relocated into on open.
        var bound = _doc.SourceSave ?? _saveContext?.Source;
        var session = new WizardSession
        {
            Plan = ExportPlan.FromSettings(_settings, _meta, bound),
            Doc = _doc,
            Catalog = _catalog,
            Specs = _roomSpecs,
            Index = _index,
            Env = _env,
            Settings = _settings,
            Meta = _meta,
            Saves = SaveImport.ListSaves(_env),
            SourceSave = bound,
            UpdateTarget = updateTarget,
            SaveContext = _saveContext,
            Palette = _allParts,
            BuyEstimate = ShipValue.Estimate(_doc, _catalog, _roomSpecs).BuyEstimate,
            OstrasortKnown = OstrasortLauncher.Detect(_settings) is not null,
            RenderPreview = () => Board.RenderGamePreview(_roomSpecs),
        };

        // The wizard reads the live document off-thread while it builds, so the editing surface goes dead for its
        // whole run rather than only around each engine call.
        var wizard = new ExportWizard(session, preselect) { Owner = this };
        using (FreezeDoc()) wizard.ShowDialog();

        // the update destination relocates the save context on demand; keep it for the rest of the session
        _saveContext ??= session.SaveContext;

        // Stand-in parts go straight onto the document rather than through the undo stack, so nothing else would
        // record that the design now has unsaved changes. Same path as ship identity and view orientation.
        if (wizard.DocumentEdited)
        {
            _stateDirty = true;
            RefreshChrome();
        }

        // Name and identity edited in the wizard flow back onto the design's saved metadata, so the two never drift.
        ApplyExportedIdentity(session.Plan.ShipName, session.Plan.Identity);
    }

    /// <summary>Fold the name and identity the user typed in the export wizard back into the design's own metadata,
    /// marking the design dirty only when something actually changed. The name is folded back for the same reason
    /// the rest is: without it the wizard's "Ship name" box holds for that one export and then reverts, because
    /// every export re-seeds it from the design.</summary>
    private void ApplyExportedIdentity(string name, ExportMetadata id)
    {
        var newName = name.Length > 0 ? name : _meta.Name;   // a cancel before the ship step leaves it unset
        if (newName == _meta.Name
            && id.PublicName == _meta.PublicName && id.Make == _meta.Make && id.Model == _meta.Model
            && id.Year == _meta.Year && id.Designation == _meta.Designation && id.Description == _meta.Description)
            return;

        _meta.Name = newName;
        SetMetaIdentity(id);
        _stateDirty = true;
        RefreshChrome();
    }

    /// <summary>Copy an <see cref="ExportMetadata"/> onto the design's metadata. Does not touch the design name or
    /// the dirty flag: the two callers differ on both.</summary>
    private void SetMetaIdentity(ExportMetadata id)
    {
        _meta.PublicName = id.PublicName; _meta.Make = id.Make; _meta.Model = id.Model;
        _meta.Year = id.Year; _meta.Designation = id.Designation; _meta.Description = id.Description;
    }

    /// <summary>Save a PNG image of the ship (sprites only — no grid, overlays or UI) for sharing or reference.</summary>
    private void OnSnapshotClick(object sender, RoutedEventArgs e)
    {
        if (_doc is null || _doc.Placements.Count == 0)
        {
            Dlg.Show(this, "Place some parts before taking a snapshot.", "Snapshot",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dlg = new SaveFileDialog
        {
            Filter = "PNG image (*.png)|*.png",
            FileName = string.Join("_", _meta.Name.Split(Path.GetInvalidFileNameChars())) + ".png",
        };
        if (dlg.ShowDialog(this) != true) return;

        if (Board.RenderSnapshot() is not { } bmp)
        {
            Dlg.Show(this, "Nothing to snapshot.", "Snapshot", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try
        {
            using var fs = File.Create(dlg.FileName);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            encoder.Save(fs);
            AuditLog.Add($"Saved snapshot {dlg.FileName}.");
        }
        catch (Exception ex)
        {
            Dlg.Show(this, "Could not save the snapshot:\n\n" + ex.Message, "Snapshot",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // ---- toolbar dropdown menus (File / Design / View) ----

    /// <summary>A menu item wired to an action, optionally disabled, shown as a check state, and/or labelled with
    /// its keyboard shortcut (<paramref name="gesture"/> → the right-aligned <c>InputGestureText</c>, so the dropdown
    /// advertises the shortcut like a standard app menu).</summary>
    private static MenuItem MenuAction(string header, Action act, bool enabled = true, bool? check = null, string? gesture = null)
    {
        var item = new MenuItem { Header = header, IsEnabled = enabled };
        if (gesture is not null) item.InputGestureText = gesture;
        if (check is { } c) { item.IsCheckable = true; item.IsChecked = c; }
        item.Click += (_, _) => act();
        return item;
    }

    private static void OpenMenuUnder(ContextMenu menu, UIElement anchor)
    {
        menu.PlacementTarget = anchor;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    /// <summary>The View ▸ "Light Viz" controls. The overlay itself renders game-exact (no brightness/dimming
    /// tuners); what's configurable is the <b>exterior daylight</b>: which parallax location's sun lights shine on
    /// the design (hull-occluded, streaming through windows — glass never blocks light) and the rotation of the
    /// sun constellation (the game's world rotation of its far sun transform). Both persist.</summary>
    private MenuItem LightDimmingItem()
    {
        var menu = new MenuItem { Header = "Light Viz" };
        var current = _settings.LightSunParallax ?? "";
        var sunMenu = new MenuItem { Header = "Exterior sun" };
        sunMenu.Items.Add(MenuAction("None", () => SetSunParallax(null), check: current.Length == 0));
        if (_catalog is { } cat)
            foreach (var p in cat.ParallaxDefs.Values.Where(p => p.SunLightNames.Length > 0).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
                sunMenu.Items.Add(MenuAction(p.Name, () => SetSunParallax(p.Name), check: current == p.Name));
        menu.Items.Add(sunMenu);
        menu.Items.Add(MenuSliderRow("Sun angle", 0, 360, _settings.LightSunAngle, "0", SetSunAngle));
        return menu;
    }

    /// <summary>
    /// The WalkViz submenu: the two questions the game's own answer depends on state a plan does not carry.
    /// "Count spacewalks" admits tiles that are not part of the ship, which is what the game does (walking needs no
    /// floor) but which reads as one all-encompassing zone unless the user asks for it; "Respect Forbid zones"
    /// picks whether the analysis speaks for a crew member the painted zone actually binds. Both persist.
    /// </summary>
    private MenuItem WalkOptionsItem()
    {
        var menu = new MenuItem { Header = "Walk overlay" };
        menu.Items.Add(MenuAction("EVA Access", () => SetWalkOption(exterior: !_settings.WalkIncludeExterior),
            check: _settings.WalkIncludeExterior));
        menu.Items.Add(MenuAction("Respect Forbid zones", () => SetWalkOption(forbid: !_settings.WalkRespectForbidZones),
            check: _settings.WalkRespectForbidZones));
        return menu;
    }

    /// <summary>Persist a WalkViz switch and recompute, but only when the overlay is actually on.</summary>
    private void SetWalkOption(bool? exterior = null, bool? forbid = null)
    {
        if (exterior is { } ex) _settings.WalkIncludeExterior = ex;
        if (forbid is { } fb) _settings.WalkRespectForbidZones = fb;
        _settings.Save();
        if (Board.ShowWalk || Board.ShowAccess) ScheduleScan();   // both read the walk analysis
    }

    /// <summary>A labelled slider plus an editable numeric box hosted in a menu (stays open while adjusting): drag
    /// the slider or type an exact value (committed on Enter or focus loss). Both push through
    /// <paramref name="onChange"/> live, and the box shows the current value in <paramref name="format"/>. An
    /// optional <paramref name="suffix"/> is the unit, shown after the box ("min", "per design").</summary>
    private static MenuItem MenuSliderRow(string label, double min, double max, double value, string format,
        Action<double> onChange, string? suffix = null)
    {
        var slider = new Slider
        {
            Minimum = min, Maximum = max, Value = Math.Clamp(value, min, max), Width = 120,
            SmallChange = (max - min) / 40, LargeChange = (max - min) / 5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var box = new TextBox
        {
            Width = 44, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right,
            Margin = new Thickness(6, 0, 0, 0),
            Text = slider.Value.ToString(format, System.Globalization.CultureInfo.InvariantCulture),
        };
        slider.ValueChanged += (_, e) =>
        {
            box.Text = e.NewValue.ToString(format, System.Globalization.CultureInfo.InvariantCulture);
            onChange(e.NewValue);
        };
        void Commit()
        {
            if (double.TryParse(box.Text, System.Globalization.NumberStyles.Any,
                    System.Globalization.CultureInfo.InvariantCulture, out var v))
                slider.Value = Math.Clamp(v, min, max);   // fires ValueChanged → onChange + refreshes the box
            else
                box.Text = slider.Value.ToString(format, System.Globalization.CultureInfo.InvariantCulture);
        }
        // A TextBox inside a menu needs the click handled here or the menu swallows it before it can focus.
        box.PreviewMouseLeftButtonDown += (_, e) => { box.Focus(); box.SelectAll(); e.Handled = true; };
        box.LostFocus += (_, _) => Commit();
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); e.Handled = true; } };

        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 2, 8, 2) };
        row.Children.Add(new TextBlock { Text = label, Width = 72, VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(slider);
        row.Children.Add(box);
        if (suffix is { Length: > 0 })
            row.Children.Add(new TextBlock
            {
                Text = suffix, Foreground = ThemeManager.Dim, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0),
            });
        return new MenuItem { Header = row, StaysOpenOnClick = true };
    }

    /// <summary>Apply and persist the Light Viz exterior-sun location (null = no sun), then rescan so the
    /// lighting recomputes with the new daylight.</summary>
    private void SetSunParallax(string? name)
    {
        _settings.LightSunParallax = name;
        _settings.Save();
        if (Board.ShowLight) ScheduleScan();
    }

    /// <summary>Apply and persist the Light Viz sun-constellation angle (degrees), then rescan.</summary>
    private void SetSunAngle(double deg)
    {
        _settings.LightSunAngle = deg;
        _settings.Save();
        if (Board.ShowLight) ScheduleScan();
    }

    /// <summary>The File ▾ dropdown: document lifecycle, auto-save and recovery, import, export, and write-back to a
    /// save.</summary>
    private void OnFileMenuClick(object sender, RoutedEventArgs e)
    {
        var m = new ContextMenu();
        m.Items.Add(MenuAction("New", () => OnNewClick(this, e), gesture: "Ctrl+N"));
        m.Items.Add(MenuAction("Open…", () => OnOpenClick(this, e), gesture: "Ctrl+O"));
        m.Items.Add(MenuAction("Open Read-only…", () => OpenFile(readOnly: true), gesture: "Alt+Shift+O"));
        // The lock on the design on screen, for the menu as well as the padlock. Only for a design with a file.
        if (_active.ReadOnly || _doc?.FilePath is not null)
            m.Items.Add(MenuAction(_active.ReadOnly ? "Unlock Design…" : "Lock Design…",
                () => { ToggleLock(_active); RefreshChrome(); }));
        // Only worth an item once there is more than one to close: with a single design open the tab strip is not
        // shown either, and closing the last one is refused.
        m.Items.Add(MenuAction("Close Design", () => CloseSession(_active), enabled: _sessions.Count > 1,
            gesture: "Ctrl+W"));
        m.Items.Add(MenuAction("Save", () => OnSaveClick(this, e), gesture: "Ctrl+S"));
        m.Items.Add(MenuAction("Save As…", () => OnSaveAsClick(this, e), gesture: "Ctrl+Shift+S"));
        m.Items.Add(AutoSaveMenuItem());
        m.Items.Add(new Separator());
        m.Items.Add(BuildImportSubmenu());
        m.Items.Add(MenuAction("Export…", () => OnExportClick(this, e), gesture: "Ctrl+E"));
        m.Items.Add(new Separator());
        // A whole operation rather than a variant of import or export, and it chains both, so it sits beside them
        // rather than inside either. Being findable is the entire point of it existing.
        m.Items.Add(MenuAction("Transfer Ship to Another Save…",
            () => TransferShip(DocumentKind.Ship), enabled: _env is not null));
        m.Items.Add(MenuAction("Transfer Apartment to Another Save…",
            () => TransferShip(DocumentKind.Residence), enabled: _env is not null));
        // A design imported from a save goes back to the ship it came from; any other design is asked which ship
        // in which save it should replace, so it needs only a save to exist. One item rather than two, unlike
        // Import and Transfer above: this one acts on the open design, so it already knows which it is and there
        // is nothing for the user to choose between.
        m.Items.Add(MenuAction(_doc?.IsResidence == true ? "Update Apartment in Save…" : "Update Ship in Save…",
            () => OnUpdateSaveClick(this, e),
            enabled: _doc is not null && _env is not null));
        m.Items.Add(new Separator());
        // Beside Transfer rather than under Export: it is not an export of the open design, and it does not touch
        // the open design at all. It gathers saved designs into one mod.
        m.Items.Add(MenuAction("Ship Bundle (several ships in one mod)…", () => OpenBundleEditor(),
            enabled: _catalog is not null && _index is not null && _env is not null));
        OpenMenuUnder(m, BtnFileMenu);
    }

    /// <summary>
    /// Open the Ship Bundle editor: several saved designs gathered into one mod (see <see cref="Bundle.BundleWindow"/>).
    ///
    /// <para>It takes nothing from the editing surface but the loaded game data and the sprite atlas. Its members
    /// are <c>.oplan</c> files, and the only thing it asks about the open tabs is whether one of them is sitting on
    /// unsaved changes to a file it is about to export, which is worth saying on the row.</para>
    /// </summary>
    private void OpenBundleEditor(string? pack = null)
    {
        if (_catalog is null || _index is null || _env is null) return;
        _roomSpecs ??= RoomCertifier.LoadSpecs(_index);

        var editor = new Bundle.BundleWindow(_catalog, _index, _env, _settings, _roomSpecs, _sprites, IsOpenWithUnsavedEdits)
        {
            Owner = this,
        };
        if (pack is not null)
        {
            try { editor.OpenPack(pack); }
            catch (Exception ex)
            {
                Dlg.Error(this, "Ship Bundle", $"{Path.GetFileName(pack)} could not be read.\n\n{ex.Message}");
                return;
            }
            AuditLog.Add($"Opened the ship pack {pack}.");
        }
        editor.ShowDialog();
    }

    /// <summary>A file retried while a dialog is in the way. See <see cref="OpenRequestedFiles"/>.</summary>
    private DispatcherTimer? _requestRetry;

    /// <summary>
    /// Open the files waiting from this launch's command line, and from now on whatever another launch hands over.
    ///
    /// <para>A method of its own rather than two lines in <see cref="LoadDataAsync"/>. The handler calls instance
    /// members, and the compiler files every lambda in a method into one closure, so there it put <c>this</c> on the
    /// closure the data load hands to <see cref="Ui.OffThread"/>, and the guard stopped every Debug build at
    /// "Loading game data…". <c>UiThreadGuardTests</c> now reads every call site out of the IL to catch that.</para>
    /// </summary>
    private void ListenForRequestedFiles()
    {
        SingleInstance.App.Arrived += () => Dispatcher.BeginInvoke(OpenRequestedFiles);
        OpenRequestedFiles();
    }

    /// <summary>
    /// Open what was asked for from outside: designs and packs double-clicked in Explorer or named on the command
    /// line, whether this copy was started with them or another launch handed them over (see
    /// <see cref="SingleInstance"/>). Designs open in tabs of their own as File ▸ Open would open them, and a pack
    /// opens in the Ship Bundle editor.
    ///
    /// <para>Files that arrive while a dialog is open wait until it closes. A dialog can be partway through
    /// something on the design on screen, Save As for one, and opening another design would put a different one
    /// on screen under it. A Windows file dialog does not count as modal to WPF, but it disables the window it
    /// belongs to, so that is what is tested, and the wait is a short poll because nothing announces the dialog
    /// closing.</para>
    /// </summary>
    private void OpenRequestedFiles()
    {
        if (_catalog is null || !SingleInstance.App.HasPending)
        {
            _requestRetry?.Stop();
            return;
        }
        if (ComponentDispatcher.IsThreadModal || !Win32.IsWindowEnabled(new WindowInteropHelper(this).Handle))
        {
            _requestRetry ??= new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Background,
                (_, _) => OpenRequestedFiles(), Dispatcher);
            _requestRetry.Start();
            return;
        }
        _requestRetry?.Stop();

        var files = SingleInstance.App.TakePending();
        if (WindowState == WindowState.Minimized) Win32.ShowWindow(new WindowInteropHelper(this).Handle, Win32.SwRestore);
        Activate();

        var designs = files.Where(f => !BundleFile.IsPack(f)).ToList();
        if (designs.Count > 0) OpenDesigns(designs);
        foreach (var pack in files.Where(BundleFile.IsPack)) OpenBundleEditor(pack);
    }

    /// <summary>Whether a design is open in a tab that has unsaved changes. The bundle editor exports the file on
    /// disk either way; this is only so it can say so.</summary>
    private bool IsOpenWithUnsavedEdits(string path) =>
        _sessions.Any(s => s.Dirty && s.Doc?.FilePath is { } open
                           && string.Equals(open, path, StringComparison.OrdinalIgnoreCase));

    /// <summary>The Import ▸ submenu: start a design from an existing ship or a save game.</summary>
    private MenuItem BuildImportSubmenu()
    {
        var import = new MenuItem { Header = "Import" };
        import.Items.Add(MenuAction("From ship template…", () => ImportTemplate(DocumentKind.Ship)));
        import.Items.Add(MenuAction("From apartment template…", () => ImportTemplate(DocumentKind.Residence)));
        import.Items.Add(MenuAction("From a ship file (.json)…", ImportShipFile));
        // Named for what it lists, because the complaint about the old wording was that nobody could tell it
        // reached anything but the ship you were standing on.
        import.Items.Add(MenuAction("From a ship or apartment in a save (layout only)…", ImportSave));
        import.Items.Add(new Separator());
        // Two entries rather than one picker with both in it. A ship and an apartment are edited the same way but
        // they are not the same errand, and the ship list is the one people are looking down when they mean the
        // other. Each action lists only its own kind, so neither can be picked by accident.
        import.Items.Add(MenuAction("Your ship, for editing (write back to the save)…",
            () => ImportSaveForEditing(DocumentKind.Ship)));
        import.Items.Add(MenuAction("Your apartment, for editing (write back to the save)…",
            () => ImportSaveForEditing(DocumentKind.Residence)));
        return import;
    }

    /// <summary>The Design ▾ dropdown: ship identity, wall/floor re-skin, snapshot, the bill of materials, and the
    /// atmospheric flight report.</summary>
    /// <summary>
    /// The Simulate ▾ dropdown, and the only place either solver is chosen. The window itself carries no switch,
    /// so picking the other entry while it is open re-points the one window rather than opening a second (§26).
    ///
    /// <para>One window at a time per design: the damage state is a run against <i>this</i> ship, and a second
    /// window would be measuring a different one with no sign of it. Re-pointing keeps that run, because it
    /// belongs to the ship rather than to whichever solver is aimed at it.</para>
    /// </summary>
    private void OnSimulateMenuClick(object sender, RoutedEventArgs e)
    {
        var m = new ContextMenu();
        m.Items.Add(MenuAction("Micrometeoroid Strike…",
            () => OpenSimulate(SimulateMode.Micrometeoroid), enabled: _doc is not null));
        m.Items.Add(MenuAction("Weapon Impact…",
            () => OpenSimulate(SimulateMode.WeaponImpact), enabled: _doc is not null));
        m.Items.Add(new Separator());
        // Sits with the two solvers because all three are about damage, and apart from them because it is the only
        // one that WRITES it: a strike measures the design, the brush authors it.
        m.Items.Add(MenuAction("Damage Brush…", OpenDamageBrush, enabled: _doc is not null));
        OpenMenuUnder(m, BtnSimulateMenu);
    }

    /// <summary>Drop the painted condition from a selection, structure and deck items together in one undo step.
    /// The inverse of a brush stroke, and the only one there is.</summary>
    private void ClearPaintedCondition(IReadOnlyList<Placement> parts, IReadOnlyList<LooseObject> loose)
    {
        if (_doc is null || parts.Count + loose.Count == 0 || RefuseIfReadOnly()) return;
        var cmds = new List<IDocCommand>(parts.Count + loose.Count);
        foreach (var p in parts) cmds.Add(new SetConditionCommand(p, p.Condition, null));
        foreach (var o in loose) cmds.Add(new SetLooseConditionCommand(o, o.Condition, null));
        _stack.Push(_doc, cmds.Count == 1 ? cmds[0] : new CompositeCommand(cmds));
    }

    private DamageBrushWindow? _damageBrush;

    /// <summary>
    /// Open the Damage Brush on the active design, or bring the open one forward. One at a time, like Simulate:
    /// the brush owns the canvas's pointer while it is up, and two windows would fight over every stroke.
    /// </summary>
    private void OpenDamageBrush()
    {
        if (_doc is null) return;
        if (_damageBrush is { } open) { open.Activate(); return; }

        // Capture the SESSION, not the shim. The window outlives this method and its strokes land whenever the
        // user gets round to them, by which point _stack/_doc resolve to whichever tab is active then — so a
        // stroke painted on this design would be recorded against another one's undo history (see CONVENTIONS).
        if (RefuseIfReadOnly()) return;   // every stroke paints condition onto the design
        var session = _active;
        var window = new DamageBrushWindow(Board, _doc) { Owner = this };
        window.Committed += stroke =>
        {
            if (session.Doc is null || stroke.Count == 0) return;
            // Recorded as already-executed, exactly like a palette stroke: the brush ran each command live so the
            // wear appeared under the cursor. The stack's own dirty flag and the document's Changed event carry
            // the title, the tab star and the re-scan from here, so there is nothing else to poke.
            session.Stack.PushExecuted(
                stroke.Count == 1 ? stroke[0] : new CompositeCommand(stroke.ToList()));
        };
        window.Closed += (_, _) => _damageBrush = null;
        _damageBrush = window;
        window.Show();
    }

    private void OpenSimulate(SimulateMode mode)
    {
        if (_doc is null) return;
        if (_simulate is { } open)
        {
            open.SetMode(mode);
            open.Activate();
            return;
        }
        var window = new SimulateWindow(Board, _doc) { Owner = this };
        if (_index is not null && _catalog is not null)
        {
            window.SetAttacks(_catalog.ShipAttacks);
            // The strike-strength ceiling is derived from the authored atmosphere bands rather than hard-coded, so
            // it needs the same game data the flight report reads.
            window.SetBodies(Atmosphere.LoadBodies(_index));
        }
        window.SetMode(mode);
        window.Closed += (_, _) => _simulate = null;
        _simulate = window;
        window.Show();
    }

    private SimulateWindow? _simulate;

    private void OnDesignMenuClick(object sender, RoutedEventArgs e)
    {
        var m = new ContextMenu();
        m.Items.Add(MenuAction("Ship Info…", () => OnShipInfoClick(this, e), gesture: "Ctrl+I"));
        m.Items.Add(MenuAction("Ship Re-skin…", () => OnThemeClick(this, e)));
        // Whole-ship like the re-skin above it, and reached the same way. The count can't be shown in the header:
        // the menu is built before the document is walked, and walking every part to label a menu item would run on
        // every menu open. RepairAll reports it in the confirmation instead.
        m.Items.Add(MenuAction("Repair All…", RepairAll, enabled: _doc is not null));
        // Whole-ship like the two above, and the after-the-fact version of the import dialog's loose-items option.
        // The count goes in the confirmation rather than the header, for the same reason Repair All's does.
        m.Items.Add(MenuAction("Remove All Loose Items…", RemoveAllLooseItems, enabled: _doc is not null));
        m.Items.Add(new Separator());
        m.Items.Add(MenuAction("Snapshot…", () => OnSnapshotClick(this, e)));
        m.Items.Add(MenuAction("Bill of Materials…", () => OnMaterialsClick(this, e), gesture: "Ctrl+B"));
        // Beside the bill rather than in it: the bill counts install kits for structure you build, the manifest
        // counts the items aboard. See ManifestWindow for why mixing the two would break the bill.
        m.Items.Add(MenuAction("Item Manifest…", ShowManifest, enabled: _doc is not null));
        // Atmospheric flight on a design with no drive and no rotors is not a report, it is a column of zeroes.
        m.Items.Add(MenuAction("Flight Dynamics…", () => OnFlightClick(this, e),
            enabled: _doc is not null && !_doc.IsResidence));
        // Not gated on a residence: an apartment has lights, pumps and a station uplink too.
        m.Items.Add(MenuAction("Power Budget…", () => OnPowerClick(this, e), enabled: _doc is not null));
        m.Items.Add(new Separator());
        // One entry: both readings ("will these two mate" and "will this airlock mate with anything") are the
        // same feature asked at two ranges, and splitting them made the tool look like two (issue #47).
        m.Items.Add(MenuAction("Docking Compatibility…", OpenDockingCheck, enabled: _doc is not null));
        // Whole-ship, and the reason the feature exists: the game's own editor is one weapon at a time (#51).
        m.Items.Add(MenuAction("Firing Groups…", OpenFiringGroups, enabled: _doc is not null));
        OpenMenuUnder(m, BtnDesignMenu);
    }

    // ---- docking (issue #47) ----

    private DockingWindow? _docking;

    /// <summary>The active design as the docking check sees it. Always the INCOMING ship: the game's test is
    /// directional, and flying your design in to something else is the way round a player meets it.</summary>
    private DockShip? DesignAsDockShip()
    {
        if (_doc is null || _catalog is null) return null;
        var name = _doc.FilePath is { } f ? Path.GetFileNameWithoutExtension(f) : _meta.Name;
        return DockShip.FromDocument(_doc, _catalog, DockDefs.For(_catalog), name);
    }

    /// <summary>
    /// Whether this design can hard-dock with a ship you pick. Modeless like the other reports, and it captures
    /// the SESSION rather than the shim: the window outlives this method and its highlight has to land on the
    /// design that asked for it rather than on whichever tab is active when the user gets round to clicking
    /// (see CONVENTIONS).
    /// </summary>
    private void OpenDockingCheck()
    {
        if (DesignAsDockShip() is not { } design) return;
        if (_docking is { } open) { open.Activate(); return; }

        var session = _active;
        // The blocking tiles reuse the canvas's existing tile highlight, the same one the Ship Rating report and
        // the Problems list draw through. A second highlight layer drawing the identical rectangle would be
        // duplication rather than clarity.
        var window = new DockingWindow(design, DesignAsDockShip, _catalog!, _index,
            cells => ShowReportCells(session, cells),
            parts => session.Board.SetDockedGhost(parts),
            PickDockTarget)
        {
            Owner = this,
        };
        window.Closed += (_, _) => { _docking = null; session.Docking = null; };
        _docking = window;
        session.Docking = window;
        window.Show();
    }

    /// <summary>
    /// Read in the ship to dock against. Four sources, because the useful comparison differs: a template answers
    /// "will I fit that station", another tab answers "do my two designs mate", and a design file or a save ship
    /// answers it for something you already have.
    ///
    /// <para>A template is built from its own grid frame rather than imported first. That frame is part of the
    /// answer (see <see cref="DockGrid"/>), and importing would replace it with Ostraplan's.</para>
    ///
    /// <para>Every other route keeps deck cargo, because the game counts it: a crate near an airlock refuses a
    /// mate. Reading a ship layout-only here would report a dock the game will not give you.</para>
    /// </summary>
    private async Task<DockShip?> PickDockTarget(Window owner)
    {
        if (_catalog is null) return null;

        var rows = new List<SourceKindRow>
        {
            new("A ship template", "A stock or modded ship from your Ostranauts install.", ShipSourceKind.Template),
            new("Another open design", "One of the other tabs open right now.", ShipSourceKind.OpenTab),
            new("A design", "One of your saved .oplan designs.", ShipSourceKind.Design),
            new("A ship in a save", "A ship you own in one of your save games.", ShipSourceKind.Save),
        };
        var kindDlg = new ShipSourceDialog("Dock with which ship?",
            "The ship your design would dock with. Only its layout is read. Your design is not touched.",
            rows) { Owner = owner };
        if (kindDlg.ShowDialog() != true || kindDlg.Selected is not { } kind) return null;

        return kind switch
        {
            ShipSourceKind.Template => DockFromTemplate(owner),
            ShipSourceKind.OpenTab => DockFromOpenTab(owner),
            ShipSourceKind.Design => DockFromDesign(owner),
            ShipSourceKind.Save => await DockFromSave(owner),
            _ => null,
        };
    }

    private DockShip? DockFromTemplate(Window owner)
    {
        if (_index is null) return null;

        var ships = TemplateImport.ListShipFiles(_index);
        if (ships.Count == 0)
        {
            Dlg.Info(owner, "Docking Compatibility", "No ship templates were found in your game data.");
            return null;
        }

        var browser = new TemplateBrowserDialog(ships) { Title = "Dock with which template?", Owner = owner };
        if (browser.ShowDialog() != true || browser.Selected is not { } entry) return null;

        try
        {
            var lookup = DockDefs.For(_catalog!);
            foreach (var tmpl in ShipTemplate.ParseFileChecked(File.ReadAllText(entry.Path), out _))
                return DockShip.FromTemplate(tmpl, _catalog!, lookup);
            Dlg.Warn(owner, "Docking Compatibility", "That file holds no ship.");
            return null;
        }
        catch (Exception ex)
        {
            Dlg.Error(owner, "Docking Compatibility", "Couldn't read that ship template.\n\n" + ex.Message);
            return null;
        }
    }

    private DockShip? DockFromOpenTab(Window owner)
    {
        var others = _sessions.Where(s => !ReferenceEquals(s, _active) && s.Doc is not null).ToList();
        if (others.Count == 0)
        {
            Dlg.Info(owner, "Docking Compatibility",
                "No other design is open. Open one in another tab first.");
            return null;
        }

        var names = others
            .Select(s => s.Doc!.FilePath is { } f ? Path.GetFileNameWithoutExtension(f) : s.Meta.Name)
            .ToList();
        var dlg = new ListPickDialog("Dock with which open design?",
            "Unsaved edits are included.", names) { Owner = owner };
        if (dlg.ShowDialog() != true || dlg.SelectedIndex is not { } i) return null;

        return DockShip.FromDocument(others[i].Doc!, _catalog!, DockDefs.For(_catalog!), names[i]);
    }

    private DockShip? DockFromDesign(Window owner)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Choose the design to dock with",
            Filter = DesignFilters.Open,
        };
        if (dlg.ShowDialog(owner) != true) return null;

        try
        {
            var file = OplanFile.Load(dlg.FileName);
            var (doc, missing) = file.ToDocument(_catalog!);
            // A part that could not be resolved is a hole in that ship's hull as far as this check can see, and a
            // hole is exactly what lets a dock through. Say so rather than report a fit that is not really there.
            if (missing.Count > 0)
                Dlg.Warn(owner, "That design is missing mods",
                    $"{missing.Count} part(s) in “{DesignName(file, dlg.FileName)}” aren't in your current game and "
                    + "mods, so they leave gaps in its hull.\n\n"
                    + "The check may pass a dock the game would refuse.");
            return DockShip.FromDocument(doc, _catalog!, DockDefs.For(_catalog!), DesignName(file, dlg.FileName));
        }
        catch (Exception ex)
        {
            Dlg.Error(owner, "Docking Compatibility", "Couldn't read that design.\n\n" + ex.Message);
            return null;
        }
    }

    private async Task<DockShip?> DockFromSave(Window owner)
    {
        if (_env is null) return null;

        var saves = SaveImport.ListSaves(_env);
        if (saves.Count == 0)
        {
            Dlg.Info(owner, "Docking Compatibility", "No save games found in your Ostranauts Saves folder.");
            return null;
        }

        var picker = new SavePickerDialog(saves, "Dock with a ship in which save?",
            "Reads the ship's layout to test the fit. Nothing is written or imported.",
            "Choose save") { Owner = owner };
        if (picker.ShowDialog() != true || picker.Selected is not { } save) return null;

        var ships = SaveImport.ListPlayerShips(save.ZipPath);
        if (ships.Count == 0)
        {
            Dlg.Warn(owner, "Docking Compatibility",
                "Couldn't find a ship in that save (no owned ships and no current ship on record).");
            return null;
        }

        var shipDlg = new ShipChoiceDialog(save.Name, ships) { Owner = owner };
        if (shipDlg.ShowDialog() != true || shipDlg.Selected is not { } chosen) return null;

        var (catalog, zip, regId) = (_catalog!, save.ZipPath, chosen.RegId);
        try
        {
            // Deck cargo included, unlike the retrofit reader above: the game counts it when it tests a dock.
            var result = await Ui.OffThread(
                () => SaveImport.ImportShipLayout(zip, regId, catalog, ImportOptions.Everything));
            return DockShip.FromDocument(result.Doc, catalog, DockDefs.For(catalog), chosen.Name);
        }
        catch (Exception ex)
        {
            Dlg.Error(owner, "Docking Compatibility", "Couldn't read that ship.\n\n" + ex.Message);
            return null;
        }
    }

    /// <summary>Fit to ship, the one-shot camera command that used to sit in the View menu among persistent
    /// settings (#50). Same action as the F key.</summary>
    private void OnFitClick(object sender, RoutedEventArgs e) => Board.FitContent();

    /// <summary>
    /// Cycle the symmetry axes: Off, Vertical, Horizontal, Both, Off. The same action as the M key, and the same
    /// order, so the button and the keyboard are one control with two surfaces rather than two ways to reach
    /// different behaviour.
    ///
    /// <para>No dropdown for the four modes. Cycling reaches every one of them in at most three clicks, which is
    /// fewer than opening a menu to pick one, and a menu of four radio items is a lot of chrome to choose between
    /// four states that have an obvious order.</para>
    ///
    /// <para>Symmetry sits with Surfaces in the edit-mode cluster because it changes what a click <b>does</b>: a
    /// placement is mirrored across the axes as it is laid. It is not an overlay, and being filed as one is why it
    /// spent so long inside a menu named for views.</para>
    ///
    /// <para><see cref="ShipCanvas.CycleSymmetry"/> aims the axes at the cursor when it turns them on, and the
    /// cursor is over this button rather than the grid — so the canvas falls back to the design's own centre, the
    /// same as the View menu used to (issue #46).</para>
    /// </summary>
    private void OnSymmetryToggleClick(object sender, RoutedEventArgs e)
    {
        Board.CycleSymmetry();
        SyncViewToggles();
    }

    private void OnLightMenuClick(object sender, RoutedEventArgs e) =>
        OpenOptionsUnder(LightDimmingItem(), BtnLightMenu);

    private void OnWalkMenuClick(object sender, RoutedEventArgs e) =>
        OpenOptionsUnder(WalkOptionsItem(), BtnWalkMenu);

    /// <summary>
    /// Open one overlay's options under its own ▾. The three builders each return a <see cref="MenuItem"/> because
    /// they were written as submenus of the View menu; now that each hangs off its own button there is no parent
    /// left to nest under, so their children are lifted into a menu of their own rather than leaving the user a
    /// one-item menu that only opens another one.
    /// </summary>
    private void OpenOptionsUnder(MenuItem built, UIElement anchor)
    {
        var m = new ContextMenu();
        foreach (var child in built.Items.Cast<object>().ToList())
        {
            built.Items.Remove(child);   // a menu item may only have one parent
            m.Items.Add(child);
        }
        OpenMenuUnder(m, anchor);
    }

    // ---- toolbar view toggles (promoted from the View menu) ----

    private void OnZonesToggleClick(object sender, RoutedEventArgs e) => Board.ToggleZones();
    private void OnRoomsToggleClick(object sender, RoutedEventArgs e) => Board.ToggleRooms();
    private void OnPowerToggleClick(object sender, RoutedEventArgs e) => Board.TogglePower();
    private void OnLightToggleClick(object sender, RoutedEventArgs e) => Board.ToggleLight();
    private void OnWalkToggleClick(object sender, RoutedEventArgs e) => Board.ToggleWalk();
    private void OnAccessToggleClick(object sender, RoutedEventArgs e) => Board.ToggleAccess();
    private void OnWireToggleClick(object sender, RoutedEventArgs e) => Board.ToggleShowWire();

    /// <summary>Show or hide the loot spawners, and remember the choice (#68). App-wide like Force place and the
    /// backdrop, rather than per design: it is about the person looking at the plan, not about the ship.</summary>
    private void OnSpawnersToggleClick(object sender, RoutedEventArgs e) =>
        ApplyLayers(Board.Layers.WithHidden(PlanLayer.Spawners, Board.ShowSpawners));

    private void OnSpawnersMenuClick(object sender, RoutedEventArgs e) =>
        OpenOptionsUnder(SpawnerOptionsItem(), BtnSpawnersMenu);

    /// <summary>
    /// The Spawners submenu: when a scatter square is drawn, and how.
    ///
    /// <para>Two lists rather than one, because the reporter's five modes are a <b>when</b> crossed with a
    /// <b>how</b> and collapsing them into a flat list makes some combinations unreachable. "Only when selected,
    /// drawn as the enlarged icon" is a perfectly reasonable way to work and a five-entry list has no room for
    /// it. Both persist, and neither changes what the design holds.</para>
    /// </summary>
    private MenuItem SpawnerOptionsItem()
    {
        var menu = new MenuItem { Header = "Spawners" };

        var when = new MenuItem { Header = "Show the scatter" };
        when.Items.Add(MenuAction("Never (origin only)", () => SetSpawnerView(when: SpawnerScatterWhen.Never),
            check: Board.ScatterWhen == SpawnerScatterWhen.Never));
        when.Items.Add(MenuAction("Only when selected", () => SetSpawnerView(when: SpawnerScatterWhen.Selected),
            check: Board.ScatterWhen == SpawnerScatterWhen.Selected));
        when.Items.Add(MenuAction("Always", () => SetSpawnerView(when: SpawnerScatterWhen.Always),
            check: Board.ScatterWhen == SpawnerScatterWhen.Always));
        menu.Items.Add(when);

        var style = new MenuItem { Header = "Draw it as" };
        style.Items.Add(MenuAction("A box over the tiles it reaches",
            () => SetSpawnerView(style: SpawnerScatterStyle.Box),
            check: Board.ScatterStyle == SpawnerScatterStyle.Box));
        style.Items.Add(MenuAction("The spawner, enlarged (as the game's editor)",
            () => SetSpawnerView(style: SpawnerScatterStyle.Sprite),
            check: Board.ScatterStyle == SpawnerScatterStyle.Sprite));
        menu.Items.Add(style);

        return menu;
    }

    /// <summary>Apply and persist one half of the spawner view, leaving the other where it was.</summary>
    private void SetSpawnerView(SpawnerScatterWhen? when = null, SpawnerScatterStyle? style = null)
    {
        var nextWhen = when ?? Board.ScatterWhen;
        var nextStyle = style ?? Board.ScatterStyle;
        foreach (var session in _sessions) session.Board.SetSpawnerView(nextWhen, nextStyle);
        _settings.SpawnerScatterWhen = nextWhen.ToString();
        _settings.SpawnerScatterStyle = nextStyle.ToString();
        _settings.Save();
    }

    /// <summary>Reflect the live overlay state onto the toolbar toggle buttons' IsChecked, so the Fluent theme paints
    /// the active view with its own (theme-aware, correct-contrast) checked accent. Called at startup and from every
    /// ...Changed handler, so the highlight stays in step whether the toggle came from a button, a keyboard gesture,
    /// or code. Assigning IsChecked raises Checked/Unchecked but never Click, so this cannot re-enter the toggles.</summary>
    private void SyncViewToggles()
    {
        BtnZones.IsChecked = Board.ShowZones;
        BtnRooms.IsChecked = Board.ShowRooms;
        BtnPower.IsChecked = Board.ShowPower;
        BtnLight.IsChecked = Board.ShowLight;
        BtnWalk.IsChecked = Board.ShowWalk;
        BtnAccess.IsChecked = Board.ShowAccess;
        BtnWire.IsChecked = Board.ShowWire;
        BtnSpawners.IsChecked = Board.ShowSpawners;
        BtnSurface.IsChecked = Board.SurfaceMode;
        BtnForce.IsChecked = Board.ForcePlace;
        ForceBadge.Visibility = Board.ForcePlace ? Visibility.Visible : Visibility.Collapsed;
        // Lit whenever any axis is live. The button cycles four states but only reports two, because "mirroring
        // or not" is what the highlight is for; which axes is answered by the axes drawn on the plan.
        BtnSymmetry.IsChecked = Board.SymMode != SymmetryMode.Off;
        SyncToolStrip();
    }

    /// <summary>
    /// Pick a save, pick anything in it you own, and import that as a pristine layout.
    ///
    /// <para>One list for ships and apartments alike, unfiltered. This path writes nothing, so there is no wrong
    /// row to land on and no reason to make the user choose the errand before the thing. It used to skip the
    /// question entirely and take whatever the character was standing on, which is a station as often as not.</para>
    /// </summary>
    private async void ImportSave()
    {
        if (_catalog is null || _env is null) return;

        var saves = SaveImport.ListSaves(_env);
        if (saves.Count == 0)
        {
            Dlg.Show(this, "No save games found in your Ostranauts Saves folder.", "Import",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var picker = new SavePickerDialog(saves, "Import from a save game",
            "Imports a ship or apartment you own as a clean layout. Crew, wear and damage are left out.",
            "Choose save") { Owner = this };
        if (picker.ShowDialog() != true || picker.Selected is not { } save) return;

        var ships = SaveImport.ListPlayerShips(save.ZipPath);
        if (ships.Count == 0)
        {
            // An unreadable save and a save holding nothing of yours both come back empty, and they are not the
            // same news, so say which.
            Dlg.Show(this, SaveImport.WhyUnreadable(save.ZipPath)
                    ?? "Couldn't find anything you own in that save (no ships, no apartments, and no current ship "
                       + "on record).",
                "Import", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var shipDlg = new ShipChoiceDialog(save.Name, ships, kind: null,
            title: "Import which ship or apartment?",
            note: $"Everything you own in save “{save.Name}”. Only the layout is read. Nothing is written to the "
                + "save.") { Owner = this };
        if (shipDlg.ShowDialog() != true || shipDlg.Selected is not { } chosen) return;

        var noun = chosen.IsResidence ? "apartment" : "ship";
        var who = save.PlayerName.Length > 0 ? $"{save.PlayerName}'s " : "";
        if (AskImportOptions($"Import “{chosen.Name}” for planning?",
                $"{chosen.RegId} from {who}save “{save.Name}”. Wear and damage are left out, and it is never "
                + $"written back to that save. To redesign the live {noun}, use \"Your {noun}, for editing\" instead.")
            is not { } options)
            return;

        var (catalog, zip, regId) = (_catalog, save.ZipPath, chosen.RegId);
        ImportResult result;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            result = await Ui.OffThread(() => SaveImport.ImportShipLayout(zip, regId, catalog, options));
        }
        catch (Exception ex)
        {
            Dlg.Show(this, "Import failed:\n\n" + ex.Message, "Import", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }

        InstallImportedDocument(result, options: options);
        AuditLog.Add($"Imported {noun} \"{chosen.Name}\" ({chosen.RegId}) from save \"{save.Name}\" (layout only).");
    }

    /// <summary>Import the player's ship FOR EDITING: keeps each part's save identity plus a full context, so
    /// the edited layout can be written back into a copy of the save with crew and cargo preserved.</summary>
    private async void ImportSaveForEditing(DocumentKind kind)
    {
        var residence = kind == DocumentKind.Residence;
        var noun = residence ? "apartment" : "ship";

        var edit = await PickAndImportForEditing(
            $"Import your {noun} for editing",
            $"Imports your live {noun} with its identity, crew, cargo and wear, so the redesign can be "
            + "written back to the save.",
            "Choose save",
            (save, chosen) =>
            Dlg.Confirm(this, DlgKind.Info, $"Import \"{chosen.Name}\" for editing?",
                $"{(residence ? "Apartment" : "Ship")} {chosen.RegId} from save \"{save.Name}\".\n\n" +
                $"File ▸ Update {(residence ? "Apartment" : "Ship")} in Save writes the result back, as a new copy of the save (the default) or " +
                "in place, keeping crew, cargo, position and identity.\n\n" +
                (residence
                    ? "Its registration and station stay the same. Only the layout changes.\n\n"
                    : "") +
                $"The .oplan you save isn't tied to this save. The write-back asks which {noun} to write over.\n\n" +
                (residence
                    ? "Apartments can't be exported as a mod."
                    : "To make a shareable ship mod instead, use Export."),
                "Import for editing"),
            kind);
        if (edit is null) return;

        AuditLog.Add($"Imported {noun} {Describe(edit)} for editing.");
    }

    /// <summary>
    /// Transfer a ship from one save into another: the first half of the trip in one action.
    ///
    /// <para>This was always possible and almost nobody found it, because it was two unrelated menu items in
    /// sequence — import your ship for editing from save A, then export it into save B. Both halves are unchanged;
    /// this only walks them, and lands the user in the wizard with the destination already chosen.</para>
    ///
    /// <para>The ship still arrives on the canvas as a design rather than moving behind the user's back. It is what
    /// they are about to copy into another save, and it is the last chance to look at it.</para>
    /// </summary>
    private async void TransferShip(DocumentKind kind)
    {
        var residence = kind == DocumentKind.Residence;
        var noun = residence ? "apartment" : "ship";

        var edit = await PickAndImportForEditing(
            $"Transfer {(residence ? "an apartment" : "a ship")}: which save is it in?",
            $"Step 1 of 2. Choose the save the {noun} is in now. You'll pick the save it goes to next.",
            "Choose source",
            (save, chosen) =>
            Dlg.Confirm(this, DlgKind.Info, $"Transfer \"{chosen.Name}\" to another save?",
                $"{(residence ? "Apartment" : "Ship")} {chosen.RegId} from save \"{save.Name}\".\n\n" +
                (residence
                    ? "Next you pick the destination save and a station in it. The apartment arrives there as a residence you own, in a copy of that save.\n\n"
                    : "Next you pick the destination save. The ship arrives there as a new ship you own, parked a few kilometres out, in a copy of that save.\n\n") +
                $"This copies the {noun}. Neither original save is changed.\n\n" +
                "Layout, cargo, loose items, zones, wiring and condition come along. Crew do not.",
                $"Read the {noun} in"),
            kind);
        if (edit is null) return;

        AuditLog.Add($"Read {noun} {Describe(edit)} in to transfer to another save.");

        // Straight on to the second half, with the destination preselected: the save picker there is the one that
        // asks where it goes, so the user never returns to a menu to finish what they started.
        OpenExportWizard(ExportDestination.NewShipInSave);
    }

    /// <summary>
    /// Pick a save and one of its ships, import it for editing, and install it as the current design. The shared
    /// body of "Your ship, for editing" and of the transfer, which differ only in the confirmation that explains
    /// what happens next. Null when the user backed out anywhere along it, or the import failed (already reported).
    /// </summary>
    private async Task<SaveEditImportResult?> PickAndImportForEditing(
        string title, string pickerNote, string pickerVerb, Func<SaveEntry, SaveShipChoice, bool> confirm,
        DocumentKind kind = DocumentKind.Ship)
    {
        if (_catalog is null || _env is null) return null;

        var saves = SaveImport.ListSaves(_env);
        if (saves.Count == 0)
        {
            Dlg.Show(this, "No save games found in your Ostranauts Saves folder.", title,
                MessageBoxButton.OK, MessageBoxImage.Information);
            return null;
        }

        var picker = new SavePickerDialog(saves, title, pickerNote, pickerVerb) { Owner = this };
        if (picker.ShowDialog() != true || picker.Selected is not { } save) return null;

        // choose WHICH ship: the game imports the ship you're standing on, which may be a station. List what the
        // player actually owns instead (aMyShips for vessels, the ship-owner registry for apartments, which never
        // reach aMyShips), plus the current ship as an unsupported option.
        var residence = kind == DocumentKind.Residence;
        var all = SaveImport.ListPlayerShips(save.ZipPath);
        var ships = all.Where(s => s.IsResidence == residence).ToList();
        if (ships.Count == 0)
        {
            // Say which of the three things went wrong. "No apartments" on a save that has three ships in it is a
            // different problem from a save that holds nothing of yours, and both are different from one Ostraplan
            // could not read at all.
            Dlg.Show(this,
                all.Count > 0 && residence
                    ? $"You don't own an apartment in that save ({all.Count} ship(s) found). Buy one from a "
                      + "station's Real Estate kiosk, or use \"From apartment template\" to design one."
                    : SaveImport.WhyUnreadable(save.ZipPath)
                      ?? (residence
                          ? "Couldn't find anything you own in that save."
                          : "Couldn't find a ship in that save (no owned ships and no current ship on record)."),
                title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }

        var shipDlg = new ShipChoiceDialog(save.Name, ships, kind) { Owner = this };
        if (shipDlg.ShowDialog() != true || shipDlg.Selected is not { } chosen) return null;

        // editing a ship you don't own (a station, another vessel) is unsupported — gate it behind a stern warning
        if (!chosen.Owned && !ConfirmUnsupportedShip(chosen)) return null;
        if (!confirm(save, chosen)) return null;

        var (catalog, entry, reg) = (_catalog, save, chosen.RegId);
        SaveEditImportResult edit;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            edit = await Ui.OffThread(() => SaveEditImport.ImportForEditing(entry, reg, catalog));
        }
        catch (Exception ex)
        {
            Dlg.Show(this, "Import failed:\n\n" + ex.Message, title, MessageBoxButton.OK, MessageBoxImage.Error);
            return null;
        }
        finally { Mouse.OverrideCursor = null; }

        if (!OfferStandIns(edit, chosen.Name)) return null;   // cancelled at the missing-mods prompt
        InstallImportedDocument(edit.Import, edit.Context);
        return edit;
    }

    /// <summary>An imported ship as an audit-log line names it: display name, registration and source save.</summary>
    private static string Describe(SaveEditImportResult edit) =>
        $"\"{edit.Import.ShipName}\" ({edit.Context.Source.RegId}) from save \"{edit.Context.Source.SaveName}\"";

    /// <summary>
    /// The missing-mod prompt: items whose def isn't in the loaded data are invisible to every engine here but
    /// still sit in the save, so a write-back can corrupt the ship's rooms and grid (see <see cref="Substitution"/>).
    /// Offer a real part to stand in for each. Returns false when the user cancels the import outright.
    /// Applied to the imported document before it is installed, so it lands complete and the stand-ins are part of
    /// the design from the first undo step.
    /// </summary>
    private bool OfferStandIns(SaveEditImportResult edit, string shipName)
    {
        if (_catalog is null) return true;
        var outstanding = Substitution.Outstanding(edit.Doc, edit.Context, _catalog);
        if (outstanding.Count == 0) return true;

        var defs = outstanding
            .GroupBy(u => u.DefName, StringComparer.Ordinal)
            .Select(g => new MissingDefVM(g.Key, g.Count()))
            .OrderByDescending(v => v.Count).ThenBy(v => v.DefName, StringComparer.Ordinal)
            .ToList();

        var dlg = new MissingPartsDialog(defs, _allParts, shipName) { Owner = this };
        if (dlg.ShowDialog() != true) return false;

        var choices = dlg.Choices;
        if (choices.Count == 0) return true;

        var placed = 0;
        using (edit.Doc.SuspendChanged())
            foreach (var item in outstanding)
                if (choices.TryGetValue(item.DefName, out var part))
                {
                    new PlaceCommand(Substitution.StandIn(item, part.DefName, _catalog, edit.Context)).Do(edit.Doc);
                    placed++;
                }

        AuditLog.Add($"Stood in for {placed} unresolved item(s) on \"{shipName}\": "
                     + string.Join(", ", choices.Select(kv => $"{kv.Key} → {kv.Value.DefName}")));
        return true;
    }

    /// <summary>
    /// Open the export wizard with the update destination preselected. The menu item survives because people have
    /// muscle memory for it; it is now one of three ways into the same wizard rather than its own flow.
    ///
    /// <para>A design with no source save is not turned away here. The destination asks which ship to replace, which
    /// is what lets a stock template or a design drawn from scratch be moved onto a live ship.</para>
    /// </summary>
    private void OnUpdateSaveClick(object sender, RoutedEventArgs e)
    {
        if (_env is null) return;

        var saves = SaveImport.ListSaves(_env);
        if (saves.Count == 0)
        {
            Dlg.Show(this, "No save games found in your Ostranauts Saves folder.",
                "Update ship in save", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // Ask which ship BEFORE the wizard exists, so backing out of the picker cancels the action outright.
        // Asked from inside the wizard instead, a cancel could only block a step of a window already on screen.
        SaveSourceRef? target = null;
        if ((_doc?.SourceSave ?? _saveContext?.Source) is null)
        {
            if (UpdateDriver.PickTarget(this, saves, _doc?.Kind ?? DocumentKind.Ship) is not { } picked) return;
            target = new SaveSourceRef(picked.Save.Name, picked.RegId);
        }

        OpenExportWizard(ExportDestination.UpdateShipInSave, target);
    }

    /// <summary>The stern gate before editing a ship the player doesn't own (a station or another vessel).</summary>
    private bool ConfirmUnsupportedShip(SaveShipChoice c) =>
        Dlg.Confirm(this, DlgKind.Danger, "This isn't your ship",
            $"{c.Name} ({c.RegId}) is a station or another vessel, not one of your ships.\n\n" +
            "Editing something you don't own is not supported and can break your save. " +
            "Continue at your own risk.",
            "Edit it anyway");

    /// <summary>Browse core+mod ship templates and import the chosen one as a fresh design.</summary>
    private async void ImportTemplate(DocumentKind kind)
    {
        if (_catalog is null || _index is null) return;

        var residence = kind == DocumentKind.Residence;
        var noun = residence ? "apartment" : "ship";
        var ships = TemplateImport.ListShipFiles(_index, kind);
        if (ships.Count == 0)
        {
            Dlg.Show(this, $"No {noun} templates found in the game data or your mods.", "Import",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var browser = new TemplateBrowserDialog(ships, kind) { Owner = this };
        if (browser.ShowDialog() != true || browser.Selected is not { } entry) return;

        if (AskImportOptions($"Import the {noun} template “{entry.Name}”?",
                residence
                    ? "A residence sold by a Real Estate broker. It arrives as a clean design with no identity, "
                      + "wear or damage, and no station until you put it in a save."
                    : "A stock or modded ship. It arrives as a clean design with no identity, wear or "
                      + "damage.") is not { } options)
            return;

        var (catalog, path) = (_catalog, entry.Path);
        ImportResult result;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            result = await Ui.OffThread(() => TemplateImport.LoadFile(path, catalog, options));
        }
        catch (Exception ex)
        {
            Dlg.Show(this, "Import failed:\n\n" + ex.Message, "Import", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }

        InstallImportedDocument(result, options: options);
        AuditLog.Add($"Imported {noun} template \"{result.ShipName}\".");
    }

    /// <summary>Import a ship from a game-format <c>data/ships</c> <c>.json</c> anywhere on disk: one shared online, one
    /// written by Export ▸ As a ship file, or one taken out of a mod that isn't installed. Asks which ship when the file
    /// holds several, then imports it exactly as a template is imported.</summary>
    private async void ImportShipFile()
    {
        if (_catalog is null) return;

        var dlg = new OpenFileDialog
        {
            Title = "Import a ship file",
            Filter = "Ostranauts ship file (*.json)|*.json|All files (*.*)|*.*",
        };
        if (_settings.LastShipFileImportDir is { } dir && Directory.Exists(dir)) dlg.InitialDirectory = dir;
        if (dlg.ShowDialog(this) != true) return;
        var path = dlg.FileName;
        _settings.LastShipFileImportDir = Path.GetDirectoryName(path);
        _settings.Save();

        IReadOnlyList<ShipFileShip> ships;
        try
        {
            ships = TemplateImport.ShipsInFile(path);
        }
        catch (Exception ex)
        {
            Dlg.Show(this, "Import failed:\n\n" + ex.Message, "Import", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        var chosen = ships[0];
        if (ships.Count > 1)
        {
            // The template browser's list, one row per ship in the file: a game ship file is an array and a mod's
            // fleet usually shares one.
            var rows = ships.Select(s => new ShipFileEntry(s.Name, $"{s.ItemCount} items", path, s.Kind)).ToList();
            var picker = new TemplateBrowserDialog(rows)
            {
                Title = $"Import which ship from {Path.GetFileName(path)}?", Owner = this,
            };
            if (picker.ShowDialog() != true || picker.Selected is not { } entry) return;
            chosen = ships.First(s => s.Name == entry.Name);
        }

        var noun = chosen.Kind == DocumentKind.Residence ? "apartment" : "ship";
        var shown = chosen.Name.Length > 0 ? chosen.Name : Path.GetFileNameWithoutExtension(path);
        if (AskImportOptions($"Import the {noun} “{shown}”?",
                $"From {Path.GetFileName(path)}. It arrives as a clean design with no identity, wear or damage.")
            is not { } options)
            return;

        var (catalog, name) = (_catalog, chosen.Name);
        ImportResult result;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            result = await Ui.OffThread(() => TemplateImport.LoadFile(path, catalog, options, name));
        }
        catch (Exception ex)
        {
            Dlg.Show(this, "Import failed:\n\n" + ex.Message, "Import", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }

        InstallImportedDocument(result, options: options);
        AuditLog.Add($"Imported {noun} \"{result.ShipName}\" from ship file \"{path}\".");
    }

    /// <summary>Swap an imported ship in as the active document (no file path — Save prompts Save As). The
    /// optional context is retained when the ship was imported FOR EDITING, enabling write-back to the save.
    ///
    /// <para>A ship imported for editing brings its in-game identity with it, because that path can write the
    /// identity back: opening Ship Info on blanks would invite typing over an identity the ship already has,
    /// with no way to see what it was.</para></summary>
    private void InstallImportedDocument(ImportResult result, SaveShipContext? context = null, ImportOptions? options = null)
    {
        BeginDocumentInNewTab();
        CloseReports(_active);
        AttachDoc(result.Doc);
        result.Doc.FilePath = null;
        _meta = new OplanMeta { Name = result.ShipName };
        if (context is not null) SetMetaIdentity(SaveEdit.ReadIdentity(context));
        _stateDirty = false;
        _saveContext = context;
        _unresolvedParts = [];   // a fresh import is a complete, saveable design (unlike a reopened .oplan missing its mods)
        _stack.Reset();
        Board.SetDocument(result.Doc);
        Board.SetViewRot(0);
        Board.FitContentWhenReady();   // a tab just built has no layout yet; frame it as soon as it has one
        OnDocChanged();
        UpdateInspector();
        ReportImport(result, options, keptContents: context is not null, skippedHandled: context is not null);
    }

    /// <summary>
    /// Ask what to bring in besides the ship's structure, seeded from the remembered choice and saving it again.
    /// Null when the user backed out. Not used by "your ship, for editing", which always brings everything
    /// (see <see cref="ImportOptionsDialog"/>).
    /// </summary>
    private ImportOptions? AskImportOptions(string heading, string note)
    {
        var initial = new ImportOptions(
            _settings.ImportContainerContents, _settings.ImportLooseItems, _settings.ImportSpawners);
        var dlg = new ImportOptionsDialog(heading, note, initial) { Owner = this };
        if (dlg.ShowDialog() != true) return null;

        var chosen = dlg.Options;
        _settings.ImportContainerContents = chosen.ContainerContents;
        _settings.ImportLooseItems = chosen.LooseItems;
        _settings.ImportSpawners = chosen.Spawners;
        _settings.Save();
        return chosen;
    }

    /// <summary>Tell the user what the import brought in and what it left behind. Silent on a clean import.
    /// <paramref name="keptContents"/> is true for a save import FOR EDITING, where contents are always kept, stay
    /// linked to the save rather than becoming the design's own, and nothing is ever lost — whatever isn't shown
    /// (crew and what they carry) survives the write-back untouched, so that path never says "left behind".
    /// <paramref name="options"/> is what the user chose at the dialog (null means everything), so the advice can
    /// distinguish "turn the checkbox on" from "the checkbox was on and these still couldn't come".</summary>
    private void ReportImport(ImportResult result, ImportOptions? options, bool keptContents, bool skippedHandled = false)
    {
        var opts = options ?? ImportOptions.Everything;
        var notes = new List<string>();
        if (result.ContainedKept > 0)
            notes.Add($"{result.ContainedKept} item(s) came in inside their containers.\n" +
                      "Right-click a container ▸ View contents to see them.");
        if (keptContents)
        {
            if (result.ContainedDropped > 0)
                notes.Add($"{result.ContainedDropped} item(s) aren't shown as cargo, mostly what crew carry.\n" +
                          "They stay in the save, and \"Update Ship in Save\" keeps them.");
        }
        else
        {
            var fetchable = Math.Max(0, result.ContainedDropped - result.CrewDropped - result.DeckDropped);
            if (fetchable > 0)
                notes.Add($"{fetchable} contained item(s) were left behind (cargo, tools, installed modules).\n" +
                          (opts.ContainerContents
                              ? "Their containers couldn't be imported (see the missing parts below)."
                              : "Turn on \"Container contents\" at import to bring them in."));
            if (result.DeckDropped > 0)
                notes.Add($"{result.DeckDropped} item(s) inside containers lying on the deck were left behind.\n" +
                          "A deck container imports without its contents.");
            if (result.CrewDropped > 0)
                notes.Add($"{result.CrewDropped} item(s) carried by crew were left behind. Crew are never imported.");
        }
        if (result.LooseDropped > 0)
            notes.Add($"{result.LooseDropped} item(s) lying on the deck were left behind.\n" +
                      "Turn on \"Items lying on the deck\" at import to bring them in.");
        if (result.SpawnersDropped > 0)
            notes.Add($"{result.SpawnersDropped} loot spawner(s) were left behind.\n" +
                      (opts.Spawners
                          ? "They have no spawn settings, so they'd have made nothing."
                          : "Turn on \"Loot spawners\" at import to bring them in."));
        if (result.SystemDropped > 0)
            notes.Add($"{result.SystemDropped} system object(s), such as fire, were dropped.");
        if (result.NavConsolesStocked > 0)
            notes.Add($"{result.NavConsolesStocked} empty nav console(s) were fitted with the standard modules.\n" +
                      "Right-click the console ▸ View contents to change them."
                      + (result.NavModulesTrayed > 0
                          ? $" {result.NavModulesTrayed} module(s) don't fit on the screen; in game, drag them in from the console's edit menu."
                          : ""));
        // skippedHandled: the save-edit path already ran the missing-mods stand-in prompt, which says all of this
        // and more — don't follow it with a second, weaker dialog about the same defs.
        var reportSkipped = result.Skipped.Count > 0 && !skippedHandled;
        if (reportSkipped)
        {
            var names = string.Join("\n", result.Skipped.Take(12).Select(s => s.Count > 1 ? $"   • {s.DefName} (x{s.Count})" : $"   • {s.DefName}"));
            var more = result.Skipped.Count > 12 ? $"\n   …and {result.Skipped.Count - 12} more" : "";
            notes.Add($"{result.Skipped.Sum(s => s.Count)} tile(s) used {result.Skipped.Count} part(s) that aren't in your game or mods, and were skipped.\n\n{names}{more}\n\n" +
                      "Enable the mods this ship needs and import again.");
        }
        if (notes.Count == 0) return;   // clean import, the ship now on the canvas is feedback enough
        var report = $"Imported {result.ShipName}, {result.PartCount} parts.\n\n" + string.Join("\n\n", notes);
        if (reportSkipped) Dlg.Warn(this, "Import", report);
        else Dlg.Info(this, "Import", report);
    }

    private void OnUndoClick(object sender, RoutedEventArgs e)
    {
        if (TakeHistoryListClick()) return;
        Undo();
    }

    private void OnRedoClick(object sender, RoutedEventArgs e)
    {
        if (TakeHistoryListClick()) return;
        Redo();
    }

    private void Undo(int steps = 1) => StepHistory(CommandAction.Undo, steps);

    private void Redo(int steps = 1) => StepHistory(CommandAction.Redo, steps);

    /// <summary>Step the active design's history, show what the step changed, and re-read the inspector from what is
    /// left. The panel shows the selected part's name, and that name is editable in place, so a rename that has just
    /// been undone has to stop being displayed as the part's name — an undo the panel does not follow is a name the
    /// user could type back in by accident.</summary>
    private void StepHistory(CommandAction action, int steps)
    {
        if (_doc is null) return;
        var done = action == CommandAction.Undo ? _stack.Undo(_doc, steps) : _stack.Redo(_doc, steps);
        ShowHistoryStep(action, done);
        UpdateInspector();
    }

    /// <summary>
    /// Point at what an undo or redo just changed (#76). What is still on the plan becomes the selection, where the
    /// rest was is washed blue for a moment, the view is framed on all of it, and the status bar says what the step
    /// did. Each covers a case the others cannot: a part the step took away cannot be selected, and a container's
    /// contents or a device's panel change nothing that shows on the plan, so only the words say what happened.
    ///
    /// <para>The selection is replaced even when nothing survives the step. Leaving the old one would leave a
    /// selection that has nothing to do with the edit just undone, ready for the next Delete.</para>
    /// </summary>
    private void ShowHistoryStep(CommandAction action, IReadOnlyList<IDocCommand> done)
    {
        if (done.Count == 0 || _doc is null) return;
        var view = ChangeSet.Of(done).Resolve(_doc);
        Board.SetSelection(view.Parts, view.Loose);
        Board.FocusTiles(view.Covered);
        Board.MarkTiles(view.Marked);
        FlashHistoryNote(AuditLog.Recap(action, done, DefFriendlyName));
    }

    // ---- the undo/redo line in the status bar (#76) ----

    private DispatcherTimer? _historyNoteTimer;
    private int _historyNoteShown;   // which flash is up, so a fade from an older one does not hide a newer one

    /// <summary>How long the line stays before it fades: long enough to read a part name after the view jumps.</summary>
    private static readonly TimeSpan HistoryNoteHold = TimeSpan.FromSeconds(4);

    /// <summary>Show <paramref name="text"/> in the status bar, then fade it out. Each step replaces the line and
    /// restarts the clock, so holding Ctrl+Z reads as one line that keeps up rather than a queue of them.</summary>
    private void FlashHistoryNote(string text)
    {
        _historyNoteShown++;
        TxtHistory.BeginAnimation(OpacityProperty, null);
        TxtHistory.Opacity = 1;
        TxtHistory.Text = text;
        TxtHistory.ToolTip = text;
        HistoryNote.Visibility = Visibility.Visible;

        if (_historyNoteTimer is null)
        {
            _historyNoteTimer = new DispatcherTimer { Interval = HistoryNoteHold };
            _historyNoteTimer.Tick += (_, _) =>
            {
                _historyNoteTimer.Stop();
                var fadeOf = _historyNoteShown;
                var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(800));
                fade.Completed += (_, _) => { if (fadeOf == _historyNoteShown) HideHistoryNote(); };
                TxtHistory.BeginAnimation(OpacityProperty, fade);
            };
        }
        _historyNoteTimer.Stop();
        _historyNoteTimer.Start();
    }

    /// <summary>Take the line down now. Switching tabs does this: the line was about the design that was on screen.</summary>
    private void HideHistoryNote()
    {
        _historyNoteTimer?.Stop();
        _historyNoteShown++;
        TxtHistory.BeginAnimation(OpacityProperty, null);
        HistoryNote.Visibility = Visibility.Collapsed;
    }

    // ---- the history list (#76) ----

    /// <summary>How long a press on Undo or Redo has to last to open the list rather than take one step.</summary>
    private static readonly TimeSpan HistoryHoldDelay = TimeSpan.FromMilliseconds(450);

    /// <summary>The most edits the list shows. Anything older is still on the stack, reached a step at a time or from
    /// the bottom of a shorter list.</summary>
    private const int HistoryListMax = 30;

    private DispatcherTimer? _historyHold;
    private Button? _historyHeldOn;
    private bool _historyListFromHold;   // the press that opened the list must not also take a step on release

    private void OnHistoryButtonDown(object sender, MouseButtonEventArgs e)
    {
        _historyHeldOn = (Button)sender;
        _historyListFromHold = false;
        if (_historyHold is null)
        {
            _historyHold = new DispatcherTimer { Interval = HistoryHoldDelay };
            _historyHold.Tick += (_, _) =>
            {
                _historyHold.Stop();
                if (_historyHeldOn is not { IsPressed: true } held) return;
                _historyListFromHold = true;
                ShowHistoryList(held);
            };
        }
        _historyHold.Stop();
        _historyHold.Start();
    }

    private void OnHistoryButtonUp(object sender, MouseButtonEventArgs e) => _historyHold?.Stop();

    private void OnHistoryButtonRightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        ShowHistoryList((Button)sender);
    }

    /// <summary>True, once, when a Click arrives from the press that held the list open. The list takes the mouse
    /// capture as it opens, so normally the button never sees its own release; this is the guard for when it does.</summary>
    private bool TakeHistoryListClick()
    {
        if (!_historyListFromHold) return false;
        _historyListFromHold = false;
        return true;
    }

    /// <summary>
    /// The edits Undo (or Redo) would step through, the next one first, like a browser's Back list. Picking one steps
    /// through it and everything above it in one go, and the change is shown as a whole: the selection, the mark and
    /// the frame cover every step taken, not just the last.
    /// </summary>
    private void ShowHistoryList(Button button)
    {
        if (_doc is null || !button.IsEnabled) return;
        var undo = ReferenceEquals(button, BtnUndo);
        var steps = undo ? _stack.UndoSteps : _stack.RedoSteps;
        if (steps.Count == 0) return;

        var session = _active;   // the clicks land later, and must land on the design the list was read from
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        menu.Closed += (_, _) => _historyListFromHold = false;
        for (var i = 0; i < Math.Min(steps.Count, HistoryListMax); i++)
        {
            var count = i + 1;
            // A TextBlock rather than a string header, so an underscore in a part or zone name is not read as an
            // access key and dropped.
            var item = new MenuItem { Header = new TextBlock { Text = AuditLog.Describe(steps[i], DefFriendlyName) } };
            item.Click += (_, _) =>
            {
                if (!ReferenceEquals(session, _active)) return;
                if (undo) Undo(count);
                else Redo(count);
            };
            menu.Items.Add(item);
        }
        if (steps.Count > HistoryListMax)
        {
            var rest = steps.Count - HistoryListMax;
            menu.Items.Add(new MenuItem
            {
                Header = new TextBlock { Text = undo ? $"and {rest} earlier" : $"and {rest} more" },
                IsEnabled = false,
            });
        }
        menu.IsOpen = true;
    }

    /// <summary>The Help ▾ dropdown: controls/keybinds, tips, report a bug, and the on-disk activity log.</summary>
    private void OnHelpMenuClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = BtnHelp, Placement = PlacementMode.Bottom };
        void Add(string header, Action act)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => act();
            menu.Items.Add(item);
        }
        Add("Controls & keybinds (F1)", ShowHelp);
        Add("Tips…", () => OpenTipHub(this));   // there even with tips off, so turning them off never loses them
        Add("View Changelog", ViewChangelog);
        menu.Items.Add(new Separator());
        Add("Report a Bug…", ReportBug);
        menu.Items.Add(new Separator());
        Add("View Activity Log", ViewLogs);
        Add("Open Log Folder", OpenLogFolder);
        Add("Clear Activity Log…", ClearLogs);
        menu.IsOpen = true;
    }

    // ---- report a bug ----

    private const int MaxIssueUrl = 7000;   // GitHub won't accept issue URLs much beyond this

    /// <summary>
    /// Open a pre-filled GitHub issue for Ostraplan in the browser (a short template plus a diagnostics header),
    /// and — because a GitHub issue URL is capped near <see cref="MaxIssueUrl"/> chars — write the <b>full</b>
    /// diagnostics to a scrubbed file the user drags into the issue to attach. That file carries this session's
    /// entire activity trail, the tail of the crash log (<c>error.log</c>), and any catalog load warnings; a
    /// best-effort slice of the recent trail is still folded inline so the report is useful even un-attached.
    /// </summary>
    private void ReportBug()
    {
        try
        {
            var prompt =
                "# Ostraplan bug report\n\n" +
                "## What were you trying to do?\n\n\n" +
                "## What went wrong?\n\n\n" +
                "## Steps to reproduce\n\n1. \n2. \n3. \n\n" +
                "**Screenshots**\nDrag any screenshots in here.\n\n" +
                "---\n" +
                "*Diagnostics (please keep these):*\n" +
                DiagnosticsHeader();

            var reportPath = WriteDiagnosticsFile();   // the complete, unabridged record for attachment

            var head = prompt;
            if (reportPath is not null)
                head += $"\n> Please **drag the diagnostics file** (`{Path.GetFileName(reportPath)}`) " +
                        "into this issue to attach it.\n";

            OpenUrl(IssueUrl(head + InlineTrailWithinUrlBudget(head)));

            if (reportPath is not null)
            {
                RevealInExplorer(reportPath);
                AuditLog.Add($"Opened a pre-filled GitHub bug report; wrote diagnostics to {Path.GetFileName(reportPath)}.");
                Dlg.Info(this, "Report a bug",
                    "A GitHub issue has opened in your browser, and Explorer shows the diagnostics file.\n\n" +
                    $"Please drag \"{Path.GetFileName(reportPath)}\" into the issue. It holds your activity trail " +
                    "and recent errors, with your account name and paths removed.");
            }
            else
            {
                AuditLog.Add("Opened a pre-filled GitHub bug report (diagnostics file could not be written).");
            }
        }
        catch (Exception ex)
        {
            Dlg.Error(this, "Report a bug", ex.Message);
        }
    }

    private static string IssueUrl(string body) =>
        "https://github.com/Valtora/Ostraplan/issues/new?labels=bug"
        + "&title=" + Uri.EscapeDataString("[Bug] ")
        + "&body=" + Uri.EscapeDataString(body);

    /// <summary>The diagnostics header block (version, OS, game, design summary, mod-override state), shared by
    /// the inline issue body and the attached diagnostics file.</summary>
    private string DiagnosticsHeader() =>
        $"- Ostraplan: v{AppVersion}\n" +
        $"- OS: {DescribeOs()}\n" +
        $"- Game: {_env?.InstalledVersion ?? "unknown"}\n" +
        $"- Design: {DescribeDocument()}\n" +
        $"- Mod overrides: {(Board.AllowModdedOverrides ? "on" : "off")}\n" +
        // Worth a line of its own in every report: a design built under it can carry placements the Law refuses,
        // and a reader who does not know that will look for a bug in the checker instead (#67).
        $"- Force place: {(Board.ForcePlace ? "on" : "off")}\n" +
        // A hidden layer looks like missing parts and a locked one like clicks that do nothing, so a report about
        // either has to say whether the panel was the cause.
        $"- Layers: {Board.Layers.Summary() ?? "all shown and unlocked"}\n";

    /// <summary>Ostraplan's crash log (unhandled-exception stack traces), beside the activity log.</summary>
    private static string ErrorLogPath => Path.Combine(AuditLog.Dir, "error.log");

    /// <summary>
    /// Compose the full diagnostics report — environment, the tail of the crash log, catalog load warnings, and
    /// this session's <b>entire</b> activity trail — and write it (scrubbed) to
    /// <c>%APPDATA%\Ostraplan\reports\Ostraplan-diagnostics-&lt;timestamp&gt;.md</c>. Returns the path, or null if it
    /// couldn't be written (a report must still open without it).
    /// </summary>
    private string? WriteDiagnosticsFile()
    {
        try
        {
            static string Section(string title, IReadOnlyList<string> lines, string empty) =>
                lines.Count == 0
                    ? $"## {title}\n\n{empty}\n\n"
                    : $"## {title}\n\n```\n{string.Join("\n", lines)}\n```\n\n";

            var errors = LogTail.LastLines(ErrorLogPath, 200);
            // A bug report gets ALL of them, core included: unfixable for the user is not the same as uninteresting
            // to me, and a core defect is often exactly what explains the behaviour being reported.
            var warnings = (_index?.Warnings ?? []).Concat(_catalog?.Warnings ?? [])
                                                   .Select(w => w.ToString()).ToList();
            var repaired = _index?.Repaired ?? [];   // loaded fine, but only after mending — see DataIndex.Parse
            var trail = AuditLog.SessionTrail();

            var content =
                "# Ostraplan diagnostics\n\n" +
                "*Generated by Help ▸ Report a Bug. Your Windows account name and file paths are scrubbed.*\n\n" +
                "## Environment\n\n" + DiagnosticsHeader() + "\n" +
                Section("Recent errors (error.log)", errors, "_None recorded this session or last._") +
                (warnings.Count > 0 ? Section("Catalog load warnings", warnings.Take(200).ToList(), "") : "") +
                (repaired.Count > 0 ? Section("Data files mended on load", repaired.Take(200).ToList(), "") : "") +
                Section("Activity trail (this session, most-recent-last)", trail, "_Nothing logged yet._");

            var dir = Path.Combine(AuditLog.Dir, "reports");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, $"Ostraplan-diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.md");
            File.WriteAllText(path, content);
            return path;
        }
        catch { return null; }
    }

    /// <summary>The largest most-recent-last slice of this session's activity trail whose resulting issue URL
    /// still fits GitHub's limit, as a collapsible block — or "" when even one line won't fit. The full trail is
    /// always in the attached file; this is the best-effort inline copy.</summary>
    private string InlineTrailWithinUrlBudget(string head)
    {
        var recent = AuditLog.Recent(200);
        if (recent.Count == 0) return "";
        for (var take = recent.Count; take > 0; take -= Math.Max(1, take / 8))
        {
            var block = "\n<details>\n<summary>Recent actions (from Ostraplan's activity log)</summary>\n\n```\n"
                        + string.Join("\n", recent.Skip(recent.Count - take)) + "\n```\n</details>\n";
            if (IssueUrl(head + block).Length <= MaxIssueUrl) return block;
        }
        return "";
    }

    /// <summary>Open Explorer with the file pre-selected, so the user can drag it straight into the GitHub issue.</summary>
    private static void RevealInExplorer(string path)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true }); }
        catch { /* revealing is a convenience; never fail the report over it */ }
    }

    /// <summary>Resolve a def name to its friendly name for the activity trail (null → the raw def is used).</summary>
    private string? DefFriendlyName(string defName) => _catalog?.Lookup(defName)?.Friendly;

    /// <summary>A one-line, path-free summary of the design on screen for the bug report's diagnostics, with a count
    /// of the others open beside it: how many tabs were up is often the difference between a report that reproduces
    /// and one that does not.</summary>
    private string DescribeDocument()
    {
        if (_doc is null) return "none";
        var kind = (_doc.SourceSave ?? _saveContext?.Source) is not null ? "save-bound"
            : _doc.FilePath is { } path ? (OplanFile.IsCompressed(path) ? ".oplanz" : ".oplan") : "unsaved";
        var dirty = _stack.Dirty ? ", unsaved changes" : "";
        var incomplete = _unresolvedParts.Count > 0 ? $", {_unresolvedParts.Count} missing-mod part(s)" : "";
        var others = _sessions.Count > 1 ? $" (+{_sessions.Count - 1} more open)" : "";
        return $"{_doc.Placements.Count} parts, {kind}{dirty}{incomplete}{others}";
    }

    /// <summary>
    /// A human-readable OS string that tells Windows 11 from 10 (both report 10.0.x via
    /// <see cref="Environment.OSVersion"/> — 11 is build 22000+), with the edition and display
    /// version pulled from the registry when available. Ported from Ostrasort.
    /// </summary>
    private static string DescribeOs()
    {
        var v = Environment.OSVersion.Version;
        var name = v.Major == 10 && v.Build >= 22000 ? "Windows 11" : $"Windows {v.Major}";
        string? edition = null, display = null;
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            display = key?.GetValue("DisplayVersion") as string;   // e.g. "24H2"
            if (key?.GetValue("ProductName") as string is { } product)
            {
                // ProductName often still says "Windows 10 <edition>" on 11 — trust only the edition suffix.
                var m = System.Text.RegularExpressions.Regex.Match(product, @"Windows\s+\d+\s+(.+)$");
                if (m.Success) edition = m.Groups[1].Value.Trim();
            }
        }
        catch { /* registry unavailable — fall back to the name/version */ }

        var s = name;
        if (edition is { Length: > 0 }) s += " " + edition;
        s += $" ({v.Major}.{v.Minor}.{v.Build}";
        s += display is { Length: > 0 } ? $", {display})" : ")";
        return s;
    }

    // ---- activity log ----

    /// <summary>Open the on-disk activity log in the default text editor.</summary>
    private void ViewLogs()
    {
        if (!File.Exists(AuditLog.FilePath))
        {
            Dlg.Info(this, "Activity log", "Nothing has been logged yet.");
            return;
        }
        try { OpenUrl(AuditLog.FilePath); }
        catch (Exception ex) { Dlg.Error(this, "Activity log", ex.Message); }
    }

    /// <summary>Open the folder holding the activity log (and settings) in Explorer.</summary>
    private void OpenLogFolder()
    {
        try
        {
            Directory.CreateDirectory(AuditLog.Dir);
            OpenUrl(AuditLog.Dir);
        }
        catch (Exception ex) { Dlg.Error(this, "Activity log", ex.Message); }
    }

    /// <summary>Empty the on-disk activity log, behind a confirmation.</summary>
    private void ClearLogs()
    {
        if (!Dlg.Confirm(this, DlgKind.Warning, "Clear the activity log?",
                "This empties the activity log (audit.log) and can't be undone.\n\n" +
                "Keep it if you might report a bug.",
                "Clear log"))
            return;
        AuditLog.Clear();
        Dlg.Info(this, "Activity log", "The activity log has been cleared.");
    }

    // ---- settings ----

    /// <summary>Open Settings (one at a time — a second click brings the open one forward). Modeless, because
    /// UI scale is a thing you judge against the app behind it, not a value you commit blind.</summary>
    private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        if (_settingsDialog is { } open) { open.Activate(); return; }

        var dlg = new SettingsDialog(_settings, _catalog, _env, new SettingsHooks(
            SetTheme, SetUiScale, SetWindowOpenAs, SetToolbarLabels, SetBackdrop, SetModOverrides, SetNavModuleArt, SetGameRoot,
            SetSavesDir, SetRestoreTabs, SetSessionBackup, SetSessionBackupSeconds, SetCloseWithUnsaved,
            SetTipsOn, SetTipsAtStartup, SetTipsHours, SetTipsBulb, OpenTipHub))
        {
            Owner = this,
        };
        dlg.Closed += (_, _) => _settingsDialog = null;
        _settingsDialog = dlg;
        dlg.Show();
    }

    /// <summary>The plan's backdrop: apply and persist. Every open design takes it, because it is an app-wide
    /// preference like the theme rather than anything belonging to one ship (#43).</summary>
    private void SetBackdrop(BackdropSettings backdrop)
    {
        _settings.Backdrop = backdrop.Clamped();
        _settings.Save();
        AuditLog.Setting("Backdrop", BackdropLabel(_settings.BackdropOrDefault()));
        ApplyBackdrop();
    }

    /// <summary>Resolve the stored backdrop once and push it to every open design's canvas. Called on load, on a
    /// settings change, and whenever a design tab is created.</summary>
    private void ApplyBackdrop()
    {
        if (_backdrops is null) return;
        var backdrop = _settings.BackdropOrDefault();
        var visual = _backdrops.For(backdrop, _catalog);
        foreach (var s in _sessions)
        {
            s.Board.SetBackdrop(visual.Brush, visual.IsLight, visual.TileCell, visual.TileFar);
            s.Board.CoarseGrid = backdrop.CoarseGrid;
        }
    }

    /// <summary>What the activity log records a backdrop change as. The locale's own name rather than its display
    /// label, because the log is read alongside a settings file that holds the same string.</summary>
    private static string BackdropLabel(BackdropSettings b) => b.Kind switch
    {
        BackdropKind.Checker => $"checker {b.Solid}/{b.CheckerAlt}",
        BackdropKind.TileChecker => $"tile-grid checker {b.Solid}/{b.CheckerAlt}",
        BackdropKind.Locale => b.Locale ?? "locale (none chosen)",
        _ => b.Solid,
    };

    /// <summary>Theme: apply and persist. DynamicResource + Fluent ThemeMode retint the chrome live.</summary>
    private void SetTheme(string mode)
    {
        _settings.Theme = mode;
        AuditLog.Setting("Theme", mode);
        _settings.Save();
        ThemeManager.Apply(mode);
    }

    /// <summary>UI scale: apply to every open window and persist. See <see cref="UiScale"/>.</summary>
    private void SetUiScale(double scale)
    {
        _settings.UiScale = UiScaling.Clamp(scale);
        AuditLog.Setting("UI scale", UiScaling.Percent(_settings.UiScale));
        _settings.Save();
        UiScale.Apply(_settings.UiScale);
    }

    /// <summary>Settings ▸ Tabs: reopen last session's designs at launch (#73). Read at the next launch.</summary>
    private void SetRestoreTabs(bool on)
    {
        _settings.RestoreTabs = on;
        _settings.Save();
        AuditLog.Setting("Reopen designs from last time", on ? "on" : "off");
    }

    /// <summary>Settings ▸ Tabs: back up unsaved changes (#73). Turning it off removes every backup there and then,
    /// because a backup nothing will keep up to date is one that brings back stale changes after the next crash.</summary>
    private void SetSessionBackup(bool on)
    {
        _settings.SessionBackup = on;
        _settings.Save();
        _backupWarned = false;   // a fresh opt-in earns a fresh warning if the store still can't be written
        if (on) RunSessionBackup();
        else
        {
            foreach (var session in _sessions) DropBackup(session);
            RecordSession();
        }
        RestartBackupTimer();
        AuditLog.Setting("Back up unsaved changes", on
            ? $"on, every {SessionStore.ClampBackupSeconds(_settings.SessionBackupSeconds)} s"
            : "off");
    }

    /// <summary>Settings ▸ Tabs: seconds between backups. Restarts the timer so the change applies from now.</summary>
    private void SetSessionBackupSeconds(int seconds)
    {
        var value = SessionStore.ClampBackupSeconds(seconds);
        if (value == _settings.SessionBackupSeconds) return;
        _settings.SessionBackupSeconds = value;
        _settings.Save();
        RestartBackupTimer();
    }

    /// <summary>Settings ▸ Tabs: what closing does with unsaved changes.</summary>
    private void SetCloseWithUnsaved(SessionCloseMode mode)
    {
        _settings.CloseWithUnsaved = mode.ToString();
        _settings.Save();
        AuditLog.Setting("When closing with unsaved changes",
            mode == SessionCloseMode.KeepInBackup ? "keep them for next time" : "ask");
    }

    // ---- tips (#39) ----
    //
    // The card shows a tip, the bulb asks for the next one, and the Tip Hub (Help ▸ Tips) chooses which may appear.
    // Every decision about which tip comes next is TipPicker's; this region only puts the answer on screen and saves
    // what it changed. Tips are app-wide, like the theme, so none of this belongs to a session.

    private void WireTipCard()
    {
        TipCard.PreviousRequested += () => StepTip(-1);
        TipCard.NextRequested += () => StepTip(+1);
        TipCard.HideRequested += HideCurrentTip;
        TipCard.AllRequested += () => OpenTipHub(this);
        TipCard.CloseRequested += TipCard.Close;
        SyncTipChrome();
    }

    /// <summary>The bulb follows the settings, and turning tips off takes a card that is showing away with it.</summary>
    private void SyncTipChrome()
    {
        var tips = _settings.Tips;
        BtnTip.Visibility = tips.Enabled && tips.ShowBulb ? Visibility.Visible : Visibility.Collapsed;
        if (!tips.Enabled) TipCard.Close();
        else RefreshTipCard();
    }

    /// <summary>Put a tip on the card and remember it was shown, which is what moves the next one along.</summary>
    private void ShowTip(Tip tip)
    {
        TipPicker.MarkShown(_settings.Tips, tip, DateTime.UtcNow);
        _settings.Save();
        var (position, count) = TipPicker.PositionOf(Tips.All, _settings.Tips, tip);
        TipCard.Show(tip, position, count);
    }

    /// <summary>The launch's tip, if one is due. Called once the game data has loaded, and not on a launch that has
    /// just shown What's New.</summary>
    private void ShowStartupTip()
    {
        if (TipPicker.DueAtStartup(Tips.All, _settings.Tips, DateTime.UtcNow)
            && TipPicker.Next(Tips.All, _settings.Tips) is { } tip)
            ShowTip(tip);
    }

    private void OnTipClick(object sender, RoutedEventArgs e)
    {
        if (TipPicker.Next(Tips.All, _settings.Tips) is { } tip) ShowTip(tip);
        else OpenTipHub(this);   // every tip is turned off, and the hub is where they come back from
    }

    private void StepTip(int direction)
    {
        if (TipCard.Current is { } current && TipPicker.Step(Tips.All, _settings.Tips, current, direction) is { } tip)
            ShowTip(tip);
    }

    private void HideCurrentTip()
    {
        if (TipCard.Current is not { } current) return;
        _settings.Tips.SetTipHidden(current.Id, true);
        _settings.Save();
        AuditLog.Add($"Hid the tip '{current.Id}'.");
        if (TipPicker.Step(Tips.All, _settings.Tips, current, +1) is { } next) ShowTip(next);
        else TipCard.Close();
    }

    /// <summary>After a change to which tips may appear: a card showing one that may not moves on to the next, and
    /// otherwise its count catches up.</summary>
    private void RefreshTipCard()
    {
        if (TipCard.Current is not { } current) return;
        if (TipPicker.IsShown(current, _settings.Tips))
        {
            var (position, count) = TipPicker.PositionOf(Tips.All, _settings.Tips, current);
            TipCard.Show(current, position, count);
        }
        else if (TipPicker.Step(Tips.All, _settings.Tips, current, +1) is { } next) ShowTip(next);
        else TipCard.Close();
    }

    /// <summary>Help ▸ Tips, the card's All tips… and Settings ▸ Tips all open this, over whichever window asked.</summary>
    private void OpenTipHub(Window owner)
    {
        new TipHubWindow(Tips.All, _settings.Tips, () =>
        {
            _settings.Save();
            RefreshTipCard();
        })
        {
            Owner = owner,
        }.ShowDialog();
    }

    /// <summary>Settings ▸ Tips: the whole feature.</summary>
    private void SetTipsOn(bool on)
    {
        _settings.Tips.Enabled = on;
        _settings.Save();
        AuditLog.Setting("Tips", on ? "on" : "off");
        SyncTipChrome();
    }

    /// <summary>Settings ▸ Tips: when a tip appears by itself. Read at the next launch.</summary>
    private void SetTipsAtStartup(TipStartup mode)
    {
        _settings.Tips.AtStartup = mode.ToString();
        _settings.Save();
        AuditLog.Setting("Tips at startup", mode switch
        {
            TipStartup.EveryLaunch => "every launch",
            TipStartup.Never => "never",
            _ => $"at most every {_settings.Tips.Hours} h",
        });
    }

    /// <summary>Settings ▸ Tips: hours between startup tips. Logged with the mode, not on every slider step.</summary>
    private void SetTipsHours(int hours)
    {
        var value = TipSettings.ClampHours(hours);
        if (value == _settings.Tips.IntervalHours) return;
        _settings.Tips.IntervalHours = value;
        _settings.Save();
    }

    /// <summary>Settings ▸ Tips: the bulb in the toolbar.</summary>
    private void SetTipsBulb(bool on)
    {
        _settings.Tips.ShowBulb = on;
        _settings.Save();
        AuditLog.Setting("Tips bulb", on ? "shown" : "hidden");
        SyncTipChrome();
    }

    /// <summary>Whether modded parts may be placed where Ostraplan's core-game placement law says they don't fit
    /// (persisted). Core parts stay hard-blocked; overridden modded parts are placed and flagged as warnings.</summary>
    private void SetModOverrides(bool on)
    {
        Board.AllowModdedOverrides = on;
        _settings.AllowModdedOverrides = on;
        _settings.Save();
        Board.InvalidateVisual();   // refresh the armed ghost (green/amber/red) under the new rule
        AuditLog.Add(on
            ? "Modded overrides enabled — modded parts may break the placement law (flagged)."
            : "Modded overrides disabled — modded parts are enforced like core.");
    }

    /// <summary>
    /// Whether the placement law blocks or merely reports (persisted, and announced in the status bar the whole
    /// time it is on). The escape hatch for a build order the checker cannot work out for itself, so a forced part
    /// is still a Blocking problem afterwards: this stops the tool refusing the placement, it does not bless it
    /// (#67).
    ///
    /// <para>Applied to <b>every</b> open design rather than the active one. It is a property of how you are
    /// working, not of one document, and a mode this consequential must not be on in one tab and off in the next
    /// with the same marker showing in the status bar for both.</para>
    /// </summary>
    private void SetForcePlace(bool on)
    {
        foreach (var s in _sessions) s.Board.ForcePlace = on;
        _settings.ForcePlace = on;
        _settings.Save();
        SyncViewToggles();          // the button and the status-bar marker
        Board.InvalidateVisual();   // refresh the armed ghost under the new rule
        AuditLog.Add(on
            ? "Force place enabled — the placement law reports but no longer blocks."
            : "Force place disabled — the placement law is enforced again.");
    }

    private void OnForceToggleClick(object sender, RoutedEventArgs e) => SetForcePlace(!Board.ForcePlace);

    /// <summary>Settings ▸ Toolbar labels: names beside the toolbar's icons, or icons alone (persisted).</summary>
    private void SetToolbarLabels(bool on)
    {
        _settings.ToolbarLabels = on;
        _settings.Save();
        AuditLog.Setting("Toolbar labels", on ? "on" : "off");
        ApplyToolbarLabels();
    }

    /// <summary>Show or hide the label in every icon button's template at once. The buttons change width, and the
    /// ribbon's SizeChanged handlers move the toggles between one row and two to suit. The smoke render and the tests
    /// pass <paramref name="on"/> to draw either arrangement without touching the user's settings.</summary>
    internal void ApplyToolbarLabels(bool? on = null) =>
        Resources["ToolbarLabelVisibility"] = (on ?? _settings.ToolbarLabels) ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Whether the arrange window draws the nav modules with the game's art (persisted). The art itself
    /// is read at startup whatever this says, so switching it on takes effect at the next Arrange screen.</summary>
    private void SetNavModuleArt(bool on)
    {
        _settings.NavModuleArt = on;
        _settings.Save();
        AuditLog.Setting("Console module art", on ? "on" : "off");
    }

    /// <summary>The Ostranauts install folder (null = auto-detect). Persisted now, read at the next launch: the
    /// data index, catalog and sprite cache are all built from it during startup.</summary>
    private void SetGameRoot(string? path)
    {
        _settings.GameRootOverride = path;
        AuditLog.Setting("Game folder", path ?? "automatic");
        _settings.Save();
        // Deliberately not applied to the running session: the catalog, sprite cache and mod load order in
        // memory all came from the folder this session started on, and swapping the root out from under them
        // would leave the app half on each. The dialog says it takes a restart.
    }

    /// <summary>The Saves folder (null = follow the game's own setting, then the default). Takes effect at once:
    /// saves are listed on demand, so nothing loaded at startup depends on it.</summary>
    private void SetSavesDir(string? path)
    {
        _settings.SavesDirOverride = path;
        AuditLog.Setting("Saves folder", path ?? "automatic");
        _settings.Save();
        RelocateEnvironment();
    }

    /// <summary>Rebuild <see cref="_env"/> so a new Saves folder is live, <b>pinned to the install this session
    /// already loaded</b> (see <see cref="SetGameRoot"/>), and tell an open Settings window what resolved. A
    /// failure keeps the environment the app is already running on: the game data is loaded and usable, and
    /// refusing to update a path is better than losing it.</summary>
    private void RelocateEnvironment()
    {
        try
        {
            _env = GameEnv.Locate(_env?.GameRoot ?? _settings.GameRootOverride, _settings.SavesDirOverride);
        }
        catch (DirectoryNotFoundException ex)
        {
            AuditLog.Add($"Folder setting not applied to the running session: {ex.Message}");
        }
        _settingsDialog?.EnvironmentChanged(_env);
    }

    // ---- update check (Velopack) ----

    /// <summary>This build's version, from the assembly's informational version (git hash stripped).</summary>
    private static string AppVersion =>
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion.Split('+')[0] ?? "0.0";

    private bool _updateCheckBusy;   // rapid manual clicks must not stack result dialogs

    /// <summary>
    /// Velopack self-update. Runs on every launch and from the Help window's "Check for updates"
    /// button. When a newer release exists it is downloaded in the background and the toolbar button
    /// flips to "Restart to update" - the swap only happens when the user clicks it (see
    /// <see cref="PromptRestartAndApply"/>), so unsaved edits are never discarded. A launch check never
    /// pops a modal; a manual check offers the restart right away and reports when already up to date.
    /// Managed copies only: a dev / portable-unmanaged build (where <see cref="_updater"/> is null) never
    /// shows the affordance, and every network failure stays quiet unless the user asked.
    /// </summary>
    private async Task CheckForUpdateAsync(bool manual = false)
    {
        if (_updater is null)
        {
            if (manual)
                Dlg.Info(this, "Ostraplan",
                    "This copy wasn't installed by the installer, so it can't update itself.\n\n" +
                    "Download the latest release from GitHub to get the installer.");
            return;
        }
        if (_updateCheckBusy) return;
        _updateCheckBusy = true;
        try
        {
            if (_pendingUpdate is not null)   // already downloaded earlier this session
            {
                if (manual) PromptRestartAndApply();
                return;
            }

            Velopack.UpdateInfo? info;
            try
            {
                info = await _updater.CheckAndDownloadAsync();
            }
            catch (Exception ex)
            {
                AuditLog.Add($"Update check failed: {ex.Message}");
                if (manual)
                    Dlg.Warn(this, "Ostraplan", "Couldn't check for updates.\n\n" + ex.Message +
                        "\n\nYou may be offline, or GitHub may be limiting checks (about 60 an hour). " +
                        "Try again later.");
                return;
            }

            if (info is null)
            {
                if (manual) Dlg.Info(this, "Ostraplan", $"You're on the latest version (v{AppVersion}).");
                return;
            }

            // Downloaded and ready. Surface the restart affordance; a launch check leaves it at that
            // (no modal), a manual check offers the restart now.
            _pendingUpdate = info;
            var ver = VeloUpdate.VersionOf(info);
            BtnUpdate.Content = $"⬆  Restart to update to v{ver}";
            BtnUpdate.ToolTip = $"Ostraplan v{ver} has been downloaded. Click to restart and finish updating.";
            BtnUpdate.Visibility = Visibility.Visible;
            AuditLog.Add($"Update v{ver} downloaded and ready (you are on v{AppVersion}). Restart to apply.");
            if (manual) PromptRestartAndApply();
        }
        finally { _updateCheckBusy = false; }
    }

    /// <summary>
    /// Confirms, then applies the downloaded update and restarts (does not return on success).
    ///
    /// <para>Velopack ends the process itself, so <see cref="Window.Closing"/> never runs — and with it neither
    /// the unsaved-changes prompt that guards every other way out nor the settings write. Both therefore happen
    /// here, by hand, exactly as that handler does them. v0.68.3 shipped without this: clicking the update button
    /// with edits on the canvas threw them away without asking. Cancelling the save prompt cancels the restart,
    /// so the answer "actually, not now" still means what it says.</para>
    /// </summary>
    private void PromptRestartAndApply()
    {
        if (_updater is null || _pendingUpdate is null) return;
        var ver = VeloUpdate.VersionOf(_pendingUpdate);
        var dirty = _sessions.Any(s => s.Dirty);
        if (!Dlg.Confirm(this, DlgKind.Info, "Restart to finish updating",
                $"Ostraplan v{ver} has been downloaded.\n\nOstraplan will close, apply the update, and reopen." +
                (dirty ? "\n\nYou'll be asked about your unsaved changes first." : ""),
                "Restart now", "Later"))
            return;
        if (!ConfirmClose()) return;   // Cancel there cancels the restart, not just the save
        _settings.Save();
        // Recorded as a clean exit, so the relaunch reopens the designs rather than reading the restart as a crash.
        // The store is released when the process ends, which is before the new build starts.
        WriteManifest(BuildManifest(cleanExit: true));
        try
        {
            AuditLog.Add($"Applying update v{ver} and restarting.");
            _updater.ApplyAndRestart(_pendingUpdate);   // closes this process and relaunches into the new build
        }
        catch (Exception ex)
        {
            RecordSession();   // still running after all: back to a run in progress
            AuditLog.Add($"Update failed to apply: {ex.Message}");
            Dlg.Error(this, "Update failed", "Ostraplan couldn't apply the update:\n\n" + ex.Message +
                "\n\nYou can keep using this version, or download the latest release manually.");
        }
    }

    /// <summary>The game's own Steam page, offered at the install gate so "get the game" is a click, not a search.</summary>
    private const string StorePageUrl = "https://store.steampowered.com/app/1022980/Ostranauts/";

    private static void OpenUrl(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

    private void OnUpdateClick(object sender, RoutedEventArgs e) => PromptRestartAndApply();

    // ---- help ----

    private void ShowHelp()
    {
        (string Func, string Keys, string Note)[] rows =
        [
            ("Place / paint", "LMB", "With a part armed: place it, or drag to paint."),
            ("Box fill", "Shift + drag", "With a part armed: fill a box with it."),
            ("Hollow box", "Ctrl + Shift + drag", "With a part armed: place only the outline."),
            ("Select", "LMB", "Select a part. Ctrl+click adds or removes; drag on empty space to box-select."),
            ("Filter box-select", "Shift + drag", "With nothing armed: box-select even from a part, then use the chips to keep only some layers."),
            ("Select loose items", "Box-select, then filter", "Keep or drop the Loose items row in the filter. Ctrl+click a loose item to add or remove it."),
            ("Flood-select", "Alt + double-click", "On a part: select every touching tile of the same type. Ctrl+Alt+double-click adds it."),
            ("Fill a compartment", "Double-click empty space, then Enter", "Select a sealed compartment, arm a part, then press Enter to fill it (Esc to cancel)."),
            ("Tool strip", "Left of the plan", "Select, place, pan, pick up a part and erase. The lit button is the tool a click uses. Point at one for its key."),
            ("Use as brush", "Alt + click / MMB click", "Arm the part under the cursor at its rotation. Also the pick in the tool strip, and on the right-click menu."),
            ("Erase", "X", "Click or drag to delete the topmost part on each tile, as one undo step. Skips hidden and locked layers. RMB or Esc puts it down."),
            ("Layers", "Layers panel", "Hide a layer (eye) or lock it (padlock), bottom left of the plan. Either way clicks, boxes and the eraser pass through it."),
            ("Replace with…", "Ctrl+R", "Swap the selection for a part of the same layer and size. Also on the right-click menu."),
            ("Move", "Drag selection", "Move the selection, with any loose items caught in it."),
            ("Step down a stack", "Click again / `", "Click a selected part again, or press `, to select the next thing down the pile, loose items included."),
            ("Re-stack", "Ctrl+[ / Ctrl+]", "Move the selected part or loose item back or forward in its tile's draw order. Right-click ▸ Reset order undoes it."),
            ("Context menu", "RMB", "Actions for the part under the cursor. Cancels placement while a part is armed."),
            ("Rotate part", "R / Shift+R", "Rotate CW / CCW: the armed part, a selected part, or a whole selection about its centre. Walls and floors auto-tile instead."),
            ("Flip selection", "H / Shift+H", "Mirror the selection left↔right (H) or up↔down (Shift+H)."),
            ("Symmetry", "M", "Cycle Off → Vertical → Horizontal → Both. While on, selecting, moving, rotating or deleting a part does the same to its mirror."),
            ("Mod overrides", "Settings", "Let modded parts place where the core rules say they don't fit. They show amber and are flagged; check them in game."),
            ("Force place", "Force", "Place parts the placement law would block. They still show as problems. Stays on until turned off, with FORCE PLACE in the status bar."),
            ("Build last", "RMB", "Build the selected part after everything else, for a part that needs its neighbours in place first."),
            ("Power overlay", "P", "Show PowerViz: live conduit runs, orphaned runs (dim red), and unfed devices (amber)."),
            ("Rooms overlay", "C", "Show RoomViz: each compartment with what it certifies as, its size and value, and what it's missing. Unsealed compartments are red."),
            ("Light overlay", "L", "Show Light Viz: interior lighting from every fixture. The ▾ menu sets the exterior sun and its angle."),
            ("Walk overlay", "K", "Show WalkViz: tiles crew can reach, coloured by connected area, with unusable fittings ringed red. The ▾ menu sets EVA access and Forbid zones."),
            ("Access overlay", "J", "Point at a fitting to see which tiles crew work it from. Select a part to pin its marks. Amber means reachable only from outside the hull."),
            ("Surfaces mode", "T", "Ghost everything but walls and floors, and paint skins onto the deck. The Surfaces bar sets the brush and pattern. The Layers panel narrows it to walls or floors."),
            ("Wire overlay", "Toolbar toggle", "Show signal wiring: GREEN for a sensor a device follows, VIOLET for a signal box that switches it."),
            ("Spawners view", "Toolbar toggle", "Show or hide loot spawners. They never appear in play. The ▾ menu sets when and how to draw each spawner's scatter square."),
            ("Wiring things up", "Right-click ▸ Wiring…", "Right-click a device, choose Wiring…, then click its partner, or a connected one to disconnect. A pump with no sensor never runs unless forced on."),
            ("Delete", "Del", "Delete the selection."),
            ("Select all", "Ctrl+A", "Select every part in the design."),
            ("Copy / paste / duplicate", "Ctrl+C / V / D", "Copy · paste at the cursor · duplicate the selection."),
            ("Cancel", "Esc", "Cancel placement, then clear the selection."),
            ("Pan", "W A S D", "Pan the view. Hold Shift to pan faster."),
            ("Pan (mouse)", "MMB / Space + drag", "Pan the view by dragging. The hand in the tool strip makes a plain drag pan."),
            ("Rotate view", "Q / E", "Rotate the view CCW / CW."),
            ("Zoom", "Mouse wheel / + −", "Zoom at the cursor (hold Shift for bigger steps); + and − zoom at the centre."),
            ("Fit to ship", "F", "Fit the view to the whole ship."),
            ("Undo / redo", "Ctrl+Z / Ctrl+Y", "Undo · redo (Ctrl+Shift+Z also redoes). Shows what changed. Hold or right-click either button for the list."),
            ("New / open / save", "Ctrl+N / O / S", "New · open · save (Ctrl+Shift+S = Save As). Each design opens in its own tab."),
            ("Open read-only", "Alt+Shift+O", "Open designs locked. The padlock in the toolbar locks or unlocks the design on screen."),
            ("Switch / close design", "Ctrl+Tab / Ctrl+W", "Next design (Ctrl+Shift+Tab goes back) · close the one on screen."),
            ("Export", "Ctrl+E", "Export the design as a spawnable local data mod."),
            ("Ship Info / Materials", "Ctrl+I / Ctrl+B", "Edit the in-game identity · open the bill of materials."),
            ("Settings", "Ctrl+,", "Theme, UI scale, mod overrides, and the game and Saves folders."),
            ("Diagnostics", "Toolbar", "The game's nav-console checklist, with what's missing under each red row."),
            ("Tips", "💡 / Help ▾ Tips…", "Show a tip about a feature you might not have found. Settings ▸ Tips sets when they appear."),
            ("Help", "F1", "Open this window."),
        ];

        var grid = new Grid { Margin = new Thickness(18) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });                   // Function
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });                   // Keybinding
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // Note

        TextBlock Cell(string text, Brush fg, int r, int c, bool wrap = false, bool bold = false, double? max = null)
        {
            var t = new TextBlock
            {
                Text = text, Foreground = fg, Margin = new Thickness(0, 4, 22, 4),
                FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            };
            if (wrap) t.TextWrapping = TextWrapping.Wrap;
            if (max is { } m) t.MaxWidth = m;
            Grid.SetRow(t, r);
            Grid.SetColumn(t, c);
            return t;
        }

        var row = 0;
        // column headers
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.Children.Add(Cell("FUNCTION", ThemeManager.Dim, row, 0, bold: true));
        grid.Children.Add(Cell("KEYBINDING", ThemeManager.Dim, row, 1, bold: true));
        grid.Children.Add(Cell("WHAT IT DOES", ThemeManager.Dim, row, 2, bold: true));
        row++;

        var zebra = new SolidColorBrush(Color.FromArgb(0x14, 0x80, 0x80, 0x80));   // faint, reads on both themes
        foreach (var (func, keys, note) in rows)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            if (row % 2 == 0)   // shade alternate rows for scan-ability (behind the cells)
            {
                var band = new System.Windows.Controls.Border { Background = zebra };
                Grid.SetRow(band, row);
                Grid.SetColumnSpan(band, 3);
                grid.Children.Add(band);
            }
            grid.Children.Add(Cell(func, ThemeManager.Ink, row, 0, bold: true));
            grid.Children.Add(Cell(keys, ThemeManager.KeyAccent, row, 1, bold: true));
            grid.Children.Add(Cell(note, ThemeManager.Ink, row, 2, wrap: true, max: 460));
            row++;
        }

        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var footer = new TextBlock
        {
            Text = "A part won't place where the game would refuse it: the ghost turns red and the status bar says why. " +
                   "Nothing can be built in the red-striped area beyond the primary airlock.",
            Foreground = ThemeManager.Dim,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 720,
            Margin = new Thickness(0, 14, 0, 0),
        };
        Grid.SetRow(footer, row);
        Grid.SetColumnSpan(footer, 3);
        grid.Children.Add(footer);
        row++;

        // version + manual update check
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var about = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 0) };
        about.Children.Add(new TextBlock
        {
            Text = $"Ostraplan v{AppVersion}", Foreground = ThemeManager.Dim,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0),
        });
        var checkUpdates = new Button { Content = "Check for updates", Padding = new Thickness(12, 3, 12, 3) };
        checkUpdates.Click += (_, _) => _ = CheckForUpdateAsync(manual: true);
        about.Children.Add(checkUpdates);
        var changelog = new Button { Content = "View Changelog", Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(8, 0, 0, 0) };
        changelog.Click += (_, _) => ViewChangelog();
        about.Children.Add(changelog);
        var reportBug = new Button { Content = "Report a bug", Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(8, 0, 0, 0) };
        reportBug.Click += (_, _) => ReportBug();
        about.Children.Add(reportBug);
        Grid.SetRow(about, row);
        Grid.SetColumnSpan(about, 3);
        grid.Children.Add(about);

        new Window
        {
            Title = "Ostraplan — controls & keybinds",
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            Background = ThemeManager.WindowBg,
            Content = new ScrollViewer { Content = grid, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 680 },
        }.ShowDialog();
    }
}
