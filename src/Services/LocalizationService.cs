using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Markup;

namespace SimpleAutoBackup.Services;

public sealed class LocalizationService : INotifyPropertyChanged
{
    private static readonly string[] SupportedLanguages = ["en", "vi", "es", "zh"];
    private readonly Dictionary<string, Dictionary<string, string>> _catalogs;
    private string _language = "en";

    private LocalizationService()
    {
        var assembly = typeof(LocalizationService).Assembly;
        _catalogs = SupportedLanguages.ToDictionary(
            language => language,
            language =>
            {
                var resourceName = $"SimpleAutoBackup.Locales.{language}.json";
                using var stream = assembly.GetManifestResourceStream(resourceName)
                    ?? throw new InvalidDataException(
                        $"Embedded locale resource '{resourceName}' was not found.");
                return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)
                    ?? throw new InvalidDataException($"{language}.json must contain a JSON object.");
            },
            StringComparer.Ordinal);
    }

    public static LocalizationService Instance { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    public string this[string key] =>
        _catalogs[_language].TryGetValue(key, out var value)
            ? value
            : _catalogs["en"].TryGetValue(key, out var fallback)
                ? fallback
                : $"[{key}]";

    public string Format(string key, params object?[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, this[key], arguments);

    public string TranslateText(string text)
    {
        if (_language == "en")
        {
            return text;
        }

        var catalog = _catalogs["en"];
        var exactMatch = catalog.FirstOrDefault(entry =>
            string.Equals(entry.Value, text, StringComparison.Ordinal));
        if (exactMatch.Key is not null
            && _catalogs[_language].TryGetValue(exactMatch.Key, out var exactTranslation))
        {
            return exactTranslation;
        }

        foreach (var entry in catalog.Where(entry => entry.Value.Contains('{', StringComparison.Ordinal)))
        {
            var matches = Regex.Matches(entry.Value, @"\{(\d+)\}");
            if (matches.Count == 0)
            {
                continue;
            }

            var pattern = new StringBuilder("^");
            var argumentIndexes = new List<int>();
            var previousIndex = 0;
            foreach (Match placeholder in matches)
            {
                pattern.Append(Regex.Escape(entry.Value[previousIndex..placeholder.Index]));
                pattern.Append("([\\s\\S]*?)");
                argumentIndexes.Add(int.Parse(placeholder.Groups[1].Value, CultureInfo.InvariantCulture));
                previousIndex = placeholder.Index + placeholder.Length;
            }

            pattern.Append(Regex.Escape(entry.Value[previousIndex..]));
            pattern.Append('$');
            var match = Regex.Match(text, pattern.ToString(), RegexOptions.CultureInvariant);
            if (!match.Success
                || !_catalogs[_language].TryGetValue(entry.Key, out var translatedTemplate))
            {
                continue;
            }

            var arguments = new object?[argumentIndexes.Max() + 1];
            for (var index = 0; index < argumentIndexes.Count; index++)
            {
                var argumentIndex = argumentIndexes[index];
                arguments[argumentIndex] ??= match.Groups[index + 1].Value;
            }

            return string.Format(CultureInfo.CurrentCulture, translatedTemplate, arguments);
        }

        return text;
    }

    public void SetLanguage(string language)
    {
        if (!SupportedLanguages.Contains(language, StringComparer.Ordinal))
        {
            throw new ArgumentOutOfRangeException(nameof(language), language, "Unsupported language.");
        }

        var cultureName = language switch
        {
            "vi" => "vi-VN",
            "es" => "es-ES",
            "zh" => "zh-CN",
            _ => "en-US",
        };
        var culture = CultureInfo.GetCultureInfo(cultureName);
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;

        if (_language == language)
        {
            return;
        }

        _language = language;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
    }
}

[MarkupExtensionReturnType(typeof(object))]
public sealed class TranslateExtension(string key) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new System.Windows.Data.Binding($"[{key}]")
        {
            Source = LocalizationService.Instance,
            Mode = System.Windows.Data.BindingMode.OneWay,
        }.ProvideValue(serviceProvider);
}
