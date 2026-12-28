# Dybal.Utils

Dybal.Utils is a collection of .NET libraries and tools for modeling data, validating inputs, registering services and managing configuration.

## [Typed values](src/Utils/Dybal.Utils.TypedValues/readme.md)

An order ID and a customer ID can both be GUIDs. If a method accepts two GUIDs, swapping them still compiles.

Typed Values gives each concept its own type so the compiler catches the mix-up. You can also define a rule once on the type, such as the valid range for a percentage.

## [Argument validation](src/Utils/Dybal.Utils.Guards/readme.md)

Use Guards when the same input checks keep appearing in constructors and methods. A short guard clause can require a non-empty name or a positive quantity. If the check fails, the exception identifies the argument and the rule it broke.

The optional [object extensions](src/Utils/Dybal.Utils.Guards.ObjectExtensions/readme.md) let you start a check directly on the value.

## [Dependency injection](src/Utils/Dybal.Utils.Extensions.DependencyInjection/readme.md)

A web application and a background worker may use the same services. Maintaining a separate list of registrations in each host makes it easy for the two to drift apart.

Declare each service’s contract and lifetime alongside its implementation. Both hosts can then discover the same registrations in the assemblies they share.

## [Configuration secrets](src/Utils/Dybal.Utils.Extensions.Configuration.Secrets/readme.md)

Configuration Secrets lets you encrypt individual settings in files you keep in Git. For example, a reviewer can see that the mail server changed without seeing the password.

The [Azure Key Vault adapter](src/Utils/Dybal.Utils.Extensions.Configuration.Secrets.AzureKeyVault/readme.md) lets applications use keys held in Azure. The [command-line tool](src/Utils/Dybal.Utils.Secrets.Cli/readme.md) lets developers update and verify individual settings.
