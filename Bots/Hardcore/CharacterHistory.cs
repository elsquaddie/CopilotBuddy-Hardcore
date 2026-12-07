using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Bots.Hardcore;

internal sealed record MissingTrainer(uint Map, int Entry, DateTimeOffset ExpiresAt);

internal sealed record CharacterHistory(int TrainingLevel = 0, MissingTrainer[]? MissingTrainers = null,
    int JumpSamples = 0, float VerifiedJumpRise = 0, float VerifiedJumpDistance = 0)
{
    public static string FileName(string realm, ulong player) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{realm.ToUpperInvariant()}:{player:X16}"))) + ".json";

    public CharacterHistory WithTrainingCheck(int level) => this with { TrainingLevel = Math.Max(TrainingLevel, level) };

    public HashSet<int> MissingOn(uint map, DateTimeOffset now) =>
        (MissingTrainers ?? []).Where(item => item.Map == map && item.Entry > 0 && item.ExpiresAt > now)
            .Select(item => item.Entry).ToHashSet();

    public CharacterHistory WithMissingTrainer(uint map, int entry, DateTimeOffset now) => this with
    {
        MissingTrainers = (MissingTrainers ?? []).Where(item => item.ExpiresAt > now && (item.Map != map || item.Entry != entry))
            .TakeLast(31).Append(new(map, entry, now.AddHours(24))).ToArray()
    };

    public CharacterHistory WithJump(float rise, float distance) => this with
    {
        JumpSamples = Math.Min(16, Math.Max(0, JumpSamples) + 1),
        VerifiedJumpRise = JumpSamples > 0 ? Math.Min(VerifiedJumpRise, rise) : rise,
        VerifiedJumpDistance = JumpSamples > 0 ? Math.Min(VerifiedJumpDistance, distance) : distance
    };

    public static CharacterHistory Load(string path) => File.Exists(path) ?
        JsonSerializer.Deserialize<CharacterHistory>(File.ReadAllText(path)) ?? new() : new();

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(this));
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
