using System.Net;
using System.Text;
using PowerMonitor.Core.Plugs;

/// <summary>Tomada Tapo de mentira (protocolo KLAP, login versão 2): servidor HTTP local para o autoteste.</summary>
internal sealed class FakeTapoDevice : IDisposable
{
    private readonly string _email;
    private readonly string _password;
    private HttpListener? _listener;
    private byte[] _localSeed = Array.Empty<byte>();
    private byte[] _remoteSeed = Array.Empty<byte>();
    private KlapCipher? _cipher;

    public FakeTapoDevice(int port, string email, string password)
    {
        Port = port;
        _email = email;
        _password = password;
    }

    public int Port { get; }
    public double Watts { get; set; } = 87.5;
    public string Host => "127.0.0.1:" + Port;

    public void Start()
    {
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
                try { Handle(ctx); } catch { /* cliente desconectou */ }
            }
        });
    }

    public void Dispose()
    {
        try { _listener?.Stop(); _listener?.Close(); } catch { }
        _listener = null;
    }

    private static byte[] ReadBody(HttpListenerContext ctx)
    {
        using var memory = new MemoryStream();
        ctx.Request.InputStream.CopyTo(memory);
        return memory.ToArray();
    }

    private void Handle(HttpListenerContext ctx)
    {
        var path = ctx.Request.Url!.AbsolutePath;
        var body = ReadBody(ctx);
        byte[] reply = Array.Empty<byte>();
        var status = 200;
        var auth = KlapCipher.AuthHashV2(_email, _password);

        if (path == "/app/handshake1" && body.Length == 16)
        {
            _localSeed = body;
            _remoteSeed = System.Security.Cryptography.RandomNumberGenerator.GetBytes(16);
            _cipher = null;
            reply = KlapCipher.Concat(_remoteSeed, KlapCipher.ServerHash(_localSeed, _remoteSeed, auth, true));
            ctx.Response.AppendHeader("Set-Cookie", "TP_SESSIONID=ABC123TESTE;TIMEOUT=86400");
        }
        else if (path == "/app/handshake2")
        {
            var expected = KlapCipher.ClientHash(_localSeed, _remoteSeed, auth, true);
            if (body.SequenceEqual(expected)) _cipher = new KlapCipher(_localSeed, _remoteSeed, auth, true);
            else status = 403;
        }
        else if (path == "/app/request" && _cipher is not null
                 && (ctx.Request.Headers["Cookie"] ?? "").Contains("TP_SESSIONID=ABC123TESTE")
                 && int.TryParse(ctx.Request.QueryString["seq"], out var seq))
        {
            var request = Encoding.UTF8.GetString(_cipher.Decrypt(body, seq));
            var json = request.Contains("get_energy_usage")
                ? "{\"error_code\":0,\"result\":{\"today_runtime\":10,\"current_power\":" + (long)Math.Round(Watts * 1000) + "}}"
                : "{\"error_code\":-1}";
            reply = _cipher.EncryptWithSequence(Encoding.UTF8.GetBytes(json), seq);
        }
        else
        {
            status = path.StartsWith("/app") ? 403 : 404;
        }

        ctx.Response.StatusCode = status;
        ctx.Response.ContentLength64 = reply.Length;
        ctx.Response.OutputStream.Write(reply, 0, reply.Length);
        ctx.Response.Close();
    }
}
