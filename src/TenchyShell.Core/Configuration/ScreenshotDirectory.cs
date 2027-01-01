namespace TenchyShell.Core.Configuration;

public static class ScreenshotDirectory
{
    public static bool IsValid(string? path)
    {
        if (!IsValidSyntax(path)) return false;
        if (!OperatingSystem.IsWindows()) return true;
        try { return new DriveInfo(path![..2] + "\\").DriveType != DriveType.Network; }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    public static bool IsValidSyntax(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains('%') || path.Length < 4 ||
            !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] is not ('/' or '\\'))
            return false;

        var segments = path[3..].Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0) return false;
        return segments.All(segment => segment is not ("." or "..") &&
            !segment.EndsWith(' ') && !segment.EndsWith('.') &&
            !segment.Any(character => character < 32 || "<>:\"|?*".Contains(character)) &&
            !IsDeviceName(segment));
    }

    public static bool IsLocalVolume(string path)
    {
        if (!IsValid(path)) return false;
        try
        {
            return new DriveInfo(path[..2] + "\\").DriveType is
                DriveType.Fixed or DriveType.Removable or DriveType.Ram;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    private static bool IsDeviceName(string segment)
    {
        var name = segment.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        if (name is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" or "CLOCK$") return true;
        return name.Length == 4 && (name.StartsWith("COM", StringComparison.Ordinal) ||
            name.StartsWith("LPT", StringComparison.Ordinal)) && "123456789¹²³".Contains(name[3]);
    }
}
