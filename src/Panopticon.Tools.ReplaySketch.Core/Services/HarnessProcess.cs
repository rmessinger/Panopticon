using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Panopticon.Tools.ReplaySketch.Services;

internal interface IHarnessProcess : IDisposable
{
    Task<string> ReadStandardOutputAsync(CancellationToken cancellationToken);
    Task<string> ReadStandardErrorAsync(CancellationToken cancellationToken);
    Task StreamOutputAsync(IProgress<string>? output, CancellationToken cancellationToken);
    Task<int> WaitForExitAsync(CancellationToken cancellationToken);
    void KillTree();
}

internal interface IHarnessProcessFactory { IHarnessProcess Start(string executablePath, string arguments); }

internal sealed class SystemHarnessProcessFactory(Action<ProcessStartInfo>? configure = null) : IHarnessProcessFactory
{
    public IHarnessProcess Start(string executablePath, string arguments) => new SystemHarnessProcess(Process.Start(CreateStartInfo(executablePath, arguments))
        ?? throw new InvalidOperationException($"Failed to start '{executablePath}'."));

    // Built without starting a process so the configure callback can be tested headlessly.
    internal ProcessStartInfo CreateStartInfo(string executablePath, string arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            Arguments = arguments,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        configure?.Invoke(startInfo);
        return startInfo;
    }
}

internal sealed class SystemHarnessProcess(Process process) : IHarnessProcess
{
    public Task StreamOutputAsync(IProgress<string>? output, CancellationToken cancellationToken) => Task.WhenAll(
        PumpAsync(process.StandardOutput, output, string.Empty, cancellationToken),
        PumpAsync(process.StandardError, output, "[stderr] ", cancellationToken));

    private static async Task PumpAsync(StreamReader reader, IProgress<string>? output, string prefix, CancellationToken cancellationToken)
    {
        while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            output?.Report(prefix + line);
        }
    }

    public Task<string> ReadStandardOutputAsync(CancellationToken cancellationToken) => process.StandardOutput.ReadToEndAsync(cancellationToken);
    public Task<string> ReadStandardErrorAsync(CancellationToken cancellationToken) => process.StandardError.ReadToEndAsync(cancellationToken);
    public async Task<int> WaitForExitAsync(CancellationToken cancellationToken) { await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false); return process.ExitCode; }

    public void KillTree()
    {
        try { process.Kill(true); }
        catch (InvalidOperationException) { }
    }

    public void Dispose() => process.Dispose();
}
