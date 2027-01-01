using TenchyShell.Core.Configuration;

namespace TenchyShell.Win32;

public readonly record struct HotkeyCombination(uint Modifiers, uint VirtualKey);

public static class HotkeyParser
{
    public static bool TryParse(string value, out HotkeyCombination combination, out string error)
    {
        var success = HotkeySyntax.TryParse(value, out var parsed, out error);
        combination = new HotkeyCombination(parsed.Modifiers, parsed.VirtualKey);
        return success;
    }
}
