using NLog;

using System.Buffers;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

Logger mainLogger = LogManager
    .Setup()
    .LoadConfiguration(builder =>
    {
        builder.ForLogger().FilterMinLevel(NLog.LogLevel.Info).WriteToConsole();
        builder.ForLogger().FilterMinLevel(NLog.LogLevel.Info).WriteToFile("logs/tcpproxy.log");
    })
    .GetCurrentClassLogger();

mainLogger.Info("Starting TCP Proxy");

var listener = new TcpListener(IPAddress.IPv6Any, 5057);
listener.Server.DualMode = true;
listener.Start();
mainLogger.Info("Listening on Port 5057");

ConcurrentDictionary<string, List<ProxyConnection>> servers = new();
ConcurrentDictionary<string, List<ProxyConnection>> clients = new();
SemaphoreSlim connectionSemaphore = new(1, 1);
Lock consoleLock = new();

using var shutdownCts = new CancellationTokenSource();
using var sigReg = PosixSignalRegistration.Create(
    OperatingSystem.IsWindows() ? PosixSignal.SIGINT : PosixSignal.SIGTERM,
    context =>
    {
        context.Cancel = true;
        shutdownCts.Cancel();
    });

var pingTask = Task.Run(() => PingServersAsync(shutdownCts.Token));

int clientsAccepted = 0;
try
{
    while (!shutdownCts.IsCancellationRequested)
    {
        var tcpClient = await listener.AcceptTcpClientAsync(shutdownCts.Token);
        int acceptId = Interlocked.Increment(ref clientsAccepted);
        WriteLog($"Accepted new Client {acceptId}: {tcpClient.GetHashCode():x}", ConsoleColor.Green);

        _ = HandleConnectionSafeAsync(tcpClient, shutdownCts.Token);
    }
}
catch (OperationCanceledException)
{
    WriteLog("Shutdown requested, stopping listener...", ConsoleColor.Yellow);
}
finally
{
    listener.Stop();
    await pingTask;
    await CloseAllConnectionsAsync();
}

async Task HandleConnectionSafeAsync(TcpClient tcpClient, CancellationToken ct)
{
    try
    {
        await HandleConnectionAsync(tcpClient, ct);
    }
    catch (OperationCanceledException) when (ct.IsCancellationRequested)
    {
        // Normal shutdown
    }
    catch (Exception ex)
    {
        WriteLog($"Unhandled connection error ({tcpClient.GetHashCode():x}): {ex.Message}", ConsoleColor.Red);
    }
}

async Task HandleConnectionAsync(TcpClient tcpClient, CancellationToken ct)
{
    tcpClient.NoDelay = true;
    await using var stream = tcpClient.GetStream();
    using var _ = tcpClient;

    byte[] buffer = ArrayPool<byte>.Shared.Rent(8192);
    ProxyConnection? self = null;

    try
    {
        // 1. Read handshake with a 30-second timeout so silent connections don't hang forever
        using var handshakeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        handshakeCts.CancelAfter(TimeSpan.FromSeconds(30));

        int bytesRead = await stream.ReadAsync(buffer, handshakeCts.Token);
        if (bytesRead == 0)
        {
            WriteLog($"Connection closed before handshake ({tcpClient.GetHashCode():x})", ConsoleColor.Yellow);
            return;
        }

        if (!TryParseHandshake(buffer.AsSpan(0, bytesRead), out string id, out bool isServer))
        {
            WriteLog($"Invalid handshake from {tcpClient.GetHashCode():x}", ConsoleColor.Red);
            return;
        }

        self = new ProxyConnection(tcpClient, stream, id, isServer);
        await RegisterAndPairAsync(self, buffer.AsMemory(0, bytesRead), ct);

        // 2. Main forwarding loop
        TimeSpan? idleTimeout = isServer ? null : TimeSpan.FromMinutes(5);

        while (!ct.IsCancellationRequested)
        {
            int read;
            if (idleTimeout is { } timeout)
            {
                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                readCts.CancelAfter(timeout);
                read = await stream.ReadAsync(buffer, readCts.Token);
            }
            else
            {
                read = await stream.ReadAsync(buffer, ct);
            }

            if (read == 0)
                break; // Remote closed cleanly

            var peer = self.Peer;
            if (peer is null)
            {
                WriteLog($"No {(isServer ? "client" : "server")} paired for {id} ({tcpClient.GetHashCode():x})", ConsoleColor.Yellow);
                if (isServer)
                    break;
                continue;
            }

            try
            {
                await peer.Stream.WriteAsync(buffer.AsMemory(0, read), ct);
                WriteLog($"Forwarding {read} bytes to {(isServer ? "client" : "server")} {id}", ConsoleColor.Gray);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException)
            {
                WriteLog($"Failed forwarding to {(isServer ? "client" : "server")} {id}: {ex.Message}", ConsoleColor.Red);
                await DisconnectAsync(peer);
                break;
            }
        }
    }
    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
    {
        WriteLog($"Connection timed out ({(self?.IsServer == true ? "Server" : "Client")} {self?.Id})", ConsoleColor.Yellow);
    }
    catch (IOException ex)
    {
        WriteLog($"IO error on {(self?.IsServer == true ? "Server" : "Client")} {self?.Id}: {ex.Message}", ConsoleColor.Red);
    }
    finally
    {
        ArrayPool<byte>.Shared.Return(buffer);
        if (self is not null)
        {
            await DisconnectAsync(self);
            WriteLog($"Disconnected {(self.IsServer ? "Server" : "Client")} {self.Id}", ConsoleColor.Red);
        }
    }
}

static bool TryParseHandshake(ReadOnlySpan<byte> data, out string id, out bool isServer)
{
    id = string.Empty;
    isServer = false;

    string registerCall = Encoding.UTF8.GetString(data);
    string[] pathValues = registerCall.Split('/');
    if (pathValues.Length < 3)
        return false;

    id = pathValues[2].Split('?')[0].Trim();
    if (string.IsNullOrEmpty(id))
        return false;

    isServer = registerCall.Contains("Server", StringComparison.Ordinal);
    return true;
}

async Task RegisterAndPairAsync(ProxyConnection self, ReadOnlyMemory<byte> initialPayload, CancellationToken ct)
{
    var ownMap = self.IsServer ? servers : clients;
    var peerMap = self.IsServer ? clients : servers;

    ProxyConnection? pairedPeer = null;

    await connectionSemaphore.WaitAsync(ct);
    try
    {
        if (!ownMap.TryGetValue(self.Id, out var ownList))
            ownMap[self.Id] = ownList = new List<ProxyConnection>();
        ownList.Add(self);

        WriteLog($"New {(self.IsServer ? "Server" : "Client")} for {self.Id} {self.Client.GetHashCode():x}", ConsoleColor.Green);

        if (peerMap.TryGetValue(self.Id, out var peerList))
        {
            foreach (var candidate in peerList)
            {
                if (candidate.Peer is null && candidate.Client.Connected)
                {
                    self.Peer = candidate;
                    candidate.Peer = self;
                    pairedPeer = candidate;
                    break;
                }
            }
        }
    }
    finally
    {
        connectionSemaphore.Release();
    }

    if (pairedPeer is not null)
    {
        var serverConn = self.IsServer ? self : pairedPeer;
        try
        {
            await serverConn.Stream.WriteAsync(new byte[] { 1 }, ct);
            if (!self.IsServer && !initialPayload.IsEmpty)
            {
                await serverConn.Stream.WriteAsync(initialPayload, ct);
            }
        }
        catch (Exception ex)
        {
            WriteLog($"Failed starting server connection for {self.Id}: {ex.Message}", ConsoleColor.Red);
            await DisconnectAsync(serverConn);
        }
    }
}

async Task DisconnectAsync(ProxyConnection conn)
{
    if (conn.MarkDisconnected())
        return;

    ProxyConnection? peerToUnpair = null;

    await connectionSemaphore.WaitAsync();
    try
    {
        var map = conn.IsServer ? servers : clients;
        if (map.TryGetValue(conn.Id, out var list))
        {
            list.Remove(conn);
            if (list.Count == 0)
                map.TryRemove(conn.Id, out _);
        }

        peerToUnpair = conn.Peer;
        if (peerToUnpair is not null)
        {
            peerToUnpair.Peer = null;
            conn.Peer = null;
        }
    }
    finally
    {
        connectionSemaphore.Release();
    }

    conn.DisposeSafe();

    if (peerToUnpair is not null)
    {
        await DisconnectAsync(peerToUnpair);
    }
}

async Task PingServersAsync(CancellationToken ct)
{
    byte[] pingByte = [123];

    while (!ct.IsCancellationRequested)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
        }
        catch (OperationCanceledException)
        {
            break;
        }

        List<ProxyConnection> unpairedServers = new();

        await connectionSemaphore.WaitAsync(ct);
        try
        {
            foreach (var (_, list) in servers)
            {
                foreach (var server in list)
                {
                    if (server.Peer is null)
                        unpairedServers.Add(server);
                }
            }
        }
        finally
        {
            connectionSemaphore.Release();
        }

        foreach (var server in unpairedServers)
        {
            if (ct.IsCancellationRequested)
                break;

            try
            {
                await server.Stream.WriteAsync(pingByte, ct);
            }
            catch
            {
                await DisconnectAsync(server);
            }
        }
    }
}

async Task CloseAllConnectionsAsync()
{
    List<ProxyConnection> all = new();
    await connectionSemaphore.WaitAsync();
    try
    {
        foreach (var (_, list) in servers)
            all.AddRange(list);
        foreach (var (_, list) in clients)
            all.AddRange(list);
    }
    finally
    {
        connectionSemaphore.Release();
    }

    foreach (var conn in all)
        conn.DisposeSafe();
}

void WriteLog(string message, ConsoleColor cc = ConsoleColor.White)
{
    lock (consoleLock)
    {
        var before = Console.ForegroundColor;
        Console.ForegroundColor = cc;
        Console.WriteLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.ffff}: {message}");
        Console.ForegroundColor = before;
    }
}

sealed class ProxyConnection(TcpClient client, NetworkStream stream, string id, bool isServer)
{
    private int _disconnected;

    public TcpClient Client { get; } = client;
    public NetworkStream Stream { get; } = stream;
    public string Id { get; } = id;
    public bool IsServer { get; } = isServer;
    public ProxyConnection? Peer { get; set; }

    public bool MarkDisconnected() => Interlocked.Exchange(ref _disconnected, 1) == 1;

    public void DisposeSafe()
    {
        try
        {
            Stream.Close();
        }
        catch { /* ignore */ }
        try
        {
            Client.Close();
        }
        catch { /* ignore */ }
    }
}