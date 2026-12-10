using System.Globalization;

namespace StoryForge.App;

/// <summary>
/// Every CLI number is read here, with the invariant culture, so the same
/// argument gives the same value on every machine whatever the machine's
/// culture does with signs and separators.
/// </summary>
public static class NumericArguments
{
    /// <summary>
    /// Reads a whole number. <see cref="NumberStyles.Integer"/> accepts a sign and
    /// surrounding white space only, so a group separator cannot change the value.
    /// A range check stays with the command that owns the option.
    /// </summary>
    public static bool TryParseInteger(string? value, out int parsed) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed);

    /// <summary>
    /// Reads a decimal number. <see cref="NumberStyles.Float"/> accepts a sign, a
    /// decimal point and an exponent, and nothing else. A command that needs a
    /// positive value keeps its own range check, so a negative value fails there
    /// with the same message as an unreadable one.
    /// </summary>
    public static bool TryParseDecimal(string? value, out double parsed) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed);
}
