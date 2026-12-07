using System.Management;
using System.Text.RegularExpressions;
using LibreHardwareMonitor.Hardware;
using PowerMonitor.Core.Data;
using PowerMonitor.Core.Models;

namespace PowerMonitor.Sensors;

/// <summary>Varredura automática do PC: CPU, GPU, placa-mãe, RAM e discos.</summary>
public sealed class HardwareScanner
{
    private const string Cimv2 = @"root\cimv2";
    private const string StorageScope = @"root\Microsoft\Windows\Storage";

    private readonly CpuTdpTable _tdpTable;

    public HardwareScanner(CpuTdpTable tdpTable) => _tdpTable = tdpTable;

    public HardwareInventory Scan()
    {
        // só abre os grupos de sensores que a sonda mostrou serem seguros neste PC (veja HardwareProbe)
        var probe = HardwareProbe.Get();
        var pc = new Computer { IsCpuEnabled = probe.CpuOk, IsGpuEnabled = probe.GpuOk, IsMotherboardEnabled = probe.BoardOk };
        pc.Open();
        try
        {
            var all = pc.Hardware.SelectMany(Flatten).ToList();
            foreach (var h in all) h.Update();

            return new HardwareInventory(
                DateTime.Now, ReadCpu(all), probe.GpuOk ? ReadGpus(all) : ReadGpusWmi(), ReadBoard(all), ReadRam(), ReadDisks());
        }
        finally
        {
            pc.Close();
        }
    }

    private static IEnumerable<IHardware> Flatten(IHardware h)
    {
        yield return h;
        foreach (var sub in h.SubHardware)
            foreach (var x in Flatten(sub))
                yield return x;
    }

    // ---------- CPU ----------
    private CpuInfo ReadCpu(List<IHardware> all)
    {
        var hw = all.FirstOrDefault(h => h.HardwareType == HardwareType.Cpu);
        var procs = Wmi(Cimv2, "SELECT Name, NumberOfCores, NumberOfLogicalProcessors FROM Win32_Processor");

        var name = (hw?.Name ?? (procs.Count > 0 ? Get(procs[0], "Name")?.ToString() : null) ?? "CPU desconhecida").Trim();
        var cores = procs.Sum(p => ToInt(Get(p, "NumberOfCores")));
        var threads = procs.Sum(p => ToInt(Get(p, "NumberOfLogicalProcessors")));
        if (threads == 0) threads = Environment.ProcessorCount;
        if (cores == 0) cores = threads;

        var entry = _tdpTable.Find(name);

        // Servidores e estações com 2 (ou mais) processadores físicos: o TDP da tabela é de um só, então multiplica pelo número deles.
        // Em máquinas virtuais cada vCPU costuma aparecer como um "processador" de 1 núcleo, por isso só multiplica quando todos têm 4 núcleos ou mais.
        var sockets = procs.Count > 1 && procs.All(p => ToInt(Get(p, "NumberOfCores")) >= 4) ? procs.Count : 1;
        double? tdp = entry is null ? null : entry.Tdp * sockets;
        return new CpuInfo(name, VendorFromName(name), cores, threads, tdp,
            entry is null ? "não encontrada na tabela" : sockets > 1 ? "tabela interna (x" + sockets + " processadores)" : "tabela interna");
    }

    // ---------- GPU ----------
    private static List<GpuInfo> ReadGpus(List<IHardware> all) =>
        all.Where(h => h.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel)
           .Select(h =>
           {
               var vendor = h.HardwareType switch
               {
                   HardwareType.GpuNvidia => "Nvidia",
                   HardwareType.GpuAmd => "AMD",
                   _ => "Intel"
               };
               var vram = h.Sensors
                   .FirstOrDefault(s => s.Name.Contains("Memory Total", StringComparison.OrdinalIgnoreCase))?.Value;
               return new GpuInfo(h.Name, vendor, GpuKind(vendor, h.Name),
                   vram.HasValue ? vram.Value : (double?)null);
           }).ToList();

    // Plano B (sensores da placa de vídeo desativados pela sonda): nome e fabricante vêm do WMI do Windows.
    private static List<GpuInfo> ReadGpusWmi() =>
        Wmi(Cimv2, "SELECT Name, AdapterCompatibility, AdapterRAM, PNPDeviceID FROM Win32_VideoController")
            .Where(d =>
            {
                var n = (Get(d, "Name")?.ToString() ?? "").ToLowerInvariant();
                return n.Length > 0 && !n.Contains("microsoft") && !n.Contains("remote") && !n.Contains("basic") && !n.Contains("virtual");
            })
            .Select(d =>
            {
                var name = (Get(d, "Name")?.ToString() ?? "GPU").Trim();
                var pnp = (Get(d, "PNPDeviceID")?.ToString() ?? "").ToUpperInvariant();
                var vendor = pnp.Contains("VEN_10DE") ? "Nvidia"
                    : pnp.Contains("VEN_1002") || pnp.Contains("VEN_1022") ? "AMD"
                    : pnp.Contains("VEN_8086") ? "Intel"
                    : (Get(d, "AdapterCompatibility")?.ToString() ?? "Desconhecido").Trim();
                var ram = ToDbl(Get(d, "AdapterRAM"));
                return new GpuInfo(name, vendor, GpuKind(vendor, name), ram > 0 ? Math.Round(ram / 1048576.0, 0) : (double?)null);
            }).ToList();

    // Heurística: Nvidia = dedicada; Intel Arc = dedicada; AMD "RX"/"Pro"/"VII" = dedicada; resto = integrada.
    private static string GpuKind(string vendor, string name)
    {
        var n = name.ToLowerInvariant();
        return vendor switch
        {
            "Nvidia" => "Dedicada",
            "Intel" => n.Contains("arc") ? "Dedicada" : "Integrada",
            _ => Regex.IsMatch(n, @"\brx\b|radeon pro|radeon vii") ? "Dedicada" : "Integrada"
        };
    }

    // ---------- Placa-mãe ----------
    private static MotherboardInfo ReadBoard(List<IHardware> all)
    {
        var b = Wmi(Cimv2, "SELECT Manufacturer, Product FROM Win32_BaseBoard").FirstOrDefault();
        var manufacturer = b is null ? "" : (Get(b, "Manufacturer")?.ToString() ?? "").Trim();
        var model = b is null ? "" : (Get(b, "Product")?.ToString() ?? "").Trim();
        if (model.Length == 0)
            model = all.FirstOrDefault(h => h.HardwareType == HardwareType.Motherboard)?.Name ?? "Desconhecida";

        var fans = all.Where(h => h.HardwareType is HardwareType.Motherboard or HardwareType.SuperIO)
                      .SelectMany(h => h.Sensors)
                      .Count(s => s.SensorType == SensorType.Fan && s.Value is > 0);
        return new MotherboardInfo(manufacturer, model, fans);
    }

    // ---------- RAM ----------
    private static RamInfo ReadRam()
    {
        var mods = Wmi(Cimv2,
                "SELECT Capacity, SMBIOSMemoryType, Speed, ConfiguredClockSpeed, Manufacturer, PartNumber FROM Win32_PhysicalMemory")
            .Select(d =>
            {
                var speed = ToInt(Get(d, "ConfiguredClockSpeed"));
                if (speed == 0) speed = ToInt(Get(d, "Speed"));
                return new RamModule(
                    Math.Round(ToDbl(Get(d, "Capacity")) / 1073741824.0, 1),
                    RamType(ToInt(Get(d, "SMBIOSMemoryType"))),
                    speed == 0 ? null : speed,
                    (Get(d, "Manufacturer")?.ToString() ?? "").Trim(),
                    (Get(d, "PartNumber")?.ToString() ?? "").Trim());
            }).ToList();

        var type = mods.Select(m => m.Type).FirstOrDefault(t => t != "Desconhecido") ?? "Desconhecido";
        return new RamInfo(mods.Count, mods.Sum(m => m.CapacityGb), type, mods);
    }

    private static string RamType(int smbios) => smbios switch
    {
        20 => "DDR", 21 => "DDR2", 24 => "DDR3", 26 => "DDR4", 34 => "DDR5",
        30 => "LPDDR4", 35 => "LPDDR5", _ => "Desconhecido"
    };

    // ---------- Discos ----------
    private static List<DiskInfo> ReadDisks()
    {
        var disks = Wmi(StorageScope, "SELECT FriendlyName, MediaType, BusType, Size FROM MSFT_PhysicalDisk")
            .Select(d => new DiskInfo(
                (Get(d, "FriendlyName")?.ToString() ?? "Disco").Trim(),
                DiskKind(ToInt(Get(d, "MediaType")), ToInt(Get(d, "BusType"))),
                Math.Round(ToDbl(Get(d, "Size")) / 1e9, 0))).ToList();

        if (disks.Count > 0) return disks;

        // Plano B se o namespace de Storage não estiver acessível.
        return Wmi(Cimv2, "SELECT Model, Size FROM Win32_DiskDrive")
            .Select(d => new DiskInfo(
                (Get(d, "Model")?.ToString() ?? "Disco").Trim(), "Desconhecido",
                Math.Round(ToDbl(Get(d, "Size")) / 1e9, 0))).ToList();
    }

    private static string DiskKind(int mediaType, int busType) =>
        busType == 7 ? "Externo (USB)" :
        busType == 17 ? "SSD NVMe" :
        mediaType == 4 ? "SSD" :
        mediaType == 3 ? "HDD" : "Desconhecido";

    // ---------- Utilitários ----------
    private static string VendorFromName(string name)
    {
        var n = name.ToLowerInvariant();
        return n.Contains("amd") ? "AMD" : n.Contains("intel") ? "Intel" : "Desconhecido";
    }

    private static List<Dictionary<string, object?>> Wmi(string scope, string query)
    {
        var list = new List<Dictionary<string, object?>>();
        try
        {
            using var searcher = new ManagementObjectSearcher(scope, query);
            foreach (ManagementBaseObject o in searcher.Get())
            {
                var d = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                foreach (PropertyData p in o.Properties) d[p.Name] = p.Value;
                list.Add(d);
                o.Dispose();
            }
        }
        catch
        {
            // Consulta indisponível neste PC: devolve lista vazia e o chamador usa o plano B.
        }
        return list;
    }

    private static object? Get(Dictionary<string, object?> d, string key) =>
        d.TryGetValue(key, out var v) ? v : null;

    private static int ToInt(object? v) => v is null ? 0 : Convert.ToInt32(v);
    private static double ToDbl(object? v) => v is null ? 0 : Convert.ToDouble(v);
}
