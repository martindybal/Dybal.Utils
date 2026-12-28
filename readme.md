# Dybal.Utils

Dybal.Utils is a collection of .NET libraries and tools for validating arguments, registering services,
creating strongly typed values and protecting individual configuration settings.

## Packages

| Package | Purpose |
| --- | --- |
| [Dybal.Utils.Guards](src/Utils/Dybal.Utils.Guards/readme.md) | Validate arguments with fluent checks such as `Guard.Argument(name).NotNull()`. |
| [Dybal.Utils.Guards.ObjectExtensions](src/Utils/Dybal.Utils.Guards.ObjectExtensions/readme.md) | Start a guard chain directly on a value with `name.Guard()`. |
| [Dybal.Utils.Extensions.DependencyInjection](src/Utils/Dybal.Utils.Extensions.DependencyInjection/readme.md) | Mark services with attributes and register them with `IServiceCollection`. |
| [Dybal.Utils.TypedValues](src/Utils/Dybal.Utils.TypedValues/readme.md) | Wrap primitives in distinct types so the compiler can catch swapped arguments, such as a first name and a last name. |
| [Dybal.Utils.TypedValues.Abstractions](src/Utils/Dybal.Utils.TypedValues.Abstractions) | Select generated converters for typed values, including System.Text.Json support. |
| [Dybal.Utils.Extensions.Configuration.Secrets](src/Utils/Dybal.Utils.Extensions.Configuration.Secrets/readme.md) | Encrypt individual settings and resolve the effective configuration values in memory. |
| [Dybal.Utils.Extensions.Configuration.Secrets.AzureKeyVault](src/Utils/Dybal.Utils.Extensions.Configuration.Secrets.AzureKeyVault/readme.md) | Use versioned Azure Key Vault RSA keys with the configuration library. |
| [Dybal.Utils.Secrets.Cli](src/Utils/Dybal.Utils.Secrets.Cli/readme.md) | Edit, inspect, verify and re-encrypt JSON settings with `dybal-secrets`. |

Guards includes the [Roslyn analyzers](src/Analyzers/Dybal.Utils.Guards.Analyzers) that check guard usage.
TypedValues includes the [source generator](src/Utils/Dybal.Utils.TypedValues.SourceGenerators)
that implements annotated types.

## Encrypt one configuration value

Keep the mail port readable and encrypt only the password. Start with an empty password slot in
`appsettings.Test.json`.

```json
{
  "Mail": {
    "Port": 587,
    "Password": null
  }
}
```

Install the [CLI](src/Utils/Dybal.Utils.Secrets.Cli/readme.md) and sign in with `az login`.
Replace the example URI below with the full versioned ID of your Azure Key Vault RSA key.

```sh
dybal-secrets set appsettings.Test.json Mail:Password --scope sample.test --key-id https://example.vault.azure.net/keys/settings/11111111111111111111111111111111
```

Enter the password at the hidden prompt. The CLI replaces `null` with an encrypted string beginning with `enc:v1:`.
At startup, resolve the value in memory using the same scope, configuration path and key version
before binding application settings. The [configuration secrets guide](src/Utils/Dybal.Utils.Extensions.Configuration.Secrets/readme.md)
explains the JSON fields, why each setting is bound to a path, how decryption works and how to rotate a key.
