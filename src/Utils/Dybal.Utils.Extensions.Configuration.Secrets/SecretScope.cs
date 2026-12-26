using System.Text.RegularExpressions;

namespace Dybal.Utils.Extensions.Configuration.Secrets;

public sealed record SecretScope(string Name, Uri KeyId)
{
    public string Name { get; } = ValidateName(Name);
    public Uri KeyId { get; } = ValidateKeyId(KeyId);

    internal string Version => KeyId.Segments[^1];

    private static string ValidateName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!Regex.IsMatch(name, @"\A[A-Za-z0-9._-]+\z", RegexOptions.CultureInvariant))
            throw new ArgumentException("Expected a scope name containing letters, digits, dots, underscores or hyphens.", nameof(name));

        return name;
    }

    private static Uri ValidateKeyId(Uri keyId)
    {
        ArgumentNullException.ThrowIfNull(keyId);
        const string pattern = @"\Ahttps://[a-zA-Z][a-zA-Z0-9-]{1,22}[a-zA-Z0-9]\.vault\.azure\.net/keys/[a-zA-Z0-9-]{1,127}/[a-fA-F0-9]{32}\z";
        if (!keyId.IsAbsoluteUri || !Regex.IsMatch(keyId.OriginalString, pattern, RegexOptions.CultureInvariant))
            throw new ArgumentException("Expected a versioned Azure Key Vault key URI.", nameof(keyId));

        return keyId;
    }
}
