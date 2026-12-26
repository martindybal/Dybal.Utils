using Dybal.Utils.Extensions.Configuration.Secrets;

namespace Dybal.Utils.Secrets.Cli;

internal sealed class CommandException(string message) : Exception(message);

internal sealed record Command(string Name, string File, string? Target, SecretScope? Scope, SecretScope? OldScope, bool HasFlag)
{
    internal const string Usage = """
        dybal-secrets list <file>
        dybal-secrets diff <file> <other-file>
        dybal-secrets set <file> <path> --scope <name> --key-id <uri> [--stdin]
        dybal-secrets get <file> <path> --scope <name> --key-id <uri> [--reveal]
        dybal-secrets verify <file> --scope <name> --key-id <uri> [--decrypt]
        dybal-secrets rekey <file> --scope <name> --key-id <new-uri> --old-key-id <old-uri>

        Use an existing JSON path such as Sms:Providers:0:Password and a versioned Azure Key Vault key URI.
        Run az login before set, get --reveal, verify --decrypt or rekey.
        Set prompts without echo. Use --stdin only with redirected input. Never pass a value as an argument.
        List and diff report encrypted paths only. Verify checks headers offline unless --decrypt is specified.
        """;

    public static Command Parse(string[] args)
    {
        if (args.Length < 2)
            throw InvalidUsage();

        var name = args[0];
        var index = 1;
        string ReadArgument()
        {
            if (index >= args.Length || string.IsNullOrWhiteSpace(args[index]) || args[index].StartsWith("--", StringComparison.Ordinal))
                throw InvalidUsage();
            return args[index++];
        }

        var file = ReadArgument();
        var target = name is "get" or "set" or "diff" ? ReadArgument() : null;
        if (name is "list" or "diff" && index == args.Length)
            return new Command(name, file, target, null, null, false);

        var flag = name switch
        {
            "get" => "--reveal",
            "set" => "--stdin",
            "verify" => "--decrypt",
            "rekey" => null,
            _ => throw InvalidUsage()
        };

        string? scope = null;
        Uri? key = null;
        Uri? previousKey = null;
        var hasFlag = false;
        while (index < args.Length)
        {
            switch (args[index++])
            {
                case "--scope" when scope is null:
                    scope = ReadArgument();
                    break;
                case "--key-id" when key is null:
                    key = ReadKeyId(ReadArgument());
                    break;
                case "--old-key-id" when name == "rekey" && previousKey is null:
                    previousKey = ReadKeyId(ReadArgument());
                    break;
                case string option when option == flag && !hasFlag:
                    hasFlag = true;
                    break;
                default:
                    throw InvalidUsage();
            }
        }

        if (scope is null || key is null || name == "rekey" && (previousKey is null || previousKey == key))
            throw InvalidUsage();

        var oldScope = previousKey is null ? null : new SecretScope(scope, previousKey);
        return new Command(name, file, target, new SecretScope(scope, key), oldScope, hasFlag);
    }

    private static Uri ReadKeyId(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) ? uri : throw InvalidUsage();

    private static CommandException InvalidUsage() => new("Invalid arguments. Run dybal-secrets --help for usage.");
}
