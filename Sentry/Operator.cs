using System.IO.Pipes;

namespace Sentry;

internal sealed class Operator(Sudo sudo, Settings settings, IHostEnvironment environment) : BackgroundService
{
    private const string Pipe = "sentry-v1";
    private const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;

    internal static async Task<int> RunAsync(string command)
    {
        using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using NamedPipeClientStream pipe = new NamedPipeClientStream(".", Pipe, PipeDirection.InOut, Options);
        await pipe.ConnectAsync(timeout.Token);
        using StreamReader reader = new StreamReader(pipe);
        await using StreamWriter writer = new StreamWriter(pipe) { AutoFlush = true };
        await writer.WriteLineAsync(command);
        string? line = await reader.ReadLineAsync(timeout.Token);
        Console.WriteLine(line ?? "Operator command failed.");
        return line == null || line.StartsWith("Error", StringComparison.Ordinal) ? 1 : 0;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await using NamedPipeServerStream pipe = new NamedPipeServerStream(Pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, Options);
            await pipe.WaitForConnectionAsync(stoppingToken);
            try
            {
                using StreamReader reader = new StreamReader(pipe);
                await using StreamWriter writer = new StreamWriter(pipe) { AutoFlush = true };
                using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                string? command = await reader.ReadLineAsync(timeout.Token);
                string result = await ExecuteCommandAsync(command);
                await writer.WriteLineAsync(result);
            }
            catch (Exception) when (!stoppingToken.IsCancellationRequested)
            {
                Console.Error.WriteLine("A local operator command failed. Check Sentry status.");
            }
        }
    }

    private async Task<string> ExecuteCommandAsync(string? command)
    {
        switch (command)
        {
            case "enable":
                sudo.Enable();
                break;
            case "drain":
                await sudo.DrainAsync();
                break;
            case "identity":
                bool supported = environment.IsStaging() || environment.IsProduction();
                return supported && sudo.IdentityLink().TryGet(out Guid link)
                    ? $"{settings.Origin}/approve/{link:N}"
                    : "Error. Identity checks require Staging or Production with grants disabled.";
            case "status":
                break;
            default:
                return "Error. Unknown operator command.";
        }

        Overview status = sudo.Overview();
        return $"enabled={status.Enabled} pending={status.Pending} active={status.Active} unresolved={status.Unresolved}";
    }
}
