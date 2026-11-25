using System;
using System.Threading;
using System.Threading.Tasks;

namespace WebCondenser.Cli;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancel.Cancel();
        };

        var app = new App(Console.Out, Console.Error, Console.IsInputRedirected ? null : Console.In)
        {
            UseColor = !Console.IsErrorRedirected && Environment.GetEnvironmentVariable("NO_COLOR") == null,
        };

        return await app.RunAsync(args, cancel.Token).ConfigureAwait(false);
    }
}
