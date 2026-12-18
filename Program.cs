using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text.Json;

string? Option(string key) => args.SkipWhile(a => a != key).Skip(1).FirstOrDefault();
bool local = args.Contains("--local");
int port = int.Parse(Option("--port") ?? "5050");
var addresses = NetworkInterface.GetAllNetworkInterfaces()
    .Where(n => n.OperationalStatus == OperationalStatus.Up)
    .OrderByDescending(n => n.GetIPProperties().GatewayAddresses.Count > 0)
    .SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(x => x.Address)
    .Where(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
    .Where(a => a.GetAddressBytes() is [10, ..] or [192, 168, ..] or [172, >= 16 and <= 31, ..]).ToArray();
var ip = local ? null : Option("--ip") is string chosen
    ? addresses.FirstOrDefault(a => a.ToString() == chosen) ?? throw new ArgumentException("Нужен локальный IPv4")
    : addresses.FirstOrDefault();
var builder = WebApplication.CreateBuilder();
builder.Logging.ClearProviders();
builder.WebHost.ConfigureKestrel(server =>
{
    server.Listen(IPAddress.Loopback, port);
    if (ip != null) server.Listen(ip, port);
});
var app = builder.Build();
string secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
string address = $"http://{ip ?? IPAddress.Loopback}:{port}";
string host = $"http://127.0.0.1:{port}/#{secret}";
var room = new Room(Capture.Monitors(), Capture.Demo(), address, args.Contains("--demo"));
app.UseWebSockets();
foreach (var (path, type) in new[] { ("index.html", "text/html"), ("app.js", "text/javascript"), ("style.css", "text/css") })
{
    var bytes = Capture.Resource("web." + path);
    app.MapGet(path == "index.html" ? "/" : "/" + path, () => Results.Bytes(bytes, type + "; charset=utf-8"));
}
app.MapGet("/ws", async (HttpContext ctx) =>
{
    if (!ctx.WebSockets.IsWebSocketRequest || ctx.Request.Headers.Origin != $"http://{ctx.Request.Host}" ||
        (ctx.Request.Host.Host != ctx.Connection.LocalIpAddress?.ToString() &&
         !(ctx.Request.Host.Host == "localhost" && IPAddress.IsLoopback(ctx.Connection.RemoteIpAddress!))))
    {
        ctx.Response.StatusCode = 403;
        return;
    }
    bool admin = IPAddress.IsLoopback(ctx.Connection.RemoteIpAddress!) &&
        ctx.WebSockets.WebSocketRequestedProtocols.Contains(secret);
    using var ws = await ctx.WebSockets.AcceptWebSocketAsync(admin ? secret : null);
    await room.Connect(ws, admin, ctx.RequestAborted);
});
await app.StartAsync();
Console.WriteLine($"mi5a  ·  Панель ведущего (личная) {host}\nЗрителям {address}\nЗавершить сервер: Ctrl+C");
if (!args.Contains("--no-browser"))
{
    try { Process.Start(new ProcessStartInfo(host) { UseShellExecute = true }); }
    catch { Console.WriteLine("Откройте панель ведущего по ссылке выше."); }
}
await app.WaitForShutdownAsync();

record Command(int[]? Ids, int Fps, int Quality, bool Demo);
sealed class Room(Display[] real, Display[] samples, string address, bool demoDefault)
{
    readonly object gate = new();
    readonly JsonSerializerOptions json = new(JsonSerializerDefaults.Web);
    WebSocket? owner;
    int viewers, fps = 10, quality = 75;
    bool demo = demoDefault || real.Length == 0;
    string? error;
    StreamSource[] live = [];
    CancellationTokenSource? capture;
    long started;
    Display[] Sources => demo ? samples : real;

    void Stop(string? reason = null)
    {
        capture?.Cancel();
        capture?.Dispose();
        capture = null;
        live = [];
        error = reason;
    }

    void Apply(Command c)
    {
        Stop();
        demo = c.Demo || real.Length == 0;
        fps = Math.Clamp(c.Fps, 1, 30);
        quality = Math.Clamp(c.Quality, 20, 95);
        live = Sources.Where(s => c.Ids?.Contains(s.Id) == true).Select(s => new StreamSource(s)).ToArray();
        if (live.Length == 0) return;
        started = Environment.TickCount64;
        capture = new();
        var token = capture.Token;
        int targetFps = fps, targetQuality = quality;
        foreach (var src in live)
            _ = Task.Run(async () =>
            {
                try { await src.Run(targetFps, targetQuality, token); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (Exception e)
                {
                    lock (gate)
                    {
                        if (token.IsCancellationRequested) return;
                        Console.WriteLine(e.Message);
                        Stop("Захват недоступен. Проверьте разрешение на запись экрана и перезапустите mi5a.");
                    }
                }
            });
    }

    public async Task Connect(WebSocket ws, bool admin, CancellationToken aborted)
    {
        lock (gate)
        {
            if (admin) owner = ws;
            else viewers++;
        }
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(aborted);
        var token = cancel.Token;
        var received = Receive();
        try
        {
            StreamSource[]? previous = null;
            long next = 0;
            var sent = new Dictionary<int, byte[]>();
            while (!received.IsCompleted && ws.State == WebSocketState.Open)
            {
                byte[]? state = null;
                StreamSource[] sources;
                lock (gate)
                {
                    if (admin && owner != ws) break;
                    sources = live;
                    long now = Environment.TickCount64;
                    if (sources != previous || now >= next)
                    {
                        state = JsonSerializer.SerializeToUtf8Bytes(new
                        {
                            admin,
                            viewers,
                            address,
                            demo,
                            hasReal = real.Length > 0,
                            fps,
                            quality,
                            error = admin ? error : null,
                            seconds = live.Length == 0 ? 0 : (now - started) / 1000,
                            screens = (admin ? Sources : live.Select(s => s.Display))
                                .Select(d => new { d.Id, d.Width, d.Height }),
                            ids = live.Select(s => s.Display.Id)
                        }, json);
                        next = now + 500;
                        if (previous != sources) sent.Clear();
                        previous = sources;
                    }
                }
                if (state != null) await ws.SendAsync(state, WebSocketMessageType.Text, true, token);
                foreach (var src in sources)
                {
                    var data = src.Latest;
                    int id = src.Display.Id;
                    if (data == null || sent.GetValueOrDefault(id) == data) continue;
                    cancel.CancelAfter(TimeSpan.FromSeconds(10));
                    await ws.SendAsync(data, WebSocketMessageType.Binary, true, token);
                    cancel.CancelAfter(Timeout.Infinite);
                    sent[id] = data;
                }
                await Task.Delay(15, token);
            }
            if (received.IsCompleted) await received;
            if (ws.State == WebSocketState.CloseReceived)
                await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", token);
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or JsonException or IOException) { }
        finally
        {
            cancel.Cancel();
            lock (gate)
            {
                if (!admin) viewers--;
                else if (owner == ws) { owner = null; Stop(); }
            }
        }

        async Task Receive()
        {
            byte[] input = new byte[4096];
            while (true)
            {
                var result = await ws.ReceiveAsync(input.AsMemory(), token);
                if (result.MessageType != WebSocketMessageType.Text || !result.EndOfMessage) return;
                if (!admin) continue;
                var cmd = JsonSerializer.Deserialize<Command>(input.AsSpan(0, result.Count), json);
                lock (gate) if (owner == ws && cmd != null) Apply(cmd);
            }
        }
    }
}

sealed class StreamSource(Display display)
{
    public Display Display => display;
    public volatile byte[]? Latest;
    public async Task Run(int fps, int quality, CancellationToken token)
    {
        using var clock = new PeriodicTimer(TimeSpan.FromSeconds(1.0 / fps));
        do
        {
            token.ThrowIfCancellationRequested();
            byte[] jpeg = Display.Grab(quality);
            // One byte identifies the monitor. Slow viewers skip stale frames.
            byte[] packet = new byte[jpeg.Length + 1];
            packet[0] = checked((byte)Display.Id);
            jpeg.CopyTo(packet, 1);
            Latest = packet;
        } while (await clock.WaitForNextTickAsync(token));
    }
}
