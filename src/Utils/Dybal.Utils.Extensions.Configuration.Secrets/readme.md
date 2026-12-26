# Dybal.Utils.Extensions.Configuration.Secrets

Keep ordinary configuration readable and protect individual values in .NET 8 or later.
Store a full `enc:v1:<compact JWE>` string as a JSON value.
The companion `Dybal.Utils.Secrets.Cli` tool edits the file.
The application decrypts the effective values in memory once during startup.

```csharp
using Dybal.Utils.Extensions.Configuration.Secrets;

var scope = new SecretScope("demo.prod.service", trustedVersionedKeyId);
var secrets = new ConfigurationSecrets(resolver);
await builder.Configuration.ResolveSecretsAsync(secrets, [scope], cancellationToken);
```

Add all configuration sources before resolving, then bind and validate application settings.
The resolver implements `ISecretKeyResolver`, owns its RSA instances and must outlive the operation.
Use `Dybal.Utils.Extensions.Configuration.Secrets.AzureKeyVault` to resolve Azure Key Vault keys.
For an `IConfiguration` snapshot, `ResolveSecretValuesAsync` returns only the decrypted entries.
In a synchronous host callback, use `ResolveSecretValues` with an `ISynchronousSecretKeyResolver`
such as `AzureSecretKeyResolver` and add the returned values through `AddInMemoryCollection`.
Treat the result as confidential. Never log configuration values or dump providers.

## Trust and rotation

Supply the scope name and versioned key URI from an independently trusted source.
The scope should identify the product, environment and service. Scope names use letters, digits,
dots, hyphens and underscores. Each name and key version pair must identify exactly one allowed key.

The format uses JWE Compact with RSA-OAEP-256 and A256GCM.
The protected header binds the scope and the uppercased, colon-delimited .NET path.
Changing the path, including an array index, requires re-encryption.
`IsEncrypted` detects the reserved `enc:` prefix, including unsupported versions.
`Inspect` checks the structure and allowed scope offline. Only decryption authenticates the payload.
Public-key encryption does not prove who edited a file. Protect changes to configuration and the key policy.
Enforce required encrypted paths in the application or its release checks.

The extension adds one in-memory provider after all marked values have been decrypted.
It does not monitor file changes. Restart after changing protected configuration.
For rotation, allow both key versions temporarily, re-encrypt with the new one and verify fresh starts
before retiring the old version. Rotate the underlying credentials at their issuer separately.
