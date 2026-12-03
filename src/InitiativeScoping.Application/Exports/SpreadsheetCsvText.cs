namespace InitiativeScoping.Application.Exports;

public static class SpreadsheetCsvText
{
    public static string Escape(string text, char[] whiteSpaceChars)
    {
        var value = text.Trim(whiteSpaceChars);
        return IsUnsafe(value) ? "'" + value : value;
    }

    public static string? Restore(string? value) =>
        value is ['\'', ..] && IsUnsafe(value[1..]) ? value[1..] : value;

    private static bool IsUnsafe(string value) =>
        value is ['=' or '+' or '-' or '@' or '\t' or '\r' or '\n' or '\'', ..];
}
