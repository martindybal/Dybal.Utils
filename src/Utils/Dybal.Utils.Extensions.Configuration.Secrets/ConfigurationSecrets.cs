using Jose;
using System.Security.Cryptography;

namespace Dybal.Utils.Extensions.Configuration.Secrets;

public sealed class ConfigurationSecrets(ISecretKeyResolver resolver)
{
    private readonly ISecretKeyResolver keyResolver = resolver ?? throw new ArgumentNullException(nameof(resolver));

    public static bool IsEncrypted(string value) =>
        value.AsSpan().TrimStart().StartsWith("enc:", StringComparison.OrdinalIgnoreCase);

    public static SecretScope Inspect(string value, string path, IReadOnlyCollection<SecretScope> scopes) =>
        SecretEnvelope.Inspect(value, path, scopes);

    public async Task<string> EncryptAsync(
        string value,
        string path,
        SecretScope scope,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(value);
        ArgumentNullException.ThrowIfNull(scope);
        cancellationToken.ThrowIfCancellationRequested();
        var headers = SecretEnvelope.Headers(scope, path);
        try
        {
            var key = await keyResolver.GetPublicKeyAsync(scope, cancellationToken).ConfigureAwait(false);
            if (key.KeySize is not (2048 or 3072 or 4096))
                throw new CryptographicException();

            cancellationToken.ThrowIfCancellationRequested();
            return SecretEnvelope.Prefix + JWT.Encode(value, key, JweAlgorithm.RSA_OAEP_256, JweEncryption.A256GCM,
                extraHeaders: headers);
        }
        catch (Exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new CryptographicException("Could not encrypt the configuration value.");
        }
    }

    public async Task<string> DecryptAsync(
        string value,
        string path,
        IReadOnlyCollection<SecretScope> scopes,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var scope = Inspect(value, path, scopes);
        try
        {
            var key = await keyResolver.GetDecryptionKeyAsync(scope, cancellationToken).ConfigureAwait(false);
            return DecryptPayload(value, key, cancellationToken);
        }
        catch (Exception)
        {
            throw DecryptionFailure(cancellationToken);
        }
    }

    internal string Decrypt(
        string value,
        string path,
        IReadOnlyCollection<SecretScope> scopes,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var scope = Inspect(value, path, scopes);
        if (keyResolver is not ISynchronousSecretKeyResolver synchronous)
            throw new NotSupportedException("The selected key resolver does not support synchronous decryption.");

        try
        {
            var key = synchronous.GetDecryptionKey(scope, cancellationToken);
            return DecryptPayload(value, key, cancellationToken);
        }
        catch (Exception)
        {
            throw DecryptionFailure(cancellationToken);
        }
    }

    private static string DecryptPayload(string value, RSA key, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var plain = JWT.Decrypt(value[SecretEnvelope.Prefix.Length..], key, JweAlgorithm.RSA_OAEP_256, JweEncryption.A256GCM);
        cancellationToken.ThrowIfCancellationRequested();
        return plain;
    }

    private static CryptographicException DecryptionFailure(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new CryptographicException("Could not decrypt the configuration value.");
    }
}
