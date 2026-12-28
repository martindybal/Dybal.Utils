using Dybal.Utils.Extensions.Configuration.Secrets;
using Jose;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Tests.Dybal.Utils.Extensions.Configuration.Secrets;

public class ConfigurationSecretsTests : IDisposable
{
    private const string Path = "Providers:0:ApplicationKey";
    private const string Version = "0123456789abcdef0123456789abcdef";
    private static readonly SecretScope Scope = new("demo.dev.service", new Uri($"https://demo.vault.azure.net/keys/config/{Version}"));
    private readonly TestKeyResolver resolver = new();
    private readonly ConfigurationSecrets secrets;

    public ConfigurationSecretsTests() => secrets = new ConfigurationSecrets(resolver);

    public void Dispose() => resolver.Dispose();

    [Fact]
    public async Task Encrypt_ProducesInteroperableCompactJweWithExpectedHeaders()
    {
        const string value = "synthetic input";
        var encrypted = await secrets.EncryptAsync(value, Path, Scope);

        Assert.StartsWith("enc:v1:", encrypted);
        Assert.DoesNotContain(value, encrypted);
        var compact = encrypted[7..];
        var headers = JWT.Headers(compact);
        Assert.Equal(5, headers.Count);
        Assert.Equal("RSA-OAEP-256", headers["alg"]);
        Assert.Equal("A256GCM", headers["enc"]);
        Assert.Equal("dybal-config-v1", headers["typ"]);
        Assert.Equal("demo.dev.service/PROVIDERS:0:APPLICATIONKEY", headers["ctx"]);
        Assert.Equal(Version, headers["kid"]);
        var key = await resolver.GetDecryptionKeyAsync(Scope, default);
        Assert.Equal(value, JWT.Decrypt(compact, key, JweAlgorithm.RSA_OAEP_256, JweEncryption.A256GCM));
    }

    [Fact]
    public async Task Decrypt_PreservesUtf8MultilineAndLargeValuesWithCaseInsensitivePath()
    {
        var value = "Žluťoučký kůň 🚑 \n \"\\\u0000" + new string('A', 8192);
        var encrypted = await secrets.EncryptAsync(value, Path, Scope);
        Assert.NotEqual(encrypted, await secrets.EncryptAsync(value, Path, Scope));
        Assert.Equal(Scope, ConfigurationSecrets.Inspect(encrypted, Path, [Scope]));
        Assert.Equal(0, resolver.DecryptionRequests);
        Assert.Equal(value, await secrets.DecryptAsync(encrypted, Path.ToLowerInvariant(), [Scope]));
        Assert.Equal(1, resolver.DecryptionRequests);
    }

    [Fact]
    public async Task Inspect_SelectsOnlyOneAllowedScopeForRotation()
    {
        var next = new SecretScope(Scope.Name, new Uri($"https://demo.vault.azure.net/keys/config/{new string('a', 32)}"));
        var other = new SecretScope("demo.prod.service", Scope.KeyId);
        var encrypted = await secrets.EncryptAsync("example", Path, Scope);

        Assert.Same(Scope, ConfigurationSecrets.Inspect(encrypted, Path, [next, other, Scope]));
        Assert.Throws<CryptographicException>(() => ConfigurationSecrets.Inspect(encrypted, Path, [Scope, Scope]));
        await Assert.ThrowsAsync<CryptographicException>(() => secrets.DecryptAsync(encrypted, Path, [next]));
        await Assert.ThrowsAsync<CryptographicException>(() => secrets.DecryptAsync(encrypted, Path, [other]));
        await Assert.ThrowsAsync<CryptographicException>(() => secrets.DecryptAsync(encrypted, "Providers:1:ApplicationKey", [Scope]));
        Assert.Equal(0, resolver.DecryptionRequests);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not encrypted")]
    [InlineData("enc:")]
    [InlineData("enc:v1:")]
    [InlineData("enc:v2:x.y.z")]
    [InlineData("enc:v1:a.b.c.d.e")]
    [InlineData("enc:v1:==.!.!.*.*")]
    public void Inspect_RejectsInvalidInput(string value)
    {
        Assert.Throws<CryptographicException>(() => ConfigurationSecrets.Inspect(value, Path, [Scope]));
    }

    [Fact]
    public async Task Inspect_RejectsUnknownDuplicateAndMalformedHeadersBeforeKeyAccess()
    {
        var encrypted = await secrets.EncryptAsync("example", Path, Scope);
        var fields = encrypted[7..].Split('.');
        string json = Encoding.UTF8.GetString(Base64Url.Decode(fields[0]));
        string[] invalid =
        [
            json.Replace("RSA-OAEP-256", "RSA-OAEP"),
            json.Replace("A256GCM", "A128GCM"),
            json.Replace("dybal-config-v1", "unknown"),
            json.Replace("demo.dev", "demo.prod"),
            json.Replace(Version, "unapproved"),
            json.Replace("{", "{\"zip\":\"DEF\","),
            json.Replace("{", "{\"other\":\"extension\","),
            json.Replace("{", "{\"typ\":\"dybal-config-v1\","),
            json.Replace("{", "{\"kid\":null,"),
            "[1]",
            "malformed"
        ];

        foreach (var header in invalid)
        {
            fields[0] = Base64Url.Encode(Encoding.UTF8.GetBytes(header));
            var changed = "enc:v1:" + string.Join('.', fields);
            await Assert.ThrowsAsync<CryptographicException>(() => secrets.DecryptAsync(changed, Path, [Scope]));
        }

        Assert.Equal(0, resolver.DecryptionRequests);
    }

    [Fact]
    public async Task Decrypt_RejectsUnauthenticatedDataAndDoesNotEchoPayload()
    {
        const string input = "private example";
        var encrypted = await secrets.EncryptAsync(input, Path, Scope);
        var fields = encrypted[7..].Split('.');
        byte[] ciphertext = Base64Url.Decode(fields[3]);
        ciphertext[0] ^= 1;
        fields[3] = Base64Url.Encode(ciphertext);
        var changed = "enc:v1:" + string.Join('.', fields);
        Assert.Same(Scope, ConfigurationSecrets.Inspect(changed, Path, [Scope]));

        var error = await Assert.ThrowsAsync<CryptographicException>(() => secrets.DecryptAsync(changed, Path, [Scope]));
        Assert.Contains(Path, error.Message);
        Assert.DoesNotContain(input, error.ToString());
        Assert.DoesNotContain(changed, error.ToString());
        Assert.Null(error.InnerException);
    }

    [Fact]
    public async Task Decrypt_ReportsTheFailingPathAndSanitizedHttpStatus()
    {
        var encrypted = await secrets.EncryptAsync("sensitive example", Path, Scope);
        var failing = new Moq.Mock<ISecretKeyResolver>();
        failing.Setup(x => x.GetDecryptionKeyAsync(Scope, default))
            .Throws(new HttpRequestException("private provider details", null, System.Net.HttpStatusCode.Forbidden));

        var error = await Assert.ThrowsAsync<CryptographicException>(() =>
            new ConfigurationSecrets(failing.Object).DecryptAsync(encrypted, Path, [Scope]));

        Assert.Contains(Path, error.Message);
        Assert.Contains("403", error.Message);
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, Assert.IsType<HttpRequestException>(error.InnerException).StatusCode);
        Assert.DoesNotContain("private provider details", error.ToString());
        Assert.DoesNotContain(encrypted, error.ToString());
    }

    [Fact]
    public async Task Decrypt_RejectsMalformedValuesWithOnlyTheSelectedPath()
    {
        var error = await Assert.ThrowsAsync<CryptographicException>(() => secrets.DecryptAsync("enc:private-details", Path, [Scope]));
        Assert.Contains(Path, error.Message);
        Assert.DoesNotContain("private-details", error.ToString());
        Assert.Null(error.InnerException);
    }

    [Fact]
    public async Task Decrypt_RespectsCancellationBeforeResolvingKey()
    {
        var cancellation = new CancellationToken(true);
        var encrypted = await secrets.EncryptAsync("example", Path, Scope);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => secrets.EncryptAsync("example", Path, Scope, cancellation));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => secrets.DecryptAsync(encrypted, Path, [Scope], cancellation));
        Assert.Equal(0, resolver.DecryptionRequests);
    }

    [Theory]
    [InlineData(":Child")]
    [InlineData("Parent:")]
    [InlineData("Parent::Child")]
    [InlineData("Parent: Child")]
    [InlineData("Parent/Child")]
    [InlineData("Parent\\Child")]
    [InlineData("Parent\nChild")]
    public async Task Encrypt_RejectsAmbiguousPaths(string path)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => secrets.EncryptAsync("example", path, Scope));
    }

    [Fact]
    public void SecretScope_SerializesAsNameAndKeyId()
    {
        string json = JsonSerializer.Serialize(Scope);
        Assert.Equal(Scope, JsonSerializer.Deserialize<SecretScope>(json));
        Assert.Throws<ArgumentException>(() => new SecretScope("prod/other", Scope.KeyId));
    }

    [Theory]
    [InlineData("http://demo.vault.azure.net/keys/key/")]
    [InlineData("https://demo.vault.azure.net/keys/config/", "")]
    [InlineData("https://demo.vault.azure.net:443/keys/key/")]
    [InlineData("https://demo.vault.azure.net.example.org/keys/key/")]
    [InlineData("https://user@demo.vault.azure.net/keys/key/")]
    [InlineData("https://demo.vault.azure.net/secrets/key/")]
    [InlineData("https://demo.vault.azure.net/keys/other/../key/")]
    [InlineData("/keys/key/")]
    public void SecretScope_OnlyAllowsVersionedAzurePublicCloudKeyIdentifiers(string prefix, string version = Version)
    {
        var value = new Uri(prefix + version, UriKind.RelativeOrAbsolute);
        Assert.Throws<ArgumentException>(() => new SecretScope(Scope.Name, value));
    }
}
