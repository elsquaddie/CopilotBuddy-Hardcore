using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Styx.Helpers;

namespace Bots.Hardcore;

internal sealed class HardcoreSettings
{
    public string CalibrationId { get; init; } = "local-realm";
    public int StopLevel { get; init; } = 30;
    public double UnknownRadius { get; init; } = 60;
    public double AggroRate { get; init; } = 1;
    public double AggroMargin { get; init; } = 5;
    public Dictionary<uint, double> DetectionRange { get; init; } = [];
    public uint[] RootableMeleeEntries { get; init; } = [];
    public uint[] NeverPullEntries { get; init; } = [];
    public string[] WhisperAutoReplyTo { get; init; } = [];
    public bool EnableShadowmeldEscape { get; init; }
    public bool EnableHerbalism { get; init; }
    public string WhisperText { get; init; } = "[Автоответ] Сейчас занят. Прочитаю сообщение, когда вернусь.";

    private static string Folder => Path.Combine(Logging.ApplicationPath, "Hardcore");
    private static JsonSerializerOptions Json => new() { WriteIndented = true };
    public static HardcoreSettings Load()
    {
        Directory.CreateDirectory(Folder);
        string path = Path.Combine(Folder, "settings.json");
        if (!File.Exists(path)) Write(path, new HardcoreSettings());
        var settings = JsonSerializer.Deserialize<HardcoreSettings>(File.ReadAllText(path)) ?? throw new InvalidDataException(path);
        if (!Regex.IsMatch(settings.CalibrationId ?? "", @"\A[A-Za-z0-9_-]{1,40}\z") ||
            settings.StopLevel is < 2 or > 30 || !double.IsFinite(settings.UnknownRadius) ||
            settings.UnknownRadius is < 45 or > 150 || !double.IsFinite(settings.AggroRate) ||
            settings.AggroRate is < .5 or > 3 || !double.IsFinite(settings.AggroMargin) || settings.AggroMargin is < 2 or > 20 ||
            settings.DetectionRange == null || settings.DetectionRange.Values.Any(v => !double.IsFinite(v) || v is < 0 or > 100) ||
            settings.RootableMeleeEntries == null ||
            settings.NeverPullEntries == null || settings.WhisperAutoReplyTo == null || settings.WhisperText == null)
            throw new InvalidDataException("Hardcore/settings.json has invalid values");
        return settings;
    }

    private string Database => Path.Combine(Folder, $"aggro-{CalibrationId}.json");
    public RadiusBook LoadBook() => new(File.Exists(Database)
        ? JsonSerializer.Deserialize<RadiusSample[]>(File.ReadAllText(Database)) ?? [] : [],
        prior: new AggroPrior(AggroRate, AggroMargin, DetectionRange));
    public void Save(RadiusBook book) => Write(Database, book.Samples);

    private static void Write<T>(string path, T data)
    {
        string pending = path + ".tmp";
        File.WriteAllText(pending, JsonSerializer.Serialize(data, Json));
        File.Move(pending, path, true);
    }

    public static void CheckProfile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            throw new InvalidDataException("Load a local Hardcore quest profile first.");
        using var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        var document = XDocument.Load(reader);
        foreach (var element in document.Descendants())
        {
            string name = element.Name.LocalName;
            if (name.Equals("CustomBehavior", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Code", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("RunCode", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("UseTransport", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Hardcore blocks profile action {name}; load an audited profile: {Path.GetFileName(path)}");
        }
    }
}
