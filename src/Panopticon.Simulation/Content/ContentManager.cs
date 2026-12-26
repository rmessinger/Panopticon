#nullable enable annotations
using System;
using System.Collections.Generic;
using System.Text;
using Panopticon.Content.Importing.Units;
using Panopticon.Content.Importing.Units.Generals;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Content.Importing.Units.Packages;
using Panopticon.Content.Translation;
using Panopticon.Data.Ini;
using Panopticon.Diagnostics;
using Panopticon.IO;
using Panopticon.Logic.Object;
using Panopticon.Utilities;
using Veldrid;

namespace Panopticon.Content;

public sealed class ContentManager : DisposableBase
{
    private readonly IGame _game;

    public SubsystemLoader SubsystemLoader { get; }

    /// <summary>
    /// Null under data-only loading (A1-2). Only read today by <c>Scene3D</c> map load
    /// (<c>WaitForIdle</c>), which is not reached without render-resource construction.
    /// </summary>
    public GraphicsDevice? GraphicsDevice { get; }

    public SageGame SageGame { get; }

    public FileSystem FileSystem { get; }
    public DiskFileSystem UserDataFileSystem { get; internal set; }

    public IniDataContext IniDataContext { get; }

    private UnitContentStaging? _unitStaging;

    public ITranslationManager TranslationManager { get; }
    // LocaleSpecificEncoding is mainaly used by "9x" ini files
    public Encoding LocaleSpecificEncoding { get; private set; }

    public FontManager FontManager { get; }

    /// <summary>Shared-pipeline result for Generals unit content; null for other games.</summary>
    public GeneralsUnitImportReport? UnitImport { get; }

    public string Language { get; }

    /// <summary>Installation the content was read from; null for engine-owned content.</summary>
    public string? InstallationPath { get; }

    public ContentManager(
        IGame game,
        FileSystem fileSystem,
        GraphicsDevice? graphicsDevice,
        SageGame sageGame,
        string? installationPath = null)
    {
        using (GameTrace.TraceDurationEvent("ContentManager()"))
        {
            _game = game;

            FileSystem = fileSystem;

            GraphicsDevice = graphicsDevice;

            SageGame = sageGame;

            InstallationPath = installationPath;

            Language = LanguageUtility.ReadCurrentLanguage(game.Definition, fileSystem);

            TranslationManager = Translation.TranslationManager.Instance;
            Translation.TranslationManager.LoadGameStrings(fileSystem, Language, game.Definition);
            LocaleSpecificEncoding = Encoding.GetEncoding(TranslationManager.CurrentLanguage.TextInfo.ANSICodePage);

            void OnLanguageChanged(object sender, EventArgs e)
            {
                //throw new NotImplementedException("Encoding change on LanguageChanged not implemented yet");
            }

            TranslationManager.LanguageChanged += OnLanguageChanged;
            AddDisposeAction(() => TranslationManager.LanguageChanged -= OnLanguageChanged);

            IniDataContext = new IniDataContext();

            // Card WI-H2a-19: Generals/ZH unit blocks parse into staging and reach the store only
            // through publication below; other games keep direct parse-time registration.
            _unitStaging = sageGame is SageGame.CncGenerals or SageGame.CncGeneralsZeroHour
                ? new UnitContentStaging()
                : null;

            SubsystemLoader = new SubsystemLoader(game.Definition, FileSystem, game, this);

            SubsystemLoader.Load(Subsystem.Core);
            SubsystemLoader.Load(Subsystem.Audio);
            SubsystemLoader.Load(Subsystem.Players);
            SubsystemLoader.Load(Subsystem.ParticleSystems);
            SubsystemLoader.Load(Subsystem.ObjectCreation);
            SubsystemLoader.Load(Subsystem.Locomotors);
            SubsystemLoader.Load(Subsystem.Sciences);
            SubsystemLoader.Load(Subsystem.Armor);
            SubsystemLoader.Load(Subsystem.Weapons);
            SubsystemLoader.Load(Subsystem.FXList);
            SubsystemLoader.Load(Subsystem.Multiplayer);
            SubsystemLoader.Load(Subsystem.LinearCampaign);
            SubsystemLoader.Load(Subsystem.Wnd);
            SubsystemLoader.Load(Subsystem.Terrain);
            SubsystemLoader.Load(Subsystem.Credits);
            SubsystemLoader.Load(Subsystem.Damage);
            SubsystemLoader.Load(Subsystem.SpecialPower);
            SubsystemLoader.Load(Subsystem.InGameUI);
            SubsystemLoader.Load(Subsystem.Rank);
            SubsystemLoader.Load(Subsystem.Animation2D);

            switch (sageGame)
            {
                // TOOD: We don't actually know how this file (which was added in the Steam Workshop update) gets loaded,
                // as the publicly released source code is for a prior version.
                // This file is required to show the correct label for the "Custom Mission" button in the singleplayer menu,
                // which was added in the aforementioned update.
                case SageGame.CncGenerals:
                case SageGame.CncGeneralsZeroHour:
                    Translation.TranslationManager.LoadStrFile(fileSystem, null, @"Data\Patch.str");
                    break;

                // Only load these INI files for a subset of games, because we can't parse them for others yet.
                // TODO: Defer subsystem loading until necessary
                case SageGame.Bfme:
                case SageGame.Bfme2:
                case SageGame.Bfme2Rotwk:
                    SubsystemLoader.Load(Subsystem.ExperienceLevels);
                    SubsystemLoader.Load(Subsystem.AttributeModifiers);
                    break;
            }

            // Unit content flows through the shared import seam (H2a): the adapter describes what the
            // INI parser staged, and the pipeline validates and publishes it before anything uses it.
            if (sageGame is SageGame.CncGenerals or SageGame.CncGeneralsZeroHour)
            {
                UnitImport = GeneralsUnitImport.Run(_game.AssetStore, sageGame, _unitStaging!);
                UnitImport.ThrowIfFailed();
                _unitStaging = null;
            }

            UpgradeManager.Initialize(_game.AssetStore);

            FontManager = new FontManager(Language, StringComparer.Create(TranslationManager.CurrentLanguage, true));
        }
    }

    private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();

    internal void LoadIniFile(string filePath)
    {
        var entry = FileSystem.GetFile(filePath);
        if (entry == null)
        {
            Logger.Warn($"INI file not found, skipping: {filePath}");
            return;
        }

        LoadIniFile(entry);
    }

    internal void LoadIniFile(FileSystemEntry entry)
    {
        using (GameTrace.TraceDurationEvent($"LoadIniFile('{entry.FilePath}'"))
        {
            var parser = new IniParser(entry, _game.AssetStore, _game.SageGame, IniDataContext, LocaleSpecificEncoding, _unitStaging);
            parser.ParseFile();
        }
    }

    internal FileSystemEntry GetMapEntry(string mapPath)
    {
        if (UserDataFileSystem is not null)
        {
            var mapEntry = UserDataFileSystem.GetFile(mapPath);
            if (mapEntry is not null)
            {
                return mapEntry;
            }
        }

        return FileSystem.GetFile(mapPath);
    }

    internal FileSystemEntry GetScriptEntry(string scriptPath) => FileSystem.GetFile(scriptPath);

    /// <summary>
    /// Loads a staged H4 unit pack from a loose pack directory into new <see cref="AssetStore"/> scopes.
    /// </summary>
    public StagedPackLoadResult LoadUnitPack(
        string packDirectory,
        IReadOnlyCollection<ContentId>? overrides = null,
        IReadOnlyCollection<string>? rootNames = null,
        IUnitVisualInstaller? visualInstaller = null)
    {
        var reader = new StagedPackReader(packDirectory);
        return reader.LoadAndPublish(
            _game.AssetStore,
            _game.SageGame,
            null,
            visualInstaller,
            overrides,
            rootNames);
    }

    /// <summary>
    /// Unloads a previously loaded staged H4 unit pack in reverse publication order.
    /// </summary>
    public void UnloadUnitPack(StagedPackPublication publication, IEnumerable<ObjectDefinition>? liveDefinitions = null)
    {
        var publisher = new UnitContentPublisher(_game.AssetStore);
        publication.Unload(publisher, liveDefinitions);
    }
}
