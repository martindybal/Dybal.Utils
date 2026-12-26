using Azure.Identity;
using Dybal.Utils.Extensions.Configuration.Secrets;
using Dybal.Utils.Extensions.Configuration.Secrets.AzureKeyVault;
using Dybal.Utils.Secrets.Cli;

using var resolver = new AzureSecretKeyResolver(new AzureCliCredential());
var console = new ConsoleSession(Console.In, Console.Out, Console.Error, Console.IsInputRedirected, Console.IsOutputRedirected);
using var shutdown = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    shutdown.Cancel();
};
return await new SecretCommands(new ConfigurationSecrets(resolver), console).RunAsync(args, shutdown.Token);
