namespace ESharp.Compiler.Tests;

/// <summary>
/// The morphos-only run options (--files, --desktop) refused for other targets. Kept apart from MorphOsVmTests and in the
/// ProcessConsole collection because it swaps Console.Error, which is process-wide.
/// </summary>
[Collection("ProcessConsole")]
public class MorphOsCliOptionTests
{
    [Fact]
    public void Files_and_desktop_options_are_for_morphos_runs_only()
    {
        var err = Console.Error;
        var text = new StringWriter();
        Console.SetError(text);
        try
        {
            Assert.Equal(1, ESharp.Cli.Program.Run(new[] { ".", "--files", "." }));
            Assert.Equal(1, ESharp.Cli.Program.Run(new[] { ".", "--target", "os4", "--desktop" }));
        }
        finally { Console.SetError(err); }
        Assert.Contains("--files is for --target morphos only", text.ToString());
        Assert.Contains("--desktop is for --target morphos only", text.ToString());
    }
}
