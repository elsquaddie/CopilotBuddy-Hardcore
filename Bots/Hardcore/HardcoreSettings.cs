using System.IO;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Styx.Helpers;
using Styx.Logic.Pathing;

namespace Bots.Hardcore;

internal sealed class HardcoreSettings
{
    public string CalibrationId { get; init; } = "local-realm";
    public int StopLevel { get; init; } = 30;
    public double UnknownRadius { get; init; } = 60;
    public SocialAssistLink[] ConfirmedAssistLinks { get; init; } = [];
    public uint[] RootableMeleeEntries { get; init; } = [];
    public uint[] NeverPullEntries { get; init; } = [];
    public string[] WhisperAutoReplyTo { get; init; } = [];
    public bool EnableShadowmeldEscape { get; init; }
    public bool EnableHerbalism { get; init; }
    public bool EnableTravelJumps { get; init; }
    public bool EnableDecisionsDetours { get; init; }
    public bool EnableNeutralExperience { get; init; } = true;
    public bool AllowNeutralPulls { get; init; } = true;
    public bool SellGreyOnCapitalVisit { get; init; }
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
            settings.UnknownRadius is < 45 or > 150 || settings.ConfirmedAssistLinks == null ||
            settings.ConfirmedAssistLinks.Any(link => link.CallerEntry == 0 || link.HelperEntry == 0) ||
            settings.RootableMeleeEntries == null ||
            settings.NeverPullEntries == null || settings.WhisperAutoReplyTo == null || settings.WhisperText == null)
            throw new InvalidDataException("Hardcore/settings.json has invalid values");
        return settings;
    }

    private string Database => Path.Combine(Folder, $"aggro-{CalibrationId}.json");
    public RadiusBook LoadBook() => new(File.Exists(Database)
        ? JsonSerializer.Deserialize<RadiusSample[]>(File.ReadAllText(Database)) ?? [] : []);
    public void Save(RadiusBook book) => Write(Database, book.Samples);

    private static void Write<T>(string path, T data)
    {
        string pending = path + ".tmp";
        File.WriteAllText(pending, JsonSerializer.Serialize(data, Json));
        File.Move(pending, path, true);
    }

    public static WoWPoint[] CheckProfile(string? path, out Dictionary<uint, int>? catalog)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            throw new InvalidDataException("Load a local Hardcore quest profile first.");
        using var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        var document = XDocument.Load(reader);
        catalog = null;
        if (document.Root?.Element("QuestOrder") is { } order && (bool?)order.Attribute("HardcoreCatalog") == true)
        {
            catalog = new();
            foreach (var pickup in order.Elements("PickUp"))
            {
                if ((uint?)pickup.Attribute("QuestId") is not { } id || id == 0 ||
                    (int?)pickup.Attribute("HardcoreMinLevel") is not { } level || level is < 1 or > 30 ||
                    !catalog.TryAdd(id, level))
                    throw new InvalidDataException("A Hardcore catalog requires a unique quest ID and a safe minimum level for each pickup.");
            }
        }
        var hotspots = new HashSet<WoWPoint>();
        foreach (var element in document.Descendants())
        {
            string name = element.Name.LocalName;
            if (name.Equals("CustomBehavior", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Code", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("RunCode", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("UseTransport", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Hardcore blocks profile action {name}; load an audited profile: {Path.GetFileName(path)}");
            if (name.Equals("Hotspot", StringComparison.OrdinalIgnoreCase) &&
                Coordinate(element, "X", out float x) && Coordinate(element, "Y", out float y) && Coordinate(element, "Z", out float z))
            {
                var point = new WoWPoint(x, y, z);
                if (HardcoreTelemetry.Valid(point)) hotspots.Add(point);
            }
        }
        return hotspots.ToArray();
    }

    private static bool Coordinate(XElement element, string name, out float coordinate) =>
        float.TryParse((string?)element.Attribute(name), NumberStyles.Float, CultureInfo.InvariantCulture, out coordinate);
}
