using Microsoft.Extensions.Configuration;

namespace Dybal.Utils.Extensions.Configuration.Secrets;

public static class ConfigurationSecretExtensions
{
    public static async Task ResolveSecretsAsync(
        this IConfigurationManager configuration,
        ConfigurationSecrets secrets,
        IReadOnlyCollection<SecretScope> scopes,
        CancellationToken cancellationToken = default)
    {
        var resolved = await configuration.ResolveSecretValuesAsync(secrets, scopes, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (resolved.Count != 0)
            configuration.AddInMemoryCollection(resolved);
    }

    public static async Task<IReadOnlyDictionary<string, string?>> ResolveSecretValuesAsync(
        this IConfiguration configuration,
        ConfigurationSecrets secrets,
        IReadOnlyCollection<SecretScope> scopes,
        CancellationToken cancellationToken = default)
    {
        var resolved = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, value) in EncryptedValues(configuration, secrets, scopes, cancellationToken))
            resolved.Add(path, await secrets.DecryptAsync(value, path, scopes, cancellationToken).ConfigureAwait(false));

        return resolved;
    }

    public static IReadOnlyDictionary<string, string?> ResolveSecretValues(
        this IConfiguration configuration,
        ConfigurationSecrets secrets,
        IReadOnlyCollection<SecretScope> scopes,
        CancellationToken cancellationToken = default)
    {
        var resolved = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, value) in EncryptedValues(configuration, secrets, scopes, cancellationToken))
            resolved.Add(path, secrets.Decrypt(value, path, scopes, cancellationToken));

        return resolved;
    }

    private static IEnumerable<(string Path, string Value)> EncryptedValues(
        IConfiguration configuration,
        ConfigurationSecrets secrets,
        IReadOnlyCollection<SecretScope> scopes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(secrets);
        ArgumentNullException.ThrowIfNull(scopes);
        cancellationToken.ThrowIfCancellationRequested();

        foreach (var (path, value) in configuration.AsEnumerable())
        {
            if (value is not null && ConfigurationSecrets.IsEncrypted(value))
                yield return (path, value);
        }
    }
}
