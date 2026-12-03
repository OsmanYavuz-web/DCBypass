using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace DCBypass;

static class AppLog
{
    public static readonly string LogPath = Path.Combine(Path.GetTempPath(), "DCBypass.log");
    private static readonly object Sync = new();
    private static long _lineCount;
    private const long MaxLines = 2000;

    public static void Init()
    {
        try
        {
            lock (Sync)
            {
                _lineCount = 0;
                File.WriteAllText(LogPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] DCBypass başlatıldı.{Environment.NewLine}");
            }
        }
        catch { }
    }

    public static void Write(string message)
    {
        try
        {
            lock (Sync)
            {
                if (_lineCount >= MaxLines)
                {
                    _lineCount = 0;
                    File.WriteAllText(LogPath, $"[{DateTime.Now:HH:mm:ss.fff}] --- Log döndürüldü ---{Environment.NewLine}");
                }
                _lineCount++;
                File.AppendAllText(LogPath, $"[{DateTime.Now:HH:mm:ss.fff}] {message}{Environment.NewLine}");
            }
        }
        catch { }
    }
}

static class SystemProxy
{
    private const string RegPath = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
    private const int INTERNET_OPTION_SETTINGS_CHANGED = 39;
    private const int INTERNET_OPTION_REFRESH = 37;

    [DllImport("wininet.dll", SetLastError = true)]
    private static extern bool InternetSetOption(IntPtr hInternet, int dwOption, IntPtr lpBuffer, int dwBufferLength);

    private static bool _enabledByUs;
    private static int _prevEnable;
    private static string? _prevServer;
    private static string? _prevOverride;
    private static bool _savedPrev;

    public static void Enable(int port)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RegPath, writable: true);
            if (key == null) return;

            if (!_savedPrev)
            {
                var currentServer = key.GetValue("ProxyServer") as string;
                var currentEnable = Convert.ToInt32(key.GetValue("ProxyEnable", 0));
                var lastOurs = key.GetValue("DCBypassServer") as string;
                _prevOverride = key.GetValue("ProxyOverride") as string;
                if (currentServer == $"127.0.0.1:{port}" || (!string.IsNullOrEmpty(lastOurs) && currentServer == lastOurs))
                {
                    _prevEnable = 0;
                    _prevServer = null;
                }
                else
                {
                    _prevEnable = currentEnable;
                    _prevServer = currentServer;
                }
                _savedPrev = true;
            }

            key.SetValue("ProxyEnable", 1, RegistryValueKind.DWord);
            key.SetValue("ProxyServer", $"127.0.0.1:{port}", RegistryValueKind.String);
            key.SetValue("ProxyOverride", "localhost;127.*;10.*;192.168.*;<local>", RegistryValueKind.String);
            key.SetValue("DCBypassServer", $"127.0.0.1:{port}", RegistryValueKind.String);
            _enabledByUs = true;
            NotifyWindows();
            DiscordUpdaterConfig.Enable();
            AppLog.Write($"SystemProxy etkinleştirildi: 127.0.0.1:{port}");
        }
        catch (Exception ex)
        {
            AppLog.Write($"SystemProxy.Enable hatası: {ex.Message}");
        }
    }

    public static void Restore()
    {
        if (!_enabledByUs) return;
        _enabledByUs = false;
        DiscordUpdaterConfig.Restore();
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RegPath, writable: true);
            if (key == null) return;
            key.SetValue("ProxyEnable", _prevEnable, RegistryValueKind.DWord);
            if (_prevServer != null)
                key.SetValue("ProxyServer", _prevServer, RegistryValueKind.String);
            else
                key.DeleteValue("ProxyServer", throwOnMissingValue: false);
            if (_prevOverride != null)
                key.SetValue("ProxyOverride", _prevOverride, RegistryValueKind.String);
            else
                key.DeleteValue("ProxyOverride", throwOnMissingValue: false);
            key.DeleteValue("DCBypassServer", throwOnMissingValue: false);
            NotifyWindows();
            AppLog.Write("SystemProxy eski haline döndürüldü.");
        }
        catch (Exception ex)
        {
            AppLog.Write($"SystemProxy.Restore hatası: {ex.Message}");
        }
    }

    private static void NotifyWindows()
    {
        InternetSetOption(IntPtr.Zero, INTERNET_OPTION_SETTINGS_CHANGED, IntPtr.Zero, 0);
        InternetSetOption(IntPtr.Zero, INTERNET_OPTION_REFRESH, IntPtr.Zero, 0);
    }
}

static class DiscordUpdaterConfig
{
    private const string BridgeEndpoint = "http://updates.discord.com/";
    private static readonly string[] Channels = ["discord", "discordptb", "discordcanary"];

    public static void Enable()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        foreach (var ch in Channels)
        {
            var path = Path.Combine(appData, ch, "settings.json");
            if (!File.Exists(path)) continue;
            try
            {
                var node = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
                if (node == null) continue;
                node["NEW_UPDATE_ENDPOINT"] = BridgeEndpoint;
                node.Remove("SKIP_HOST_UPDATE");
                File.WriteAllText(path, node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                AppLog.Write($"[UpdaterConfig] {ch}/settings.json -> NEW_UPDATE_ENDPOINT={BridgeEndpoint}");
            }
            catch (Exception ex)
            {
                AppLog.Write($"[UpdaterConfig] {ch} yazma hatası: {ex.Message}");
            }
        }
    }

    public static void Restore()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        foreach (var ch in Channels)
        {
            var path = Path.Combine(appData, ch, "settings.json");
            if (!File.Exists(path)) continue;
            try
            {
                var node = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
                if (node == null) continue;
                if (node["NEW_UPDATE_ENDPOINT"]?.GetValue<string>() == BridgeEndpoint)
                {
                    node.Remove("NEW_UPDATE_ENDPOINT");
                    File.WriteAllText(path, node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                    AppLog.Write($"[UpdaterConfig] {ch}/settings.json geri yüklendi.");
                }
            }
            catch (Exception ex)
            {
                AppLog.Write($"[UpdaterConfig] {ch} geri yükleme hatası: {ex.Message}");
            }
        }
    }
}

sealed class BypassProxyServer : IDisposable
{
    private readonly ConcurrentDictionary<string, (IPAddress Ip, DateTime ExpiresAt)> _dnsCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly HttpClient _dohClientPrimary;
    private readonly HttpClient _dohClientFallback;
    private readonly HttpClient _tls13BridgeClient;
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;

    private static readonly TimeSpan DnsCacheTtl = TimeSpan.FromMinutes(5);
    private static readonly Regex ManifestHttpsRegex = new(
        @"https://([a-zA-Z0-9.-]+\.(?:discordapp\.net|discord\.com|discordapp\.com))/",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly string[] TargetSuffixes =
    [
        "discord.com",
        "discordapp.com",
        "discordapp.net",
        "discord.gg",
        "discord.media",
        "discordcdn.com",
        "discordstatus.com",
        "dis.gd"
    ];

    public bool IsRunning => _listener != null;
    public int ActivePort { get; private set; }

    public BypassProxyServer()
    {
        _dohClientPrimary = CreateDohClient("1.1.1.1");
        _dohClientFallback = CreateDohClient("1.0.0.1");
        _tls13BridgeClient = CreateTls13BridgeClient();
    }

    private HttpClient CreateTls13BridgeClient()
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            AutomaticDecompression = DecompressionMethods.None,
            AllowAutoRedirect = false,
            SslOptions = new SslClientAuthenticationOptions
            {
                EnabledSslProtocols = SslProtocols.Tls13
            },
            ConnectCallback = async (context, ct) =>
            {
                string host = context.DnsEndPoint.Host;
                var ip = await ResolveHostAsync(host, useDoh: true);
                var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                socket.NoDelay = true;
                await socket.ConnectAsync(ip, context.DnsEndPoint.Port, ct);
                return new TlsSplitStream(new NetworkStream(socket, ownsSocket: true), host);
            }
        };
        return new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(10) };
    }

    private static HttpClient CreateDohClient(string dohIp)
    {
        var ip = IPAddress.Parse(dohIp);
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            ConnectCallback = async (_, ct) =>
            {
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                socket.NoDelay = true;
                await socket.ConnectAsync(ip, 443, ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
        client.DefaultRequestHeaders.Add("Accept", "application/dns-json");
        return client;
    }

    public void Dispose()
    {
        Stop();
        _dohClientPrimary.Dispose();
        _dohClientFallback.Dispose();
        _tls13BridgeClient.Dispose();
    }

    public void Start()
    {
        if (IsRunning) return;
        _cts = new CancellationTokenSource();
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        ActivePort = ((IPEndPoint)_listener.LocalEndpoint).Port;
        SystemProxy.Enable(ActivePort);
        _ = AcceptLoopAsync(_listener, _cts.Token);
    }

    public void Stop()
    {
        if (!IsRunning) return;
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        _listener = null;
        ActivePort = 0;
        _cts?.Dispose();
        _cts = null;
        SystemProxy.Restore();
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var client = await listener.AcceptTcpClientAsync(ct);
                _ = HandleClientAsync(client, ct);
            }
            catch
            {
                break;
            }
        }
    }

    private static bool NeedsBypass(string host)
    {
        foreach (var suffix in TargetSuffixes)
        {
            if (host.Equals(suffix, StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith("." + suffix, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private async Task<IPAddress> ResolveHostAsync(string host, bool useDoh)
    {
        if (IPAddress.TryParse(host, out var parsed))
            return parsed;

        if (!useDoh)
        {
            var addrs = await Dns.GetHostAddressesAsync(host);
            return addrs.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? addrs[0];
        }

        if (_dnsCache.TryGetValue(host, out var cached) && cached.ExpiresAt > DateTime.UtcNow)
            return cached.Ip;

        var url = $"https://cloudflare-dns.com/dns-query?name={Uri.EscapeDataString(host)}&type=A";
        foreach (var client in new[] { _dohClientPrimary, _dohClientFallback })
        {
            try
            {
                var json = await client.GetStringAsync(url);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("Answer", out var answers))
                {
                    foreach (var ans in answers.EnumerateArray())
                    {
                        if (ans.TryGetProperty("type", out var t) && t.GetInt32() == 1 &&
                            ans.TryGetProperty("data", out var data) &&
                            IPAddress.TryParse(data.GetString(), out var ip))
                        {
                            _dnsCache[host] = (ip, DateTime.UtcNow + DnsCacheTtl);
                            AppLog.Write($"[DoH] {host} -> {ip}");
                            return ip;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AppLog.Write($"[DoH] {host} sorgu hatası: {ex.Message}");
            }
        }

        var fallbackAddrs = await Dns.GetHostAddressesAsync(host);
        var fallback = fallbackAddrs.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? fallbackAddrs[0];
        AppLog.Write($"[DNS Fallback] {host} -> {fallback}");
        return fallback;
    }

    private static (string host, int port) ParseHostPort(string authority, int defaultPort)
    {
        if (authority.StartsWith('['))
        {
            int endBracket = authority.IndexOf(']');
            if (endBracket > 0)
            {
                string host = authority[1..endBracket];
                int port = endBracket + 2 < authority.Length && authority[endBracket + 1] == ':'
                    ? int.Parse(authority[(endBracket + 2)..])
                    : defaultPort;
                return (host, port);
            }
        }

        int colon = authority.LastIndexOf(':');
        if (colon > 0 && int.TryParse(authority[(colon + 1)..], out int parsedPort))
            return (authority[..colon], parsedPort);

        return (authority, defaultPort);
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            string? targetHost = null;
            bool bypass = false;
            try
            {
                client.NoDelay = true;
                var clientStream = client.GetStream();
                var headerBuf = new byte[8192];
                int read = await clientStream.ReadAsync(headerBuf, ct);
                if (read <= 0) return;

                var headerText = Encoding.ASCII.GetString(headerBuf, 0, read);
                var firstLine = headerText.Split("\r\n")[0];
                var parts = firstLine.Split(' ');
                if (parts.Length < 2) return;

                if (parts[0].Equals("CONNECT", StringComparison.OrdinalIgnoreCase))
                {
                    var (host, port) = ParseHostPort(parts[1], 443);
                    targetHost = host;
                    bypass = NeedsBypass(host);
                    var ip = await ResolveHostAsync(host, useDoh: bypass);

                    using var remote = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                    remote.NoDelay = true;
                    await remote.ConnectAsync(ip, port, ct);

                    var ok = Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\n");
                    await clientStream.WriteAsync(ok, ct);

                    using var remoteStream = new NetworkStream(remote, ownsSocket: false);
                    var c2r = bypass
                        ? RelayWithTlsRecordSplitAsync(clientStream, remoteStream, host, ct)
                        : clientStream.CopyToAsync(remoteStream, ct);
                    var r2c = bypass
                        ? RelayRemoteToClientLoggedAsync(remoteStream, clientStream, host, ct)
                        : remoteStream.CopyToAsync(clientStream, ct);
                    var finished = await Task.WhenAny(c2r, r2c);
                    if (finished.IsFaulted && finished.Exception != null)
                        throw finished.Exception.InnerException ?? finished.Exception;
                }
                else
                {
                    var uri = new Uri(parts[1]);
                    targetHost = uri.Host;
                    bypass = NeedsBypass(uri.Host);
                    if (bypass && uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase))
                    {
                        // Discord updater gibi TLS 1.2 kullanan istemciler için HTTP -> HTTPS (TLS 1.3 + SNI split) köprüsü
                        await HandleHttpToTls13BridgeAsync(clientStream, parts[0], uri, headerText, ct);
                        return;
                    }

                    var ip = await ResolveHostAsync(uri.Host, useDoh: bypass);
                    using var remote = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                    remote.NoDelay = true;
                    await remote.ConnectAsync(ip, uri.Port, ct);
                    using var remoteStream = new NetworkStream(remote, ownsSocket: false);
                    await remoteStream.WriteAsync(headerBuf.AsMemory(0, read), ct);
                    await Task.WhenAny(clientStream.CopyToAsync(remoteStream, ct), remoteStream.CopyToAsync(clientStream, ct));
                }
            }
            catch (Exception ex)
            {
                if (bypass && ex is not OperationCanceledException)
                {
                    var se = ex.InnerException as SocketException ?? ex as SocketException;
                    AppLog.Write($"[Bypass Hata] {targetHost}: {ex.GetType().Name} ({se?.SocketErrorCode}): {ex.Message}");
                }
            }
        }
    }

    private async Task HandleHttpToTls13BridgeAsync(NetworkStream clientStream, string method, Uri uri, string rawHeaders, CancellationToken ct)
    {
        bool isUpdatesHost = uri.Host.Equals("updates.discord.com", StringComparison.OrdinalIgnoreCase);
        var httpsUrl = $"https://{uri.Host}{uri.PathAndQuery}";

        using var req = new HttpRequestMessage(new HttpMethod(method), httpsUrl);
        var lines = rawHeaders.Split("\r\n");
        for (int i = 1; i < lines.Length; i++)
        {
            if (string.IsNullOrEmpty(lines[i])) break;
            int colon = lines[i].IndexOf(':');
            if (colon <= 0) continue;
            string name = lines[i][..colon].Trim();
            string val = lines[i][(colon + 1)..].Trim();

            if (name.Equals("Host", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Connection", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Proxy-Connection", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Keep-Alive", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
                continue;

            // Manifest JSON'unu düzgün okuyabilmek için updates.discord.com'da sıkıştırma isteme
            if (isUpdatesHost && name.Equals("Accept-Encoding", StringComparison.OrdinalIgnoreCase))
                continue;

            req.Headers.TryAddWithoutValidation(name, val);
        }

        using var resp = await _tls13BridgeClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        string contentType = resp.Content.Headers.ContentType?.ToString() ?? "application/octet-stream";

        if (isUpdatesHost && contentType.Contains("json", StringComparison.OrdinalIgnoreCase) && !method.Equals("HEAD", StringComparison.OrdinalIgnoreCase))
        {
            var body = await resp.Content.ReadAsStringAsync(ct);
            // İndirme bağlantılarının da TLS 1.3 köprüsünden geçmesi için Discord indirme URL'lerini http:// yap
            var rewritten = ManifestHttpsRegex.Replace(body, "http://$1/");
            var bodyBytes = Encoding.UTF8.GetBytes(rewritten);

            var sb = new StringBuilder();
            sb.Append($"HTTP/1.1 {(int)resp.StatusCode} {resp.ReasonPhrase}\r\n");
            sb.Append($"Content-Type: {contentType}\r\n");
            sb.Append($"Content-Length: {bodyBytes.Length}\r\n");
            sb.Append("Connection: close\r\n\r\n");

            await clientStream.WriteAsync(Encoding.ASCII.GetBytes(sb.ToString()), ct);
            await clientStream.WriteAsync(bodyBytes, ct);
            await clientStream.FlushAsync(ct);
            AppLog.Write($"[TLS1.3 Bridge] {method} {httpsUrl} -> {(int)resp.StatusCode} ({bodyBytes.Length}B JSON)");
            return;
        }

        var headerSb = new StringBuilder();
        headerSb.Append($"HTTP/1.1 {(int)resp.StatusCode} {resp.ReasonPhrase}\r\n");
        headerSb.Append($"Content-Type: {contentType}\r\n");
        if (resp.Content.Headers.ContentLength.HasValue)
            headerSb.Append($"Content-Length: {resp.Content.Headers.ContentLength.Value}\r\n");
        if (resp.Content.Headers.ContentEncoding.Count > 0)
            headerSb.Append($"Content-Encoding: {string.Join(", ", resp.Content.Headers.ContentEncoding)}\r\n");
        if (resp.Content.Headers.ContentRange != null)
            headerSb.Append($"Content-Range: {resp.Content.Headers.ContentRange}\r\n");
        if (resp.Headers.ETag != null)
            headerSb.Append($"ETag: {resp.Headers.ETag}\r\n");
        if (resp.Headers.Location != null)
        {
            var loc = ManifestHttpsRegex.Replace(resp.Headers.Location.ToString(), "http://$1/");
            headerSb.Append($"Location: {loc}\r\n");
        }
        headerSb.Append("Connection: close\r\n\r\n");

        await clientStream.WriteAsync(Encoding.ASCII.GetBytes(headerSb.ToString()), ct);
        if (!method.Equals("HEAD", StringComparison.OrdinalIgnoreCase))
        {
            using var bodyStream = await resp.Content.ReadAsStreamAsync(ct);
            await bodyStream.CopyToAsync(clientStream, ct);
        }
        await clientStream.FlushAsync(ct);
        AppLog.Write($"[TLS1.3 Bridge] {method} {httpsUrl} -> {(int)resp.StatusCode} ({resp.Content.Headers.ContentLength?.ToString() ?? "?"}B)");
    }

    private sealed class TlsSplitStream : Stream
    {
        private readonly NetworkStream _inner;
        private readonly string _host;
        private bool _firstWrite = true;

        public TlsSplitStream(NetworkStream inner, string host)
        {
            _inner = inner;
            _host = host;
        }

        public override bool CanRead => _inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => _inner.CanWrite;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => _inner.Flush();
        public override Task FlushAsync(CancellationToken ct) => _inner.FlushAsync(ct);
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => _inner.ReadAsync(buffer, offset, count, ct);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => _inner.ReadAsync(buffer, ct);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            WriteAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct)
        {
            return WriteAsync(buffer.AsMemory(offset, count), ct).AsTask();
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
        {
            if (_firstWrite && buffer.Length > 10 && buffer.Span[0] == 0x16 && buffer.Span[1] == 0x03)
            {
                _firstWrite = false;
                var (records, consumed) = TrySplitTlsRecord(buffer.Span, _host);
                if (records != null)
                {
                    for (int i = 0; i < records.Count; i++)
                    {
                        await _inner.WriteAsync(records[i], ct);
                        await _inner.FlushAsync(ct);
                        if (i < records.Count - 1)
                            await Task.Delay(5, ct);
                    }
                    if (consumed < buffer.Length)
                    {
                        await _inner.WriteAsync(buffer[consumed..], ct);
                        await _inner.FlushAsync(ct);
                    }
                    return;
                }
            }
            _firstWrite = false;
            await _inner.WriteAsync(buffer, ct);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _inner.Dispose();
            base.Dispose(disposing);
        }

        public override ValueTask DisposeAsync() => _inner.DisposeAsync();
    }

    private static async Task RelayWithTlsRecordSplitAsync(NetworkStream client, NetworkStream remote, string host, CancellationToken ct)
    {
        var buf = new byte[16384];
        int first = await client.ReadAsync(buf, ct);
        if (first <= 0) return;

        // ClientHello birden fazla TCP paketinde geldiyse tüm TLS kaydını tamamla
        if (first >= 5 && buf[0] == 0x16 && buf[1] == 0x03)
        {
            int expectedTotal = 5 + BinaryPrimitives.ReadUInt16BigEndian(buf.AsSpan(3, 2));
            if (expectedTotal <= buf.Length)
            {
                while (first < expectedTotal)
                {
                    int more = await client.ReadAsync(buf.AsMemory(first, buf.Length - first), ct);
                    if (more <= 0) break;
                    first += more;
                }
            }
        }

        var (records, consumed) = TrySplitTlsRecord(buf.AsSpan(0, first), host);
        if (records != null)
        {
            bool hasTls13 = HasTls13SupportedVersion(buf.AsSpan(0, first));
            AppLog.Write($"[TLS Split] {host}: {first}B (rec={buf[0]:X2}{buf[1]:X2}{buf[2]:X2}, tls13={hasTls13}) -> {records.Count} kayıt ({string.Join("+", records.Select(r => $"{r.Length}B"))})");
            for (int i = 0; i < records.Count; i++)
            {
                await remote.WriteAsync(records[i], ct);
                await remote.FlushAsync(ct);
                if (i < records.Count - 1)
                    await Task.Delay(5, ct);
            }
            if (consumed < first)
            {
                await remote.WriteAsync(buf.AsMemory(consumed, first - consumed), ct);
                await remote.FlushAsync(ct);
            }
        }
        else
        {
            AppLog.Write($"[TLS NoSplit] {host}: {first}B");
            await remote.WriteAsync(buf.AsMemory(0, first), ct);
        }

        int n;
        while ((n = await client.ReadAsync(buf, ct)) > 0)
        {
            await remote.WriteAsync(buf.AsMemory(0, n), ct);
        }
    }

    private static async Task RelayRemoteToClientLoggedAsync(NetworkStream remote, NetworkStream client, string host, CancellationToken ct)
    {
        var buf = new byte[16384];
        long total = 0;
        bool loggedFirst = false;
        try
        {
            int n;
            while ((n = await remote.ReadAsync(buf, ct)) > 0)
            {
                if (!loggedFirst)
                {
                    loggedFirst = true;
                    string hdr = n >= 5 ? $"{buf[0]:X2} {buf[1]:X2} {buf[2]:X2} {buf[3]:X2} {buf[4]:X2}" : $"{n}B";
                    AppLog.Write($"[Remote<-] {host}: ilk yanıt {n}B ({hdr})");
                }
                total += n;
                await client.WriteAsync(buf.AsMemory(0, n), ct);
            }
            if (total == 0)
                AppLog.Write($"[Remote<-] {host}: 0B erken EOF");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var se = ex.InnerException as SocketException ?? ex as SocketException;
            AppLog.Write($"[Remote Hata] {host} (alınan={total}B): {ex.GetType().Name} ({se?.SocketErrorCode}): {ex.Message}");
            throw;
        }
    }

    private static bool HasTls13SupportedVersion(ReadOnlySpan<byte> span)
    {
        // ClientHello extensions içinde supported_versions (0x002b) ve TLS 1.3 (0x0304) arar
        for (int i = 43; i <= span.Length - 7; i++)
        {
            if (span[i] == 0x00 && span[i + 1] == 0x2b)
            {
                int extLen = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(i + 2, 2));
                if (extLen >= 3 && i + 4 + extLen <= span.Length)
                {
                    int listLen = span[i + 4];
                    if (listLen + 1 == extLen)
                    {
                        for (int j = i + 5; j + 1 < i + 5 + listLen; j += 2)
                            if (span[j] == 0x03 && span[j + 1] == 0x04)
                                return true;
                    }
                }
            }
        }
        return false;
    }

    private static (List<byte[]>? records, int consumed) TrySplitTlsRecord(ReadOnlySpan<byte> span, string host)
    {
        if (span.Length <= 10 || span[0] != 0x16 || span[1] != 0x03)
            return (null, 0);

        int recordLen = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(3, 2));
        if (5 + recordLen > span.Length || recordLen <= 4)
            return (null, 0);

        var payload = span.Slice(5, recordLen);
        byte verMajor = span[1];
        byte verMinor = span[2];

        // 1) İlk 2 bayt bölmesi (klasik TLS başlık DPI'ları için)
        // 2) SNI alan adının tam ortasından bölme (Vodafone vb. SNI tarayan DPI'lar için)
        var cuts = new List<int> { 0, 2 };

        int sniSplit = FindSniSplitPoint(payload, host);
        if (sniSplit > 2 && sniSplit < recordLen)
            cuts.Add(sniSplit);

        cuts.Add(recordLen);

        var records = new List<byte[]>(cuts.Count - 1);
        for (int i = 0; i < cuts.Count - 1; i++)
        {
            int start = cuts[i];
            int len = cuts[i + 1] - start;
            var rec = new byte[5 + len];
            rec[0] = 0x16;
            rec[1] = verMajor;
            rec[2] = verMinor;
            BinaryPrimitives.WriteUInt16BigEndian(rec.AsSpan(3, 2), (ushort)len);
            payload.Slice(start, len).CopyTo(rec.AsSpan(5));
            records.Add(rec);
        }

        return (records, 5 + recordLen);
    }

    private static int FindSniSplitPoint(ReadOnlySpan<byte> payload, string host)
    {
        if (string.IsNullOrEmpty(host)) return -1;

        var hostBytes = Encoding.ASCII.GetBytes(host.ToLowerInvariant());
        int idx = payload.IndexOf(hostBytes);
        if (idx < 0) return -1;

        // "discord" kelimesi geçiyorsa doğrudan "dis|cord" arasından böl
        var discordIdx = host.IndexOf("discord", StringComparison.OrdinalIgnoreCase);
        if (discordIdx >= 0)
            return idx + discordIdx + 3;

        // Diğer hedef alan adlarında (örn. dis.gd) ortadan böl
        return idx + Math.Max(1, hostBytes.Length / 2);
    }
}

sealed class TrayAppContext : ApplicationContext
{
    private readonly BypassProxyServer _server;
    private readonly NotifyIcon _trayIcon;
    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _toggleItem;
    private readonly ToolStripMenuItem _discordItem;
    private readonly Icon _activeIcon;
    private readonly Icon _inactiveIcon;

    public TrayAppContext()
    {
        _server = new BypassProxyServer();
        _activeIcon = CreateCircleIcon(Color.FromArgb(67, 181, 129));
        _inactiveIcon = CreateCircleIcon(Color.FromArgb(140, 140, 140));

        _statusItem = new ToolStripMenuItem("DCBypass: Aktif") { Enabled = false };
        _toggleItem = new ToolStripMenuItem("Proxy'yi Durdur", null, (_, _) => ToggleProxy());
        _discordItem = new ToolStripMenuItem("Discord'u Başlat", null, (_, _) => ToggleDiscord());
        var logItem = new ToolStripMenuItem("Logları Aç", null, (_, _) => OpenLogs());
        var exitItem = new ToolStripMenuItem("Çıkış", null, (_, _) => ExitApp());

        var menu = new ContextMenuStrip();
        menu.Items.Add(_statusItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_toggleItem);
        menu.Items.Add(_discordItem);
        menu.Items.Add(logItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(exitItem);
        menu.Opening += (_, _) => UpdateDiscordMenuItem();

        _trayIcon = new NotifyIcon
        {
            ContextMenuStrip = menu,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => ToggleProxy();

        SystemEvents.SessionEnding += (_, _) => _server.Stop();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => _server.Stop();

        try
        {
            _server.Start();
            UpdateUi();
            _trayIcon.ShowBalloonTip(2000, "DCBypass", $"Aktif (127.0.0.1:{_server.ActivePort}). Sağ tıklayıp yönetebilirsiniz.", ToolTipIcon.None);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"DCBypass başlatılamadı:\n{ex.Message}", "DCBypass", MessageBoxButtons.OK, MessageBoxIcon.Error);
            ExitApp();
        }
    }

    private void ToggleProxy()
    {
        if (_server.IsRunning)
            _server.Stop();
        else
            _server.Start();
        UpdateUi();
    }

    private void UpdateUi()
    {
        if (_server.IsRunning)
        {
            _trayIcon.Icon = _activeIcon;
            _trayIcon.Text = $"DCBypass: Aktif (Port {_server.ActivePort})";
            _statusItem.Text = $"DCBypass: Aktif (127.0.0.1:{_server.ActivePort})";
            _toggleItem.Text = "Proxy'yi Durdur";
        }
        else
        {
            _trayIcon.Icon = _inactiveIcon;
            _trayIcon.Text = "DCBypass: Kapalı";
            _statusItem.Text = "DCBypass: Kapalı";
            _toggleItem.Text = "Proxy'yi Başlat";
        }
    }

    private static bool IsDiscordRunning() => Process.GetProcessesByName("Discord").Length > 0;

    private void UpdateDiscordMenuItem()
    {
        _discordItem.Text = IsDiscordRunning() ? "Discord'u Kapat" : "Discord'u Başlat";
    }

    private void ToggleDiscord()
    {
        if (IsDiscordRunning())
        {
            foreach (var p in Process.GetProcessesByName("Discord"))
            {
                try { p.Kill(); } catch { }
            }
            return;
        }

        try
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var discordDir = Path.Combine(localAppData, "Discord");
            if (!Directory.Exists(discordDir))
            {
                MessageBox.Show("Discord kurulumu bulunamadı.", "DCBypass", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            var exe = Directory.GetDirectories(discordDir, "app-*")
                .OrderByDescending(d => d)
                .Select(d => Path.Combine(d, "Discord.exe"))
                .FirstOrDefault(File.Exists);

            if (exe != null)
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
        }
        catch { }
    }

    private static void OpenLogs()
    {
        try
        {
            if (File.Exists(AppLog.LogPath))
                Process.Start(new ProcessStartInfo(AppLog.LogPath) { UseShellExecute = true });
            else
                MessageBox.Show("Henüz log dosyası oluşturulmadı.", "DCBypass", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch { }
    }

    private void ExitApp()
    {
        _server.Dispose();
        _trayIcon.Visible = false;
        _trayIcon.Dispose();
        _activeIcon.Dispose();
        _inactiveIcon.Dispose();
        Application.Exit();
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private static Icon CreateCircleIcon(Color color)
    {
        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);
        using var brush = new SolidBrush(color);
        g.FillEllipse(brush, 3, 3, 26, 26);
        using var pen = new Pen(Color.White, 2.5f);
        g.DrawEllipse(pen, 3, 3, 26, 26);
        var hIcon = bmp.GetHicon();
        try
        {
            return (Icon)Icon.FromHandle(hIcon).Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }
}

static class Program
{
    [STAThread]
    static void Main()
    {
        using var mutex = new Mutex(true, "Local\\DCBypassTrayApp_SingleInstance", out bool isNew);
        if (!isNew)
        {
            MessageBox.Show("DCBypass zaten çalışıyor (sağ altta sistem tepsisinde).", "DCBypass", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        AppLog.Init();
        ApplicationConfiguration.Initialize();
        Application.Run(new TrayAppContext());
    }
}
