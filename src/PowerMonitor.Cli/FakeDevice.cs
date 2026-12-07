using System.Net;
using System.Net.Sockets;
using System.Text;

/// <summary>Tomada de mentira: um servidor HTTP local que imita Shelly (Gen1 e Gen2), Tasmota e Home Assistant.</summary>
internal sealed class FakeDevice : IDisposable
{
    private HttpListener? _listener;
    private TcpListener? _tcp;
    private CancellationTokenSource? _tcpCts;
    public FakeDevice(int port) => Port = port;
    public int Port { get; }
    public string Mode { get; set; } = "gen2";
    /// <summary>True = escuta no loopback IPv6 ([::1]) em vez de 127.0.0.1 (para rodar o autoteste onde o IPv4 local é bloqueado).</summary>
    public bool UseIPv6 { get; set; }
    public string Host => (UseIPv6 ? "[::1]:" : "127.0.0.1:") + Port;

    public void Start()
    {
        if (UseIPv6)
        {
            // HttpListener não escuta em IPv6 neste ambiente (o prefixo com o endereço literal é rejeitado e
            // "+" e "*" só ligam o IPv4): serve por TCP direto no loopback IPv6, com HTTP mínimo (só o bastante
            // para os clientes das tomadas: linha do pedido, cabeçalhos e corpo JSON).
            _tcp = new TcpListener(IPAddress.IPv6Loopback, Port);
            _tcp.Start();
            _tcpCts = new CancellationTokenSource();
            var token = _tcpCts.Token;
            var tcp = _tcp;
            _ = Task.Run(async () =>
            {
                while (!token.IsCancellationRequested)
                {
                    TcpClient client;
                    try { client = await tcp.AcceptTcpClientAsync(token); } catch { break; }
                    _ = Task.Run(async () => await ServeTcpAsync(client, token), token);
                }
            }, token);
            return;
        }
        _listener = new HttpListener();
        _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
        _listener.Start();
        var listener = _listener;
        _ = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = await listener.GetContextAsync(); } catch { break; }
                try { Handle(ctx); } catch { /* cliente desconectou: segue atendendo os próximos */ }
            }
        });
    }

    public void Stop()
    {
        try { _listener?.Stop(); _listener?.Close(); } catch { }
        _listener = null;
        try { _tcpCts?.Cancel(); _tcp?.Stop(); } catch { }
        _tcp = null;
    }

    public void Dispose() => Stop();

    private async Task ServeTcpAsync(TcpClient client, CancellationToken token)
    {
        using var _ = client;
        try
        {
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            var requestLine = await reader.ReadLineAsync();
            if (requestLine is null) return;
            var parts = requestLine.Split(' ');
            if (parts.Length < 2) return;
            var target = parts[1];
            // lê os cabeçalhos até a linha vazia (o "ha" precisa do Authorization)
            string? authorization = null;
            string? line;
            while ((line = await reader.ReadLineAsync()) is not null && line.Length > 0)
            {
                if (line.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase))
                    authorization = line["Authorization:".Length..].Trim();
            }
            var q = target.IndexOf('?');
            var path = q >= 0 ? target[..q] : target;
            var query = q >= 0 ? target[q..] : "";
            var (status, body) = Route(path, query, authorization);
            var bytes = Encoding.UTF8.GetBytes(body);
            var header = $"HTTP/1.1 {status} {(status == 200 ? "OK" : status == 401 ? "Unauthorized" : "Not Found")}\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(header), token);
            await stream.WriteAsync(bytes, token);
        }
        catch { /* cliente desconectou: segue atendendo os próximos */ }
    }

    private void Handle(HttpListenerContext ctx)
    {
        var (status, body) = Route(ctx.Request.Url!.AbsolutePath, ctx.Request.Url.Query, ctx.Request.Headers["Authorization"]);
        var bytes = Encoding.UTF8.GetBytes(body);
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json";
        ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
        ctx.Response.Close();
    }

    /// <summary>Responde a um pedido (caminho, query e Authorization): o mesmo para o HttpListener e o TCP direto.</summary>
    private (int Status, string Body) Route(string path, string query, string? authorization)
    {
        string? body = null;
        var status = 200;

        switch (Mode)
        {
            case "gen2":
                if (path == "/shelly") body = """{"name":null,"id":"shellyplugsg3-TEST","mac":"AABBCCDDEEFF","model":"S3PL-00112EU","gen":3,"ver":"1.4.4","auth_en":false}""";
                else if (path == "/rpc/Switch.GetStatus") body = """{"id":0,"source":"HTTP","output":true,"apower":123.4,"voltage":127.1,"current":0.97,"aenergy":{"total":10.5}}""";
                break;
            case "gen1":
                if (path == "/shelly") body = """{"type":"SHPLG-S","mac":"AABBCCDDEEFF","auth":false,"num_outputs":1}""";
                else if (path == "/status") body = """{"relays":[{"ison":true}],"meters":[{"power":45.6,"is_valid":true,"total":123}]}""";
                break;
            case "tasmota":
                if (path == "/cm" && (query.Contains("Status%202", StringComparison.OrdinalIgnoreCase) || query.Contains("Status 2")))
                    body = """{"StatusFWR":{"Version":"13.4.0(tasmota)","BuildDateTime":"2026-01-01T00:00:00"}}""";
                else if (path == "/cm" && (query.Contains("Status%208", StringComparison.OrdinalIgnoreCase) || query.Contains("Status 8")))
                    body = """{"StatusSNS":{"Time":"2026-11-07T10:00:00","ENERGY":{"Total":1.2,"Today":0.1,"Power":88,"ApparentPower":90,"Voltage":127,"Current":0.7}}}""";
                break;
            case "ha":
                if (authorization != "Bearer abc123") { status = 401; body = "{}"; break; }
                if (path == "/api/states/sensor.pc_power") body = """{"entity_id":"sensor.pc_power","state":"88.8","attributes":{"unit_of_measurement":"W"}}""";
                else if (path == "/api/states/sensor.pc_kw") body = """{"entity_id":"sensor.pc_kw","state":"0.25","attributes":{"unit_of_measurement":"kW"}}""";
                else if (path == "/api/states/sensor.off") body = """{"entity_id":"sensor.off","state":"unavailable","attributes":{}}""";
                break;
        }

        if (body is null && status == 200) status = 404;
        return (status, body ?? "");
    }

    public static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }
}
