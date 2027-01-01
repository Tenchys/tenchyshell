namespace TenchyShell.App;

/// <summary>Resumen de los atajos rechazados durante la preparación de la sesión.</summary>
internal sealed class StartupHotkeyNotice
{
    private readonly Dictionary<int, Entry> entries = new();

    internal sealed record Entry(string Action, string Combination, string Reason);

    public static bool ShouldShow(bool automatedBenchmark, bool packagedDiagnostic, bool timedExit) =>
        !automatedBenchmark && !packagedDiagnostic && !timedExit;

    public void Add(int id, string action, string combination, string reason) =>
        entries.TryAdd(id, new(action, combination, reason));

    public string? CreateText()
    {
        if (entries.Count == 0) return null;
        var lines = entries.Values.Select(entry => $"{entry.Action} ({entry.Combination}) — {entry.Reason}");
        return $"No se pudieron registrar {entries.Count} atajo(s). El resto de la sesión seguirá funcionando.\r\n\r\n" +
            string.Join("\r\n", lines) +
            "\r\n\r\nRevisa los atajos en la configuración TOML o libera la combinación en la otra aplicación. Los detalles están en los logs.";
    }
}
