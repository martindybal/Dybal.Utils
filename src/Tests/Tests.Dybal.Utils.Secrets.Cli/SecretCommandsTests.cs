using System.Text;
using System.Text.Json;
using Dybal.Utils.Extensions.Configuration.Secrets;
using Dybal.Utils.Secrets.Cli;
using Xunit;

namespace Tests.Dybal.Utils.Secrets.Cli;

public sealed class SecretCommandsTests : UnitTestsBase, IDisposable
{
    private const string Scope = "sample.testing.host";
    private const string Key = "https://example.vault.azure.net/keys/test/11111111111111111111111111111111";
    private const string NextKey = "https://example.vault.azure.net/keys/test/22222222222222222222222222222222";
    private static readonly string[] Options = ["--scope", Scope, "--key-id", Key];
    private readonly OfflineKeys keys = new();
    private readonly string directory = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N"))).FullName;
    private readonly string file;
    private readonly string other;

    public SecretCommandsTests()
    {
        file = Path.Combine(directory, "settings.json");
        other = Path.Combine(directory, "other.json");
        File.WriteAllText(file, """{"A":null, "B":"ordinary text"}""");
    }

    [Fact]
    public async Task SetOnlyReplacesTheSelectedJsonToken()
    {
        const string prefix = "{\r\n  // Keep the exact layout\r\n  \"Popis\": \"příliš\", \"Nested\": [null, {\"\\u0050assword\": ";
        const string suffix = "},],\r\n  \"Repeated\": \"placeholder\",\r\n}\r\n";
        const string value = "  text with \"quotes\", <tag> and \\slashes\nžluťoučký  ";
        File.WriteAllText(file, prefix + "\"placeholder\"" + suffix, new UTF8Encoding(true));

        var result = await RunAsync(["set", file, "nested:1:password", .. Options, "--stdin"], value + "\r\n");

        Assert.Equal(0, result.Code);
        Assert.DoesNotContain(value, result.Output + result.Error);
        var item = new JsonSettingsFile(file).Find("Nested:1:Password");
        Assert.True(item.IsEncrypted);
        Assert.Equal(Encoding.UTF8.Preamble.ToArray().Concat(Encoding.UTF8.GetBytes(prefix + JsonSerializer.Serialize(item.Value) + suffix)), File.ReadAllBytes(file));
        Assert.Equal(value, await new ConfigurationSecrets(keys).DecryptAsync(item.Value!, item.Path, [new SecretScope(Scope, new Uri(Key))]));
    }

    [Fact]
    public async Task ListDiffVerifyAndDefaultGetOnlyReportMetadata()
    {
        File.Copy(file, other);
        await SetAsync("A", "first-private-value");
        var list = await RunAsync(["list", file]);
        var diff = await RunAsync(["diff", other, file]);
        var verify = await RunAsync(["verify", file, .. Options]);
        var get = await RunAsync(["get", file, "A", .. Options]);

        Assert.Equal("A", list.Output.Trim());
        Assert.Equal("Added A", diff.Output.Trim());
        Assert.Equal("No longer encrypted A", (await RunAsync(["diff", file, other])).Output.Trim());
        Assert.Equal(0, keys.DecryptionRequests);
        Assert.Equal(1, keys.PublicKeyRequests);
        var check = await RunAsync(["verify", file, "--decrypt", .. Options]);
        Assert.Equal(1, keys.DecryptionRequests);
        foreach (var result in new[] { list, diff, verify, get, check })
        {
            Assert.Equal(0, result.Code);
            Assert.DoesNotContain("first-private-value", result.Output + result.Error);
            Assert.DoesNotContain("ordinary text", result.Output + result.Error);
            Assert.DoesNotContain("enc:v1:", result.Output + result.Error);
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task RevealRefusesRedirectionBeforeAskingForTheKey(bool inputRedirected, bool outputRedirected)
    {
        await SetAsync("A", "not-for-a-pipe");
        var result = await RunAsync(["get", file, "A", .. Options, "--reveal"], inputRedirected: inputRedirected, outputRedirected: outputRedirected);
        Assert.NotEqual(0, result.Code);
        Assert.Empty(result.Output);
        Assert.DoesNotContain("not-for-a-pipe", result.Error);
        Assert.Equal(0, keys.DecryptionRequests);
    }

    [Fact]
    public async Task ExplicitInteractiveRevealUsesAnEscapedJsonString()
    {
        const string value = "private\nline\u001b[0m";
        await SetAsync("A", value);
        var result = await RunAsync(["get", file, "A", .. Options, "--reveal"], inputRedirected: false, outputRedirected: false);
        Assert.Equal(0, result.Code);
        Assert.Equal(JsonSerializer.Serialize(value), result.Output.Trim());
        Assert.Empty(result.Error);
    }

    [Fact]
    public async Task RekeyChangesEveryEncryptedValueAndPreservesOrdinaryValues()
    {
        File.WriteAllText(file, """{"A":null, "B":null, "C":"untouched"}""");
        await SetAsync("A", "alpha");
        await SetAsync("B", "beta");
        File.Copy(file, other);

        var result = await RekeyAsync();
        Assert.Equal(0, result.Code);
        Assert.NotEqual(0, (await RunAsync(["verify", file, .. Options])).Code);
        var updated = new JsonSettingsFile(file);
        Assert.Equal(new[] { "Changed A", "Changed B" }, updated.Differences(new JsonSettingsFile(other)).ToArray());
        Assert.Equal("untouched", updated.Find("C").Value);
        var scope = new SecretScope(Scope, new Uri(NextKey));
        var secrets = new ConfigurationSecrets(keys);
        Assert.Equal("alpha", await secrets.DecryptAsync(updated.Find("A").Value!, "A", [scope]));
        Assert.Equal("beta", await secrets.DecryptAsync(updated.Find("B").Value!, "B", [scope]));
    }

    [Fact]
    public async Task RekeyFailureLeavesNoPartiallyRewrittenFileAndNoSensitiveDiagnostic()
    {
        await SetAsync("A", "alpha");
        await SetAsync("B", "beta");
        var before = File.ReadAllBytes(file);
        keys.FailDecryptionAt = 2;

        var result = await RekeyAsync();

        Assert.NotEqual(0, result.Code);
        Assert.Empty(result.Output);
        Assert.Contains("setting 'B'", result.Error);
        Assert.DoesNotContain("synthetic failure", result.Error);
        Assert.DoesNotContain("alpha", result.Error);
        Assert.Equal(before, File.ReadAllBytes(file));
        Assert.Single(Directory.GetFiles(directory));
    }

    [Theory]
    [InlineData("""{"A":null, "a":null}""")]
    [InlineData("""{"A":null, "N":{"X":[],"x":{}}}""")]
    [InlineData("""{"A":null, "N:O":null}""")]
    [InlineData("""{"A":null, "bad\nkey":null}""")]
    [InlineData("""{"A":5}""")]
    [InlineData("""{"A":[] }""")]
    [InlineData("""{"A":"missing terminator}""")]
    public async Task InvalidInputFailsWithoutWritingOrRequestingKeys(string json)
    {
        File.WriteAllText(file, json);
        var result = await RunAsync(["set", file, "A", .. Options, "--stdin"], "sensitive");
        Assert.NotEqual(0, result.Code);
        Assert.DoesNotContain("sensitive", result.Error + result.Output);
        Assert.Equal(json, File.ReadAllText(file));
        Assert.Equal(0, keys.PublicKeyRequests);
    }

    [Fact]
    public async Task SetRepairsShiftedArrayEntriesOneAtATimeAndWarnsAboutRemainingPaths()
    {
        File.WriteAllText(file, """{"Mail":[null,null]}""");
        await SetAsync("Mail:0", "alpha");
        await SetAsync("Mail:1", "beta");
        File.WriteAllText(file, File.ReadAllText(file).Replace("[", "[null,"));

        var first = await RunAsync(["set", file, "Mail:1", .. Options, "--stdin"], "first replacement");
        Assert.Equal(0, first.Code);
        Assert.Contains("Mail:2", first.Error);
        Assert.DoesNotContain("Mail:1", first.Error);
        Assert.DoesNotContain("enc:", first.Error);
        Assert.DoesNotContain("first replacement", first.Error);
        var invalid = await RunAsync(["verify", file, .. Options]);
        Assert.NotEqual(0, invalid.Code);
        Assert.Contains("Mail:2", invalid.Error);

        var second = await RunAsync(["set", file, "Mail:2", .. Options, "--stdin"], "second replacement");
        Assert.Equal(0, second.Code);
        Assert.Empty(second.Error);
        Assert.Equal(0, (await RunAsync(["verify", file, .. Options, "--decrypt"])).Code);
    }

    [Fact]
    public async Task SetCanReplaceAnUnreadableTargetWithoutExposingItsContents()
    {
        File.WriteAllText(file, """{"A":"enc:unknown:example"}""");
        var result = await RunAsync(["set", file, "A", .. Options, "--stdin"], "replacement");
        Assert.Equal(0, result.Code);
        Assert.Empty(result.Error);
        Assert.DoesNotContain("example", result.Output);
        Assert.Equal(0, (await RunAsync(["verify", file, .. Options, "--decrypt"])).Code);
    }

    [Fact]
    public async Task RejectsUnsafeArgumentsAndMissingMetadata()
    {
        var before = File.ReadAllText(file);
        string[][] invalid =
        [
            ["set", file, "A", .. Options, "unsafe-argument"],
            ["set", file, "A", .. Options, "--stdin", "--stdin"],
            ["set", file, "A", .. Options, "--scope", "other"],
            ["set", file, "A", .. Options],
            ["set", file, "A", .. Options, "--stdin"],
            ["set", file, "Missing", .. Options, "--stdin"],
            ["get", file, "A", .. Options],
            ["get", file, "A", "--scope", Scope],
            ["get", file, "A", "--key-id", Key],
            ["get", file, "A", "--key-id", "https://example.vault.azure.net/keys/test", "--scope", Scope],
            ["verify", file, .. Options],
            ["verify", file, .. Options, "--reveal"],
            ["rekey", file, .. Options],
            ["rekey", file, .. Options, "--old-key-id", Key]
        ];
        foreach (var args in invalid)
        {
            var result = await RunAsync(args);
            Assert.NotEqual(0, result.Code);
            Assert.DoesNotContain("unsafe-argument", result.Error + result.Output);
        }
        Assert.Equal(before, File.ReadAllText(file));
        Assert.Equal(0, keys.PublicKeyRequests);
        Assert.Equal(0, keys.DecryptionRequests);
    }

    [Fact]
    public async Task ConcurrentEditIsNotOverwritten()
    {
        const string updated = """{"A":"edited separately"}""";
        keys.OnEncrypt = () => File.WriteAllText(file, updated);
        var result = await RunAsync(["set", file, "A", .. Options, "--stdin"], "synthetic");
        Assert.NotEqual(0, result.Code);
        Assert.Equal(updated, File.ReadAllText(file));
        Assert.Single(Directory.GetFiles(directory));
    }

    private async Task SetAsync(string path, string value)
    {
        var result = await RunAsync(["set", file, path, .. Options, "--stdin"], value);
        Assert.Equal(0, result.Code);
    }

    private Task<(int Code, string Output, string Error)> RekeyAsync() =>
        RunAsync(["rekey", file, "--scope", Scope, "--key-id", NextKey, "--old-key-id", Key]);

    private async Task<(int Code, string Output, string Error)> RunAsync(string[] args, string input = "", bool inputRedirected = true, bool outputRedirected = true)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        using var reader = new StringReader(input);
        var session = new ConsoleSession(reader, output, error, inputRedirected, outputRedirected);
        var code = await new SecretCommands(new ConfigurationSecrets(keys), session).RunAsync(args);
        return (code, output.ToString(), error.ToString());
    }

    public void Dispose()
    {
        keys.Dispose();
        File.Delete(file);
        File.Delete(other);
        Directory.Delete(directory);
    }
}
