using System.Text;
using System.Text.Json;

namespace Dybal.Utils.Secrets.Cli;

internal sealed record ConsoleSession(TextReader Input, TextWriter Output, TextWriter Error, bool InputRedirected, bool OutputRedirected)
{
    public static TextReader OpenUtf8Input(Stream input) =>
        new StreamReader(input, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true), detectEncodingFromByteOrderMarks: false);

    public async Task<string> ReadSecretAsync(bool stdin, CancellationToken cancellationToken)
    {
        if (stdin != InputRedirected)
            throw new CommandException("Use --stdin with redirected input, or enter the value at the terminal.");

        var value = stdin ? await ReadPipeAsync(cancellationToken) : ReadHidden(cancellationToken);
        if (value.Length == 0)
            throw new CommandException("An empty secret is not allowed.");
        return value;
    }

    public void RequireInteractiveSession()
    {
        if (OutputRedirected || InputRedirected)
            throw new CommandException("Revealing a value requires an interactive terminal with no redirection.");
    }

    public void Reveal(string value)
    {
        RequireInteractiveSession();
        Output.WriteLine(JsonSerializer.Serialize(value));
    }

    private async Task<string> ReadPipeAsync(CancellationToken cancellationToken)
    {
        string value;
        try
        {
            value = await Input.ReadToEndAsync(cancellationToken).WaitAsync(cancellationToken);
        }
        catch (DecoderFallbackException)
        {
            throw new CommandException("Standard input must contain valid UTF-8.");
        }
        if (value.EndsWith("\r\n", StringComparison.Ordinal))
            return value[..^2];
        return value.EndsWith('\n') ? value[..^1] : value;
    }

    private string ReadHidden(CancellationToken cancellationToken)
    {
        Error.Write("Secret (hidden): ");
        var value = new StringBuilder();
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var key = Console.ReadKey(intercept: true);
                if (key.Key == ConsoleKey.Enter)
                    return value.ToString();
                if (key.Key == ConsoleKey.Escape)
                    throw new OperationCanceledException();
                if (key.Key == ConsoleKey.Backspace && value.Length > 0)
                    value.Length--;
                else if (!char.IsControl(key.KeyChar))
                    value.Append(key.KeyChar);
            }
        }
        finally
        {
            Error.WriteLine();
        }
    }
}
