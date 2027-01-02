using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using WirelessBatteryMonitor.Localization;
using WirelessBatteryMonitor.Models;
using Xunit;

namespace WirelessBatteryMonitor.Tests;

public sealed class LocalizationTests
{
    [Theory]
    [InlineData(AppLanguage.English, "Devices")]
    [InlineData(AppLanguage.Russian, "Устройства")]
    public void UiText_SelectsRequestedLanguage(AppLanguage language, string expected)
    {
        Assert.Equal(expected, UiText.Get("Устройства", language));
        Assert.Equal("USB", UiText.Get("USB", language));
    }

    [Fact]
    public void ReleaseNotes_SelectLanguageAndKeepLegacyNotes()
    {
        const string body = "<!-- language:ru -->\nРусский текст\n<!-- language:en -->\nEnglish text";
        Assert.Equal("English text", UiText.SelectReleaseNotes(body, AppLanguage.English));
        Assert.Equal("Русский текст", UiText.SelectReleaseNotes(body, AppLanguage.Russian));
        Assert.Equal("Previous release", UiText.SelectReleaseNotes("Previous release", AppLanguage.English));
    }

    [Fact]
    public void Catalog_CoversAllXamlKeysAndKeepsFormatArguments()
    {
        using var stream = typeof(UiText).Assembly
            .GetManifestResourceStream("WirelessBatteryMonitor.Localization.Strings.json")!;
        using var catalog = JsonDocument.Parse(stream);
        var english = catalog.RootElement.GetProperty("English");

        foreach (var item in catalog.RootElement.GetProperty("XamlRussian").EnumerateObject())
        {
            string key = item.Value.GetString()!;
            Assert.True(english.TryGetProperty(key, out _), $"Missing translation for {item.Name}: {key}");
        }

        foreach (var item in english.EnumerateObject())
        {
            string translation = item.Value.GetString()!;
            Assert.NotEmpty(translation.Trim());
            if (!Regex.IsMatch(item.Name, @"\{\d+")) continue;

            var source = CompositeFormat.Parse(item.Name);
            var target = CompositeFormat.Parse(translation);
            Assert.Equal(source.MinimumArgumentCount, target.MinimumArgumentCount);
        }
    }
}
