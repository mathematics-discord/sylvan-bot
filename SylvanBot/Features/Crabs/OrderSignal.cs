using System.Globalization;

namespace SylvanBot.Features.Crabs;

// Only docker exec in this container needs access. The short-lived command never loads credentials,
// opens the database or connects to Discord. The publisher alone owns the durable transition.
internal static class OrderSignal
{
    internal static readonly string Path = System.IO.Path.Combine(AppContext.BaseDirectory, ".crabs-order-02");

    internal static bool Production => IsProduction(
        Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT"),
        Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT"));

    internal static bool IsProduction(string? deployment, string? runtime) =>
        string.Equals(deployment, "Production", StringComparison.OrdinalIgnoreCase)
        && (runtime is null || string.Equals(runtime, "Production", StringComparison.OrdinalIgnoreCase));

    internal static int Request(string[] args)
    {
        if (!Production
            || args is not [_, "release" or "verify", var destination]
            || !ulong.TryParse(destination, NumberStyles.None, CultureInfo.InvariantCulture, out ulong channel)
            || channel == 0)
            return 2;

        string temporary = Path + Guid.NewGuid().ToString("N");
        File.WriteAllText(temporary, args[1] + " " + destination);

        try
        {
            File.Move(temporary, Path);
        }
        catch (IOException) when (File.Exists(Path))
        {
            // Leave the first request in place. Only a receipt can prove what has been consumed.
            File.Delete(temporary);
            Console.WriteLine("An Order 02 request is already queued. Check the publisher receipt.");
            return 0;
        }

        Console.WriteLine("Order 02 request queued. Check the publisher receipt.");
        return 0;
    }
}