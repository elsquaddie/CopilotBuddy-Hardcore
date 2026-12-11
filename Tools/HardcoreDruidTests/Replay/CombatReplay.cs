using System.Globalization;
using System.Text.Json;

namespace Bots.Hardcore.Replay;

// The log omits guard pulses, GUIDs and some feasibility inputs. The line range describes one encounter.
internal static class CombatReplay
{
    public static void Run(string path, int firstLine, int lastLine)
    {
        var historical = new BaselineFightPolicy();
        var current = new FightPolicy();
        bool opened = false;
        int lineNumber = 0;
        foreach (string line in File.ReadLines(path))
        {
            if (++lineNumber < firstLine) continue;
            if (lineNumber > lastLine) break;
            if (line.Contains("[N] [Hardcore] opening on ", StringComparison.Ordinal)) opened = true;
            const string marker = "[HardcoreCombat] ";
            int offset = line.IndexOf(marker, StringComparison.Ordinal);
            if (offset >= 0)
            {
                using var observation = JsonDocument.Parse(line[(offset + marker.Length)..]);
                var datum = observation.RootElement;
                double now = TimeSpan.ParseExact(line[1..13], @"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture).TotalSeconds;
                var frame = ToFrame(datum, now, opened);
                var a = historical.Decide(frame);
                var b = current.Decide(frame);
                var observed = datum.GetProperty("action").GetString();
                bool diverged = b.Action.ToString() != observed;
                string phase = diverged ? "divergence" : "matched";
                string enemies = string.Join(",", datum.GetProperty("enemies").EnumerateArray()
                    .Select(enemy => $"{enemy.GetProperty("id")}:{enemy.GetProperty("hpPoints")}hp@{enemy.GetProperty("distance")}yd"));
                Console.WriteLine(FormattableString.Invariant(
                    $"{lineNumber} {line[..14]} {datum.GetProperty("hpPoints")}hp ({frame.Health}%) {datum.GetProperty("manaPoints")}mp [{enemies}] {observed} {a.Action} {b.Action} {phase}; {b.Reason}; {current.Outlook}"));
                if (diverged || observed != a.Action.ToString()) break;
            }
            if (line.Contains("[N] [Hardcore] patrol about to reach fight;", StringComparison.Ordinal))
            {
                historical.Retreat("patrol about to reach fight");
                current.Retreat("patrol about to reach fight");
            }
        }
    }

    private static FightFrame ToFrame(JsonElement datum, double now, bool opened)
    {
        var enemies = datum.GetProperty("enemies").EnumerateArray().ToArray();
        var threats = enemies.Select(enemy => new Threat(enemy.GetProperty("id").GetUInt64(),
            enemy.GetProperty("rootable").GetBoolean(), 0, enemy.GetProperty("unsafeEnemy").GetBoolean(),
            enemy.GetProperty("hp").GetDouble(), MeleeRange: enemy.GetProperty("melee").GetBoolean(),
            Aggressive: enemy.TryGetProperty("aggressive", out var aggressive) && aggressive.GetBoolean())).ToArray();
        var spells = datum.GetProperty("spells").EnumerateArray().ToArray();
        int mana = datum.GetProperty("manaPoints").GetInt32();
        bool Affordable(JsonElement spell) => spell.GetProperty("safe").GetBoolean() &&
            (spell.GetProperty("cost").GetInt32() <= mana ||
             datum.GetProperty("castId").GetInt32() == spell.GetProperty("id").GetInt32());
        int? HealCast(int spellId) => spells
            .Where(spell => spell.GetProperty("baseId").GetInt32() == spellId && Affordable(spell))
            .Select(spell => (int?)spell.GetProperty("castMs").GetInt32()).FirstOrDefault();
        var hotActive = datum.GetProperty("auras").EnumerateArray()
            .Select(aura => aura.GetProperty("id").GetInt32()).ToHashSet();
        bool HasRejuvenation(JsonElement spell) => spell.GetProperty("baseId").GetInt32() == 774 &&
            hotActive.Contains(spell.GetProperty("id").GetInt32());
        var heal = HealCast(8936) ?? HealCast(5185) ??
            (spells.Any(HasRejuvenation) ? null : HealCast(774));
        return new FightFrame(true, datum.GetProperty("level").GetInt32(), true,
            datum.GetProperty("hp").GetDouble(), datum.GetProperty("mana").GetDouble(), threats, Now: now,
            RootsKnown: spells.Any(spell => spell.GetProperty("baseId").GetInt32() == 339 && Affordable(spell)),
            CanHeal: threats is [{ Unsafe: false }] && heal.HasValue, ExpectedContact: opened,
            HealthLossPerSecond: datum.GetProperty("hpLossPerSecond").GetDouble(), HealCastMs: heal ?? 0,
            LatencyMs: datum.GetProperty("latencyMs").GetDouble(),
            NearestEnemyYards: enemies.Length == 0 ? null : enemies.Min(e => e.GetProperty("distance").GetDouble()));
    }
}
