using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Panopticon.Audio;
using Panopticon.Client;
using Panopticon.Content;
using Panopticon.Data.Sav;
using Panopticon.Graphics;
using Panopticon.Gui;
using Panopticon.Gui.Apt;
using Panopticon.Gui.Wnd.Controls;
using Panopticon.Input;
using Panopticon.Input.Cursors;
using Panopticon.IO;
using Panopticon.Logic;
using Panopticon.Logic.Orders;
using Panopticon.Mods.BuiltIn;
using Panopticon.Network;
using Panopticon.Scripting;
using Panopticon.Terrain;
using Veldrid;

namespace Panopticon.Tests;

public abstract class MockedGameTest : IDisposable
{
    private protected TestGame Generals { get; } = new(SageGame.CncGenerals);
    private protected TestGame ZeroHour { get; } = new(SageGame.CncGeneralsZeroHour);

    public void Dispose()
    {
        GC.SuppressFinalize(this);
    }

    internal class TestGame : IGame
    {
        public IGameDefinition Definition { get; }
        public SageGame SageGame { get; }
        public Configuration Configuration { get; private set; }
        public GameOutcome CurrentOutcome => VictorySystem.CurrentOutcome;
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
        public string UserDataLeafName { get; }
        public string UserDataFolder { get; }
        public string UserAppDataFolder { get; }
        public GamePanel Panel { get; }
        public Viewport Viewport { get; }
        public CursorManager Cursors { get; }
        public GraphicsLoadContext GraphicsLoadContext { get; }
        public AssetStore AssetStore { get; }
        public ContentManager ContentManager { get; }
        public GraphicsDevice GraphicsDevice { get; }
        public InputMessageBuffer InputMessageBuffer { get; }
        public SkirmishManager SkirmishManager { get; set; }
        public LobbyManager LobbyManager { get; }
        public List<GameSystem> GameSystems { get; }
        public GraphicsSystem Graphics { get; }
        // The test host keeps the Legacy preset: tests assert against the 1x baseline and do
        // not need the default 4x path.
        public GraphicsSettings GraphicsSettings { get; set; } = GraphicsSettings.Legacy();
        public GraphicsSettings EffectiveGraphicsSettings => GraphicsSettings;
        public ScriptingSystem Scripting { get; }
        public LuaScriptEngine Lua { get; set; }
        public GameState GameState { get; }
        public GameStateMap GameStateMap { get; }
        public CampaignManager CampaignManager { get; }
        public TerrainLogic TerrainLogic { get; }
        public TerrainVisual TerrainVisual { get; }
        public GhostObjectManager GhostObjectManager { get; }
        public bool IsRunning { get; }
        public Action Restart { get; set; }
        public Scene2D Scene2D { get; }
        public IScene3D Scene3D { get; set; }
        public NetworkMessageBuffer NetworkMessageBuffer { get; set; }
        public Texture LauncherImage { get; }
        public GameLogic GameLogic { get; }

        private TimeSpan _aiDecisionSpan;

        public void AddAiDecisionSpan(TimeSpan span) => _aiDecisionSpan += span;

        public TimeSpan ConsumeAiDecisionSpan()
        {
            var span = _aiDecisionSpan;
            _aiDecisionSpan = TimeSpan.Zero;
            return span;
        }

        public GameClient GameClient { get; }
        public VictorySystem VictorySystem { get; }
        public PlayerManager PlayerManager { get; }
        public TeamFactory TeamFactory { get; }
        public PartitionCellManager PartitionCellManager { get; }
        public bool InGame { get; }
        public float LogicUpdateScaleFactor { get; set; }
        public bool IsLogicRunning { get; set; }
        public TimeInterval MapTime { get; }
        public TimeInterval CurrentGameTime { get; }
        public TimeInterval RenderTime { get; }
        public TimeSpan CumulativeLogicUpdateError { get; }
        public OrderGeneratorSystem OrderGenerator { get; }
        public AudioSystem Audio { get; private set; }
        public SelectionSystem Selection { get; }
        public IGameEngine GameEngine { get; }
#pragma warning disable CS0067 // The event 'Game.X' is never used
        public event EventHandler<GameUpdatingEventArgs> Updating;
        public event EventHandler RenderCompleted;
        public event EventHandler<OrderProcessedEventArgs> OrderProcessed;
        public event EventHandler<GameObjectCreatedEventArgs> ObjectCreated;
        public event EventHandler<GameObjectDestroyedEventArgs> ObjectDestroyed;
        public event EventHandler<GameObjectConstructionCompletedEventArgs> ConstructionCompleted;
        public event EventHandler MatchOutcomeDecided;
#pragma warning restore CS0067 // The event 'Game.X' is never used
        public List<Order> InjectedOrders { get; } = new();
        public void InjectOrders(IEnumerable<Order> orders)
        {
            InjectedOrders.AddRange(orders);
        }

        public void LoadSaveFile(FileSystemEntry entry)
        {
            throw new NotImplementedException();
        }

        public void LoadReplayFile(FileSystemEntry replayFileEntry)
        {
            throw new NotImplementedException();
        }

        public void ShowMainMenu()
        {
            throw new NotImplementedException();
        }

        public Window LoadWindow(string wndFileName)
        {
            throw new NotImplementedException();
        }

        public AptWindow LoadAptWindow(string aptFileName)
        {
            throw new NotImplementedException();
        }

        public void StartCampaign(string side)
        {
            throw new NotImplementedException();
        }

#pragma warning disable CS8618, CS8625 // Non-nullable properties not initialized in constructor; nulls passed to mock AssetStore (intentional mock)
        public TestGame(SageGame game, Panopticon.Navigation.Navigation navigation = null)
        {
            SageGame = game;
            Definition = GameDefinition.FromGame(game);
            LogicUpdateScaleFactor = 1f;
            AssetStore = new AssetStore(game, null, null, null, null, null, null, OnDemandAssetLoadStrategy.None);
            IsLogicRunning = true;
            GameSystems = new List<GameSystem>();

            AssetStore.PushScope();

            AssetStore.Ranks.Add(new RankTemplate { InternalId = 1 });

            // Headless test host: NoAudio=true short-circuits AudioSystem.PlayAudioEvent,
            // and MoneyDepositSound/MoneyWithdrawSound are pinned to a non-null reference so
            // BankAccount.Deposit/Withdraw's eager argument evaluation does not NRE when a
            // docked path (e.g. SupplyCenterDockUpdate.DumpBoxes) exercises playSound=true.
            // Audio is constructed before GameEngine so GameEngine.AudioSystem is non-null
            // (modules resolve audio through IGameEngine.AudioSystem, not IGame.Audio).
            Configuration = new Configuration { NoAudio = true };
            Audio = new AudioSystem(this);
            GameEngine = new GameEngine(AssetStore.LoadContext, Audio, null, null, null, navigation, null, null, Scene3D, this);
            var stubAudioRef = new LazyAssetReference<BaseAudioEventInfo>(new AudioEvent());
            var miscAudio = AssetStore.MiscAudio.Current;
            typeof(MiscAudio)
                .GetProperty(nameof(MiscAudio.MoneyDepositSound))!
                .SetValue(miscAudio, stubAudioRef);
            typeof(MiscAudio)
                .GetProperty(nameof(MiscAudio.MoneyWithdrawSound))!
                .SetValue(miscAudio, stubAudioRef);

            PlayerManager = new PlayerManager(this);
            PlayerManager.OnNewGame([Panopticon.Data.Map.Player.CreateNeutralPlayer(), Panopticon.Data.Map.Player.CreateCivilianPlayer()], GameType.Skirmish);

            TerrainLogic = new TerrainLogic();
            TerrainLogic.SetHeightMapData(Panopticon.Data.Map.HeightMapData.Create(0, new ushort[2, 2] { { 0, 0 }, { 0, 0 } }));

            VictorySystem = new VictorySystem(this);
            GameSystems.ForEach(gs => gs.Initialize());
            GameLogic = new GameLogic(this);
            VictorySystem.OutcomeDecided += (_, _) => MatchOutcomeDecided?.Invoke(this, EventArgs.Empty);
        }

#pragma warning restore CS8618, CS8625

        public void StartCampaign(string campaignName, string missionName)
        {
            throw new NotImplementedException();
        }

        public void StartSkirmishOrMultiPlayerGame(string mapFileName, IConnection connection, PlayerSetting[] playerSettings,
            int seed, bool isMultiPlayer)
        {
            throw new NotImplementedException();
        }

        public void StartSinglePlayerGame(string mapFileName)
        {
            throw new NotImplementedException();
        }

        public void EndGame()
        {
            throw new NotImplementedException();
        }

        public void StartRun()
        {
            throw new NotImplementedException();
        }

        public void Update(IEnumerable<InputMessage> messages)
        {
            throw new NotImplementedException();
        }

        public void Step()
        {
            throw new NotImplementedException();
        }

        public void Render()
        {
            throw new NotImplementedException();
        }

        public void Dispose()
        {
            throw new NotImplementedException();
        }

        public Vector2 GetTopLeftUV()
        {
            throw new NotImplementedException();
        }

        public Vector2 GetBottomRightUV()
        {
            throw new NotImplementedException();
        }

        public IEnumerable<PlayerTemplate> GetPlayableSides()
        {
            return AssetStore.PlayerTemplates.Where(x => x.PlayableSide);
        }

        public MappedImage GetMappedImage(string name)
        {
            throw new NotImplementedException();
        }

        public void Exit()
        {
            throw new NotImplementedException();
        }
    }
}
