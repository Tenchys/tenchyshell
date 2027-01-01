namespace TenchyShell.Tui;

/// <summary>Localiza el resumidor distribuido con los binarios de TenchyShell.</summary>
public static class TelemetrySummaryScriptLocator
{
    public const string ScriptFileName = "summarize-live-telemetry.ps1";

    public static string? Find(string? applicationDirectory = null)
    {
        var directory = applicationDirectory ?? AppContext.BaseDirectory;
        if (!Path.IsPathFullyQualified(directory)) return null;

        var scriptPath = Path.Combine(directory, "scripts", ScriptFileName);
        return File.Exists(scriptPath) ? scriptPath : null;
    }
}
