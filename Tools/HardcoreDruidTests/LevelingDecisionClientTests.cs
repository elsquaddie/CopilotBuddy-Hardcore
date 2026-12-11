using System.Text.Json;
using Bots.Hardcore;

internal static class LevelingDecisionClientTests
{
    public static void Run(Action<bool, string> check)
    {
        string directory = Path.Combine(Path.GetTempPath(), "leveling-client-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            LevelingOption[] options = [new("a", 10, 4, 1, "one"), new("b", 11, 5, 2, "two")];
            var client = new LevelingDecisionClient();
            string requestPath = Path.Combine(directory, "leveling-request.json");
            string responsePath = Path.Combine(directory, "leveling-response.json");
            const string secret = "character-realm-private-state";
            client.Choose(directory, secret, 5, 1, 2, 0, [options[0]]);
            check(!client.IsPending && !File.Exists(requestPath), "leveling advisor skips a single option");
            client.Choose(directory, secret, 5, 1, 2, 0, options);
            string requestText = File.ReadAllText(requestPath);
            using var request = JsonDocument.Parse(requestText);
            Guid id = request.RootElement.GetProperty("Id").GetGuid();
            check(client.IsPending && request.RootElement.GetProperty("Options").GetArrayLength() == 2 &&
                !requestText.Contains(secret, StringComparison.Ordinal) && !requestText.Contains(directory, StringComparison.Ordinal),
                "leveling request includes choices without local state or path");
            void Reply(Guid replyId, string choice) => File.WriteAllText(responsePath,
                JsonSerializer.Serialize(new { Id = replyId, Choice = choice }));
            string? Choose(string state, IReadOnlyList<LevelingOption> current) => client.Choose(directory, state, 5, 1, 2, 0, current);
            Reply(Guid.NewGuid(), "a");
            Thread.Sleep(300);
            check(Choose(secret, options) == null && client.IsPending, "reject another request's reply");
            Reply(id, "unlisted");
            Thread.Sleep(300);
            check(Choose(secret, options) == null && client.IsPending, "reject unlisted leveling choice");
            Reply(id, "b");
            Thread.Sleep(300);
            check(Choose(secret, options) == "b" && !client.IsPending, "accept a current listed leveling choice");
            check(Choose("changed", options) == null && client.IsPending, "changed state invalidates the previous reply");
            check(Choose(secret, [options[0], options[1] with { QuestLevel = 6 }]) == null && client.IsPending,
                "changed option data invalidates the previous reply");

            var expired = new LevelingDecisionClient();
            expired.Choose(directory, "expiry", 5, 1, 2, 0, options);
            using var expiringRequest = JsonDocument.Parse(File.ReadAllText(requestPath));
            var expiringId = expiringRequest.RootElement.GetProperty("Id").GetGuid();
            Thread.Sleep(TimeSpan.FromSeconds(12.2));
            Reply(expiringId, "a");
            check(expired.Choose(directory, "expiry", 5, 1, 2, 0, options) == null && !expired.IsPending,
                "reject a reply after the leveling request expires");

            string fileAsDirectory = Path.Combine(directory, "file");
            File.WriteAllText(fileAsDirectory, "blocked");
            var unavailable = new LevelingDecisionClient();
            check(unavailable.Choose(fileAsDirectory, "state", 5, 1, 2, 0, options) == null && !unavailable.IsPending,
                "filesystem errors fall back without blocking");
        }
        finally { Directory.Delete(directory, true); }
    }
}
