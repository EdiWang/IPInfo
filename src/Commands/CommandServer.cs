using System.IO.Pipes;
using System.Text.Json;

namespace IPInfo.Commands;

internal sealed class CommandServer(CommandPipe endpoint, DatabaseCommands commands,
    ILogger<CommandServer> logger) : BackgroundService
{
    private const int Capacity = 4;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Keep the first instance open for the lifetime of the service. A second
        // host must never receive commands intended for the first host.
        var listeners = new List<NamedPipeServerStream>();
        try
        {
            for (var i = 0; i < Capacity; i++)
                listeners.Add(new(endpoint.Name, PipeDirection.InOut, Capacity, PipeTransmissionMode.Byte,
                    CommandPipe.Options | (i == 0 ? PipeOptions.FirstPipeInstance : PipeOptions.None)));
            await Task.WhenAll(listeners.Select(pipe => ListenAsync(pipe, stoppingToken)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogError("Local CLI unavailable ({Error}). Check pipe permissions and IPINFO_INSTANCE.",
                ex.GetType().Name);
        }
        finally
        {
            foreach (var pipe in listeners) pipe.Dispose();
        }
    }

    private async Task ListenAsync(NamedPipeServerStream pipe, CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var connected = false;
            try
            {
                await pipe.WaitForConnectionAsync(stoppingToken);
                connected = true;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                var args = await CommandPipe.ReadAsync<string[]>(pipe, timeout.Token);
                timeout.CancelAfter(Timeout.InfiniteTimeSpan);
                var disconnect = WatchClientAsync(pipe, timeout);
                try
                {
                    var reply = await commands.ExecuteAsync(args, timeout.Token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(5));
                    await CommandPipe.WriteAsync(pipe, reply, timeout.Token);
                }
                finally
                {
                    await timeout.CancelAsync();
                    await disconnect;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException
                or UnauthorizedAccessException or OperationCanceledException)
            {
                logger.LogDebug("Local command connection ended ({Error}).", ex.GetType().Name);
            }
            finally
            {
                if (connected) pipe.Disconnect();
            }
        }
    }

    private static async Task WatchClientAsync(Stream pipe, CancellationTokenSource request)
    {
        try
        {
            // One request per connection. EOF or extra data cancels the work.
            await pipe.ReadExactlyAsync(new byte[1], request.Token);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { return; }
        catch (IOException) { }
        await request.CancelAsync();
    }
}
