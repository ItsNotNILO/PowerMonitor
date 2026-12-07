using System.Text.Json;
using System.Text.RegularExpressions;

namespace PowerMonitor.Core.Data;

public sealed record CpuTdpEntry(string Nome, string Familia, double Tdp);

/// <summary>Tabela interna nome → TDP. Carrega todos os arquivos cpus_*.json de uma pasta.</summary>
public sealed class CpuTdpTable
{
    private readonly Dictionary<string, CpuTdpEntry> _map;

    private CpuTdpTable(Dictionary<string, CpuTdpEntry> map) => _map = map;

    public int Count => _map.Count;

    public static CpuTdpTable LoadFromDirectory(string dir)
    {
        var map = new Dictionary<string, CpuTdpEntry>(StringComparer.Ordinal);
        var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

        if (Directory.Exists(dir))
        {
            foreach (var file in Directory.GetFiles(dir, "cpus_*.json")
                         .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                var part = JsonSerializer.Deserialize<Dictionary<string, CpuTdpEntry>>(
                    File.ReadAllText(file), opts);
                if (part is null) continue;
                foreach (var kv in part) map[kv.Key] = kv.Value; // arquivos posteriores sobrescrevem
            }
        }
        return new CpuTdpTable(map);
    }

    /// <summary>Mesma normalização do cpus.py: remove marcas, "N-Core Processor", "with ...", etc.</summary>
    public static string Normalize(string? name)
    {
        var n = (name ?? "").ToLowerInvariant()
            .Replace("™", "").Replace("®", "").Replace("\u200b", "");
        n = Regex.Replace(n, @"\((r|tm)\)", "");
        // o Windows escreve "11th Gen Intel(R) Core(TM) i5-11400" nas Intel de 11ª geração em diante
        n = Regex.Replace(n, @"^\s*\d+(st|nd|rd|th) gen\s+", "");
        n = Regex.Replace(n, @"@.*|\bw/ .*|\bwith .*", "");
        n = Regex.Replace(n,
            @"\b(\d+|dual|triple|quad|six|eight|twelve|sixteen)-core\b|\bprocessor\b|\bcpu\b|\(oem only\)|\bamd\b", "");
        return Regex.Replace(n, @"\s+", " ").Trim();
    }

    /// <summary>Retorna a entrada da CPU ou null se não estiver na tabela.</summary>
    public CpuTdpEntry? Find(string windowsName)
    {
        var key = Normalize(windowsName);
        if (_map.TryGetValue(key, out var e)) return e;
        if (_map.TryGetValue(key.Replace(" pro ", " "), out e)) return e;
        // Xeon E5 de 1ª geração aparece no Windows como "E5-2670 0" (o 0 final não faz parte do modelo)
        var withoutZero = Regex.Replace(key, @"\s0$", "");
        if (withoutZero != key && _map.TryGetValue(withoutZero, out e)) return e;
        return null;
    }
}
