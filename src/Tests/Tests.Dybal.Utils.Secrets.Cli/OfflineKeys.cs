using System.Security.Cryptography;
using Dybal.Utils.Extensions.Configuration.Secrets;

namespace Tests.Dybal.Utils.Secrets.Cli;

internal sealed class OfflineKeys : ISecretKeyResolver, IDisposable
{
    private readonly Dictionary<Uri, RSA> keys = new();
    public int PublicKeyRequests { get; private set; }
    public int DecryptionRequests { get; private set; }
    public int? FailDecryptionAt { get; set; }
    public Action? OnEncrypt { get; set; }

    public Task<RSA> GetPublicKeyAsync(SecretScope scope, CancellationToken cancellationToken)
    {
        PublicKeyRequests++;
        OnEncrypt?.Invoke();
        if (!keys.ContainsKey(scope.KeyId))
            keys.Add(scope.KeyId, RSA.Create(2048));
        return Task.FromResult(keys[scope.KeyId]);
    }

    public Task<RSA> GetDecryptionKeyAsync(SecretScope scope, CancellationToken cancellationToken)
    {
        DecryptionRequests++;
        if (DecryptionRequests == FailDecryptionAt)
            throw new InvalidOperationException("Never print this synthetic failure");
        return Task.FromResult(keys[scope.KeyId]);
    }

    public void Dispose()
    {
        foreach (var key in keys.Values)
            key.Dispose();
    }
}
