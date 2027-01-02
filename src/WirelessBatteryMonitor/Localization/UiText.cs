using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows.Markup;
using WirelessBatteryMonitor.Models;

namespace WirelessBatteryMonitor.Localization;

public static class UiText
{
    private sealed record Catalog(
        Dictionary<string, string> English,
        Dictionary<string, string> XamlRussian);

    private static readonly Lazy<Catalog> Strings = new(() =>
    {
        using Stream stream = typeof(UiText).Assembly
            .GetManifestResourceStream("WirelessBatteryMonitor.Localization.Strings.json")
            ?? throw new InvalidOperationException("The UI translation catalog is missing.");
        return JsonSerializer.Deserialize<Catalog>(stream)
            ?? throw new InvalidOperationException("The UI translation catalog is empty.");
    });

    public static AppLanguage Language { get; set; }
    public static bool IsEnglish => Language == AppLanguage.English;

    public static string Get(string russian) => Get(russian, Language);

    public static string Get(string russian, AppLanguage language) =>
        language == AppLanguage.English && Strings.Value.English.TryGetValue(russian, out var english)
            ? english
            : russian;

    public static string Format(string russian, params object?[] values) =>
        string.Format(IsEnglish ? CultureInfo.GetCultureInfo("en-US") : CultureInfo.CurrentCulture, Get(russian), values);

    internal static string FromXaml(string key) =>
        Strings.Value.XamlRussian.TryGetValue(key, out var russian) ? Get(russian) : key;

    public static string SelectReleaseNotes(string body) => SelectReleaseNotes(body, Language);

    public static string SelectReleaseNotes(string body, AppLanguage language)
    {
        const string englishMarker = "<!-- language:en -->";
        const string russianMarker = "<!-- language:ru -->";
        int russian = body.IndexOf(russianMarker, StringComparison.Ordinal);
        int english = body.IndexOf(englishMarker, StringComparison.Ordinal);
        if (russian < 0 || english <= russian)
            return body;

        return (language == AppLanguage.English
            ? body[(english + englishMarker.Length)..]
            : body[(russian + russianMarker.Length)..english]).Trim();
    }
}

[MarkupExtensionReturnType(typeof(string))]
public sealed class TextExtension(string key) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) => UiText.FromXaml(key);
}
