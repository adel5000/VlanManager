using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace VlanManager.Core.Services;

public interface IPowerShellRunner
{
    /// <summary>Runs an embedded script with JSON arguments and returns the object it passed to Write-Result.</summary>
    Task<JsonElement> RunAsync(string script, object arguments, IProgress<string>? progress = null, TimeSpan? timeout = null, CancellationToken ct = default);
}

/// <summary>
/// Runs scripts in Windows PowerShell 5.1. Script and arguments travel over stdin as base64, so user input is
/// always data and never part of a command line. Because this process is elevated, the executable is addressed
/// by full path and only system module and program folders are searched.
/// </summary>
public sealed class PowerShellRunner(CommandLog log) : IPowerShellRunner
{
    private const string ResultMarker = "##RESULT##";
    private const string ErrorMarker = "##ERROR##";

    private const string Bootstrap = """
        $ErrorActionPreference = 'Stop'; $ProgressPreference = 'SilentlyContinue'
        $system = [Environment]::SystemDirectory
        $env:PSModulePath = $system + '\WindowsPowerShell\v1.0\Modules'
        $env:PATH = $system + ';' + $system + '\Wbem'
        [Console]::OutputEncoding = New-Object Text.UTF8Encoding $false
        function Read-Text { [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String([Console]::In.ReadLine())) }
        try {
            $body = [scriptblock]::Create((Read-Text))
            $p = Read-Text | ConvertFrom-Json
            $null = & $body
        } catch {
            [Console]::Out.WriteLine('##ERROR##' + [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($_.Exception.Message)))
            exit 1
        }
        """;

    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(90);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string LoadScript(string name)
    {
        using var stream = typeof(PowerShellRunner).Assembly.GetManifestResourceStream("Scripts." + name)
            ?? throw new ArgumentException($"Unknown script '{name}'.", nameof(name));
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    public Task<JsonElement> RunAsync(string script, object arguments, IProgress<string>? progress = null, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        log.Write(LogLevel.Info, $"{script} {JsonSerializer.Serialize(arguments, Json)}");
        return RunTextAsync(LoadScript("Common") + "\n" + LoadScript(script), arguments, progress, timeout, ct);
    }

    internal async Task<JsonElement> RunTextAsync(string scriptText, object arguments, IProgress<string>? progress = null, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            WorkingDirectory = Environment.SystemDirectory,
        };
        foreach (var argument in (string[])["-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "RemoteSigned", "-Command", Bootstrap])
            start.ArgumentList.Add(argument);

        string? result = null, error = null;
        var stderr = new StringBuilder();
        using var process = new Process { StartInfo = start };
        process.OutputDataReceived += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Data)) return;
            if (e.Data.StartsWith(ResultMarker, StringComparison.Ordinal)) result = Decode(e.Data[ResultMarker.Length..]);
            else if (e.Data.StartsWith(ErrorMarker, StringComparison.Ordinal)) error = Decode(e.Data[ErrorMarker.Length..]);
            else
            {
                var isCommand = e.Data.StartsWith("> ", StringComparison.Ordinal);
                log.Write(isCommand ? LogLevel.Command : LogLevel.Output, e.Data);
                if (isCommand) progress?.Report(e.Data[2..]);
            }
        };
        process.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) stderr.AppendLine(e.Data); };

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout ?? DefaultTimeout);
        try
        {
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            await process.StandardInput.WriteLineAsync(Encode(scriptText));
            await process.StandardInput.WriteLineAsync(Encode(JsonSerializer.Serialize(arguments, Json)));
            process.StandardInput.Close();
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            ct.ThrowIfCancellationRequested();
            throw Fail(Localizer.T("TimedOut"));
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception)
        {
            throw Fail(Localizer.T("PowerShellFailed", $"{e.Message} {stderr}".Trim()));
        }

        if (error is not null) throw Fail(Localizer.TranslateScript(error.Trim()));
        if (result is null) throw Fail(stderr.Length > 0 ? stderr.ToString().Trim() : Localizer.T("PowerShellNoResult", process.ExitCode));
        return JsonDocument.Parse(result).RootElement;
    }

    private NetworkOperationException Fail(string message)
    {
        log.Write(LogLevel.Error, message);
        return new NetworkOperationException(message);
    }

    private static string Encode(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));

    private static string Decode(string text) => Encoding.UTF8.GetString(Convert.FromBase64String(text));
}
