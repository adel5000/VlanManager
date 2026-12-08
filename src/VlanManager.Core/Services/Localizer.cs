using System.Globalization;
using System.Text.RegularExpressions;

namespace VlanManager.Core.Services;

/// <summary>
/// Display text in the current language. The app fills it from Strings/*/Resources.resw, so the services, the scripts
/// and the interface all share one set of translations.
/// </summary>
public static partial class Localizer
{
    /// <summary>Scripts report problems as this marker, a resource key and its arguments, separated by tabs.</summary>
    private const string ScriptMarker = "@@";
    private const char RightToLeftMark = '\u200F';

    private static IReadOnlyDictionary<string, string> _texts = new Dictionary<string, string>();

    public static bool IsRightToLeft { get; private set; }

    public static void Load(IReadOnlyDictionary<string, string> texts, bool rightToLeft)
    {
        _texts = texts;
        IsRightToLeft = rightToLeft;
    }

    public static string T(string key, params object?[] args)
    {
        var text = _texts.GetValueOrDefault(key, key);
        // Invariant, so that addresses and IDs always use the digits they are typed with.
        if (args.Length > 0) text = string.Format(CultureInfo.InvariantCulture, text, [.. args.Select(a => Isolate(Convert.ToString(a, CultureInfo.InvariantCulture)))]);
        return IsRightToLeft ? Arrange(text) : text;
    }

    /// <summary>
    /// Lets a Latin label and the value after it read as one unit ("VLAN 10", not "10 VLAN"). Arabic text that starts with
    /// a Latin word gets a right-to-left mark, because WinUI takes the direction of a text from its first letter.
    /// </summary>
    internal static string Arrange(string text)
    {
        text = LabelBeforeValue().Replace(text, "");
        return text.Any(IsArabic) && !IsArabic(text.FirstOrDefault(char.IsLetter)) && text[0] != RightToLeftMark ? RightToLeftMark + text : text;
    }

    private static bool IsArabic(char c) => c is >= '\u0590' and <= '\u08FF' or >= '\uFB1D' and <= '\uFEFC';

    [GeneratedRegex("(?<=[A-Za-z] )\u200F(?=\u202A)")]
    private static partial Regex LabelBeforeValue();

    /// <summary>Keeps a value in one piece while Arabic text surrounds it; see <see cref="Embed"/>.</summary>
    public static string Isolate(string? value) => string.IsNullOrEmpty(value) ? "" : IsRightToLeft ? Embed(value) : value;

    /// <summary>
    /// Wraps a value in Unicode direction marks. Without them the parts of a MAC address, a range or a command would be
    /// shown in the wrong order. These are the older embedding marks because WinUI ignores the newer isolates; the outer
    /// right-to-left marks stop two neighbouring values from merging into one left-to-right run.
    /// </summary>
    internal static string Embed(string value)
    {
        // A leading mark means that Arrange already found the text to be Arabic.
        var isArabic = IsArabic(value.FirstOrDefault(char.IsLetter)) || (value[0] == RightToLeftMark && value.Any(IsArabic));
        return $"{RightToLeftMark}{(isArabic ? '\u202B' : '\u202A')}{value}\u202C{RightToLeftMark}";
    }

    internal static string TranslateScript(string message)
    {
        if (!message.StartsWith(ScriptMarker, StringComparison.Ordinal)) return message;
        var parts = message[ScriptMarker.Length..].Split('\t');
        // Padding covers arguments that were empty and got trimmed.
        return T(parts[0].Trim(), [.. parts.Skip(1), "", "", ""]);
    }
}
