#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.Units;
using Panopticon.Data;
using Panopticon.Data.Map;
using Panopticon.IO;
using Panopticon.Logic.Object;
using Panopticon.Terrain;
using Panopticon.Terrain.Roads;

namespace Panopticon.Content.Importing.MapSources;

/// <summary>
/// Resolved references of one map load: the map's source, scoped object, terrain, road, water, player
/// and team references, and the diagnostics for every reference that did not resolve. Internal runtime
/// state; nothing here is persisted. The object owns the isolated store of a separate map provider and
/// the textures it loads; the host store and file systems belong to the caller.
/// </summary>
/// <remarks>
/// Source selection: a legacy SAGE title is the rules host when it is installed. A map whose source is the
/// rules host, its legacy title, or a base title in the host's base chain is host-resident and reads the host
/// store and file system. Any other map source is independent and reads only its isolated store. Strict
/// loads (independent maps and every engine-host load) throw from <see cref="ThrowIfRequiredReferencesMissing"/>;
/// legacy SAGE host loads return diagnostics for logging.
/// </remarks>
internal sealed class ResolvedMapContent : IDisposable
{
    // Stands for the legacy rule when no SAGE title is the rules host. Compared by reference, never declared.
    private static readonly ContentSource NoLegacySource = new("legacy", caseSensitiveNames: false);

    private static readonly string TerrainDirectory = "Art";

    private readonly string _mapPath;
    private readonly ContentProviderDescriptor _rulesHost;
    private readonly IReadOnlyList<ContentProviderDescriptor> _catalog;
    private readonly MapSourceContent _host;
    private readonly MapSourceContent? _isolated;
    private readonly ContentSource _legacySource;
    private readonly ContentSource _mapSource;
    private readonly bool _isIndependent;
    private readonly Dictionary<AssetReference, ObjectDefinition?> _objects = new();
    private readonly List<ResolvedTerrain> _terrain = [];
    private readonly List<ResolvedRoad> _roads = [];
    private readonly List<MapInterchangeDiagnostic> _diagnostics = [];
    private readonly HashSet<string> _diagnosticMessages = new(StringComparer.Ordinal);

    private ResolvedMapContent(
        string mapPath,
        ContentProviderDescriptor rulesHost,
        IReadOnlyList<ContentProviderDescriptor> catalog,
        MapSourceContent host,
        MapSourceContent? isolated,
        ContentSource legacySource,
        ContentSource mapSource,
        bool isIndependent)
    {
        _mapPath = mapPath;
        _rulesHost = rulesHost;
        _catalog = catalog;
        _host = host;
        _isolated = isolated;
        _legacySource = legacySource;
        _mapSource = mapSource;
        _isIndependent = isIndependent;
    }

    /// <summary>Map path as given to the loader; it appears in every diagnostic.</summary>
    public string MapPath => _mapPath;

    /// <summary>Source of the map's own references.</summary>
    public ContentSource MapSource => _mapSource;

    /// <summary>The SAGE title selected as the legacy source, or null on an engine-only host.</summary>
    public ContentSource? LegacySource => ReferenceEquals(_legacySource, NoLegacySource) ? null : _legacySource;

    /// <summary>True when the map source is neither the host, its legacy title, nor a base title of the host.</summary>
    public bool IsIndependent => _isIndependent;

    /// <summary>True for independent maps and every engine-host load; <see cref="ThrowIfRequiredReferencesMissing"/> throws for these.</summary>
    public bool IsStrict => _isIndependent || !_rulesHost.RequiresInstallation;

    /// <summary>True when a SAGE host resolves a host-resident map: SAGE starting buildings may be added implicitly.</summary>
    public bool AllowsImplicitStartingBuildings => LegacyHostResident;

    /// <summary>True when a SAGE host resolves a host-resident map: SAGE skirmish scripts may be added implicitly.</summary>
    public bool AllowsImplicitSkirmishScripts => LegacyHostResident;

    /// <summary>Every required reference that did not resolve, in discovery order, each with map, source, kind and key.</summary>
    public IReadOnlyList<MapInterchangeDiagnostic> Diagnostics => _diagnostics;

    /// <summary>Terrain textures resolved for the map's palette, each with the definition and TGA bytes of its source.</summary>
    public IReadOnlyList<ResolvedTerrain> TerrainTextures => _terrain;

    /// <summary>Road templates selected for the map's road segments, each with the source that defined it.</summary>
    public IReadOnlyList<ResolvedRoad> RoadTemplates => _roads;

    /// <summary>Water sets of the map source; empty for dry maps.</summary>
    public IReadOnlyList<WaterSet> WaterSets => _waterSets;

    /// <summary>Water transparency of the map source.</summary>
    public WaterTransparency? WaterTransparency { get; private set; }

    /// <summary>The water set for the lighting time; null for dry maps and when lighting or the set is missing.</summary>
    public WaterSet? ActiveWaterSet { get; private set; }

    private IReadOnlyList<WaterSet> _waterSets = [];

    private bool LegacyHostResident => !ReferenceEquals(_legacySource, NoLegacySource) && !_isIndependent;

    /// <summary>
    /// Resolves every reference of a validated map. Nothing is thrown for missing references: they are collected
    /// in <see cref="Diagnostics"/>, and <see cref="ThrowIfRequiredReferencesMissing"/> decides whether the load fails.
    /// </summary>
    /// <param name="mapPath">Map path, carried into every diagnostic.</param>
    /// <param name="map">The validated interchange whose palette, lighting and water areas are resolved.</param>
    /// <param name="objects">Materialized placed objects; their type scopes, road types and properties are resolved.</param>
    /// <param name="mapFile">Resident legacy map for player and team references; null skips those checks.</param>
    /// <param name="rulesHost">Provider that hosts the rules; its SAGE title, if any, is the legacy source.</param>
    /// <param name="catalog">All known providers, used to walk the host's base chain.</param>
    /// <param name="hostStore">The main store the host owns. Host-resident references resolve here, never in a copy.</param>
    /// <param name="hostFileSystem">The host's file system for host-resident textures and files.</param>
    /// <param name="mapDiscovery">Provider of a separate map source; null for maps of the host's own source.</param>
    /// <param name="mapFileSystem">File system of the separate map provider; required when the map is independent.</param>
    public static ResolvedMapContent Resolve(
        string mapPath,
        ValidatedMapInterchange map,
        IReadOnlyList<MapObject> objects,
        MapFile? mapFile,
        ContentProviderDescriptor rulesHost,
        IReadOnlyList<ContentProviderDescriptor> catalog,
        AssetStore hostStore,
        FileSystem hostFileSystem,
        ContentProviderDiscovery? mapDiscovery = null,
        FileSystem? mapFileSystem = null)
    {
        ArgumentNullException.ThrowIfNull(mapPath);
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(objects);
        ArgumentNullException.ThrowIfNull(rulesHost);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(hostStore);
        ArgumentNullException.ThrowIfNull(hostFileSystem);

        if (mapDiscovery is not null && mapDiscovery.Availability != ContentProviderAvailability.Available)
        {
            throw new ArgumentException($"Map provider '{mapDiscovery.Provider.Source.Id}' is not available: {mapDiscovery.Describe()}.", nameof(mapDiscovery));
        }

        var legacySource = rulesHost.RequiresInstallation && rulesHost.Definition is not null ? rulesHost.Source : NoLegacySource;
        var mapSource = mapDiscovery?.Provider.Source ?? rulesHost.Source;
        var hostResident = IsHostResident(mapSource, rulesHost, catalog, legacySource);
        var isIndependent = !hostResident;

        if (isIndependent && mapFileSystem is null)
        {
            throw new ArgumentException($"Map '{mapPath}' comes from source '{mapSource.Id}' and needs its file system.", nameof(mapFileSystem));
        }

        var host = MapSourceContent.Borrow(rulesHost.Source, hostStore, hostFileSystem);
        MapSourceContent? isolated = isIndependent
            ? MapSourceContent.Isolate(mapSource, mapFileSystem!, rulesHost.Definition?.Game ?? SageGame.CncGenerals, hostStore)
            : null;

        var content = new ResolvedMapContent(mapPath, rulesHost, catalog, host, isolated, legacySource, mapSource, isIndependent);

        try
        {
            content.Preflight(map, objects, mapFile);
            return content;
        }
        catch
        {
            content.Dispose();
            throw;
        }
    }

    /// <summary>The ObjectDefinition a placed type resolved to in preflight, or null when it did not resolve.</summary>
    public ObjectDefinition? ResolveObject(AssetReference type)
    {
        return _objects.TryGetValue(type, out var definition) ? definition : null;
    }

    /// <summary>The road template collection of a source, for later road construction; null when the source has no content here.</summary>
    public ScopedAssetCollection<RoadTemplate>? RoadTemplateCollection(ContentSource source)
    {
        return Lookup(source)?.Store.RoadTemplates;
    }

    /// <summary>
    /// Throws <see cref="MapImportException"/> carrying every collected diagnostic when the load is strict.
    /// Non-strict loads return normally and leave the diagnostics for logging.
    /// </summary>
    public void ThrowIfRequiredReferencesMissing()
    {
        if (IsStrict && _diagnostics.Count > 0)
        {
            throw new MapImportException(
                _diagnostics,
                $"Map '{_mapPath}' has references that did not resolve; no map content was published.");
        }
    }

    public void Dispose()
    {
        _isolated?.Dispose();
    }

    private static bool IsHostResident(ContentSource source, ContentProviderDescriptor rulesHost, IReadOnlyList<ContentProviderDescriptor> catalog, ContentSource legacySource)
    {
        if (source.Equals(rulesHost.Source))
        {
            return true;
        }

        if (!ReferenceEquals(legacySource, NoLegacySource) && source.Equals(legacySource))
        {
            return true;
        }

        return rulesHost.BaseChainContains(catalog, source.Id);
    }

    private void Preflight(ValidatedMapInterchange map, IReadOnlyList<MapObject> objects, MapFile? mapFile)
    {
        var model = map.Model;

        if (_isolated is not null)
        {
            BindIsolatedTextures(_isolated);
        }

        ResolveTerrain(model);
        ResolveObjects(objects);
        ResolveRoads(objects);
        ResolveWater(model);
        ResolvePlayers(mapFile);
        ResolveTeams(objects, mapFile);
    }

    private void BindIsolatedTextures(MapSourceContent isolated)
    {
        foreach (var road in isolated.Store.RoadTemplates)
        {
            if (!string.IsNullOrEmpty(road.Texture?.Name))
            {
                road.BindTexture(isolated.BindTexture(road.Texture.Name));
            }
        }

        foreach (var waterSet in isolated.Store.WaterSets)
        {
            if (string.IsNullOrEmpty(waterSet.WaterTexture?.Name))
            {
                continue;
            }

            var sky = string.IsNullOrEmpty(waterSet.SkyTexture?.Name) ? null : isolated.BindTexture(waterSet.SkyTexture.Name);
            waterSet.BindTextures(isolated.BindTexture(waterSet.WaterTexture.Name), sky);
        }
    }

    private void ResolveTerrain(MapInterchange model)
    {
        var entries = new List<(ContentSource Source, string Name)>();

        if (model.Blend.Palette.Count > 0)
        {
            foreach (var entry in model.Blend.Palette)
            {
                var name = string.IsNullOrEmpty(entry.Texture.Name) ? entry.Name : entry.Texture.Name;
                entries.Add((SourceFor(entry.Texture.Scope), name));
            }
        }
        else if (model.BlendTileData is { } blend)
        {
            // Heights-and-tiles legacy sources carry texture names without palette scopes.
            foreach (var texture in blend.Textures)
            {
                entries.Add((SourceFor(null), texture.Name));
            }
        }

        foreach (var group in entries.GroupBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase))
        {
            var sources = group.Select(entry => entry.Source).DistinctBy(source => source.Id, StringComparer.OrdinalIgnoreCase).ToArray();

            if (sources.Length > 1)
            {
                var ids = string.Join(", ", sources.Select(source => source.Id));
                AddDiagnostic(
                    $"Map '{_mapPath}': terrain reference '{group.Key}' is ambiguous; palette entries name sources {ids}. Give the entry one source.");
                continue;
            }

            ResolveTerrainTexture(sources[0], group.Key);
        }
    }

    private void ResolveTerrainTexture(ContentSource source, string name)
    {
        var content = Lookup(source);
        var definition = content?.FindTerrainTexture(name);
        if (content is null || definition is null || string.IsNullOrEmpty(definition.Texture))
        {
            AddMissing("terrain", source, name);
            return;
        }

        var bytes = content.ReadFile(Path.Combine(TerrainDirectory, "Terrain", definition.Texture));
        if (bytes is null)
        {
            AddMissing("terrain", source, name);
            return;
        }

        _terrain.Add(new ResolvedTerrain(name, source, definition, bytes));
    }

    private void ResolveObjects(IReadOnlyList<MapObject> objects)
    {
        foreach (var placed in objects)
        {
            // Road and bridge markers are placed as objects but are not object definitions.
            if ((placed.RoadType & RoadType.PrimaryType) != RoadType.None)
            {
                continue;
            }

            var reference = new AssetReference(placed.TypeScope ?? string.Empty, placed.TypeName);
            if (_objects.ContainsKey(reference))
            {
                continue;
            }

            var source = SourceFor(placed.TypeScope);
            var definition = FindObject(source, placed.TypeName);
            _objects[reference] = definition;

            if (definition is null)
            {
                AddMissing("object", source, placed.TypeName);
            }
        }
    }

    private void ResolveRoads(IReadOnlyList<MapObject> objects)
    {
        for (var i = 0; i < objects.Count; i++)
        {
            var start = objects[i];
            if (start.RoadType is not (RoadType.Start or RoadType.End))
            {
                continue;
            }

            // Roads are placed as start and end pairs; the end follows its start.
            var end = i + 1 < objects.Count ? objects[++i] : null;

            if (string.IsNullOrEmpty(start.TypeName))
            {
                continue;
            }

            var source = SourceFor(start.TypeScope);
            var template = FindRoad(source, start.TypeName);

            // A legacy SAGE map may name the template by its end, a corruption that SAGE and WB tolerate.
            if (template is null && LegacyHostResident && end is not null && !string.IsNullOrEmpty(end.TypeName))
            {
                source = SourceFor(end.TypeScope);
                template = FindRoad(source, end.TypeName);
            }

            if (template is null)
            {
                AddMissing("road", source, start.TypeName);
                continue;
            }

            var textureName = template.Texture?.Name;
            var content = Lookup(source);
            if (string.IsNullOrEmpty(textureName) || content is null || !content.TextureExists(textureName))
            {
                AddMissing("road", source, textureName ?? template.Name);
                continue;
            }

            _roads.Add(new ResolvedRoad(template.Name, source, template));
        }
    }

    private void ResolveWater(MapInterchange model)
    {
        var content = Lookup(_mapSource);
        if (content is null)
        {
            return;
        }

        WaterTransparency = content.Store.WaterTransparency.Current;
        _waterSets = content.Store.WaterSets.ToArray();

        var hasWater = (model.StandingWaterAreas?.Areas.Count ?? 0) > 0 || (model.RiverAreas?.Areas.Count ?? 0) > 0;
        if (!hasWater)
        {
            return;
        }

        if (model.GlobalLighting is not { } lighting)
        {
            AddDiagnostic(
                $"Map '{_mapPath}': lighting reference 'GlobalLighting' is missing; the water set is selected by its time of day in source '{_mapSource.Id}'.");
            return;
        }

        var time = Enum.Parse<TimeOfDay>(lighting.Time.ToString());
        var waterSet = _waterSets.FirstOrDefault(set => set.TimeOfDay == time);
        if (waterSet is null)
        {
            AddMissing("water", _mapSource, $"WaterSet {time}");
            return;
        }

        ActiveWaterSet = waterSet;

        var textureName = waterSet.WaterTexture?.Name;
        if (string.IsNullOrEmpty(textureName) || !content.TextureExists(textureName))
        {
            AddMissing("water", _mapSource, textureName ?? "WaterTexture");
        }
    }

    private void ResolvePlayers(MapFile? mapFile)
    {
        var players = mapFile?.SidesList?.Players;
        if (players is null)
        {
            return;
        }

        var content = Lookup(_mapSource);

        foreach (var player in players)
        {
            // A neutral player has no faction and the structural civilian has no template; neither is a playable player.
            if (string.IsNullOrEmpty(player.Faction) || string.Equals(player.Faction, "FactionCivilian", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var template = content?.FindPlayerTemplate(PlayerTemplateName(player.Faction));
            if (template is null)
            {
                AddMissing("player", _mapSource, player.Faction);
            }
        }
    }

    private void ResolveTeams(IReadOnlyList<MapObject> objects, MapFile? mapFile)
    {
        if (mapFile is null)
        {
            return;
        }

        var teams = mapFile.SidesList?.Teams ?? mapFile.Teams?.Items ?? [];

        foreach (var placed in objects)
        {
            if (!placed.Properties.TryGetValue("originalOwner", out var owner) || owner.Value is not string text || text.Length == 0)
            {
                continue;
            }

            // The owner names its team after a slash, as in GameObject.FromMapObject.
            var name = text.Contains('/') ? text.Split('/')[1] : text;
            if (!teams.Any(team => string.Equals(team.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                AddMissing("team", _mapSource, name);
            }
        }
    }

    private static string PlayerTemplateName(string faction)
    {
        // Matches Logic.Player.FromMapData: America, China and GLA factions share one template name.
        foreach (var prefix in new[] { "FactionAmerica", "FactionChina", "FactionGLA" })
        {
            if (faction.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return prefix;
            }
        }

        return faction;
    }

    private ContentSource SourceFor(string? scope)
    {
        return MapContentSourcePolicy.ResolveSource(scope, _legacySource, [_mapSource]);
    }

    private MapSourceContent? Lookup(ContentSource source)
    {
        if (ReferenceEquals(source, NoLegacySource))
        {
            return null;
        }

        if (_isolated is not null && source.Equals(_mapSource))
        {
            return _isolated;
        }

        return IsHostResident(source, _rulesHost, _catalog, _legacySource) ? _host : null;
    }

    private ObjectDefinition? FindObject(ContentSource source, string name)
    {
        var content = Lookup(source);
        if (content is not null)
        {
            return content.FindObject(name);
        }

        // Other sources read only their own collection; the host's objects never stand in for them.
        return ReferenceEquals(source, NoLegacySource) ? null : _host.Store.GetSourceContent(source).ObjectDefinitions.FindLoaded(name);
    }

    private RoadTemplate? FindRoad(ContentSource source, string name)
    {
        return Lookup(source)?.FindRoad(name);
    }

    private void AddMissing(string kind, ContentSource source, string key)
    {
        if (ReferenceEquals(source, NoLegacySource))
        {
            AddDiagnostic(
                $"Map '{_mapPath}': {kind} reference '{key}' uses the legacy source 'legacy', but no SAGE title is the rules host. Select the map's title as the rules host.");
            return;
        }

        AddDiagnostic($"Map '{_mapPath}': {kind} reference '{key}' is missing from source '{source.Id}'.");
    }

    private void AddDiagnostic(string message)
    {
        if (_diagnosticMessages.Add(message))
        {
            _diagnostics.Add(new MapInterchangeDiagnostic(MapInterchangeDiagnostic.ContentReference, message));
        }
    }

    /// <summary>A terrain texture of a source: its definition and the TGA bytes read from the same source.</summary>
    internal sealed record ResolvedTerrain(string Name, ContentSource Source, TerrainTexture Definition, byte[] TgaBytes);

    /// <summary>A road template selected for a road segment, with the source that defined it.</summary>
    internal sealed record ResolvedRoad(string Name, ContentSource Source, RoadTemplate Template);
}
