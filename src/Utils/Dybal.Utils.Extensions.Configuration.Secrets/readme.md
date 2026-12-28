# Dybal.Utils.Extensions.Configuration.Secrets

Protect selected .NET configuration values while keeping the surrounding JSON easy to review.
The [CLI](../Dybal.Utils.Secrets.Cli/readme.md) writes encrypted values. The application resolves them in memory once at startup.
The [Azure Key Vault adapter](../Dybal.Utils.Extensions.Configuration.Secrets.AzureKeyVault/readme.md) lets the application use a private key that stays in the vault.

## What goes in Git

Suppose an application reads `Mail:Port` and `Mail:Password`. Start with a local file like this.

```json
{
  "Mail": {
    "Port": 587,
    "Password": null
  }
}
```

Install the [CLI](../Dybal.Utils.Secrets.Cli/readme.md), sign in with `az login` and use the versioned
URI of the approved key. Replace the placeholder before committing.

```sh
dybal-secrets set appsettings.Test.json Mail:Password --scope sample.test --key-id https://example.vault.azure.net/keys/settings/11111111111111111111111111111111
```

Enter the value at the hidden prompt. A typical diff changes just the password line.
The example below abbreviates all five parts of the stored string. It cannot be decrypted.

```json
{
  "Mail": {
    "Port": 587,
    "Password": "enc:v1:<header>.<encrypted-key>.<iv>.<ciphertext>.<tag>"
  }
}
```

The password stays a single JSON string so the application can use the same `Mail` options class,
environment variable overrides and ordinary .NET configuration paths. A JSON object with separate
encryption fields would turn the password into a section with children. Port 587 remains a number.
The library recognizes the reserved `enc:` prefix. It does not infer sensitivity from property names.
Enforce your required encrypted paths in code review or CI before accepting a file.

## What the string means

`enc:` identifies a protected setting. `v1:` selects this format. The remainder is a
[JWE Compact Serialization](https://www.rfc-editor.org/rfc/rfc7516#section-3.1)
with five base64url segments separated by dots. Base64url is an encoding and provides no secrecy.

| Segment | Meaning |
| --- | --- |
| Protected header | Readable metadata authenticated together with the value. |
| Encrypted key | A fresh 256-bit content key for this value, encrypted with the approved RSA public key. |
| IV | The 12-byte nonce for AES-GCM. |
| Ciphertext | The encrypted UTF-8 bytes of the setting. |
| Tag | The 16-byte authentication tag used to verify the ciphertext and protected header. |

For the example above, decoding the first segment yields a JSON object like this.

```json
{
  "alg": "RSA-OAEP-256",
  "enc": "A256GCM",
  "typ": "dybal-config-v1",
  "kid": "11111111111111111111111111111111",
  "ctx": "sample.test/MAIL:PASSWORD"
}
```

- `alg` specifies how the content key is protected. `enc` specifies how the value itself is protected.
  Using a separate content key lets the same format store a short password or a long connection string.
- `typ` identifies the configuration format. The reader accepts only the expected type and algorithms.
- `kid` identifies an approved key **version**. It contains no private key material and cannot choose a vault endpoint.
- `ctx` binds the value to the exact scope name and the invariant uppercase .NET path.
  `Mail:Password` and `mail:password` refer to the same setting. Moving it to `Other:Password` changes the binding.
  Arrays use zero-based indices, so inserting a provider before `Mail:Providers:0:Password` can change its path.

Header fields, paths, scope names and the approximate size of the stored value are visible to readers.
Avoid putting confidential information in names. A fresh key and nonce mean that writing the same password
twice produces different strings. A Git diff can establish that a setting was rewritten. It cannot establish
that the underlying credential changed.

## Where the key comes from

The application supplies the allowed scope names and full versioned key URIs separately.
For example, a deployment could store this public metadata in a reviewed manifest.

```json
{
  "Name": "sample.test",
  "KeyId": "https://example.vault.azure.net/keys/settings/11111111111111111111111111111111"
}
```

The application is responsible for loading and approving this mapping. The library does not automatically
discover a manifest. Check the expected vault, key name and environment before accepting a URI.
Use separate keys when services or environments require separate access rights. A scope prevents an
accidental copy across settings. Everyone with permission to decrypt using a shared key belongs to
the same access boundary.

1. An editor signs in and runs `set`. The CLI reads the public key for the approved version, encrypts
   the value locally and replaces only the selected JSON token. The RSA private key stays in Azure.
2. At startup, .NET combines its configuration sources. The resolver inspects the effective values
   and matches each protected header to exactly one allowed scope and key version for that path.
3. For each match, Key Vault decrypts the encrypted content key. The application uses that key locally
   to authenticate the original header and decrypt the value. Temporary content key and plaintext
   byte buffers are cleared after use.
4. Only after every value succeeds does the extension add one in-memory provider. A missing permission,
   altered value or mismatched path stops resolution without installing a partial provider. The file stays encrypted.

## Startup example

Reference the core package, the Azure Key Vault adapter and `Azure.Identity`. The following example
takes the trusted key URI from deployment configuration. Include the environment file in the normal
.NET configuration sources before calling this code.

```csharp
using Azure.Identity;
using Dybal.Utils.Extensions.Configuration.Secrets;
using Dybal.Utils.Extensions.Configuration.Secrets.AzureKeyVault;

var keyId = Environment.GetEnvironmentVariable("MAIL_SETTINGS_KEY_ID")
    ?? throw new InvalidOperationException("Missing key identifier.");
var scope = new SecretScope("sample.test", new Uri(keyId));
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
using (var resolver = new AzureSecretKeyResolver(new ManagedIdentityCredential()))
{
    var secrets = new ConfigurationSecrets(resolver);
    await builder.Configuration.ResolveSecretsAsync(secrets, [scope], timeout.Token);
}
```

Bind and validate application options after this step. Avoid logging configuration dumps,
options or environment contents. Resolved values exist as ordinary strings in application memory.
The extension does not watch files. Restart the application to pick up changes.

For an `IConfiguration` snapshot, `ResolveSecretValuesAsync` returns the decrypted entries
without adding a provider. Synchronous host callbacks can use `ResolveSecretValues` with an
`ISynchronousSecretKeyResolver`. For remote keys, implement `IContentKeyDecryptor` to pass
cancellation through the key operation. Return a fresh content key buffer on each call.
The caller clears it after use. Resolvers that supply local RSA handles retain ownership of those handles.

## Verification, edits and recovery

- `verify` checks the format, key version, scope and path offline. `verify --decrypt` also checks
  access to the key and authenticates each value. Use the latter before a rollout.
- To rename a setting or reorder an array, write each affected value at its final path with `set`.
  It can repair one entry while warning about other mismatches. Verify the whole file afterwards.
- To change the RSA key version, approve the new URI, use `rekey` and verify the result.
  Keep the old version usable while older releases may be restored.
- To rotate a password or token, issue a replacement at its provider, update its consumers with `set`,
  verify the rollout and revoke the old credential. Re-encrypting the old value alone leaves it valid.
- Public-key encryption cannot identify who authored an edit or prevent a rollback to a previous
  ciphertext at the same path. Protect the repository, trusted key mapping and deployment process.
