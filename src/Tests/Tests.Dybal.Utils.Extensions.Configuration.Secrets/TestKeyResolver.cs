using Dybal.Utils.Extensions.Configuration.Secrets;
using System.Security.Cryptography;

namespace Tests.Dybal.Utils.Extensions.Configuration.Secrets;

internal sealed class TestKeyResolver : ISynchronousSecretKeyResolver, IDisposable
{
    private readonly RSA privateKey = RSA.Create(2048);
    private readonly RSA publicKey;

    public TestKeyResolver() => publicKey = RSA.Create(privateKey.ExportParameters(false));

    public int DecryptionRequests { get; private set; }

    public Task<RSA> GetPublicKeyAsync(SecretScope scope, CancellationToken cancellationToken) => Task.FromResult(publicKey);

    public Task<RSA> GetDecryptionKeyAsync(SecretScope scope, CancellationToken cancellationToken)
    {
        DecryptionRequests++;
        return Task.FromResult(privateKey);
    }

    public int SynchronousRequests { get; private set; }

    public RSA GetDecryptionKey(SecretScope scope, CancellationToken cancellationToken)
    {
        SynchronousRequests++;
        return privateKey;
    }

    public void Dispose()
    {
        publicKey.Dispose();
        privateKey.Dispose();
    }
}
