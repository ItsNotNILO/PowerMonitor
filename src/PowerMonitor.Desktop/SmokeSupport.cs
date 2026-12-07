using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace PowerMonitor.Desktop;

/// <summary>Tomada Shelly de mentira (servidor HTTP local), usada só pelo autoteste do painel.</summary>
internal sealed class FakeShellyServer : IDisposable
{
    private readonly HttpListener _listener = new();

    public FakeShellyServer(double watts)
    {
        Watts = watts;
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        Port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
        _listener.Start();
        _ = Task.Run(Loop);
    }

    public int Port { get; }
    public double Watts { get; set; }
    public string Host => "127.0.0.1:" + Port;

    private async Task Loop()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync(); }
            catch { break; }

            var isStatus = ctx.Request.Url!.AbsolutePath == "/rpc/Switch.GetStatus";
            var body = isStatus ? $"{{\"id\":0,\"apower\":{Watts.ToString(CultureInfo.InvariantCulture)}}}" : "{}";
            var bytes = Encoding.UTF8.GetBytes(body);
            ctx.Response.StatusCode = isStatus ? 200 : 404;
            ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
            ctx.Response.Close();
        }
    }

    public void Dispose()
    {
        try { _listener.Stop(); _listener.Close(); } catch { }
    }
}
