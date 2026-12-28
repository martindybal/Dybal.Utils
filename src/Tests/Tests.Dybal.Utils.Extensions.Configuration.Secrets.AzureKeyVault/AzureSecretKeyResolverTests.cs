using Azure;
using Azure.Core;
using Azure.Core.Pipeline;
using Azure.Security.KeyVault.Keys;
using Azure.Security.KeyVault.Keys.Cryptography;
using Dybal.Utils.Extensions.Configuration.Secrets;
using Dybal.Utils.Extensions.Configuration.Secrets.AzureKeyVault;
using Microsoft.Extensions.Configuration;
using Moq;
using System.Net;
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
        Assert.Same(publicKey, await resolver.GetPublicKeyAsync(Scope, default));
        var remoteKey = await resolver.GetDecryptionKeyAsync(Scope, default);
        Assert.IsType<RSAKeyVault>(remoteKey);
        Assert.ThrowsAny<CryptographicException>(() => publicKey.ExportParameters(true));
        Assert.Equal(Scope.KeyId, Assert.Single(requested));
    }

    [Fact]
    public async Task Runtime_DecryptsThroughOneClientWithoutCreatingOrExportingRsa()
    {
        using var key = RSA.Create(2048);
        using var editor = new AzureSecretKeyResolver(_ => new CryptographyClient(new JsonWebKey(key)));
        var encrypted = await new ConfigurationSecrets(editor).EncryptAsync("example", "Token", Scope);
        using var configuration = new ConfigurationManager { ["Token"] = encrypted };
        using var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        var algorithm = EncryptionAlgorithm.RsaOaep256;
        var client = new Mock<CryptographyClient>(MockBehavior.Strict);
        DecryptResult Decrypt(byte[] ciphertext) => CryptographyModelFactory.DecryptResult(
            Scope.KeyId.AbsoluteUri, key.Decrypt(ciphertext, RSAEncryptionPadding.OaepSHA256), algorithm);
        client.Setup(c => c.Decrypt(algorithm, It.IsAny<byte[]>(), token))
            .Returns((EncryptionAlgorithm _, byte[] ciphertext, CancellationToken _) => Decrypt(ciphertext));
        client.Setup(c => c.DecryptAsync(algorithm, It.IsAny<byte[]>(), token))
            .Returns((EncryptionAlgorithm _, byte[] ciphertext, CancellationToken _) => Task.FromResult(Decrypt(ciphertext)));
        var requests = new List<Uri>();
        using var runtime = new AzureSecretKeyResolver(uri =>
        {
            requests.Add(uri);
            return client.Object;
        });
        var secrets = new ConfigurationSecrets(runtime);

        Assert.Equal("example", await secrets.DecryptAsync(encrypted, "Token", [Scope], token));
        Assert.Equal("example", configuration.ResolveSecretValues(secrets, [Scope], token)["Token"]);
        Assert.Equal(Scope.KeyId, Assert.Single(requests));
        client.VerifyAll();
        client.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AzureSdk_UsesRemoteDecryptWhenPublicKeyReadIsForbidden()
    {
        using var handler = new DecryptOnlyHandler();
        using var http = new HttpClient(handler);
        var options = new CryptographyClientOptions { Transport = new HttpClientTransport(http) };
        using var resolver = new AzureSecretKeyResolver(uri =>
            new CryptographyClient(uri, Mock.Of<TokenCredential>(), options));

        var contentKey = await resolver.DecryptContentKeyAsync(Scope, new byte[256], default);

        Assert.Equal(new byte[32], contentKey);
        Assert.Equal([HttpMethod.Get, HttpMethod.Post], handler.Methods);
    }

    private sealed class DecryptOnlyHandler : HttpMessageHandler
    {
        public List<HttpMethod> Methods { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Methods.Add(request.Method);
            if (request.Method == HttpMethod.Get)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));

            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal(Scope.KeyId.AbsolutePath + "/decrypt", request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"value":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"}""")
            });
        }
    }

    [Fact]
    public async Task DecryptContentKeyAsync_CancelsAnInflightRequest()
    {
        using var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        byte[] ciphertext = [1, 2, 3];
        var client = new Mock<CryptographyClient>(MockBehavior.Strict);
        client.Setup(c => c.DecryptAsync(EncryptionAlgorithm.RsaOaep256, ciphertext, token))
            .Returns(async (EncryptionAlgorithm _, byte[] _, CancellationToken received) =>
            {
                await Task.Delay(Timeout.Infinite, received);
                throw new InvalidOperationException();
            });
        using var resolver = new AzureSecretKeyResolver(_ => client.Object);

        var pending = resolver.DecryptContentKeyAsync(Scope, ciphertext, token);
        Assert.False(pending.IsCompleted);
        cancellation.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(token, error.CancellationToken);
        client.VerifyAll();
    }

    [Theory]
    [InlineData(403)]
    [InlineData(0)]
    public async Task DecryptContentKey_SanitizesSdkErrorsAndKeepsHttpStatus(int status)
    {
        const string privateDetail = "test sensitive detail";
        byte[] ciphertext = [1, 2, 3];
        var client = new Mock<CryptographyClient>(MockBehavior.Strict);
        client.Setup(c => c.Decrypt(EncryptionAlgorithm.RsaOaep256, ciphertext, default))
            .Throws(new RequestFailedException(status, privateDetail));
        client.Setup(c => c.DecryptAsync(EncryptionAlgorithm.RsaOaep256, ciphertext, default))
            .ThrowsAsync(new RequestFailedException(status, privateDetail));
        using var resolver = new AzureSecretKeyResolver(_ => client.Object);

        var sync = Assert.Throws<CryptographicException>(() => resolver.DecryptContentKey(Scope, ciphertext, default));
        var asyncError = await Assert.ThrowsAsync<CryptographicException>(() => resolver.DecryptContentKeyAsync(Scope, ciphertext, default));
        Assert.All(new[] { sync, asyncError }, error =>
        {
            var cause = Assert.IsType<HttpRequestException>(error.InnerException);
            Assert.Equal(status > 0 ? (HttpStatusCode)status : null, cause.StatusCode);
            Assert.Equal("Key Vault request failed.", cause.Message);
            Assert.Null(cause.InnerException);
            Assert.DoesNotContain(privateDetail, error.ToString());
        });
        client.VerifyAll();
    }

    [Fact]
    public async Task TransportFailure_RetainsTheCategoryWithoutSensitiveDetails()
    {
        using var resolver = new AzureSecretKeyResolver(_ => throw new HttpRequestException("test sensitive detail"));
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => resolver.DecryptContentKeyAsync(Scope, [1], default));
        Assert.DoesNotContain("test sensitive detail", error.ToString());
        Assert.Null(error.InnerException);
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
        await Assert.ThrowsAsync<ObjectDisposedException>(() => resolver.DecryptContentKeyAsync(Scope, [1], default));
        Assert.Throws<ObjectDisposedException>(() => resolver.DecryptContentKey(Scope, [1], default));
    }

    private static SecretScope CreateScope(char version) =>
        new("demo.dev.service", new Uri($"https://demo.vault.azure.net/keys/service/{new string(version, 32)}"));
}
