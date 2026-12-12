using System.IO;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Styx.Helpers;
using Styx.Logic.Pathing;

namespace Bots.Hardcore;

internal readonly record struct GrindWaypoint(uint Zone, int MinLevel, int MaxLevel, WoWPoint Point);

internal sealed class HardcoreSettings
{
    public string CalibrationId { get; init; } = "local-realm";
    public int StopLevel { get; init; } = 30;
    public int PlayerbotsStopLevel { get; init; } = 80;
    public double UnknownRadius { get; init; } = 60;
    public SocialAssistLink[] ConfirmedAssistLinks { get; init; } = [];
    public uint[] RootableMeleeEntries { get; init; } = [];
    public uint[] NeverPullEntries { get; init; } = [];
    public string[] WhisperAutoReplyTo { get; init; } = [];
    public bool EnableShadowmeldEscape { get; init; }
    public bool EnableHerbalism { get; init; }
    public bool EnableSoloFeralMelee { get; init; }
    public bool EnableTravelJumps { get; init; }
    public bool EnableDecisionsDetours { get; init; }
    public bool EnableLevelingDecisions { get; init; }
    public bool EnableNeutralExperience { get; init; } = true;
    public bool EnablePlayerbotsGrinding { get; init; } = true;
    public bool AllowNeutralPulls { get; init; } = true;
    public bool SellGreyOnCapitalVisit { get; init; }
    public bool RestockAtVendor { get; init; }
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
            (settings.StopLevel is < 2 or > 30) || (settings.PlayerbotsStopLevel is < 2 or > 80) ||
            !double.IsFinite(settings.UnknownRadius) ||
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

    public static WoWPoint[] CheckProfile(string? path, uint currentMap, out Dictionary<uint, CatalogRule>? catalog,
        out GrindWaypoint[] grindPoints)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            throw new InvalidDataException("Load a local Hardcore quest profile first.");
        using var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        var document = XDocument.Load(reader);
        catalog = null;
        uint legacyMap = (uint)Math.Max(0, (int?)document.Root?.Element("ContinentID") ?? 1);
        var points = new List<GrindWaypoint>();
        foreach (var area in document.Root!.Elements("HardcoreGrindArea"))
        {
            if ((uint?)area.Attribute("Map") != currentMap) continue;
            int minimum = (int)area.Attribute("MinLevel")!, maximum = (int)area.Attribute("MaxLevel")!;
            uint zone = (uint)area.Attribute("Zone")!;
            if (zone == 0 || minimum < 1 || maximum < minimum || maximum > 80)
                throw new InvalidDataException("Invalid Hardcore grind area level or zone.");
            foreach (var element in area.Elements("Point"))
            {
                if (!Coordinate(element, "X", out var x) || !Coordinate(element, "Y", out var y) ||
                    !Coordinate(element, "Z", out var z) || !HardcoreTelemetry.Valid(new WoWPoint(x, y, z)))
                    throw new InvalidDataException("Invalid Hardcore grind waypoint.");
                points.Add(new(zone, minimum, maximum, new(x, y, z)));
            }
        }
        grindPoints = points.ToArray();
        if (document.Root?.Element("QuestOrder") is { } order && (bool?)order.Attribute("HardcoreCatalog") == true)
        {
            catalog = new();
            foreach (var pickup in order.Elements("PickUp"))
            {
                if ((uint?)pickup.Attribute("QuestId") is not { } id || id == 0 ||
                    (int?)pickup.Attribute("HardcoreMinLevel") is not { } level || level is < 1 or > 80 ||
                    !catalog.TryAdd(id, new(level, (int?)pickup.Attribute("HardcoreRequiredLevel") ?? 1,
                        (uint?)pickup.Attribute("HardcoreZone") ?? 0, (uint?)pickup.Attribute("HardcorePrevious") ?? 0,
                        (uint?)pickup.Attribute("HardcoreTurnInZone") ?? 0,
                        (uint?)pickup.Attribute("HardcoreMap") ?? legacyMap,
                        (uint?)pickup.Attribute("HardcoreTurnInMap") ?? legacyMap,
                        (int?)pickup.Attribute("HardcorePickupOrder") ?? int.MaxValue,
                        (int?)pickup.Attribute("HardcoreWorkOrder") ?? int.MaxValue)))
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
                ((uint?)element.Ancestors("Quest").FirstOrDefault()?.Attribute("HardcoreMap") ?? legacyMap) == currentMap &&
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
