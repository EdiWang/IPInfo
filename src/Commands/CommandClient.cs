using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;

namespace IPInfo.Commands;

internal static class CommandClient
{
    public static async Task<int> RunAsync(string[] args)
    {
        if (args is ["--help"])
        {
            Console.WriteLine(CommandRequest.Usage);
            return 0;
        }
        using var cancellation = new CancellationTokenSource();
        void Cancel(object? sender, ConsoleCancelEventArgs e)
        {
            e.Cancel = true;
            cancellation.Cancel();
        }
        Console.CancelKeyPress += Cancel;
        try
        {
            var endpoint = new CommandPipe(Environment.GetEnvironmentVariable("IPINFO_INSTANCE"));
            var reply = await SendAsync(endpoint, args, cancellation.Token);
            if (reply.Databases is not null)
                Console.WriteLine(JsonSerializer.Serialize(reply, JsonSerializerOptions.Web));
            if (reply.Error is not null) Console.Error.WriteLine(reply.Error);
            return reply.ExitCode;
        }
        finally
        {
            Console.CancelKeyPress -= Cancel;
        }
    }

    internal static async Task<CommandReply> SendAsync(CommandPipe endpoint, string[] args,
        CancellationToken token, int connectTimeoutMs = 3000)
    {
        if (CommandRequest.Parse(args) is null) return new(2, CommandRequest.Usage);
        using var pipe = new NamedPipeClientStream(".", endpoint.Name, PipeDirection.InOut,
            CommandPipe.Options, TokenImpersonationLevel.Identification);
        try
        {
            await pipe.ConnectAsync(connectTimeoutMs, token);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(args[0] == "status" ? TimeSpan.FromSeconds(10) : TimeSpan.FromMinutes(60));
            await CommandPipe.WriteAsync(pipe, args, deadline.Token);
            return await CommandPipe.ReadAsync<CommandReply>(pipe, deadline.Token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return new(130, "Command cancelled.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException
            or OperationCanceledException or InvalidDataException or JsonException)
        {
            return new(3, "Local API unavailable. Check the running instance and user identity.");
        }
    }
}
