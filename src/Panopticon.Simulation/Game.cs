using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Audio;
using Panopticon.Client;
using Panopticon.Content;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Content.Providers;
using Panopticon.Data;
using Panopticon.Data.Apt;
using Panopticon.Data.Map;
using Panopticon.Data.Rep;
using Panopticon.Data.Sav;
using Panopticon.Data.Wnd;
using Panopticon.Diagnostics;
using Panopticon.Graphics;
using Panopticon.Graphics.Rendering;
using Panopticon.Graphics.Shaders;
using Panopticon.Gui;
using Panopticon.Gui.Apt;
using Panopticon.Gui.Wnd;
using Panopticon.Gui.Wnd.Controls;
using Panopticon.Input;
using Panopticon.Input.Cursors;
using Panopticon.IO;
using Panopticon.Logic;
using Panopticon.Logic.Map;
using Panopticon.Mathematics;
using Panopticon.Network;
using Panopticon.Rendering;
using Panopticon.Scripting;
using Panopticon.Simulation.GeneratedBuildings;
using Panopticon.Simulation.GeneratedBuildings.Integrity;
using Panopticon.Utilities;
using Veldrid;
using Veldrid.ImageSharp;

namespace Panopticon;

public sealed class Game : DisposableBase, IGame
{
    static Game()
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
    }

    private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();

    private InputLoggerMessageHandler _inputLoggerHandler;

    private readonly GameInstallation _installation;
    private readonly FileSystem _fileSystem;
#nullable enable
    private FileSystem? _mapProviderFileSystem;
#nullable restore
    private readonly WndCallbackResolver _wndCallbackResolver;

    public CursorManager Cursors { get; }

    GraphicsLoadContext IGame.GraphicsLoadContext => GraphicsLoadContext;
    internal GraphicsLoadContext GraphicsLoadContext { get; }
    public AssetStore AssetStore { get; }

    public ContentManager ContentManager { get; }

    public GraphicsDevice GraphicsDevice { get; }

    public InputMessageBuffer InputMessageBuffer { get; }

    public SkirmishManager SkirmishManager { get; set; }

    public LobbyManager LobbyManager { get; }

    public List<GameSystem> GameSystems { get; }

    /// <summary>
    /// Gets the graphics system.
    /// </summary>
    public GraphicsSystem Graphics { get; }

    public GraphicsSettings GraphicsSettings { get; set; } = GraphicsSettings.Enhanced();

    internal GraphicsSettingsController GraphicsSettingsController { get; private set; }

    /// <summary>
    /// Gets the settings snapshot after device-capability validation; may differ from
    /// <see cref="GraphicsSettings"/> when the requested values exceed device limits.
    /// </summary>
    public GraphicsSettings EffectiveGraphicsSettings => GraphicsSettingsController.Effective;

    private GraphicsSettings _appliedGraphicsSettings;

    /// <summary>
    /// Gets the scripting system.
    /// </summary>
    public ScriptingSystem Scripting { get; }

    /// <summary>
    /// Load lua script engine.
    /// </summary>
    public LuaScriptEngine Lua { get; set; }

    /// <summary>
    /// Gets the selection system.
    /// </summary>
    public SelectionSystem Selection { get; }

    /// <summary>
    /// Gets the order generator system.
    /// </summary>
    public OrderGeneratorSystem OrderGenerator { get; }

    public VictorySystem VictorySystem { get; }

    /// <summary>
    /// Gets the audio system
    /// </summary>
    public AudioSystem Audio { get; }

    public GameState GameState { get; } = new GameState();

    GameStateMap IGame.GameStateMap => GameStateMap;

    internal GameStateMap GameStateMap { get; } = new GameStateMap();

    public CampaignManager CampaignManager { get; } = new CampaignManager();

    public Terrain.TerrainLogic TerrainLogic { get; } = new Terrain.TerrainLogic();

    public Terrain.TerrainVisual TerrainVisual { get; } = new Terrain.TerrainVisual();

    public GhostObjectManager GhostObjectManager { get; } = new GhostObjectManager();

    /// <summary>
    /// Is the game running?
    /// This is only false when the game is shutting down.
    /// </summary>
    public bool IsRunning { get; private set; }

    public Action Restart { get; set; }

    // When non-null the current match should be saved to this path when it ends.
    private (string outputPath, ReplayHeader header)? _pendingReplaySave;
    public bool InGame { get; private set; } = false;

    // Set after a successful LoadMap so save-file writing (GameStateMap) can
    // record the map path and game type of the live run (WI-A1-13).
    internal string CurrentMapPath { get; private set; }

    internal GameType CurrentGameType { get; private set; }

    public event EventHandler<GameUpdatingEventArgs> Updating;
    public event EventHandler<Logic.Orders.OrderProcessedEventArgs> OrderProcessed;
    public event EventHandler<Logic.GameObjectCreatedEventArgs> ObjectCreated;
    public event EventHandler<Logic.GameObjectDestroyedEventArgs> ObjectDestroyed;
    public event EventHandler<Logic.GameObjectConstructionCompletedEventArgs> ConstructionCompleted;

    internal void RaiseOrderProcessed(Logic.Orders.OrderProcessedEventArgs args) =>
        OrderProcessed?.Invoke(this, args);

    internal void RaiseObjectCreated(Logic.GameObjectCreatedEventArgs args) =>
        ObjectCreated?.Invoke(this, args);

    internal void RaiseObjectDestroyed(Logic.GameObjectDestroyedEventArgs args) =>
        ObjectDestroyed?.Invoke(this, args);

    internal void RaiseConstructionCompleted(Logic.GameObjectConstructionCompletedEventArgs args) =>
        ConstructionCompleted?.Invoke(this, args);

    public void InjectOrders(IEnumerable<Logic.Orders.Order> orders) =>
        NetworkMessageBuffer?.InjectOrdersNow(orders);

    /// <summary>
    /// Returns the <see cref="Logic.Object.ObjectId"/> of the first live game object whose
    /// <see cref="Logic.Object.ObjectDefinition"/> name equals <paramref name="definitionName"/>,
    /// or <see cref="Logic.Object.ObjectId.Invalid"/> when no match is found.
    /// </summary>
    public Logic.Object.ObjectId FindFirstObjectByDefinitionName(string definitionName)
    {
        foreach (var obj in GameLogic.Objects)
        {
            if (obj?.Definition?.Name == definitionName)
            {
                return obj.Id;
            }
        }

        return Logic.Object.ObjectId.Invalid;
    }

    /// <summary>
    /// Fired when a <see cref="Render"/> completes, but before
    /// <see cref="Panel"/>'s <see cref="GamePanel.Framebuffer"/>
    /// is copied to <see cref="GraphicsDevice.SwapchainFramebuffer"/>.
    /// Useful for drawing additional overlays.
    /// </summary>
    public event EventHandler RenderCompleted;

    /// <summary>
    /// This is how fast we actually tick through updates.
    /// </summary>
    private float LogicUpdateInterval => GameEngine.MsPerLogicFrame / LogicUpdateScaleFactor;

    public float LogicUpdateScaleFactor { get; set; } = 1f;

    /// <inheritdoc/>
    public bool PresentationEffectsEnabled { get; set; } = true;

    /// <summary>
    /// The renderer-free logic stepper (A1-3). Owns the fixed-rate logic and scripting step
    /// previously embedded in <see cref="Update"/>.
    /// </summary>
    internal LogicStepper LogicStepper { get; }

    public void LoadSaveFile(FileSystemEntry entry)
    {
        SaveFile.Load(entry, this);
        SyncGeneratedBuildingVisibility();
        SyncGeneratedBuildingFootprints();
    }

    // Live events hide ranges as they happen; after a restore, visibility is rebuilt from the objects instead.
    internal void SyncGeneratedBuildingVisibility()
    {
        if (_generatedBuildingRenderer is { } renderer)
        {
            GeneratedBuildingVisibility.Synchronize(renderer, GameLogic.Objects);
        }
    }

    private void OnGeneratedBuildingSectionCollapsed(object sender, GeneratedBuildingSectionCollapsedEventArgs args)
    {
        _generatedBuildingRenderer?.HideSection(args.SourceId, args.SectionIndex);
    }

    private void OnGeneratedBuildingSectionDamageLevelChanged(object sender, GeneratedBuildingSectionDamageChangedEventArgs args)
    {
        _generatedBuildingRenderer?.SetSectionDamageLevel(args.SourceId, args.SectionIndex, args.Current);
    }

    private void OnGeneratedBuildingDestroyed(object sender, GeneratedBuildingDestroyedEventArgs args)
    {
        _generatedBuildingRenderer?.HideBuilding(args.SourceId);
    }

    // Covers buildings without a structure, which never raise BuildingDestroyed. A destroyed building releases its footprint.
    private void OnGeneratedBuildingLifecycleChanged(object sender, GameObjectLifecycleEventArgs args)
    {
        if (args.Reason == GameObjectLifecycleEventReason.Destroyed && args.GameObject.BodyModule is Panopticon.Logic.Object.GeneratedBuildingBody body)
        {
            _generatedBuildingRenderer?.HideBuilding(body.SourceId);
            ApplyGeneratedBuildingFootprintChanges(_generatedBuildingFootprints?.Release(body.SourceId) ?? []);
        }
    }

    // After a restore the live buildings are the saved ones; the footprint state is recomputed from them.
    internal void SyncGeneratedBuildingFootprints()
    {
        if (_generatedBuildingFootprints is null)
        {
            return;
        }

        var live = GameLogic.Objects
            .Where(obj => !obj.IsDestroyed && obj.BodyModule is Panopticon.Logic.Object.GeneratedBuildingBody)
            .Select(obj => ((Panopticon.Logic.Object.GeneratedBuildingBody)obj.BodyModule).SourceId)
            .ToArray();
        ApplyGeneratedBuildingFootprintChanges(_generatedBuildingFootprints.Synchronize(live));
    }

    // Writes changed cells to the navigation graph (incrementally) and to the terrain impassability feed.
    private void ApplyGeneratedBuildingFootprintChanges(IReadOnlyList<FootprintCellChange> changes)
    {
        if (changes.Count == 0 || Scene3D?.Navigation is not { } navigation)
        {
            return;
        }

        navigation.UpdateNodePassability(changes.Select(change => (change.X, change.Y, !change.Impassable)).ToArray());

        if (Scene3D.Terrain?.ImpassabilityOverride is { } feed)
        {
            foreach (var change in changes)
            {
                feed[change.X, change.Y] = change.Impassable;
            }
        }
    }

    public void LoadReplayFile(FileSystemEntry replayFileEntry)
    {
        var replayFile = ReplayFile.FromFileSystemEntry(replayFileEntry);

        var mapFilename = replayFile.Header.Metadata.MapFile.Replace("userdata", ContentManager.UserDataFileSystem?.RootDirectory);
        mapFilename = FileSystem.NormalizeFilePath(mapFilename);

        // The metadata path may or may not include the .map extension.
        if (!mapFilename.EndsWith(".map", StringComparison.OrdinalIgnoreCase))
            mapFilename += ".map";

        var pSettings = ParseReplayMetaToPlayerSettings(replayFile.Header.Metadata.Slots, replayFile.Header.Metadata.SD);

        StartSkirmishOrMultiPlayerGame(
            mapFilename,
            new ReplayConnection(replayFile),
            pSettings.ToArray(),
            replayFile.Header.Metadata.SD,
            isMultiPlayer: false); // TODO
    }

    private List<PlayerSetting> ParseReplayMetaToPlayerSettings(ReplaySlot[] slots, int seed)
    {
        // Seeded from the replay's recorded run seed so re-loading a replay re-rolls the same
        // factions for slots recorded as random (A2, WI-A2-03).
        var random = new Random(seed);

        // TODO: set the correct factions & colors
        var pSettings = new List<PlayerSetting>();

        var availableColors = new HashSet<MultiplayerColor>(AssetStore.MultiplayerColors);

        foreach (var slot in slots)
        {
            var colorIndex = (int)slot.Color;
            if (colorIndex >= 0 && colorIndex < AssetStore.MultiplayerColors.Count)
            {
                availableColors.Remove(AssetStore.MultiplayerColors.GetByIndex(colorIndex));
            }
        }

        foreach (var slot in slots)
        {
            var owner = PlayerOwner.Player;

            if (slot.SlotType == ReplaySlotType.Empty)
            {
                continue;
            }

            var factionIndex = slot.Faction;
            if (factionIndex == -1) // random
            {
                var maxFactionIndex = AssetStore.PlayerTemplates.Count;
                var minFactionIndex = 2; // 0 and 1 are civilian and observer

                var diff = maxFactionIndex - minFactionIndex;
                factionIndex = minFactionIndex + (random.Next() % diff);
            }

            var faction = AssetStore.PlayerTemplates.GetByIndex(factionIndex).Side;

            ColorRgb color;

            var colorIndex = (int)slot.Color;
            if (colorIndex >= 0 && colorIndex < AssetStore.MultiplayerColors.Count)
            {
                color = AssetStore.MultiplayerColors.GetByIndex(slot.Color).RgbColor;
            }
            else
            {
                var multiplayerColor = availableColors.First();
                color = multiplayerColor.RgbColor;
                availableColors.Remove(multiplayerColor);
            }

            if (slot.SlotType == ReplaySlotType.Computer)
            {
                switch (slot.ComputerDifficulty)
                {
                    case ReplaySlotDifficulty.Easy:
                        owner = PlayerOwner.EasyAi;
                        break;

                    case ReplaySlotDifficulty.Medium:
                        owner = PlayerOwner.MediumAi;
                        break;

                    case ReplaySlotDifficulty.Hard:
                        owner = PlayerOwner.HardAi;
                        break;
                }

            }

            pSettings.Add(new PlayerSetting(slot.StartPosition, faction, color, slot.Team, owner, slot.HumanName));
        }

        return pSettings;
    }

    private ReplaySlot[] BuildReplaySlotsFromSettings(PlayerSetting[] playerSettings)
    {
        var slots = new List<ReplaySlot>();
        foreach (var ps in playerSettings)
        {
            var colorIndex = (sbyte)AssetStore.MultiplayerColors
                .Select((c, i) => (c, i))
                .FirstOrDefault(pair => pair.c.RgbColor.R == ps.Color.R
                                     && pair.c.RgbColor.G == ps.Color.G
                                     && pair.c.RgbColor.B == ps.Color.B).i;

            var factionIndex = AssetStore.PlayerTemplates
                .Select((t, i) => (t, i))
                .FirstOrDefault(pair => pair.t.Side == ps.SideName).i;

            var startPos = ps.StartPosition ?? -1;

            switch (ps.Owner)
            {
                case PlayerOwner.Player:
                    slots.Add(ReplaySlot.CreateHuman(
                        string.IsNullOrEmpty(ps.Name) ? Environment.MachineName : ps.Name,
                        colorIndex, factionIndex, startPos, ps.Team));
                    break;
                case PlayerOwner.EasyAi:
                    slots.Add(ReplaySlot.CreateComputer(ReplaySlotDifficulty.Easy, colorIndex, factionIndex, startPos, ps.Team));
                    break;
                case PlayerOwner.MediumAi:
                    slots.Add(ReplaySlot.CreateComputer(ReplaySlotDifficulty.Medium, colorIndex, factionIndex, startPos, ps.Team));
                    break;
                case PlayerOwner.HardAi:
                    slots.Add(ReplaySlot.CreateComputer(ReplaySlotDifficulty.Hard, colorIndex, factionIndex, startPos, ps.Team));
                    break;
            }
        }

        return slots.ToArray();
    }

    /// <summary>
    /// Is the game running logic updates?
    /// Automatically starts and stops the map timer.
    /// </summary>
    public bool IsLogicRunning
    {
        get => _isLogicRunning;
        set
        {
            _isLogicRunning = value;
            LogicStepper?.CancelStepping();

            if (!_isLogicRunning)
            {
                _mapTimer.Pause();
            }
            else
            {
                _mapTimer.Continue();
            }
        }
    }

    private bool _isLogicRunning;

    // Measures time when IsLogicRunning == true.
    // Is reset when the map changes.
    private readonly DeltaTimer _mapTimer;

    /// <summary>
    /// Used for RenderDoc integration
    /// </summary>
    public static RenderDoc RenderDoc;

    /// <summary>
    /// The amount of time the game has been in this map while running logic updates.
    /// </summary>
    public TimeInterval MapTime { get; private set; }

    // Increments continuously.
    // Never stops, never resets.
    // Used for FPS calculations and rendering-related things that should advanced even when the game is paused.
    private readonly DeltaTimer _renderTimer;

    public TimeInterval CurrentGameTime => _renderTimer.CurrentGameTime;

    /// <summary>
    /// The amount of time the game has been rendering frames.
    /// </summary>
    public TimeInterval RenderTime { get; private set; }

    public TimeSpan CumulativeLogicUpdateError => LogicStepper.CumulativeLogicUpdateError;

    public IGameDefinition Definition { get; }
    public SageGame SageGame => Definition.Game;

    public Configuration Configuration { get; private set; }

    private readonly LoadedModelProviderSet _modelProviders = new();
    private bool _cleanupStarted;

    /// <summary>
    /// The session's content: rules host, provider catalog and separate map provider. Defaults to the host installation alone until UseContentResolution binds a resolved selection.
    /// </summary>
    public ContentResolution Content { get; private set; }

    /// <summary>The resolved references of the loaded map; owned until the next load, EndGame or Dispose.</summary>
#nullable enable
    internal ResolvedMapContent? MapContent { get; private set; }
#nullable restore

    public string UserDataLeafName => Definition.UserDataLeafName ?? AssetStore.GameData.Current.UserDataLeafName;

    public string UserDataFolder
    {
        get
        {
            if (Configuration.UserDataRootPath is not null)
            {
                return Configuration.UserDataRootPath;
            }

            return UserDataLeafName != null
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), UserDataLeafName)
                : null;
        }
    }

    public string UserAppDataFolder
    {
        get
        {
            if (Configuration.UserDataRootPath is not null)
            {
                return Configuration.UserDataRootPath;
            }

            return UserDataLeafName != null
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), UserDataLeafName)
                : null;
        }
    }

    public GamePanel Panel { get; }

    public Viewport Viewport { get; private set; }

    public Scene2D Scene2D { get; }

    private GeneratedBuildingRenderer _generatedBuildingRenderer;

    // Runtime mask state of generated building footprints; null when the map has no buildings or cannot attribute them.
    private GeneratedBuildingFootprints _generatedBuildingFootprints;

    // Test seam: records the live map path and game type that a direct LoadMap call does not, so save files can be written.
    internal void RecordLiveMapForTest(string mapPath, GameType gameType)
    {
        CurrentMapPath = mapPath;
        CurrentGameType = gameType;
        InGame = true;
    }

    // Test seam: the footprint state of the loaded map, or null.
    internal GeneratedBuildingFootprints GeneratedBuildingFootprintState => _generatedBuildingFootprints;

    private IScene3D _scene3D;
    public IScene3D Scene3D
    {
        get => _scene3D;
        set
        {
            foreach (var gameSystem in GameSystems)
            {
                gameSystem.OnSceneChanging();
            }

            RemoveAndDispose(ref _scene3D);
            _scene3D = AddDisposable(value);

            foreach (var gameSystem in GameSystems)
            {
                gameSystem.OnSceneChanged();
            }

            if (value != null)
            {
                PartitionCellManager.OnNewGame();
            }
        }
    }

    private NetworkMessageBuffer _networkMessageBuffer;
    public NetworkMessageBuffer NetworkMessageBuffer
    {
        get => _networkMessageBuffer;
        // TODO: Make this private again later.
        set
        {
            _networkMessageBuffer?.Dispose();
            _networkMessageBuffer = value;
        }
    }

    public Texture LauncherImage { get; }

    public GameOutcome CurrentOutcome => VictorySystem.CurrentOutcome;

    public event EventHandler MatchOutcomeDecided;

    public VictoryOptions VictoryOptions
    {
        get => _victoryOptions;
        set
        {
            _victoryOptions = value ?? VictoryOptions.Default;
            VictorySystem.ApplyOptions(_victoryOptions);
        }
    }

    private VictoryOptions _victoryOptions = VictoryOptions.Default;

    GameLogic IGame.GameLogic => GameLogic;
    internal GameLogic GameLogic { get; }

    private TimeSpan _aiDecisionSpan;

    void IGame.AddAiDecisionSpan(TimeSpan span) => _aiDecisionSpan += span;

    TimeSpan IGame.ConsumeAiDecisionSpan()
    {
        var span = _aiDecisionSpan;
        _aiDecisionSpan = TimeSpan.Zero;
        return span;
    }

    GameClient IGame.GameClient => GameClient;
    internal GameClient GameClient { get; }

    VictorySystem IGame.VictorySystem => VictorySystem;

    public PlayerManager PlayerManager { get; }

    public TeamFactory TeamFactory { get; }

    public PartitionCellManager PartitionCellManager { get; }

    public IGameEngine GameEngine => Scene3D.GameEngine;

    public Game(GameInstallation installation)
        : this(installation, null, new Configuration(), null)
    {
    }

    public Game(
        GameInstallation installation,
        GraphicsBackend? preferredBackend,
        Configuration config,
        GameWindow window,
        GraphicsSettings graphicsSettings = null)
    {
        using (GameTrace.TraceDurationEvent("Game()"))
        {
            Configuration = config;

            // Argument validation precedes every native/device resource creation below:
            // DisposableBase has no finalizer, so throwing later would leak the
            // GraphicsDevice and shader resources already registered with it.
            if (Configuration.UserDataRootPath is not null && !Directory.Exists(Configuration.UserDataRootPath))
            {
                throw new DirectoryNotFoundException(
                    $"Configuration.UserDataRootPath does not exist: {Configuration.UserDataRootPath}");
            }

            // Applied before graphics-resource construction: the shader-set store and its
            // pipelines are built from the settings once, so the initial preset must be known
            // here. Later swaps change only what the frame-boundary applier supports.
            if (graphicsSettings != null)
            {
                GraphicsSettings = graphicsSettings;
            }

            // TODO: This should probably be done in some dynamic way.
            // We can't change our backend at runtime though. See NeoDemo.cs
            if (Configuration.UseRenderDoc && RenderDoc == null)
            {
                RenderDoc.Load(out RenderDoc);
            }

            // TODO: Read game version from assembly metadata or .git folder
            // TODO: Set window icon.
            GraphicsDevice = AddDisposable(GraphicsDeviceUtility.CreateGraphicsDevice(preferredBackend, window));

            Panel = AddDisposable(new GamePanel(GraphicsDevice));

            InputMessageBuffer = new InputMessageBuffer();

            // TODO: Re-enable input logging when a cross-platform log path is configured.
            // _inputLoggerHandler = new InputLoggerMessageHandler();
            // InputMessageBuffer.Handlers.Add(_inputLoggerHandler);

            InputMessageBuffer.Handlers.Add(
                new CallbackMessageHandler(
                    HandlingPriority.Engine,
                    message =>
                    {
                        if (message.MessageType == InputMessageType.KeyDown && message.Value.Key == Key.F9)
                        {
                            ToggleLogicRunning();
                            return InputMessageResult.Handled;
                        }

                        if (!IsLogicRunning && message.MessageType == InputMessageType.KeyDown && message.Value.Key == Key.F10)
                        {
                            Step();
                            return InputMessageResult.Handled;
                        }

                        if (message.MessageType == InputMessageType.KeyDown && message.Value.Key == Key.Pause)
                        {
                            Restart?.Invoke();
                            return InputMessageResult.Handled;
                        }

                        return InputMessageResult.NotHandled;
                    }));

            Definition = installation.Game;
            _installation = installation;
            Content = ContentResolution.ForInstallation(installation);

            _fileSystem = AddDisposable(installation.CreateFileSystem());

            _mapTimer = AddDisposable(new DeltaTimer());
            _mapTimer.Start();

            _renderTimer = AddDisposable(new DeltaTimer());
            _renderTimer.Start();

            _wndCallbackResolver = new WndCallbackResolver();

            var standardGraphicsResources = AddDisposable(new StandardGraphicsResources(GraphicsDevice, GraphicsSettings));
            var shaderSetStore = AddDisposable(new ShaderSetStore(
                GraphicsDevice,
                RenderPipeline.CreateGameOutputDescription(GraphicsSettings),
                linearColourSpace: GraphicsSettings.ColourSpaceMode == ColourSpaceMode.Linear));
            var shaderResources = AddDisposable(new ShaderResourceManager(GraphicsDevice, standardGraphicsResources, shaderSetStore));
            GraphicsLoadContext = new GraphicsLoadContext(GraphicsDevice, standardGraphicsResources, shaderResources, shaderSetStore);
            GraphicsSettingsController = new GraphicsSettingsController(GraphicsDevice);

            var assetLoadStrategy = Definition.CreateAssetLoadStrategy();
            assetLoadStrategy.ColourSpace = GraphicsSettings.ColourSpaceMode;

            AssetStore = new AssetStore(
                SageGame,
                _fileSystem,
                LanguageUtility.ReadCurrentLanguage(Definition, _fileSystem),
                GraphicsDevice,
                GraphicsLoadContext.StandardGraphicsResources,
                GraphicsLoadContext.ShaderResources,
                shaderSetStore,
                assetLoadStrategy);
            AssetStore.RootUnitSource = Definition.UnitSource;

            // TODO
            AssetStore.PushScope();

            ContentManager = AddDisposable(new ContentManager(
                this,
                _fileSystem,
                GraphicsDevice,
                SageGame,
                installation.Path));

            // Create file system for user data folder and load user maps.
            // This has to be done after the ContentManager is initialized and
            // the GameData.ini file has been parsed because we don't know
            // the UserDataFolder before then. The root override itself is
            // validated at the top of the constructor.
            if (UserDataFolder is not null && Directory.Exists(UserDataFolder))
            {
                ContentManager.UserDataFileSystem = AddDisposable(new DiskFileSystem(UserDataFolder));
            }

            // An explicit user-data root replaces both operating-system locations, so
            // app-data routing applies only to the OS-derived configuration.
            var usesOsUserDataFolders = Configuration.UserDataRootPath is null;
            if (usesOsUserDataFolders && SageGame >= SageGame.Bfme && UserAppDataFolder is not null && Directory.Exists(UserAppDataFolder))
            {
                ContentManager.UserDataFileSystem = AddDisposable(new DiskFileSystem(UserAppDataFolder));
            }

            // TODO
            //if (SageGame >= SageGame.Cnc3 && UserAppDataFolder is not null && Directory.Exists(UserAppDataFolder))
            //{
            //    var userDataFileSystem = ContentManager.UserDataFileSystem ?? AddDisposable(new DiskFileSystem(UserAppDataFolder));

            //    ContentManager.UserDataFileSystem = AddDisposable(new CompositeFileSystem(
            //        userDataFileSystem,
            //        new VirtualFileSystem(
            //            @"data\\maps\\internal",
            //            new DiskFileSystem(UserAppDataFolder))));
            //}
            if (ContentManager.UserDataFileSystem is not null)
            {
                new UserMapCache(ContentManager).Initialize(AssetStore);
            }

            GameSystems = new List<GameSystem>();

            Audio = AddDisposable(new AudioSystem(this));

            Graphics = AddDisposable(new GraphicsSystem(this));

            Scripting = AddDisposable(new ScriptingSystem(this));

            Lua = AddDisposable(new LuaScriptEngine(this));

            Scene2D = new Scene2D(this);

            Selection = AddDisposable(new SelectionSystem(this));

            OrderGenerator = AddDisposable(new OrderGeneratorSystem(this));

            VictorySystem = AddDisposable(new VictorySystem(this));
            VictorySystem.OutcomeDecided += (_, _) => MatchOutcomeDecided?.Invoke(this, EventArgs.Empty);

            Panel.ClientSizeChanged += OnPanelSizeChanged;
            Panel.EnsureFrame(window?.DrawableBounds ?? new Mathematics.Rectangle(0, 0, 1, 1)); // fallback set for sav2json tool

            GameSystems.ForEach(gs => gs.Initialize());

            Cursors = AddDisposable(new CursorManager(AssetStore, ContentManager, window, GraphicsSettings));
            Cursors.SetCursor(Panopticon.Logic.OrderGenerators.Cursors.PointerForPolicy(GraphicsSettings.CursorPolicy), CurrentGameTime);

            LauncherImage = LoadLauncherImage();

            _mapTimer.Reset();

            LobbyManager = new LobbyManager(this);

            LogicStepper = new LogicStepper(this);

            IsRunning = true;
            IsLogicRunning = true;

            GameLogic = AddDisposable(new GameLogic(this));
            GameLogic.GeneratedBuildingIntegrity.SectionCollapsed += OnGeneratedBuildingSectionCollapsed;
            GameLogic.GeneratedBuildingIntegrity.BuildingDestroyed += OnGeneratedBuildingDestroyed;
            GameLogic.GeneratedBuildingIntegrity.SectionDamageLevelChanged += OnGeneratedBuildingSectionDamageLevelChanged;
            GameLogic.ObjectLifecycleChanged += OnGeneratedBuildingLifecycleChanged;

            GameClient = AddDisposable(new GameClient(this));

            PlayerManager = new PlayerManager(this);

            TeamFactory = new TeamFactory(this);

            PartitionCellManager = new PartitionCellManager(this);
        }
    }

    private void OnPanelSizeChanged(object sender, EventArgs e)
    {
        var newSize = Panel.ClientBounds.Size;

        Viewport = new Viewport(
            0,
            0,
            newSize.Width,
            newSize.Height,
            0,
            1);

        Scene2D.WndWindowManager.OnViewportSizeChanged(newSize);
        Scene2D.AptWindowManager.OnViewportSizeChanged(newSize);

        Scene3D?.Camera.OnViewportSizeChanged();
    }

    public void ShowMainMenu()
    {
        if (_pendingReplaySave.HasValue && NetworkMessageBuffer != null)
        {
            NetworkMessageBuffer.SaveReplay(_pendingReplaySave.Value.outputPath, _pendingReplaySave.Value.header);
            _pendingReplaySave = null;
        }

        var useShellMap = Configuration.LoadShellMap && !string.IsNullOrEmpty(AssetStore.GameData.Current?.ShellMapName);
        if (useShellMap)
        {
            var shellMapName = AssetStore.GameData.Current.ShellMapName;
            LoadMap(shellMapName, null, GameType.SinglePlayer);
            Scripting.Active = true;
        }

        // TODO: MainMenu should never be null.
        if (Definition.MainMenu != null)
        {
            Definition.MainMenu.AddToScene(this, Scene2D, useShellMap);
        }
    }

    internal static Func<FileSystemEntry, MapFile, IMapReader> MapReaderFactory { get; set; } =
        (entry, mapFile) => mapFile is not null
            ? new LegacyMapReader(mapFile, entry?.FilePath)
            : new PackageReader(entry?.FilePath ?? string.Empty);

    /// <summary>
    /// Resolves every reference of the map at this boundary before sides and scene are built. A strict load (independent map or engine host) throws MapImportException with map, source and key; any other load logs its diagnostics. The game owns the resolved content until the next load, EndGame or Dispose.
    /// With an independent map provider bound, only maps the provider has, and packages addressed on disk by path or by a path inside the source, take it as their source.
    /// </summary>
    internal void LoadMap(
        string mapPath,
        PlayerSetting[] playerSettings,
        GameType gameType)
    {
        var rulesHost = Content.RulesHostProvider!;
        var mapProvider = Content.MapProvider;
        var providerIsIndependent = ResolvedMapContent.IsIndependentMap(rulesHost, Content.Catalog, mapProvider);

        // An independent map provider claims the maps it has, packages addressed on disk by path, and
        // packages named by a path inside it, whose source it then is. A relative name whose resolution
        // leaves the source root is not claimed; it may still resolve as an on-disk or host path.
        // Anything the host's own file systems answer (the shell map, an installed map) stays
        // host-resident, exactly as when no provider is bound.
        FileSystemEntry entryFromProvider = providerIsIndependent
            ? MapProviderEntry(MapProviderFileSystem(mapProvider!), mapPath)
            : null;
        var entry = entryFromProvider ?? ContentManager.GetMapEntry(mapPath);

        if (IsArchiveAddressedPackage(mapPath, entry))
        {
            throw new MapImportException(
            [
                new MapInterchangeDiagnostic(
                    MapInterchangeDiagnostic.UnsupportedAddressing,
                    $"Package addressing through archive container for '{mapPath}' is unsupported; packages must be loose directories."),
            ]);
        }

        var isPackage = IsDirectoryPackage(mapPath, entry, out var packageDirectory);
        var independent = entryFromProvider is not null || (providerIsIndependent && isPackage);
        var strict = ResolvedMapContent.IsStrictLoad(rulesHost, Content.Catalog, independent ? mapProvider : null);

        MapFile mapFile;
        MapInterchange model;
        ValidatedMapInterchange validatedModel;
        MapObject[] mapObjects;
        bool[,] maskFeed;
        bool useMaskFeed;
        string effectivePath;

        if (!isPackage)
        {
            if (providerIsIndependent && entry is null)
            {
                throw new MapImportException(
                [
                    new MapInterchangeDiagnostic(
                        MapPackageChunkDiagnostic.FileMissing,
                        $"Map '{mapPath}' does not exist in map source '{mapProvider!.Provider.Source.Id}' or on disk."),
                ]);
            }

            mapFile = MapFile.FromFileSystemEntry(entry!);
            model = MapReaderFactory(entry!, mapFile).Read();
            validatedModel = ValidatedMapInterchange.Create(model);
            var heightMapData = RuntimeBridge.MaterializeHeightMapData(validatedModel);
            mapObjects = RuntimeBridge.MaterializeMapObjects(validatedModel);
            useMaskFeed = RuntimeBridge.TryGetMaskFeed(validatedModel, out maskFeed);
            mapFile.HeightMapData = heightMapData;
            effectivePath = entry!.FilePath;
        }
        else
        {
            // The reader always receives the resolved package directory: a provider entry carries a
            // path relative to the source root, which the factory would probe against the working
            // directory and append the manifest name to a second time.
            var packageEntry = new FileSystemEntry(
                new DiskFileSystem(packageDirectory),
                packageDirectory,
                0,
                () => throw new NotSupportedException("A directory package is not a single file stream."));

            var reader = MapReaderFactory(packageEntry, null!);
            if (reader is LegacyMapReader)
            {
                reader = new PackageReader(packageDirectory);
            }

            model = reader.Read();
            validatedModel = ValidatedMapInterchange.Create(model);
            mapFile = MapFile.FromInterchange(validatedModel, synthesizeSkirmishDefaults: !strict);
            mapObjects = RuntimeBridge.MaterializeMapObjects(validatedModel);
            useMaskFeed = RuntimeBridge.TryGetMaskFeed(validatedModel, out maskFeed);
            effectivePath = packageDirectory;
        }

        RemoveAndDispose(ref _generatedBuildingRenderer);

        var mapContent = ResolvedMapContent.Resolve(
            mapPath,
            validatedModel,
            mapObjects,
            mapFile,
            rulesHost,
            Content.Catalog,
            AssetStore,
            _fileSystem,
            independent ? mapProvider : null,
            independent ? MapProviderFileSystem(mapProvider!) : null);

        try
        {
            mapContent.ThrowIfRequiredReferencesMissing();
            if (mapContent.IsStrict && playerSettings is not null)
            {
                var declaredFactions = mapFile.SidesList?.Players.Select(player => player.Faction).ToArray() ?? [];
                var missingPlayer = playerSettings
                    .Where(setting => !declaredFactions.Any(faction =>
                        faction == setting.SideName ||
                        faction == "Faction" + setting.SideName))
                    .Select(setting => (PlayerSetting?)setting)
                    .FirstOrDefault();
                if (missingPlayer.HasValue)
                {
                    var setting = missingPlayer.Value;
                    var diagnostic = new MapInterchangeDiagnostic(
                        "player",
                        $"Map '{mapPath}' from source '{mapContent.MapSource.Id}' does not declare faction '{setting.SideName}'. Available factions: {string.Join(", ", declaredFactions)}.");
                    throw new MapImportException(
                        [diagnostic],
                        $"Map '{mapPath}' has references that did not resolve; no map content was published.");
                }
            }

            foreach (var diagnostic in mapContent.Diagnostics)
            {
                Logger.Warn(diagnostic.ToString());
            }

            foreach (var note in mapContent.Notes)
            {
                Logger.Info(note.ToString());
            }

            SidesListUtility.SetupGameSides(
                this,
                mapFile,
                playerSettings,
                gameType,
                mapContent.AllowsImplicitSkirmishScripts,
                out var mapPlayers,
                out var mapTeams,
                out var mapScriptLists);

            TerrainLogic.SetHeightMapData(mapFile.HeightMapData);

            new Scene3D(
                this,
                mapFile,
                effectivePath,
                mapContent,
                mapPlayers,
                mapTeams,
                mapScriptLists,
                gameType,
                playerSettings,
                mapObjects,
                useMaskFeed ? maskFeed : null,
                model.Layout.GeospatialTransform is not null);

            _generatedBuildingFootprints = null;
            if (model.Buildings is { } objectLayer && objectLayer.Buildings.Count > 0)
            {
                // Scene3D resets GameLogic and destroys prior objects, so attach after those stale events.
                _generatedBuildingRenderer = AddDisposable(new GeneratedBuildingRenderer(GraphicsLoadContext, objectLayer));
                _generatedBuildingRenderer.Attach(Graphics.RenderPipeline);
                GeneratedBuildingObjects.Materialize(this, objectLayer);
                _generatedBuildingFootprints = GeneratedBuildingFootprints.TryCreate(model, objectLayer.Buildings);
            }
        }
        catch
        {
            mapContent.Dispose();
            RemoveAndDispose(ref _generatedBuildingRenderer);
            throw;
        }

        MapContent?.Dispose();
        MapContent = mapContent;
    }

    private FileSystem MapProviderFileSystem(ContentProviderDiscovery mapProvider)
    {
        _mapProviderFileSystem ??= AddDisposable(mapProvider.Installation?.CreateFileSystem()
            ?? new DiskFileSystem(mapProvider.Path ?? throw new InvalidOperationException($"Map provider '{mapProvider.Provider.Source.Id}' is available without an installation path.")));
        return _mapProviderFileSystem;
    }

    // These helpers use nullable entry parameters; scope the annotations to these members
    // so the legacy file's disabled annotations context stays unchanged.
#nullable enable

    private static bool IsArchiveAddressedPackage(string mapPath, FileSystemEntry? entry)
    {
        if (entry != null && entry.FileSystem is not DiskFileSystem)
        {
            if (entry.FilePath.EndsWith(MapPackageFormat.ManifestFileName, StringComparison.OrdinalIgnoreCase) ||
                entry.FilePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (mapPath.Contains(".big", StringComparison.OrdinalIgnoreCase) &&
            (mapPath.EndsWith(MapPackageFormat.ManifestFileName, StringComparison.OrdinalIgnoreCase) ||
             mapPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
             mapPath.Contains("/package", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return false;
    }

    private static bool IsDirectoryPackage(string mapPath, FileSystemEntry? entry, out string packageDirectory)
    {
        // The entry answers first: it already encodes provider-before-host precedence, and a name the
        // source holds must not be shadowed by a same-named path under the working directory.
        if (entry != null && entry.FileSystem is DiskFileSystem diskFs)
        {
            var fullPath = Path.Combine(diskFs.RootDirectory, entry.FilePath);
            if (Directory.Exists(fullPath) && File.Exists(Path.Combine(fullPath, MapPackageFormat.ManifestFileName)))
            {
                packageDirectory = fullPath;
                return true;
            }

            if (File.Exists(fullPath) &&
                Path.GetFileName(fullPath).Equals(MapPackageFormat.ManifestFileName, StringComparison.OrdinalIgnoreCase))
            {
                packageDirectory = Path.GetDirectoryName(fullPath) ?? fullPath;
                return true;
            }
        }

        if (Directory.Exists(mapPath))
        {
            var manifest = Path.Combine(mapPath, MapPackageFormat.ManifestFileName);
            if (File.Exists(manifest))
            {
                packageDirectory = Path.GetFullPath(mapPath);
                return true;
            }
        }

        if (File.Exists(mapPath) &&
            Path.GetFileName(mapPath).Equals(MapPackageFormat.ManifestFileName, StringComparison.OrdinalIgnoreCase))
        {
            packageDirectory = Path.GetDirectoryName(Path.GetFullPath(mapPath)) ?? mapPath;
            return true;
        }

        packageDirectory = string.Empty;
        return false;
    }

    /// <summary>
    /// Checks whether the specified map path identifies a directory package.
    /// </summary>
    /// <param name="mapPath">The path to validate.</param>
    /// <returns><see langword="true"/> if the path is a valid directory package; otherwise, <see langword="false"/>.</returns>
    public static bool IsDirectoryPackagePath(string? mapPath)
    {
        return !string.IsNullOrEmpty(mapPath) && IsDirectoryPackage(mapPath, null, out _);
    }

    /// <summary>
    /// Checks whether the specified map path identifies a directory package.
    /// </summary>
    /// <param name="mapPath">The path to validate.</param>
    /// <param name="entry">Optional file system entry associated with the map path.</param>
    /// <returns><see langword="true"/> if the path is a valid directory package; otherwise, <see langword="false"/>.</returns>
    public static bool IsDirectoryPackagePath(string? mapPath, FileSystemEntry? entry)
    {
        return !string.IsNullOrEmpty(mapPath) && IsDirectoryPackage(mapPath, entry, out _);
    }

    // The provider claims a file its own root answers, probing <path>/manifest.json for a package named
    // by its directory, which GetFile cannot answer because a directory is not a file. A relative path
    // whose resolution leaves the root is not claimed: it may still resolve as an on-disk or host path.
    private static FileSystemEntry? MapProviderEntry(FileSystem fileSystem, string mapPath)
    {
        var entry = fileSystem.GetFile(mapPath) ??
            fileSystem.GetFile(Path.Combine(mapPath, MapPackageFormat.ManifestFileName));
        if (entry is null)
        {
            return null;
        }

        if (!Path.IsPathRooted(mapPath) && entry.FileSystem is DiskFileSystem disk)
        {
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(disk.RootDirectory));
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(disk.RootDirectory, entry.FilePath)));
            if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                return null;
            }
        }

        return entry;
    }

#nullable restore

    public Window LoadWindow(string wndFileName)
    {
        var entry = ContentManager.FileSystem.GetFile(Path.Combine("Window", wndFileName));
        if (entry == null)
        {
            throw new Exception($"Window file {wndFileName} was not found.");
        }

        var wndFile = WndFile.FromFileSystemEntry(entry, AssetStore);
        return new Window(wndFile, this, _wndCallbackResolver);
    }

    public AptWindow LoadAptWindow(string aptFileName)
    {
        var entry = ContentManager.FileSystem.GetFile(aptFileName);
        var aptFile = AptFile.FromFileSystemEntry(entry);
        return new AptWindow(this, ContentManager, aptFile);
    }

    // The engine's own camera waypoint name, as UserMapCache reads it.
    private const string InitialCameraWaypointName = "InitialCameraPosition";

    private void LookAtStart(Vector3 position)
    {
        Scene3D.TacticalView.LookAt(position);
        Scene3D.TacticalView.InitHeightForMap();
        Scene3D.TacticalView.SetAngleAndPitchToDefault();
        Scene3D.TacticalView.SetZoomToDefault();
    }

    // TODO(Port): GameLogic::startNewGame in GameLogic.cpp
    private void StartGame(
        string mapFileName,
        IConnection connection,
        PlayerSetting[] playerSettings,
        GameType gameType,
        int seed)
    {
        Audio.StopCurrentMusicTrack();
        InGame = true;

        // TODO: Loading screen.
        while (Scene2D.WndWindowManager.OpenWindowCount > 0)
        {
            Scene2D.WndWindowManager.PopWindow();
        }

        while (Scene2D.AptWindowManager.OpenWindowCount > 0)
        {
            Scene2D.AptWindowManager.PopWindow();
        }

        LoadMap(mapFileName, playerSettings, gameType);

        if (Scene3D == null)
        {
            throw new Exception($"Failed to load Scene3D \"{mapFileName}\"");
        }

        CurrentMapPath = mapFileName;
        CurrentGameType = gameType;

        // The run seed determines the simulation's random stream (A2, deep dive
        // a2-reproducibility §2.1). Replay loads pass the seed recorded in the replay metadata.
        var runSeed = unchecked((uint)seed);
        GameLogic.Random.Initialize(runSeed);
        GameClient.Random.Initialize(runSeed);
        var implicitStartingBuildings = MapContent?.AllowsImplicitStartingBuildings == true;

        if (gameType != GameType.SinglePlayer && !Configuration.SkipStartingBuildings && implicitStartingBuildings)
        {
            var cameraSet = false;
            for (var i = 0; i < playerSettings.Length; i++)
            {
                var playerSetting = playerSettings[i];
                var player = Scene3D.Players[i + 2];
                var startingBuilding = Scene3D.CreateSkirmishPlayerStartingBuilding(playerSetting, player);

                if (player.IsHuman && !cameraSet)
                {
                    cameraSet = true;
                    Scene3D.TacticalView.LookAt(startingBuilding.Transform.Translation);
                    Scene3D.TacticalView.InitHeightForMap();
                    Scene3D.TacticalView.SetAngleAndPitchToDefault();
                    Scene3D.TacticalView.SetZoomToDefault();
                }
            }
        }
        else if (gameType != GameType.SinglePlayer)
        {
            // A map that may add no implicit starting buildings takes its camera from its own waypoints.
            var humanIndex = Array.FindIndex(playerSettings, setting => setting.Owner == PlayerOwner.Player);

            if (humanIndex >= 0 && Scene3D.Waypoints.TryGetPlayerStart(playerSettings[humanIndex].StartPosition ?? 1, out var start))
            {
                LookAtStart(start.Position);
            }
        }

        if (gameType == GameType.SinglePlayer && !implicitStartingBuildings
            && Scene3D.Waypoints.TryGetByName(InitialCameraWaypointName, out var initialCamera))
        {
            LookAtStart(initialCamera.Position);
        }

        Scene3D.FrustumCulling = true;

        NetworkMessageBuffer = new NetworkMessageBuffer(this, connection);

        if (!string.IsNullOrEmpty(Configuration.SaveReplayFile) && gameType != GameType.SinglePlayer)
        {
            var replaySlots = BuildReplaySlotsFromSettings(playerSettings);
            var metadata = ReplayMetadata.Create(
                mapFileName,
                mapCrc: 0,
                mapSize: 0,
                seed,
                startingCredits: 0,
                replaySlots);
            var header = ReplayHeader.Create(metadata);
            var replayDir = Path.Combine(UserDataFolder ?? string.Empty, "Replays");
            var outputPath = Path.Combine(replayDir, Configuration.SaveReplayFile);
            _pendingReplaySave = (outputPath, header);
        }

        // Spectators (WI-M5-09) get no control bar: the observer side has none authored, and a
        // spectated battle shows no command UI by design. The bar is host UI: a definition without one,
        // or a local player whose side the host itself does not define, runs without it.
        if (Definition.ControlBar is { } controlBar
            && Scene3D.LocalPlayer.Side != "FactionObserver"
            && (MapContent?.IsHostPlayerTemplate(Scene3D.LocalPlayer.Template) ?? true))
        {
            Scene2D.ControlBar = controlBar.Create(Scene3D.LocalPlayer.Side, this);
            Scene2D.ControlBar.AddToScene(Scene2D);
        }

        if (Definition.CommandListOverlay != null)
        {
            Scene2D.UnitOverlay = Definition.CommandListOverlay.Create(this);
        }

        // Reset everything, and run the first update on the first frame.
        _mapTimer.Reset();
        LogicStepper.Reset();

        // Scripts should be enabled in all games, even replays
        Scripting.Active = true;
    }

    public void StartCampaign(string side)
    {
        // TODO: Difficulty

        var campaign = AssetStore.CampaignTemplates.GetByName(side);
        var firstMission = campaign.Missions[campaign.FirstMission];

        StartSinglePlayerGame(firstMission.Map);
    }

    public void StartCampaign(string campaignName, string missionName)
    {
        var campaign = AssetStore.CampaignTemplates.GetByName(campaignName);
        var mission = campaign.Missions[missionName];

        StartSinglePlayerGame(mission.Map);
    }

    public void StartSkirmishOrMultiPlayerGame(
        string mapFileName,
        IConnection connection,
        PlayerSetting[] playerSettings,
        int seed,
        bool isMultiPlayer)
    {
        StartGame(
            mapFileName,
            connection,
            playerSettings,
            isMultiPlayer ? GameType.MultiPlayer : GameType.Skirmish,
            seed);
    }

    public void StartSinglePlayerGame(string mapFileName)
    {
        StartSinglePlayerGame(mapFileName, Environment.TickCount);
    }

    public void StartSinglePlayerGame(string mapFileName, int seed)
    {
        StartGame(
            mapFileName,
            new EchoConnection(),
            null,
            GameType.SinglePlayer,
            seed);
    }

    public void EndGame()
    {
        // TODO: there's a huge memory leak somewhere here...
        // Hopefully it will be fixed when we refactor ContentManager.

        Audio.StopCurrentMusicTrack();

        Scene3D.Dispose();
        Scene3D = null;
        MapContent?.Dispose();
        MapContent = null;
        RemoveAndDispose(ref _generatedBuildingRenderer);

        NetworkMessageBuffer.Dispose();
        NetworkMessageBuffer = null;

        while (Scene2D.WndWindowManager.OpenWindowCount > 0)
        {
            Scene2D.WndWindowManager.PopWindow();
        }
        while (Scene2D.AptWindowManager.OpenWindowCount > 0)
        {
            Scene2D.AptWindowManager.PopWindow();
        }

        InGame = false;
        CurrentMapPath = null;

        ShowMainMenu();
    }

    public void StartRun()
    {
        var totalGameTime = MapTime.TotalTime;
        LogicStepper.StartRun(totalGameTime);
    }

    /// <summary>
    /// Opens model providers by source id through the loader registry. Providers whose definition is
    /// this game's definition or its base chain are already loaded by the rules host and are skipped.
    /// All-or-nothing: a provider without a loader, or any failing load, leaves nothing opened by this
    /// call. Loading an already-loaded source returns the open instance. Disposing the game disposes them.
    /// </summary>
    public IReadOnlyList<LoadedModelProvider> LoadModelProviders(IReadOnlyList<ContentProviderDiscovery> providers)
    {
        return _modelProviders.Load(this, providers, ModelProviderLoaderRegistry.Default);
    }

    /// <summary>
    /// Binds the session's content resolution. Call after construction and before the first map load. The resolution must have succeeded and its rules host must be this game's installation.
    /// </summary>
    public void UseContentResolution(ContentResolution resolution)
    {
        ArgumentNullException.ThrowIfNull(resolution);

        if (!resolution.Succeeded)
        {
            throw new ArgumentException("The content resolution failed; a session needs a resolved rules host.", nameof(resolution));
        }

        if (MapContent is not null)
        {
            throw new InvalidOperationException("The session's content cannot change while a map is loaded.");
        }

        if (resolution.RulesHostInstallation is not { } host || !IsThisInstallation(host))
        {
            throw new ArgumentException("The resolution's rules host is not this game's installation.", nameof(resolution));
        }

        Content = resolution;
        _mapProviderFileSystem = null;
    }

    private bool IsThisInstallation(GameInstallation host)
    {
        return ReferenceEquals(host, _installation)
            || (ReferenceEquals(host.Game, _installation.Game) && string.Equals(host.Path, _installation.Path, StringComparison.OrdinalIgnoreCase));
    }

    public void Update(IEnumerable<InputMessage> messages)
    {
        // Update timers, input and UI state
        LocalLogicTick(messages);

        var totalGameTime = MapTime.TotalTime;

        LogicStepper.AdvanceLogic(totalGameTime);
    }

    private void LocalLogicTick(IEnumerable<InputMessage> messages)
    {
        _mapTimer.Update();
        MapTime = _mapTimer.CurrentGameTime;

        _renderTimer.Update();
        RenderTime = _renderTimer.CurrentGameTime;

        InputMessageBuffer.PumpEvents(messages, RenderTime);

        // Prevent virtual Update() call when the game has already started, it's only needed in the menu
        if (SkirmishManager != null && SkirmishManager.Settings.Status != SkirmishGameStatus.Started)
        {
            SkirmishManager?.Update();

            // TODO: This is a hack just to get MapTime correct immediately after we start a game.
            _mapTimer.Update();
            MapTime = _mapTimer.CurrentGameTime;
        }

        // How close are we to the next logic frame?
        var tickT = (float)(1.0 - TimeSpanUtility.Max(LogicStepper.NextLogicUpdate - MapTime.TotalTime, TimeSpan.Zero)
                                 .TotalMilliseconds / LogicUpdateInterval);

        // We pass RenderTime to Scene2D so that the UI remains responsive even when the game is paused.
        Scene2D.LocalLogicTick(RenderTime, Scene3D?.LocalPlayer);

        // Same idea for the camera: while logic is paused the map timer is frozen, so input-driven
        // camera motion (keyboard scroll, zoom settle) is driven by render time instead.
        Scene3D?.LocalLogicTick(MapTime, tickT, IsLogicRunning ? null : RenderTime);

        Audio.Update(Scene3D?.Camera);
        Cursors.Update(RenderTime);

        Updating?.Invoke(this, new GameUpdatingEventArgs(RenderTime));
    }

    private void ToggleLogicRunning()
    {
        IsLogicRunning = !IsLogicRunning;
    }

    public void Step()
    {
        LogicStepper.StepOnce();
    }

    /// <summary>
    /// Switches the map timer to fixed-timestep mode, advancing exactly one logic frame per
    /// <see cref="Update"/> call regardless of wall-clock time. Used by deterministic headless
    /// measurement (the Unit Validation Ground) so logic-frame counts are reproducible across
    /// machines and runs. See deep dive P9 §2.9.
    /// </summary>
    internal void EnableFixedLogicTimestep()
    {
        _mapTimer.FixedDelta = TimeSpan.FromMilliseconds(GameEngine.MsPerLogicFrame);
    }

    /// <summary>
    /// Switches the render timer to fixed-timestep mode, advancing exactly one render frame per
    /// <see cref="Update"/> call regardless of wall-clock time. Used by the visual regression
    /// harness so presentation-side animation (water, shaders, cursors) advances identically
    /// across runs on the same host.
    /// </summary>
    internal void EnableFixedRenderTimestep()
    {
        _renderTimer.FixedDelta = TimeSpan.FromSeconds(GameEngine.MsPerLogicFrame / 1000.0);
    }

    public void Render()
    {
        ApplyGraphicsSettingsIfChanged();

        Graphics.Draw(RenderTime);
        RenderCompleted?.Invoke(this, EventArgs.Empty);
    }

    private void ApplyGraphicsSettingsIfChanged()
    {
        if (ReferenceEquals(_appliedGraphicsSettings, GraphicsSettings))
        {
            return;
        }

        _appliedGraphicsSettings = GraphicsSettings;

        // Pipelines were built once with the construction-time sample count; report it as the
        // session ceiling so a later preset swap never claims an unsupportable effective count.
        var sessionSampleCount = GraphicsSettingsController.FromTextureSampleCount(
            GraphicsLoadContext.ShaderSetStore.OutputDescription.SampleCount);
        GraphicsSettingsController.Apply(GraphicsSettings, sessionSampleCount,
            GraphicsLoadContext.StandardGraphicsResources.Settings.PrefilteredTerrainTextures);
        Scene3D?.Shadows.ApplyTier(GraphicsSettings.ShadowTier);
        Graphics?.RenderPipeline?.ApplySamplerSettings(GraphicsSettingsController.Effective);
        Cursors?.ApplyGraphicsSettings(GraphicsSettingsController.Effective, RenderTime);
    }

    protected override void Dispose(bool disposeManagedResources)
    {
        if (_cleanupStarted)
        {
            return;
        }

        // Idle is confirmed before anything is destroyed: destroying resources of an in-flight frame is undefined,
        // and NVIDIA reports VK_ERROR_DEVICE_LOST. An unconfirmed wait throws here, leaving cleanup retriable.
        Exception idleFailure = GraphicsDevice?.WaitForIdleBeforeCleanup();
        _cleanupStarted = true;
        try
        {
            try
            {
                MapContent?.Dispose();
                MapContent = null;
                _modelProviders.Dispose();
                base.Dispose(disposeManagedResources);
            }
            finally
            {
                if (_inputLoggerHandler != null)
                {
                    _inputLoggerHandler.Dispose();
                    _inputLoggerHandler = null;
                }

                if (UPnP.Status == UPnPStatus.PortsForwarded)
                {
                    UPnP.RemovePortForwardingAsync().Wait();
                }

                GC.Collect();
            }
        }
        catch (Exception cleanupFailure) when (idleFailure != null)
        {
            throw new AggregateException(idleFailure, cleanupFailure);
        }

        if (idleFailure != null)
        {
            throw idleFailure;
        }
    }

    private Texture LoadLauncherImage()
    {
        var launcherImagePath = Definition.LauncherImagePath;
        if (launcherImagePath != null)
        {
            var prefixLang = Definition.LauncherImagePrefixLang;
            if (prefixLang)
            {
                launcherImagePath = ContentManager.Language + launcherImagePath;
            }

            var launcherImageEntry = _fileSystem.GetFile(launcherImagePath);
            if (launcherImageEntry != null)
            {
                return AddDisposable(new ImageSharpTexture(launcherImageEntry.Open()).CreateDeviceTexture(
                    GraphicsDevice, GraphicsDevice.ResourceFactory));
            }
        }

        return null;
    }

    // TODO: Move these to somewhere more suitable.
    public Vector2 GetTopLeftUV()
    {
        return GraphicsDevice.IsUvOriginTopLeft ?
            new Vector2(0, 0) :
            new Vector2(0, 1);
    }

    public Vector2 GetBottomRightUV()
    {
        return GraphicsDevice.IsUvOriginTopLeft ?
            new Vector2(1, 1) :
            new Vector2(1, 0);
    }

    // TODO: Move this to somewhere better.
    public IEnumerable<PlayerTemplate> GetPlayableSides() => AssetStore.PlayerTemplates.Where(x => x.PlayableSide);

    // TODO: Remove this.
    public MappedImage GetMappedImage(string name) => AssetStore.MappedImages.GetByName(name);

    public void Exit()
    {
        // TODO: Ensure we've cleaned up all resources.
        IsRunning = false;
    }
}

internal enum GameType
{
    SinglePlayer = 0,
    MultiPlayer = 1,
    Skirmish = 2,
}

public sealed class GameUpdatingEventArgs : EventArgs
{
    public TimeInterval GameTime { get; }

    public GameUpdatingEventArgs(TimeInterval gameTime)
    {
        GameTime = gameTime;
    }
}
