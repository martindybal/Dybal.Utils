using Azure.Core;
using Azure.Security.KeyVault.Keys.Cryptography;
using System.Security.Cryptography;

namespace Dybal.Utils.Extensions.Configuration.Secrets.AzureKeyVault;

public sealed class AzureSecretKeyResolver : ISynchronousSecretKeyResolver, IDisposable
{
    private readonly Func<Uri, CryptographyClient> createClient;
    private readonly Dictionary<Uri, KeyPair> keys = new();
    private readonly SemaphoreSlim gate = new(1, 1);
    private bool disposed;

    public AzureSecretKeyResolver(TokenCredential credential)
    {
        ArgumentNullException.ThrowIfNull(credential);
        createClient = keyId => new CryptographyClient(keyId, credential);
    }

    internal AzureSecretKeyResolver(Func<Uri, CryptographyClient> createClient) => this.createClient = createClient;

    public async Task<RSA> GetPublicKeyAsync(SecretScope scope, CancellationToken cancellationToken) =>
        (await GetKeysAsync(scope, cancellationToken).ConfigureAwait(false)).PublicKey;

    public async Task<RSA> GetDecryptionKeyAsync(SecretScope scope, CancellationToken cancellationToken) =>
        (await GetKeysAsync(scope, cancellationToken).ConfigureAwait(false)).VaultKey;

    public RSA GetDecryptionKey(SecretScope scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        gate.Wait(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var pair = keys.GetValueOrDefault(scope.KeyId)
                ?? Cache(scope.KeyId, createClient(scope.KeyId).CreateRSA(cancellationToken));
            return pair.VaultKey;
        }
        catch (Exception) when (!disposed)
        {
            throw LoadFailure(cancellationToken);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<KeyPair> GetKeysAsync(SecretScope scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            return keys.GetValueOrDefault(scope.KeyId)
                ?? Cache(scope.KeyId, await createClient(scope.KeyId).CreateRSAAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (Exception) when (!disposed)
        {
            throw LoadFailure(cancellationToken);
        }
        finally
        {
            gate.Release();
        }
    }

    private KeyPair Cache(Uri keyId, RSA vaultKey)
    {
        try
        {
            var pair = new KeyPair(vaultKey, RSA.Create(vaultKey.ExportParameters(false)));
            keys.Add(keyId, pair);
            return pair;
        }
        catch
        {
            vaultKey.Dispose();
            throw;
        }
    }

    private static CryptographicException LoadFailure(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new CryptographicException("Could not load the approved Azure Key Vault key.");
    }

    public void Dispose()
    {
        gate.Wait();
        try
        {
            foreach (var pair in keys.Values)
            {
                pair.PublicKey.Dispose();
                pair.VaultKey.Dispose();
            }
            keys.Clear();
            disposed = true;
        }
        finally
        {
            gate.Release();
        }
    }

    private sealed record KeyPair(RSA VaultKey, RSA PublicKey);
}
