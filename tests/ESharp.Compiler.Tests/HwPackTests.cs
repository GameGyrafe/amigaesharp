using System.Text.RegularExpressions;

namespace ESharp.Compiler.Tests;

/// <summary>The hardware test pack's scripts (tools/hwpack): the expected counts must come from the samples (issue #191).</summary>
public class HwPackTests
{
    private static readonly string Pack = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "tools", "hwpack");

    [Fact]
    public void RunAll_has_no_hand_written_expected_counts()
    {
        var lines = File.ReadAllLines(Path.Combine(Pack, "RunAll")).Where(l => l.StartsWith("Execute RunOne ")).ToList();
        Assert.NotEmpty(lines);
        foreach (var line in lines)
        {
            var parts = line.Split(' ');
            // Execute RunOne LABEL PROGRAM EXPECTED [ARGUMENTS]: EXPECTED is "text" or a placeholder build.sh fills from a host run (counts.sh)
            Assert.True(parts[4] == "text" || Regex.IsMatch(line, @"^Execute RunOne \S+ (\S+) @ok:\1( [^@]*)?@( |$)"), line);
        }
    }

    [Fact]
    public void Every_count_override_names_a_placeholder_and_gives_a_reason()
    {
        var runAll = File.ReadAllText(Path.Combine(Pack, "RunAll"));
        foreach (var line in File.ReadAllLines(Path.Combine(Pack, "count-overrides.txt")).Where(l => !l.StartsWith('#') && l.Trim().Length > 0))
        {
            var f = line.Split('|');
            Assert.Equal(4, f.Length);
            Assert.Contains("@ok:" + f[0] + "@", runAll);
            Assert.True(int.TryParse(f[1], out _), line);
            Assert.True(int.TryParse(f[2], out var host) && host > int.Parse(f[1]), "the host count the override was made against: " + line);
            Assert.False(string.IsNullOrWhiteSpace(f[3]), line);
        }
    }
}
