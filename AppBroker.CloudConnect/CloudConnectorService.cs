using AppBroker.Main.Configuration;
using AppBroker.Plugins.Configuration;

using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Hosting;

using NLog;

using System.Buffers;
using System.Collections.Concurrent;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;

namespace AppBroker.CloudConnect;

/// <summary>
/// Maintains standby outbound TCP/TLS tunnels to the cloud TcpProxy and forwards paired
/// HTTP and SignalR connections to the local Kestrel server.
/// </summary>
internal sealed class CloudConnectorService(
    CloudConfig config,
    ServerConfig serverConfig,
    IServer server,
    IHostApplicationLifetime lifetime) : BackgroundService
{
    private const byte StartSignalByte = 1;
    private const byte PingByte = 123;
    private const int StandbyPoolSize = 2;

    private readonly Logger _logger = LogManager.GetCurrentClassLogger();
    private readonly ConcurrentDictionary<Task, byte> _activeRelays = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!config.Enabled)
        {
            _logger.Info("CloudConnect is disabled in configuration.");
            return;
        }

        if (string.IsNullOrWhiteSpace(config.ConnectionID))
        {
            _logger.Error("CloudConnect is enabled but ConnectionID is empty.");
            return;
        }

        // Wait until Kestrel has started and bound its listening addresses.
        var startedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var startedReg = lifetime.ApplicationStarted.Register(() => startedTcs.TrySetResult());
        if (!lifetime.ApplicationStarted.IsCancellationRequested)
        {
            await startedTcs.Task.WaitAsync(stoppingToken);
        }

        int localPort = ResolveLocalPort();
        _logger.Info($"CloudConnect starting against {config.CloudServerHost}:{config.CloudServerPort} -> {config.LocalHostName}:{localPort}");

        using var standbySlots = new SemaphoreSlim(StandbyPoolSize, StandbyPoolSize);

        while (!stoppingToken.IsCancellationRequested)
        {
            await standbySlots.WaitAsync(stoppingToken);

            _ = Task.Run(async () =>
            {
                bool slotReleased = false;
                try
                {
                    await RunStandbyTunnelAsync(
                        localPort,
                        onPaired: () =>
                        {
                            if (!slotReleased)
                            {
                                slotReleased = true;
                                standbySlots.Release();
                            }
                        },
                        stoppingToken);
                }
                finally
                {
                    if (!slotReleased)
                    {
                        standbySlots.Release();
                    }
                }
            }, stoppingToken);
        }

        await Task.WhenAll(_activeRelays.Keys);
    }

    private async Task RunStandbyTunnelAsync(int localPort, Action onPaired, CancellationToken ct)
    {
        var backoff = TimeSpan.FromSeconds(1);

        while (!ct.IsCancellationRequested)
        {
            TcpClient? cloudClient = null;
            Stream? cloudStream = null;

            try
            {
                cloudClient = new TcpClient { NoDelay = true };
                await cloudClient.ConnectAsync(config.CloudServerHost, config.CloudServerPort, ct);

                cloudStream = cloudClient.GetStream();
                if (config.UseSSL)
                {
                    var ssl = new SslStream(cloudStream, leaveInnerStreamOpen: false);
                    await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                    {
                        TargetHost = config.CloudTargetHost,
                    }, ct);
                    cloudStream = ssl;
                }

                byte[] registration = Encoding.UTF8.GetBytes($"/SmartHome/{config.ConnectionID}/Server");
                await cloudStream.WriteAsync(registration, ct);
                await cloudStream.FlushAsync(ct);

                // Read 1 byte at a time until TcpProxy signals pairing (byte 1),
                // discarding keep-alive ping bytes (123) without over-reading the HTTP/SignalR payload.
                if (!await WaitForStartSignalAsync(cloudStream, ct))
                {
                    _logger.Warn("Cloud proxy closed standby connection before pairing.");
                    await Task.Delay(backoff, ct);
                    backoff = NextBackoff(backoff);
                    continue;
                }

                // Paired! Release the standby slot immediately so a replacement tunnel opens.
                onPaired();

                var relayTask = RelayToLocalServerAsync(cloudClient, cloudStream, localPort, ct);
                _activeRelays[relayTask] = 0;
                try
                {
                    await relayTask;
                }
                finally
                {
                    _activeRelays.TryRemove(relayTask, out _);
                }

                return;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.Warn(ex, $"CloudConnect standby tunnel error; retrying in {backoff.TotalSeconds:0.#}s.");
                await DisposeQuietlyAsync(cloudStream, cloudClient);
                try
                {
                    await Task.Delay(backoff, ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                backoff = NextBackoff(backoff);
            }
        }
    }

    private static async Task<bool> WaitForStartSignalAsync(Stream stream, CancellationToken ct)
    {
        byte[] singleByte = new byte[1];
        while (!ct.IsCancellationRequested)
        {
            int read = await stream.ReadAsync(singleByte, ct);
            if (read == 0)
                return false;

            if (singleByte[0] == StartSignalByte)
                return true;

            // Ignore PingByte (123) and any other non-start control bytes while idle.
            if (singleByte[0] != PingByte)
                continue;
        }

        return false;
    }

    private async Task RelayToLocalServerAsync(TcpClient cloudClient, Stream cloudStream, int localPort, CancellationToken ct)
    {
        using var _ = cloudClient;
        await using var __ = cloudStream;
        using var localClient = new TcpClient { NoDelay = true };

        try
        {
            await localClient.ConnectAsync(config.LocalHostName, localPort, ct);
        }
        catch (Exception ex)
        {
            _logger.Error(ex, $"Failed connecting to local server {config.LocalHostName}:{localPort}");
            return;
        }

        await using var localStream = localClient.GetStream();
        using var relayCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        Task cloudToLocal = CopyStreamAsync(cloudStream, localStream, "Cloud->Local", relayCts);
        Task localToCloud = CopyStreamAsync(localStream, cloudStream, "Local->Cloud", relayCts);

        await Task.WhenAll(cloudToLocal, localToCloud);
    }

    private async Task CopyStreamAsync(Stream source, Stream destination, string direction, CancellationTokenSource relayCts)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(16384);
        try
        {
            while (!relayCts.IsCancellationRequested)
            {
                int bytesRead = await source.ReadAsync(buffer, relayCts.Token);
                if (bytesRead == 0)
                    break;

                await destination.WriteAsync(buffer.AsMemory(0, bytesRead), relayCts.Token);
                await destination.FlushAsync(relayCts.Token);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown or peer closed.
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        {
            _logger.Debug($"Tunnel {direction} closed: {ex.Message}");
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            await relayCts.CancelAsync();
        }
    }

    private int ResolveLocalPort()
    {
        var addresses = server.Features.Get<IServerAddressesFeature>()?.Addresses;
        if (addresses is not null)
        {
            foreach (string addr in addresses)
            {
                if (Uri.TryCreate(addr.Replace("*", "localhost").Replace("+", "localhost"), UriKind.Absolute, out var uri) && uri.Port > 0)
                {
                    return uri.Port;
                }
            }
        }

        if (serverConfig.ListenPort != 0)
            return serverConfig.ListenPort;

#if DEBUG
        return 5056;
#else
        return 5055;
#endif
    }

    private static TimeSpan NextBackoff(TimeSpan current)
    {
        var next = TimeSpan.FromSeconds(current.TotalSeconds * 2);
        return next > TimeSpan.FromSeconds(30) ? TimeSpan.FromSeconds(30) : next;
    }

    private static async Task DisposeQuietlyAsync(Stream? stream, TcpClient? client)
    {
        if (stream is not null)
        {
            try
            { await stream.DisposeAsync(); }
            catch { /* ignore */ }
        }
        if (client is not null)
        {
            try
            { client.Dispose(); }
            catch { /* ignore */ }
        }
    }
}
