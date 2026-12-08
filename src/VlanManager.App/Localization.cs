using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Markup;
using Microsoft.Windows.ApplicationModel.Resources;
using Microsoft.Windows.Globalization;
using VlanManager.Core.Services;

namespace VlanManager.App;

/// <summary>XAML text from Strings/*/Resources.resw: {app:Str Key=Save}.</summary>
[MarkupExtensionReturnType(ReturnType = typeof(string))]
public sealed partial class Str : MarkupExtension
{
    public string Key { get; set; } = "";

    protected override object ProvideValue() => Localizer.T(Key);
}

/// <summary>The language's own direction, for labels inside controls that are locked to left-to-right.</summary>
[MarkupExtensionReturnType(ReturnType = typeof(FlowDirection))]
public sealed partial class Flow : MarkupExtension
{
    protected override object ProvideValue() => Languages.Direction;
}

public static class Languages
{
    private const string Preference = "language";

    public static readonly (string Tag, string Name)[] All = [("en-US", "English"), ("ar", "العربية")];

    public static string Current { get; private set; } = "en-US";

    public static FlowDirection Direction => Localizer.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    /// <summary>Starts in the saved language, or else in the one Windows uses.</summary>
    public static void Start()
    {
        var saved = Preferences.Read(Preference);
        Load(All.Any(l => l.Tag == saved) ? saved! : System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar" ? "ar" : "en-US");
    }

    public static void Switch(string tag)
    {
        Load(tag);
        Preferences.Write(Preference, tag);
    }

    private static void Load(string tag)
    {
        Current = tag;
        // For the text inside WinUI's own controls, such as Copy and Paste menus.
        ApplicationLanguages.PrimaryLanguageOverride = tag;
        var manager = new ResourceManager();
        var context = manager.CreateResourceContext();
        context.QualifierValues["Language"] = tag;
        var map = manager.MainResourceMap.GetSubtree("Resources");
        var texts = new Dictionary<string, string>();
        for (uint i = 0; i < map.ResourceCount; i++)
        {
            var (key, value) = map.GetValueByIndex(i, context);
            texts[key] = value.ValueAsString;
        }
        Localizer.Load(texts, tag == "ar");
    }
}

/// <summary>Small choices kept as one text file each, next to the profiles.</summary>
public static class Preferences
{
    private static string PathFor(string name) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VlanManager", name + ".txt");

    public static string? Read(string name)
    {
        try { return File.Exists(PathFor(name)) ? File.ReadAllText(PathFor(name)).Trim() : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public static void Write(string name, string value)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PathFor(name))!);
            File.WriteAllText(PathFor(name), value);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The choice still applies to this session.
        }
    }
}
