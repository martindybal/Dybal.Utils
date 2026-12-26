using Azure.Security.KeyVault.Keys;
using Azure.Security.KeyVault.Keys.Cryptography;
using Dybal.Utils.Extensions.Configuration.Secrets;
using Dybal.Utils.Extensions.Configuration.Secrets.AzureKeyVault;
using Microsoft.Extensions.Configuration;
using System.Security.Cryptography;
using Xunit;

namespace Tests.Dybal.Utils.Extensions.Configuration.Secrets.AzureKeyVault;

public class AzureSecretKeyResolverTests
{
    private static readonly SecretScope Scope = CreateScope('a');

    [Fact]
    public async Task ResolvedKeys_UseAzureRsaAndPublicOnlyCopy()
    {
        using var key = RSA.Create(2048);
        var jwk = new JsonWebKey(key, includePrivateParameters: true);
        var requested = new List<Uri>();
        using var resolver = new AzureSecretKeyResolver(uri =>
        {
            requested.Add(uri);
            return new CryptographyClient(jwk);
        });
        var secrets = new ConfigurationSecrets(resolver);
        const string path = "Service:Token";
        const string original = "Zkouška příjmu 🚑";

        string encrypted = await secrets.EncryptAsync(original, path, Scope);
        Assert.Equal(original, await secrets.DecryptAsync(encrypted, path, [Scope]));

        var publicKey = await resolver.GetPublicKeyAsync(Scope, default);
        var remoteKey = await resolver.GetDecryptionKeyAsync(Scope, default);
        Assert.IsType<RSAKeyVault>(remoteKey);
        Assert.ThrowsAny<CryptographicException>(() => publicKey.ExportParameters(true));
        Assert.Equal(Scope.KeyId, Assert.Single(requested));
    }

    [Fact]
    public async Task SynchronousStartup_OpensKeyOnceAndSharesItWithAsyncCallers()
    {
        using var key = RSA.Create(2048);
        var jwk = new JsonWebKey(key, includePrivateParameters: true);
        using var editor = new AzureSecretKeyResolver(_ => new CryptographyClient(jwk));
        var encrypted = await new ConfigurationSecrets(editor).EncryptAsync("example", "Token", Scope);
        int requests = 0;
        using var runtime = new AzureSecretKeyResolver(_ =>
        {
            requests++;
            return new CryptographyClient(jwk);
        });
        using var configuration = new ConfigurationManager { ["Token"] = encrypted };

        var resolved = configuration.ResolveSecretValues(new ConfigurationSecrets(runtime), [Scope]);

        Assert.Equal("example", resolved["Token"]);
        Assert.Same(runtime.GetDecryptionKey(Scope, default), await runtime.GetDecryptionKeyAsync(Scope, default));
        Assert.Equal(1, requests);
    }

    [Fact]
    public void SynchronousKeyLookup_ProtectsErrorsAndHonorsCancellation()
    {
        using var resolver = new AzureSecretKeyResolver(_ => throw new InvalidOperationException("test sensitive detail"));
        Assert.ThrowsAny<OperationCanceledException>(() => resolver.GetDecryptionKey(Scope, new CancellationToken(true)));
        var error = Assert.Throws<CryptographicException>(() => resolver.GetDecryptionKey(Scope, default));
        Assert.DoesNotContain("test sensitive detail", error.ToString());
    }

    [Fact]
    public async Task Resolver_CachesByKeyIdAndDoesNotReuseDifferentVersions()
    {
        using var key = RSA.Create(2048);
        var jwk = new JsonWebKey(key, includePrivateParameters: true);
        using var resolver = new AzureSecretKeyResolver(_ => new CryptographyClient(jwk));
        var tasks = Enumerable.Range(0, 5).Select(_ => resolver.GetDecryptionKeyAsync(Scope, default));
        var handles = await Task.WhenAll(tasks);

        Assert.All(handles, handle => Assert.Same(handles[0], handle));
        Assert.NotSame(handles[0], await resolver.GetDecryptionKeyAsync(CreateScope('b'), default));
    }

    [Fact]
    public async Task Resolver_CanRetryAfterFailureWithoutExposingErrorDetails()
    {
        using var key = RSA.Create(2048);
        var jwk = new JsonWebKey(key, includePrivateParameters: true);
        int attempts = 0;
        using var resolver = new AzureSecretKeyResolver(_ => ++attempts == 1
            ? throw new InvalidOperationException("test sensitive detail")
            : new CryptographyClient(jwk));

        var error = await Assert.ThrowsAsync<CryptographicException>(() => resolver.GetDecryptionKeyAsync(Scope, default));
        Assert.DoesNotContain("test sensitive detail", error.ToString());
        Assert.NotNull(await resolver.GetDecryptionKeyAsync(Scope, default));
        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task Resolver_RejectsUseAfterDisposalOrCancellation()
    {
        var resolver = new AzureSecretKeyResolver(_ => throw new InvalidOperationException());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => resolver.GetPublicKeyAsync(Scope, new CancellationToken(true)));

        resolver.Dispose();
        resolver.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => resolver.GetDecryptionKeyAsync(Scope, default));
    }

    private static SecretScope CreateScope(char version) =>
        new("demo.dev.service", new Uri($"https://demo.vault.azure.net/keys/service/{new string(version, 32)}"));
}
