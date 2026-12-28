using Jose;
using System.Security.Cryptography;

namespace Dybal.Utils.Extensions.Configuration.Secrets;

public sealed class ConfigurationSecrets(ISecretKeyResolver resolver)
{
    private readonly ISecretKeyResolver keyResolver = resolver ?? throw new ArgumentNullException(nameof(resolver));

    public static bool IsEncrypted(string value) =>
        value.AsSpan().TrimStart().StartsWith("enc:", StringComparison.OrdinalIgnoreCase);

    public static SecretScope Inspect(string value, string path, IReadOnlyCollection<SecretScope> scopes) =>
        Parse(value, path, scopes).Scope;

    private static SecretEnvelope Parse(string value, string path, IReadOnlyCollection<SecretScope> scopes)
    {
        try
        {
            return SecretEnvelope.Parse(value, path, scopes);
        }
        catch (CryptographicException)
        {
            throw new CryptographicException($"Invalid encrypted setting '{path}'. Check the format, key version, scope and path.");
        }
    }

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
        catch (Exception error)
        {
            throw Failure("encrypt", path, error, cancellationToken);
        }
    }

    public async Task<string> DecryptAsync(
        string value,
        string path,
        IReadOnlyCollection<SecretScope> scopes,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var envelope = Parse(value, path, scopes);
        try
        {
            var contentKey = keyResolver is IContentKeyDecryptor remote
                ? await remote.DecryptContentKeyAsync(envelope.Scope, envelope.EncryptedKey, cancellationToken).ConfigureAwait(false)
                : DecryptKey(await keyResolver.GetDecryptionKeyAsync(envelope.Scope, cancellationToken).ConfigureAwait(false), envelope, cancellationToken);
            return envelope.Decrypt(contentKey, cancellationToken);
        }
        catch (Exception error)
        {
            throw Failure("decrypt", path, error, cancellationToken);
        }
    }

    internal string Decrypt(
        string value,
        string path,
        IReadOnlyCollection<SecretScope> scopes,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var envelope = Parse(value, path, scopes);
        if (keyResolver is not ISynchronousSecretKeyResolver synchronous)
            throw new NotSupportedException("The selected key resolver does not support synchronous decryption.");

        try
        {
            var contentKey = synchronous is IContentKeyDecryptor remote
                ? remote.DecryptContentKey(envelope.Scope, envelope.EncryptedKey, cancellationToken)
                : DecryptKey(synchronous.GetDecryptionKey(envelope.Scope, cancellationToken), envelope, cancellationToken);
            return envelope.Decrypt(contentKey, cancellationToken);
        }
        catch (Exception error)
        {
            throw Failure("decrypt", path, error, cancellationToken);
        }
    }

    private static byte[] DecryptKey(RSA key, SecretEnvelope envelope, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return key.Decrypt(envelope.EncryptedKey, RSAEncryptionPadding.OaepSHA256);
    }

    private static CryptographicException Failure(string operation, string path, Exception error, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var cause = error is CryptographicException { InnerException: { } inner } ? inner : error;
        var message = $"Could not {operation} setting '{path}'.";
        if (cause is HttpRequestException http)
        {
            var reason = http.StatusCode is { } status ? $"Key service returned HTTP {(int)status}." : "Key service connection failed.";
            return new CryptographicException($"{message} {reason}", new HttpRequestException(reason, null, http.StatusCode));
        }

        if (cause is ObjectDisposedException)
            return new CryptographicException($"{message} Key resolver was disposed.", new ObjectDisposedException("Key resolver"));

        if (cause is TimeoutException or OperationCanceledException)
            return new CryptographicException($"{message} Key service timed out.", new TimeoutException("Key service timed out."));

        return new CryptographicException($"{message} Check the key, permissions and protected value.");
    }
}
