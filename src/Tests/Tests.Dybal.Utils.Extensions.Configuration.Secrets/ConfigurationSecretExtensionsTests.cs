using Dybal.Utils.Extensions.Configuration.Secrets;
using Microsoft.Extensions.Configuration;
using System.Security.Cryptography;
using Xunit;

namespace Tests.Dybal.Utils.Extensions.Configuration.Secrets;

public class ConfigurationSecretExtensionsTests : IDisposable
{
    private static readonly SecretScope Scope = new("demo.dev.service", new Uri("https://demo.vault.azure.net/keys/config/0123456789abcdef0123456789abcdef"));
    private readonly TestKeyResolver resolver = new();
    private readonly ConfigurationSecrets secrets;

    public ConfigurationSecretExtensionsTests() => secrets = new ConfigurationSecrets(resolver);

    public void Dispose() => resolver.Dispose();

    [Fact]
    public async Task ResolveSecretsAsync_OverlaysOnlyEffectiveMarkedValues()
    {
        const string path = "Providers:1:Token";
        const string second = "Alternative:Key";
        var firstEncrypted = await secrets.EncryptAsync("first", path, Scope);
        var secondEncrypted = await secrets.EncryptAsync("second", second, Scope);
        using var configuration = new ConfigurationManager();
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Hidden"] = "enc:v1:bad",
            [path] = firstEncrypted,
            [second] = secondEncrypted,
            ["Timeout"] = "30"
        });
        configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Hidden"] = "override" });
        var originalProviders = ((IConfigurationRoot)configuration).Providers.ToList();

        await configuration.ResolveSecretsAsync(secrets, [Scope]);

        Assert.Equal("first", configuration["providers:1:token"]);
        Assert.Equal("second", configuration[second]);
        Assert.Equal("override", configuration["Hidden"]);
        Assert.Equal("30", configuration["Timeout"]);
        Assert.Equal(2, resolver.DecryptionRequests);
        Assert.Equal(originalProviders.Count + 1, ((IConfigurationRoot)configuration).Providers.Count());
        Assert.True(originalProviders[1].TryGet(path, out var stored));
        Assert.Equal(firstEncrypted, stored);
    }

    [Fact]
    public async Task ResolveSecretValuesAsync_ReturnsOnlyProtectedEntriesWithoutChangingConfiguration()
    {
        const string path = "Provider:Token";
        var encrypted = await secrets.EncryptAsync("example", path, Scope);
        using var configuration = new ConfigurationManager { [path] = encrypted, ["Timeout"] = "30" };

        var values = await configuration.ResolveSecretValuesAsync(secrets, [Scope]);

        Assert.Equal("example", values["provider:token"]);
        Assert.Single(values);
        Assert.Equal(encrypted, configuration[path]);
    }

    [Fact]
    public async Task ResolveSecretValues_UsesOnlyTheSynchronousKeyResolver()
    {
        const string path = "Provider:Token";
        var encrypted = await secrets.EncryptAsync("example", path, Scope);
        using var configuration = new ConfigurationManager { [path] = encrypted, ["Timeout"] = "30" };

        var values = configuration.ResolveSecretValues(secrets, [Scope]);

        Assert.Equal("example", values["provider:token"]);
        Assert.Single(values);
        Assert.Equal(encrypted, configuration[path]);
        Assert.Equal(0, resolver.DecryptionRequests);
        Assert.Equal(1, resolver.SynchronousRequests);
    }

    [Fact]
    public async Task ResolveSecretValues_RejectsAsynchronousOnlyResolversBeforeAnyKeyRequest()
    {
        var encrypted = await secrets.EncryptAsync("example", "Token", Scope);
        using var configuration = new ConfigurationManager { ["Token"] = encrypted };
        var asyncOnly = new Moq.Mock<ISecretKeyResolver>(Moq.MockBehavior.Strict);
        var unsupported = new ConfigurationSecrets(asyncOnly.Object);

        Assert.Throws<NotSupportedException>(() => configuration.ResolveSecretValues(unsupported, [Scope]));
        Assert.Equal(encrypted, configuration["Token"]);
        asyncOnly.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("enc:")]
    [InlineData("enc:v2:future")]
    [InlineData("ENC:v1:")]
    [InlineData("  enc:v1:malformed")]
    public async Task ResolveSecretsAsync_LeavesConfigurationUntouchedOnFailure(string invalid)
    {
        var encrypted = await secrets.EncryptAsync("synthetic", "A", Scope);
        using var configuration = new ConfigurationManager { ["A"] = encrypted, ["B"] = invalid };
        var originalProviders = ((IConfigurationRoot)configuration).Providers.ToList();

        await Assert.ThrowsAsync<CryptographicException>(() => configuration.ResolveSecretsAsync(secrets, [Scope]));
        Assert.Throws<CryptographicException>(() => configuration.ResolveSecretValues(secrets, [Scope]));

        Assert.Equal(encrypted, configuration["A"]);
        Assert.Equal(invalid, configuration["B"]);
        Assert.Equal(originalProviders, ((IConfigurationRoot)configuration).Providers);
    }

    [Fact]
    public async Task ResolveSecretsAsync_DoesNothingForUnmarkedConfiguration()
    {
        using var configuration = new ConfigurationManager { ["Unmarked"] = "message with enc:v1: in text" };
        var originalProviders = ((IConfigurationRoot)configuration).Providers.ToList();

        await configuration.ResolveSecretsAsync(secrets, []);

        Assert.Equal(0, resolver.DecryptionRequests);
        Assert.Equal(originalProviders, ((IConfigurationRoot)configuration).Providers);
    }

    [Fact]
    public async Task ResolveSecretsAsync_HonorsCancellationWithNoValues()
    {
        using var configuration = new ConfigurationManager();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            configuration.ResolveSecretsAsync(secrets, [Scope], new CancellationToken(true)));
    }
}
