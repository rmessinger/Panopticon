using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using Panopticon.Data;
using Panopticon.Mods.BuiltIn;
using Panopticon.Tools.ReplaySketch.Model;

namespace Panopticon.Tools.ReplaySketch.Services;

/// <summary>
/// Resolves the Generals installation for one ReplaySketch session through the shared tool content
/// resolver. Precedence is the resolver's: explicit path (<see cref="SetPath"/>), then the
/// CNC_GENERALS_PATH environment variable, then auto-discovery. The process environment is never written.
/// </summary>
public sealed class GeneralsInstallationService
{
    private readonly InstallationDiscovery _discovery;
    private string? _explicitPath;
    private GameInstallation? _cachedInstallation;
    private string? _unavailableReason;

    public GeneralsInstallationService(InstallationDiscovery? discovery = null)
    {
        _discovery = discovery ?? InstallationDiscovery.CreateDefault(ContentProviderCatalog.All);
    }

    /// <summary>
    /// Sets the explicit install path for this instance only. A blank value clears it. The cached result is dropped.
    /// </summary>
    public void SetPath(string folderPath)
    {
        ReplaySketchLog.Write($"GeneralsInstallationService.SetPath path='{folderPath}'");
        _explicitPath = string.IsNullOrWhiteSpace(folderPath) ? null : folderPath;
        _cachedInstallation = null;
        _unavailableReason = null;
    }

    /// <summary>
    /// Reason the last <see cref="TryGetInstallation"/> call failed: the resolver's failure messages joined.
    /// Null when the last call resolved, or when no call has run.
    /// </summary>
    public string? UnavailableReason => _unavailableReason;

    /// <summary>
    /// Resolves the Generals installation. Returns <c>false</c> and a null <paramref name="installation"/>
    /// when the resolver fails; the failure is available from <see cref="UnavailableReason"/>.
    /// Only successes are cached, and a cached folder that no longer exists is resolved again.
    /// </summary>
    public bool TryGetInstallation(out GameInstallation? installation)
    {
        if (_cachedInstallation is { Path: { } cachedPath } cached)
        {
            if (Directory.Exists(cachedPath))
            {
                ReplaySketchLog.Write($"GeneralsInstallationService.TryGetInstallation using cached result '{cachedPath}'");
                installation = cached;
                return true;
            }

            ReplaySketchLog.Write($"GeneralsInstallationService.TryGetInstallation cached folder '{cachedPath}' is gone; resolving again");
            _cachedInstallation = null;
        }

        ReplaySketchLog.Write("GeneralsInstallationService.TryGetInstallation resolving");
        var stopwatch = Stopwatch.StartNew();
        var result = new ToolContentResolver(_discovery, SelectionOptionNames.None)
            .Resolve(new ToolContentRequest(Game: StockContentRequirements.Game, GamePath: _explicitPath));

        if (result.Succeeded && result.Resolution?.RulesHostInstallation is { } resolved)
        {
            _cachedInstallation = resolved;
            _unavailableReason = null;
            installation = resolved;
            ReplaySketchLog.Write(
                $"GeneralsInstallationService.TryGetInstallation found '{resolved.Path}' after {stopwatch.ElapsedMilliseconds} ms");
            return true;
        }

        _unavailableReason = result.Errors.Count > 0
            ? string.Join(" ", result.Errors)
            : "Generals installation not found.";
        installation = null;
        ReplaySketchLog.Write(
            $"GeneralsInstallationService.TryGetInstallation no installation after {stopwatch.ElapsedMilliseconds} ms; reason: {_unavailableReason}");
        return false;
    }

    /// <summary>
    /// Sets <c>CNC_GENERALS_PATH</c> on a child process to the explicit path. Does nothing when no explicit path is set,
    /// so the child inherits the same environment-or-discovery resolution as this process.
    /// </summary>
    public void ApplyTo(ProcessStartInfo startInfo)
    {
        ArgumentNullException.ThrowIfNull(startInfo);

        if (_explicitPath is null || PathVariable is null)
        {
            return;
        }

        startInfo.Environment[PathVariable] = _explicitPath;
    }

    /// <summary>
    /// Multi-line diagnostic text: the resolver reason first, then the explicit path and the environment value.
    /// </summary>
    public string GetDiagnostics()
    {
        var lines = new StringBuilder();
        lines.AppendLine($"Reason: {_unavailableReason ?? "(none; last resolution succeeded or none ran)"}");
        lines.AppendLine($"Explicit path: {(_explicitPath ?? "(not set)")}");

        var envValue = PathVariable is { } variable ? Environment.GetEnvironmentVariable(variable) : null;
        lines.Append($"{PathVariable ?? "Environment variable"}: {(string.IsNullOrEmpty(envValue) ? "(not set)" : envValue)}");
        return lines.ToString();
    }

    private static string? PathVariable => ContentProviderCatalog.FromGame(StockContentRequirements.Game)?.EnvironmentVariable;
}
