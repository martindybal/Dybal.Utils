# Dybal.Utils.Extensions.Configuration.Secrets.AzureKeyVault

Resolve inline encrypted .NET configuration values with versioned Azure Key Vault RSA keys.
Reference `Azure.Identity` in the host to choose a credential.

```csharp
using Azure.Identity;
using Dybal.Utils.Extensions.Configuration.Secrets;
using Dybal.Utils.Extensions.Configuration.Secrets.AzureKeyVault;

var scope = new SecretScope("demo.prod.service", trustedVersionedKeyId);
using (var resolver = new AzureSecretKeyResolver(new ManagedIdentityCredential()))
{
    var secrets = new ConfigurationSecrets(resolver);
    await builder.Configuration.ResolveSecretsAsync(secrets, [scope], cancellationToken);
}
```

Supply the trusted key identifier separately from the encrypted value.
Use the public Azure URI format `https://<vault>.vault.azure.net/keys/<name>/<32-hex-version>`.
Use a different key and access boundary for each service and environment.

Give authors permission to read the public key. Decryption also requires the Key Vault
decrypt operation. Local development may use `AzureCliCredential` with a development identity.
Use a dedicated workload identity in production.

The resolver caches RSA handles per key URI for its lifetime. Each value still requires an individual
decryption operation at startup. Dispose the resolver after all operations have finished.
If startup fails, leave serving instances in place and check vault permissions, key versions and connectivity.
Do not log configuration values or write decrypted files.
