using System.Diagnostics;
using System.Management;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LibreHardwareMonitor.Hardware;

namespace PowerMonitor.Sensors;

/// <summary>Resultado da sonda: quais grupos de sensores podem ser lidos com segurança neste PC.</summary>
public sealed record ProbeResult(bool CpuOk, bool GpuOk, bool BoardOk, string Summary, IReadOnlyList<string> Details);

/// <summary>
/// Os sensores (LibreHardwareMonitor) falam direto com drivers do Windows e, em alguns PCs (por exemplo uma placa de vídeo
/// antiga com driver legado), uma leitura derruba o programa inteiro com um erro nativo que não dá para capturar.
/// A sonda testa CPU, placa de vídeo e placa-mãe cada uma em um PROCESSO SEPARADO. Se um grupo trava ou falha, ele fica
/// desativado e o programa usa outro caminho (WMI do Windows) em vez de cair. O resultado fica guardado e só é refeito
/// quando muda o hardware, o driver da placa de vídeo, o Windows ou a versão da biblioteca.
/// </summary>
public static class HardwareProbe
{
    public const string WorkerPrefix = "--probe-hw=";
    private static readonly object Gate = new();
    private static ProbeResult? _cached;

    [DllImport("kernel32.dll")]
    private static extern uint SetErrorMode(uint mode);

    private sealed record CacheFile(string Key, bool Cpu, bool Gpu, bool Board, string[] Details);

    private static string CachePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PowerMonitor", "hw-probe.json");

    /// <summary>Verdadeiro quando o programa foi aberto só para testar um grupo de sensores (processo filho da sonda).</summary>
    public static bool IsWorkerCall(string[] args, out string kind)
    {
        foreach (var arg in args)
        {
            if (arg.StartsWith(WorkerPrefix, StringComparison.OrdinalIgnoreCase))
            {
                kind = arg[WorkerPrefix.Length..].Trim().ToLowerInvariant();
                return true;
            }
        }
        kind = "";
        return false;
    }

    /// <summary>Roda no processo filho: abre só o grupo pedido, lê os sensores algumas vezes e sai (0 = tudo certo).</summary>
    public static int RunWorker(string kind)
    {
        SetErrorMode(0x0001 | 0x0002 | 0x8000); // sem janelas de erro do Windows se o processo cair
        try
        {
            var pc = new Computer { IsCpuEnabled = kind == "cpu", IsGpuEnabled = kind == "gpu", IsMotherboardEnabled = kind == "board" };
            pc.Open();
            try
            {
                for (var i = 0; i < 3; i++)
                {
                    foreach (var hardware in pc.Hardware.SelectMany(Flatten))
                    {
                        hardware.Update();
                        foreach (var sensor in hardware.Sensors) _ = sensor.Value;
                    }
                    Thread.Sleep(300);
                }
            }
            finally
            {
                pc.Close();
            }
            return 0;
        }
        catch
        {
            return 2;
        }
    }

    /// <summary>Resultado da sonda (feita uma vez por execução; reaproveita o guardado quando o hardware não mudou).</summary>
    public static ProbeResult Get()
    {
        lock (Gate)
        {
            return _cached ??= Compute();
        }
    }

    /// <summary>Apaga o resultado guardado para a sonda ser refeita na próxima vez.</summary>
    public static void ForgetCache()
    {
        lock (Gate)
        {
            _cached = null;
            try { File.Delete(CachePath); } catch { /* não existia */ }
        }
    }

    private static ProbeResult Compute()
    {
        if (Environment.GetEnvironmentVariable("POWERMONITOR_SKIP_PROBE") == "1")
            return Make(true, true, true, new[] { "sonda desativada (POWERMONITOR_SKIP_PROBE=1)" });

        var key = BuildKey();
        try
        {
            if (File.Exists(CachePath) && JsonSerializer.Deserialize<CacheFile>(File.ReadAllText(CachePath)) is { } cache && cache.Key == key)
                return Make(cache.Cpu, cache.Gpu, cache.Board, cache.Details);
        }
        catch
        {
            // cache ilegível: refaz a sonda
        }

        var cpu = Probe("cpu");
        var gpu = Probe("gpu");
        var board = Probe("board");
        var details = new[] { "CPU: " + cpu.Detail, "placa de vídeo: " + gpu.Detail, "placa-mãe: " + board.Detail };
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
            File.WriteAllText(CachePath, JsonSerializer.Serialize(new CacheFile(key, cpu.Ok, gpu.Ok, board.Ok, details)));
        }
        catch
        {
            // sem permissão para guardar: só refaz a sonda na próxima vez
        }
        return Make(cpu.Ok, gpu.Ok, board.Ok, details);
    }

    private static ProbeResult Make(bool cpu, bool gpu, bool board, IReadOnlyList<string> details)
    {
        static string State(bool ok, string name) => ok ? name + " ok" : name + " DESATIVADA";
        var summary = "Sensores: " + State(cpu, "CPU") + "; " + State(gpu, "placa de vídeo") + "; " + State(board, "placa-mãe");
        return new ProbeResult(cpu, gpu, board, summary, details);
    }

    private static (bool Ok, string Detail) Probe(string kind)
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return (true, "sem como testar (caminho do programa desconhecido)");

            var args = WorkerPrefix + kind;
            if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            {
                var dll = Assembly.GetEntryAssembly()?.Location;
                if (string.IsNullOrEmpty(dll)) return (true, "sem como testar (executado pelo dotnet)");
                args = "\"" + dll + "\" " + args;
            }

            var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true };
            using var process = Process.Start(psi);
            if (process is null) return (true, "sem como testar (o teste não iniciou)");

            if (!process.WaitForExit(30000))
            {
                try { process.Kill(true); } catch { /* já saiu */ }
                return (false, "travou (passou de 30 s)");
            }
            return process.ExitCode == 0
                ? (true, "ok")
                : (false, "falhou com o código " + unchecked((uint)process.ExitCode).ToString("X8"));
        }
        catch (Exception ex)
        {
            return (true, "sem como testar (" + ex.Message + ")");
        }
    }

    private static string BuildKey()
    {
        var sb = new StringBuilder();
        sb.Append(typeof(Computer).Assembly.GetName().Version).Append('|').Append(Environment.OSVersion.Version).Append('|');
        foreach (var part in Wmi("SELECT Name FROM Win32_Processor", "Name")) sb.Append(part).Append('|');
        foreach (var part in Wmi("SELECT Name, DriverVersion FROM Win32_VideoController", "Name", "DriverVersion")) sb.Append(part).Append('|');
        foreach (var part in Wmi("SELECT Product FROM Win32_BaseBoard", "Product")) sb.Append(part).Append('|');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())))[..16];
    }

    private static List<string> Wmi(string query, params string[] properties)
    {
        var result = new List<string>();
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\cimv2", query);
            foreach (ManagementBaseObject item in searcher.Get())
            {
                result.Add(string.Join("/", properties.Select(p => item[p]?.ToString() ?? "")));
                item.Dispose();
            }
        }
        catch
        {
            // consulta indisponível: a chave só fica menos específica
        }
        return result;
    }

    private static IEnumerable<IHardware> Flatten(IHardware h)
    {
        yield return h;
        foreach (var sub in h.SubHardware)
            foreach (var x in Flatten(sub))
                yield return x;
    }
}
