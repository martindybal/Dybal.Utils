using System.Security.Cryptography;
using System.Text.Json;
using Azure;
using Azure.Identity;
using Dybal.Utils.Extensions.Configuration.Secrets;

namespace Dybal.Utils.Secrets.Cli;

internal sealed class SecretCommands(ConfigurationSecrets secrets, ConsoleSession console)
{
    public async Task<int> RunAsync(string[] args, CancellationToken cancellationToken = default)
    {
        try
        {
            if (args is ["--help"] or ["-h"] or ["help"])
            {
                console.Output.WriteLine(Command.Usage);
                return 0;
            }

            var command = Command.Parse(args);
            cancellationToken.ThrowIfCancellationRequested();
            var file = new JsonSettingsFile(command.File);
            switch (command.Name)
            {
                case "list":
                    foreach (var setting in file.Encrypted)
                        console.Output.WriteLine(setting.Path);
                    break;
                case "diff":
                    foreach (var difference in file.Differences(new JsonSettingsFile(command.Target!)))
                        console.Output.WriteLine(difference);
                    break;
                case "get":
                    await GetAsync(file.Find(command.Target!), command.Scope!, command.HasFlag, cancellationToken);
                    break;
                case "set":
                    await SetAsync(file, command.Target!, command.Scope!, command.HasFlag, cancellationToken);
                    break;
                case "verify":
                    await VerifyAsync(file, command.Scope!, command.HasFlag, cancellationToken);
                    break;
                case "rekey":
                    await RekeyAsync(file, command.OldScope!, command.Scope!, cancellationToken);
                    break;
            }

            return 0;
        }
        catch (Exception exception)
        {
            console.Error.WriteLine(exception switch
            {
                CommandException error => error.Message,
                OperationCanceledException => "Cancelled.",
                JsonException => "Invalid JSON settings file.",
                IOException or UnauthorizedAccessException => "Cannot read or replace the settings file. Check access and retry.",
                AuthenticationFailedException or RequestFailedException => "Azure request failed. Check az login and key permissions.",
                CryptographicException error => error.Message,
                ArgumentException => "Invalid scope name, key URI, path or value.",
                _ => "The operation failed. No details were printed to protect sensitive information."
            });
            return exception is CommandException ? 2 : 1;
        }
    }

    private async Task GetAsync(Setting item, SecretScope scope, bool reveal, CancellationToken cancellationToken)
    {
        if (!item.IsEncrypted)
            throw new CommandException("The selected value is not encrypted.");
        if (!reveal)
        {
            ConfigurationSecrets.Inspect(item.Value!, item.Path, [scope]);
            console.Output.WriteLine($"Encrypted {item.Path} (header only)");
            return;
        }

        console.RequireInteractiveSession();
        var value = await secrets.DecryptAsync(item.Value!, item.Path, [scope], cancellationToken);
        console.Reveal(value);
    }

    private async Task SetAsync(JsonSettingsFile file, string path, SecretScope scope, bool stdin, CancellationToken cancellationToken)
    {
        var item = file.Find(path);
        if (item.Kind is not (JsonTokenType.String or JsonTokenType.Null))
            throw new CommandException("Set accepts only an existing string or null. Add a null placeholder for a new secret.");

        foreach (var setting in file.Encrypted.Where(setting => setting != item))
        {
            try
            {
                ConfigurationSecrets.Inspect(setting.Value!, setting.Path, [scope]);
            }
            catch (CryptographicException error)
            {
                console.Error.WriteLine($"Warning: {error.Message} Repair this path and run verify.");
            }
        }

        var value = await console.ReadSecretAsync(stdin, cancellationToken);
        var encrypted = await secrets.EncryptAsync(value, item.Path, scope, cancellationToken);
        file.Replace(new Dictionary<Setting, string> { [item] = encrypted }, cancellationToken);
        console.Output.WriteLine($"Updated {item.Path}");
    }

    private async Task VerifyAsync(JsonSettingsFile file, SecretScope scope, bool decrypt, CancellationToken cancellationToken)
    {
        var items = InspectAll(file, scope);
        if (decrypt)
        {
            foreach (var item in items)
                await secrets.DecryptAsync(item.Value!, item.Path, [scope], cancellationToken);
        }
        console.Output.WriteLine(decrypt
            ? $"Verified {items.Length} encrypted values."
            : $"Checked {items.Length} headers only. Use --decrypt to authenticate the values.");
    }

    private async Task RekeyAsync(JsonSettingsFile file, SecretScope oldScope, SecretScope newScope, CancellationToken cancellationToken)
    {
        var items = InspectAll(file, oldScope);
        var changes = new Dictionary<Setting, string>();
        foreach (var item in items)
        {
            var value = await secrets.DecryptAsync(item.Value!, item.Path, [oldScope], cancellationToken);
            changes.Add(item, await secrets.EncryptAsync(value, item.Path, newScope, cancellationToken));
        }

        file.Replace(changes, cancellationToken);
        console.Output.WriteLine($"Re-encrypted {items.Length} values. The underlying credentials did not change.");
    }

    private static Setting[] InspectAll(JsonSettingsFile file, SecretScope scope)
    {
        var items = file.Encrypted.ToArray();
        if (items.Length == 0)
            throw new CommandException("No encrypted values found.");
        foreach (var item in items)
            ConfigurationSecrets.Inspect(item.Value!, item.Path, [scope]);
        return items;
    }
}
