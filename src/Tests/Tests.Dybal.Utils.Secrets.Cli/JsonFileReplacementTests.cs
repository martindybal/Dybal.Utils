using System.Text;
using Dybal.Utils.Secrets.Cli;
using Xunit;

namespace Tests.Dybal.Utils.Secrets.Cli;

public sealed class JsonFileReplacementTests : UnitTestsBase, IDisposable
{
    private const string Json = "{\r\n  \"Endpoint\": \"příklad\", \"Secret\" : null\r\n}\r\n";
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("dybal-replace-");
    private readonly string file;
    private readonly string target;

    public JsonFileReplacementTests()
    {
        file = Path.Combine(directory.FullName, "config.json");
        target = Path.Combine(directory.FullName, "target.json");
        File.WriteAllText(file, Json, new UTF8Encoding(true));
    }

    [Fact]
    public void ReplacingAnOrdinaryFilePreservesBytesOutsideTheValue()
    {
        var settings = new JsonSettingsFile(file);

        Replace(settings);

        var expected = Json.Replace("null", "\"enc:v1:synthetic\"");
        Assert.Equal(Encoding.UTF8.Preamble.ToArray().Concat(Encoding.UTF8.GetBytes(expected)), File.ReadAllBytes(file));
        Assert.Null(new FileInfo(file).LinkTarget);
        Assert.Single(directory.GetFiles());
    }

    [Fact]
    public void RechecksLinkTargetEvenWhenTheNewFileHasIdenticalBytes()
    {
        var settings = new JsonSettingsFile(file);
        var original = File.ReadAllBytes(file);
        File.Move(file, target);
        try
        {
            File.CreateSymbolicLink(file, target);
        }
        catch (IOException error) when (OperatingSystem.IsWindows() && (error.HResult & 0xFFFF) == 1314)
        {
            return;
        }

        Assert.Throws<CommandException>(() => Replace(settings));
        Assert.Equal(original, File.ReadAllBytes(target));
        Assert.NotNull(new FileInfo(file).LinkTarget);
    }

    private static void Replace(JsonSettingsFile settings)
    {
        settings.Replace(new Dictionary<Setting, string> { [settings.Find("Secret")] = "enc:v1:synthetic" }, CancellationToken.None);
    }

    public void Dispose()
    {
        File.Delete(file);
        File.Delete(target);
        directory.Delete();
    }
}
