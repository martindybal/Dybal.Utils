using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Base64Url = Jose.Base64Url;

namespace Dybal.Utils.Extensions.Configuration.Secrets;

internal sealed class SecretEnvelope(
    SecretScope scope, string protectedHeader, byte[] encryptedKey, byte[] nonce, byte[] ciphertext, byte[] tag)
{
    internal const string Prefix = "enc:v1:";
    private const string Type = "dybal-config-v1";

    internal static Dictionary<string, object> Headers(SecretScope scope, string path) => new()
    {
        ["kid"] = scope.Version,
        ["typ"] = Type,
        ["ctx"] = scope.Name + "/" + CanonicalPath(path)
    };

    internal SecretScope Scope { get; } = scope;
    internal byte[] EncryptedKey { get; } = encryptedKey;

    internal string Decrypt(byte[] contentKey, CancellationToken cancellationToken)
    {
        byte[]? plaintext = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (contentKey.Length != 32)
                throw InvalidEnvelope();

            plaintext = new byte[ciphertext.Length];
            using var aes = new AesGcm(contentKey, 16);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, Encoding.ASCII.GetBytes(protectedHeader));
            cancellationToken.ThrowIfCancellationRequested();
            return new UTF8Encoding(false, true).GetString(plaintext);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(contentKey);
            if (plaintext is not null)
                CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    internal static SecretEnvelope Parse(string value, string path, IReadOnlyCollection<SecretScope> scopes)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(scopes);
        string canonicalPath = CanonicalPath(path);
        if (!value.StartsWith(Prefix, StringComparison.Ordinal))
            throw InvalidEnvelope();

        var fields = value[Prefix.Length..].Split('.', 6);
        if (fields.Length != 5)
            throw InvalidEnvelope();

        var encryptedKey = Decode(fields[1]);
        var nonce = Decode(fields[2]);
        var ciphertext = Decode(fields[3]);
        var tag = Decode(fields[4]);
        if (encryptedKey.Length is not (256 or 384 or 512) || nonce.Length != 12 || tag.Length != 16 || ciphertext.Length == 0)
            throw InvalidEnvelope();

        var headers = ParseHeaders(Decode(fields[0]));
        if (headers.Count != 5 || headers.GetValueOrDefault("typ") != Type
            || headers.GetValueOrDefault("alg") != "RSA-OAEP-256" || headers.GetValueOrDefault("enc") != "A256GCM"
            || !headers.TryGetValue("kid", out var version) || !headers.TryGetValue("ctx", out var context))
            throw InvalidEnvelope();

        SecretScope? selected = null;
        foreach (var scope in scopes)
        {
            if (scope.Version != version || context != scope.Name + "/" + canonicalPath)
                continue;

            if (selected is not null)
                throw InvalidEnvelope();

            selected = scope;
        }

        return new SecretEnvelope(selected ?? throw InvalidEnvelope(), fields[0], encryptedKey, nonce, ciphertext, tag);
    }

    private static string CanonicalPath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (path.Any(char.IsControl) || path.Contains('/') || path.Contains('\\')
            || path.Split(':').Any(segment => segment.Length == 0 || segment.Trim() != segment))
            throw new ArgumentException("Expected a colon-delimited configuration path.", nameof(path));

        return path.ToUpperInvariant();
    }

    private static Dictionary<string, string> ParseHeaders(byte[] bytes)
    {
        try
        {
            using var document = JsonDocument.Parse(bytes);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw InvalidEnvelope();

            var headers = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (property.Value.ValueKind != JsonValueKind.String || !headers.TryAdd(property.Name, property.Value.GetString()!))
                    throw InvalidEnvelope();
            }
            return headers;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            throw InvalidEnvelope();
        }
    }

    private static byte[] Decode(string part)
    {
        try
        {
            byte[] bytes = Base64Url.Decode(part);
            if (Base64Url.Encode(bytes) != part)
                throw InvalidEnvelope();

            return bytes;
        }
        catch (Exception error) when (error is FormatException or ArgumentException)
        {
            throw InvalidEnvelope();
        }
    }

    private static CryptographicException InvalidEnvelope() =>
        new("Invalid encrypted configuration value, key version or scope.");
}
