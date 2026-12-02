using System.Text.Json;
using DropShift.Core.Models;
using DropShift.Core.Services;

namespace DropShift.Core.Tests;

public class LogAndSettingsTests
{
    [Fact]
    public void CleanupOldLogs_DeletesOldAndExcessLogs_KeepsTodayAndOtherFiles()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dropshift-logtest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var today = Path.Combine(dir, $"dropshift-{DateTime.Now:yyyyMMdd}.log");
            var recent = Path.Combine(dir, "dropshift-20261201.log");
            var excess = Path.Combine(dir, "dropshift-20261130.log");
            var tooOld = Path.Combine(dir, "dropshift-20200101.log");
            var unrelated = Path.Combine(dir, "other.txt");

            File.WriteAllText(today, "today");
            File.WriteAllText(recent, "recent");
            File.WriteAllText(excess, "excess");
            File.WriteAllText(tooOld, "old");
            File.WriteAllText(unrelated, "keep");

            var now = DateTime.UtcNow;
            File.SetLastWriteTimeUtc(today, now);
            File.SetLastWriteTimeUtc(recent, now.AddDays(-1));
            File.SetLastWriteTimeUtc(excess, now.AddDays(-2));
            File.SetLastWriteTimeUtc(tooOld, now.AddDays(-30));

            Log.CleanupOldLogs(dir, maxFiles: 2, maxAgeDays: 14);

            Assert.True(File.Exists(today));
            Assert.True(File.Exists(recent));
            Assert.False(File.Exists(excess));
            Assert.False(File.Exists(tooOld));
            Assert.True(File.Exists(unrelated));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void LastOptionsByTarget_RoundTripsCaseInsensitively()
    {
        var prefs = new UserPreferences
        {
            LastOptionsByTarget = new Dictionary<string, ConversionOptions>(StringComparer.OrdinalIgnoreCase)
            {
                ["mp3"] = new ConversionOptions { AudioBitrateKbps = 320 }
            }
        };

        var json = JsonSerializer.Serialize(prefs);
        var loaded = JsonSerializer.Deserialize<UserPreferences>(json)!;
        var normalized = new Dictionary<string, ConversionOptions>(loaded.LastOptionsByTarget, StringComparer.OrdinalIgnoreCase);

        Assert.True(normalized.TryGetValue("MP3", out var opt));
        Assert.Equal(320, opt!.AudioBitrateKbps);
    }
}
