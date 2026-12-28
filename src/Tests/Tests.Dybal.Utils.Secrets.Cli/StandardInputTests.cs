using System.Text;
using Dybal.Utils.Secrets.Cli;
using Xunit;

namespace Tests.Dybal.Utils.Secrets.Cli;

public sealed class StandardInputTests : UnitTestsBase
{
    [Theory]
    [InlineData(false, "\n")]
    [InlineData(true, "\r\n")]
    [InlineData(true, "")]
    public async Task ReadsUtf8WithAnOptionalBomAndRemovesOnlyOneLineEnding(bool bom, string terminator)
    {
        const string text = "  Příliš žluťoučký 🦊\n第二行  ";
        var encoding = new UTF8Encoding(bom);
        var bytes = encoding.GetPreamble().Concat(encoding.GetBytes(text + terminator)).ToArray();

        Assert.Equal(text, await ReadAsync(bytes));
    }

    [Theory]
    [InlineData("EFBBBF")]
    [InlineData("EFBBBFC328")]
    [InlineData("61E282")]
    [InlineData("FFFE4100")]
    [InlineData("FEFF0041")]
    [InlineData("FFFE000041000000")]
    public async Task RejectsEmptyOrMalformedUtf8AndOtherEncodings(string hex)
    {
        var exception = await Assert.ThrowsAsync<CommandException>(() => ReadAsync(Convert.FromHexString(hex)));

        Assert.DoesNotContain(hex, exception.Message);
    }

    [Fact]
    public async Task CancellationDoesNotWaitForAnUnresponsivePipeToClose()
    {
        using var cancellation = new CancellationTokenSource();
        using var input = new PendingInput();
        var session = new ConsoleSession(input, TextWriter.Null, TextWriter.Null, true, true);
        var read = session.ReadSecretAsync(true, cancellation.Token);

        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    private static async Task<string> ReadAsync(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        using var input = ConsoleSession.OpenUtf8Input(stream);
        var session = new ConsoleSession(input, TextWriter.Null, TextWriter.Null, true, true);
        return await session.ReadSecretAsync(true, CancellationToken.None);
    }

    private sealed class PendingInput : TextReader
    {
        private readonly TaskCompletionSource<string> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override Task<string> ReadToEndAsync(CancellationToken cancellationToken) => pending.Task;

        protected override void Dispose(bool disposing)
        {
            pending.TrySetCanceled();
            base.Dispose(disposing);
        }
    }
}
