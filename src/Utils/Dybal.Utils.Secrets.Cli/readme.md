# Dybal.Utils.Secrets.Cli

`dybal-secrets` is a .NET tool for editing individual encrypted values in a JSON configuration file.
It works with `Dybal.Utils.Extensions.Configuration.Secrets` and versioned Azure Key Vault RSA keys.
It targets .NET 8 and can run on a newer major runtime when .NET 8 is absent.
See [how the JSON format works](../Dybal.Utils.Extensions.Configuration.Secrets/readme.md) for a walkthrough.
Each file uses one scope and one key version. Scope, path and version must also match the application's configuration.

## Setup

Install the tool from your configured package source after publishing the package. Run Azure CLI login as the intended developer account for online commands.

```sh
dotnet tool install --global Dybal.Utils.Secrets.Cli
az login
dybal-secrets --help
```

The tool only uses the signed-in Azure CLI identity. Supply an approved key URI, including the 32-character version. The file never selects the vault endpoint. The examples below use a synthetic key URI.

## Edit one value

Add an empty slot to the desired file without writing a real secret into it.

```json
{
  "Sms": {
    "Enabled": true,
    "Providers": [
      { "Password": null }
    ]
  }
}
```

```sh
dybal-secrets set appsettings.Test.json Sms:Providers:0:Password --scope sample.test --key-id https://example.vault.azure.net/keys/settings/11111111111111111111111111111111
```

Enter the value at the hidden prompt. Escape cancels. For automation, pipe a value from a trusted source into the tool with `--stdin`. Use UTF-8 with or without a UTF-8 BOM. Invalid UTF-8 is rejected before encryption.
The tool removes one final LF or CRLF and preserves other whitespace. Neither a plaintext command-line argument nor an empty value is accepted.

`set` replaces an existing string or null. It preserves other bytes, including whitespace, comments, escaped names, array order, trailing commas and a UTF-8 BOM. Names must be unique ignoring case. Use nested JSON properties and zero-based array indices. A colon separates path segments and cannot appear inside a property name. The encrypted token is bound to the path. After renaming properties or moving array entries, use `set` on each affected path.
It replaces the selected value even if its old header is invalid and warns about other invalid headers.
Finish with `verify --decrypt` to check the entire file.

## Inspect safely

```sh
dybal-secrets list appsettings.Test.json
dybal-secrets diff previous.json appsettings.Test.json
dybal-secrets get appsettings.Test.json Sms:Providers:0:Password --scope sample.test --key-id https://example.vault.azure.net/keys/settings/11111111111111111111111111111111
dybal-secrets verify appsettings.Test.json --scope sample.test --key-id https://example.vault.azure.net/keys/settings/11111111111111111111111111111111
```

- `list` reports paths with an encrypted marker. `diff` compares those markers and ciphertexts without decrypting them. A changed ciphertext does not imply a changed underlying value.
- `get` checks the selected header. Add `--reveal` only at a trusted, interactive terminal. This prints the value as an escaped JSON string and refuses redirected input or output. Keep terminal recordings and session transcripts off.
- `verify` checks all encrypted headers offline. Add `--decrypt` to authenticate every value through Azure without printing it. Both modes reject files without encrypted values. Only marked values are checked. Separately enforce the list of paths that must be encrypted.
- A successful command exits with zero. Errors return a nonzero exit code without echoing arguments, payloads or provider diagnostics.

## Change the key version

```sh
dybal-secrets rekey appsettings.Test.json --scope sample.test --old-key-id https://example.vault.azure.net/keys/settings/11111111111111111111111111111111 --key-id https://example.vault.azure.net/keys/settings/22222222222222222222222222222222
```

`rekey` re-encrypts all marked values under the new key. It stages the encrypted result next to the original and replaces the file only after every operation succeeds. Retain the old key while previous releases still need it. Verify the updated file with the new key and `--decrypt` before rollout.

The underlying passwords and tokens stay unchanged. Rotate them separately at their issuing services, then use `set` for their replacements.
