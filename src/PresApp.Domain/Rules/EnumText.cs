namespace PresApp.Domain.Rules;

public static class EnumText
{
    /// <summary>Enum.TryParse that only takes the names of the values: a number ("99") is not one.</summary>
    public static bool TryParse<T>(string? text, out T value, bool ignoreCase = false) where T : struct, Enum =>
        Enum.TryParse(text, ignoreCase, out value) && Enum.IsDefined(value) && !int.TryParse(text, out _);
}
