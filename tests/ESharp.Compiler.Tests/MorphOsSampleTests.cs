using ESharp.Compiler;

namespace ESharp.Compiler.Tests;

/// <summary>MorphOS-only changes found by running the samples in the VM (issue #182, step 3).</summary>
public class MorphOsSampleTests
{
    private static readonly string Samples = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "samples");

    private static string Build(string sample, string file, string target)
    {
        var r = EsCompiler.Compile(new[] { new SourceFile(file, File.ReadAllText(Path.Combine(Samples, sample, file))) }, Targets.Find(target)!.ToOptions());
        Assert.True(r.Success, string.Join("\n", r.Diagnostics));
        return r.C!;
    }

    /// <summary>
    /// audio.device on MorphOS (3.21, VM) shares its channels like AROS's: "any one channel" gave units 1, 2, 1, 2 and the first voice's
    /// write failed with ADIOERR_NOALLOCATION. MorphOS and AROS ask for one fixed channel per voice; the classic Amiga and AmigaOS 4 do not.
    /// </summary>
    [Theory]
    [InlineData("morphos", true)]
    [InlineData("aros", true)]
    [InlineData("m68k", false)]
    [InlineData("os4", false)]
    public void Sound_asks_for_one_fixed_channel_per_voice_on_morphos_and_aros(string target, bool fixedChannel)
    {
        string c = Build("sound", "Sound.cs", target);
        Assert.Equal(fixedChannel, c.Contains("Sound__map[0] = ((uint8_t)((int32_t)((uint32_t)(1) << ((v) & 31))));"));
    }

    /// <summary>
    /// MorphOS's audio.device (3.21, VM) starts every cycle of a write on a 20 ms step of its mixer, so a short sample repeated through
    /// ioa_Cycles plays with gaps (issue #199). Sound writes the repeats into one longer buffer there; the other targets do not.
    /// </summary>
    [Theory]
    [InlineData("morphos", true)]
    [InlineData("aros", false)]
    [InlineData("m68k", false)]
    [InlineData("os4", false)]
    public void Sound_writes_out_repeats_of_a_short_sample_only_on_morphos(string target, bool repeats)
    {
        string c = Build("sound", "Sound.cs", target);
        Assert.Equal(repeats, c.Contains("Sound_Repeat("));
        Assert.Equal(repeats, c.Contains("Sound__repeat["));
    }

    /// <summary>The samples' MorphOS-only skips: the other targets keep their checks.</summary>
    [Fact]
    public void The_chipcheck_drop_checks_are_skipped_only_on_morphos()
    {
        string morphos = Build("chipcheck", "ChipCheck.cs", "morphos");
        string m68k = Build("chipcheck", "ChipCheck.cs", "m68k");
        Assert.DoesNotContain("return drop == ", morphos);
        Assert.Contains("return drop == ", m68k);
    }

    [Fact]
    public void The_timing_steps_check_runs_on_morphos_as_everywhere_since_issue_203()
    {
        // Frame.WaitVBlank paces the MorphOS VM's frames to a grid of frame ends (issue #203), so the check is no longer skipped there.
        Assert.DoesNotContain("skip ten frames owe about ten steps", Build("timing", "Timing.cs", "morphos"));
        Assert.Contains("ten frames owe about ten steps", Build("timing", "Timing.cs", "morphos"));
    }
}
