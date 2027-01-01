namespace TenchyShell.Core.Applications;

/// <summary>Identifica el formato de una aplicación empaquetada, familia!aplicación.</summary>
public static class ApplicationUserModelId
{
    public static bool IsPackaged(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var separator = value.IndexOf('!');
        if (separator <= 0 || separator != value.LastIndexOf('!') || separator == value.Length - 1) return false;
        var family = value[..separator];
        var publisherSeparator = family.LastIndexOf('_');
        if (publisherSeparator is < 3 or > 50 || family.Length - publisherSeparator - 1 != 13) return false;
        return family[..publisherSeparator].All(IsIdentifierCharacter) &&
               family[(publisherSeparator + 1)..].All(char.IsAsciiLetterOrDigit) &&
               value[(separator + 1)..].All(IsIdentifierCharacter);
    }

    private static bool IsIdentifierCharacter(char character) =>
        char.IsAsciiLetterOrDigit(character) || character is '.' or '-';
}
