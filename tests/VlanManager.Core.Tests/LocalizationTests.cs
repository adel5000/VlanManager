using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using VlanManager.Core.Services;

namespace VlanManager.Core.Tests;

public class LocalizationTests
{
    private static readonly string Source = Path.Combine(FindRepository(), "src");

    /// <summary>Every test runs in English, or in Arabic when VLANMANAGER_TEST_LANGUAGE is "ar".</summary>
    [ModuleInitializer]
    internal static void ChooseLanguage()
    {
        var language = Environment.GetEnvironmentVariable("VLANMANAGER_TEST_LANGUAGE") == "ar" ? "ar" : "en-US";
        Localizer.Load(Read(language), language == "ar");
    }

    [Theory]
    [InlineData("DHCP \u0646\u0634\u0637", "\u200FDHCP \u0646\u0634\u0637")]
    [InlineData("\u0646\u0634\u0637 DHCP", "\u0646\u0634\u0637 DHCP")]
    [InlineData("DHCP", "DHCP")]
    public void ArabicTextThatStartsWithALatinWordIsStillRightToLeft(string text, string expected) =>
        Assert.Equal(expected, Localizer.Arrange(text));

    [Theory]
    [InlineData("02:1A:2B:3C:4D:5E", '\u202A')]
    [InlineData("192.168.10.10/24", '\u202A')]
    [InlineData("\u0634\u0628\u0643\u0629 10", '\u202B')]
    public void ValuesInsideArabicTextKeepTheirOwnDirection(string value, char mark) =>
        Assert.Equal($"\u200F{mark}{value}\u202C\u200F", Localizer.Embed(value));

    [Fact]
    public void LatinLabelsStayInFrontOfTheirValueInArabic() =>
        Assert.Equal("VLAN \u202A10\u202C\u200F: \u200F\u202Ax\u202C\u200F", Localizer.Arrange($"VLAN {Localizer.Embed("10")}: {Localizer.Embed("x")}"));

    [Fact]
    public void Arabic_covers_every_text_with_the_same_placeholders()
    {
        var (english, arabic) = (Read("en-US"), Read("ar"));
        Assert.Equal(english.Keys.Order(), arabic.Keys.Order());
        foreach (var (key, text) in english)
        {
            Assert.Equal(Placeholders(text), Placeholders(arabic[key]));
            // Names and abbreviations such as "VLAN {0}" are the same in both.
            if (arabic[key] == text) Assert.Matches(@"^(VLAN Manager|Trunk|[A-Z0-9 ]*)[ :]*(\{\d\}[ :]*)*$", text);
            else Assert.Matches(@"[\u0600-\u06FF]", arabic[key]);
        }
    }

    [Fact]
    public void Every_text_used_exists_and_every_text_is_used()
    {
        var used = new HashSet<string>();
        foreach (var file in Directory.EnumerateFiles(Source, "*", SearchOption.AllDirectories).Where(f => !Regex.IsMatch(f, @"[\\/](bin|obj)[\\/]")))
        {
            var pattern = Path.GetExtension(file) switch
            {
                // Also finds both halves of T(condition ? "One" : "Two", ...).
                ".cs" => @"\bT\((?:[^""();]*\?\s*""(?<key>\w+)""\s*:\s*)?""(?<key>\w+)""|FileAccess\(""(?<key>\w+)""",
                ".xaml" => @"app:Str Key=(?<key>\w+)",
                ".ps1" => @"\(Message '(?<key>\w+)'",
                _ => null,
            };
            if (pattern is not null) used.UnionWith(Regex.Matches(File.ReadAllText(file), pattern).SelectMany(m => m.Groups["key"].Captures).Select(c => c.Value));
        }
        Assert.Equal(Read("en-US").Keys.Order(), used.Order());
    }

    [Fact]
    public void No_interface_text_is_written_directly_in_xaml()
    {
        foreach (var file in Directory.EnumerateFiles(Path.Combine(Source, "VlanManager.App"), "*.xaml", SearchOption.AllDirectories).Where(f => !Regex.IsMatch(f, @"[\\/](bin|obj)[\\/]")))
            Assert.DoesNotMatch(@"\b(Text|Content|Header|Title|Message|Label|ToolTip|OnContent|OffContent)=""(?!VLAN Manager""|IPv4""|TCP""|UDP"")[A-Za-z]", File.ReadAllText(file));
    }

    [Fact]
    public void Script_errors_are_translated()
    {
        Assert.Equal(Localizer.T("AdapterDisabled", "Lab"), Localizer.TranslateScript("@@AdapterDisabled\tLab"));
        Assert.Equal("Access is denied.", Localizer.TranslateScript("Access is denied."));
    }

    private static string[] Placeholders(string text) => [.. Regex.Matches(text, @"\{\d\}").Select(m => m.Value).Distinct().Order()];

    private static Dictionary<string, string> Read(string language) => XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Strings", language, "Resources.resw"))
        .Root!.Elements("data").ToDictionary(d => d.Attribute("name")!.Value, d => d.Element("value")!.Value);

    private static string FindRepository()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder.FullName, "VlanManager.sln"))) folder = folder.Parent ?? throw new DirectoryNotFoundException("VlanManager.sln");
        return folder.FullName;
    }
}
