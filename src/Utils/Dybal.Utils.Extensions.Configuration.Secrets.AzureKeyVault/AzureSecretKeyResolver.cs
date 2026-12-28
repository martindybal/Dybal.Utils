using Azure;
using Azure.Core;
using Azure.Security.KeyVault.Keys.Cryptography;
using System.Net;
using System.Security.Cryptography;

namespace Dybal.Utils.Extensions.Configuration.Secrets.AzureKeyVault;

public sealed class AzureSecretKeyResolver : ISynchronousSecretKeyResolver, IContentKeyDecryptor, IDisposable
{
    private readonly Func<Uri, CryptographyClient> createClient;
    private readonly Dictionary<Uri, KeyState> keys = new();
    private readonly SemaphoreSlim rsaGate = new(1, 1);
    private bool disposed;

    public AzureSecretKeyResolver(TokenCredential credential)
    {
        ArgumentNullException.ThrowIfNull(credential);
        createClient = keyId => new CryptographyClient(keyId, credential);
    }

    internal AzureSecretKeyResolver(Func<Uri, CryptographyClient> createClient) => this.createClient = createClient;

    public async Task<byte[]> DecryptContentKeyAsync(SecretScope scope, byte[] encryptedKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(encryptedKey);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var client = GetState(scope.KeyId).Client;
            var result = await client.DecryptAsync(EncryptionAlgorithm.RsaOaep256, encryptedKey, cancellationToken).ConfigureAwait(false);
            return result.Plaintext;
        }
        catch (Exception error)
        {
            throw KeyFailure(error, cancellationToken);
        }
    }

    public byte[] DecryptContentKey(SecretScope scope, byte[] encryptedKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(encryptedKey);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var client = GetState(scope.KeyId).Client;
            return client.Decrypt(EncryptionAlgorithm.RsaOaep256, encryptedKey, cancellationToken).Plaintext;
        }
        catch (Exception error)
        {
            throw KeyFailure(error, cancellationToken);
        }
    }

    public Task<RSA> GetPublicKeyAsync(SecretScope scope, CancellationToken cancellationToken) =>
        GetRsaAsync(scope, publicOnly: true, cancellationToken);

    public Task<RSA> GetDecryptionKeyAsync(SecretScope scope, CancellationToken cancellationToken) =>
        GetRsaAsync(scope, publicOnly: false, cancellationToken);

    public RSA GetDecryptionKey(SecretScope scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        rsaGate.Wait(cancellationToken);
        try
        {
            var state = GetState(scope.KeyId);
            return state.VaultKey ??= state.Client.CreateRSA(cancellationToken);
        }
        catch (Exception error)
        {
            throw KeyFailure(error, cancellationToken);
        }
        finally
        {
            rsaGate.Release();
        }
    }

    private async Task<RSA> GetRsaAsync(SecretScope scope, bool publicOnly, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        await rsaGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var state = GetState(scope.KeyId);
            state.VaultKey ??= await state.Client.CreateRSAAsync(cancellationToken).ConfigureAwait(false);
            if (!publicOnly)
                return state.VaultKey;

            return state.PublicKey ??= RSA.Create(state.VaultKey.ExportParameters(false));
        }
        catch (Exception error)
        {
            throw KeyFailure(error, cancellationToken);
        }
        finally
        {
            rsaGate.Release();
        }
    }

    private KeyState GetState(Uri keyId)
    {
        lock (keys)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (!keys.TryGetValue(keyId, out var state))
            {
                state = new KeyState(createClient(keyId));
                keys.Add(keyId, state);
            }

            return state;
        }
    }

    private static Exception KeyFailure(Exception error, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        const string message = "Key Vault request failed.";
        return error switch
        {
            RequestFailedException request => new CryptographicException(message,
                new HttpRequestException(message, null, request.Status > 0 ? (HttpStatusCode)request.Status : null)),
            HttpRequestException http => new HttpRequestException(message, null, http.StatusCode),
            ObjectDisposedException => new ObjectDisposedException(nameof(AzureSecretKeyResolver)),
            TimeoutException or OperationCanceledException => new TimeoutException("Key Vault request timed out."),
            _ => new CryptographicException("Could not use the approved Azure Key Vault key.")
        };
    }

    public void Dispose()
    {
        rsaGate.Wait();
        try
        {
            lock (keys)
            {
                disposed = true;
                foreach (var state in keys.Values)
                {
                    state.PublicKey?.Dispose();
                    state.VaultKey?.Dispose();
                }
                keys.Clear();
            }
        }
        finally
        {
            rsaGate.Release();
        }
    }

    private sealed class KeyState(CryptographyClient client)
    {
        internal CryptographyClient Client { get; } = client;
        internal RSA? VaultKey { get; set; }
        internal RSA? PublicKey { get; set; }
    }
}
