using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using PowerMonitor.Core.Diagnostics;
using PowerMonitor.Core.Models;

namespace PowerMonitor.Sensors;

/// <summary>
/// Lê do Windows o que o diagnóstico precisa: tipo de chassi, bateria (tomada ou bateria, nível, taxa de carga ou descarga) e brilho
/// da tela. Só leitura. Cada leitura é independente: se uma falha ou o computador não tem aquilo (desktop não tem bateria), vira
/// "não informado", nunca erro.
/// </summary>
public static class ComputerFactsReader
{
    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte AcLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    /// <summary>
    /// A potência da CPU e da placa de vídeo vêm do último cálculo por software (breakdown): o diagnóstico não abre os sensores uma
    /// segunda vez. Sem breakdown (uma tomada mede o PC), essas duas linhas ficam "sem leitura".
    /// </summary>
    public static async Task<ComputerFacts> ReadAsync(PowerBreakdown? breakdown, bool hasDedicatedGpu, bool hasIntegratedGpu, ProbeResult probe, CancellationToken ct = default)
    {
        var (chassis, batteryPresent, onAc, percent, charge, discharge, brightness) = await ReadWindowsAsync(ct);
        return new ComputerFacts(
            chassis, batteryPresent, onAc, percent, charge, discharge, brightness,
            breakdown?.CpuSource, breakdown?.CpuW,
            breakdown?.GpuSource, breakdown?.GpuW,
            hasDedicatedGpu, hasIntegratedGpu, probe.BoardOk, probe.Summary);
    }

    private static async Task<(List<int> Chassis, bool Battery, bool? OnAc, int? Percent, double? Charge, double? Discharge, int? Brightness)> ReadWindowsAsync(CancellationToken ct)
    {
        try
        {
            return await Task.Run(ReadWindowsBlocking, ct).WaitAsync(TimeSpan.FromSeconds(8), ct);
        }
        catch (OperationCanceledException) { throw; }
        catch
        {
            // demorou demais ou o Windows não respondeu: o diagnóstico mostra tudo como não informado
            return (new List<int>(), false, null, null, null, null, null);
        }
    }

    private static (List<int> Chassis, bool Battery, bool? OnAc, int? Percent, double? Charge, double? Discharge, int? Brightness) ReadWindowsBlocking()
    {
        var chassis = ReadChassis();

        var battery = false;
        bool? onAc = null;
        int? percent = null;
        try
        {
            if (GetSystemPowerStatus(out var s))
            {
                battery = (s.BatteryFlag & 128) == 0 && s.BatteryFlag != 255;
                onAc = s.AcLineStatus switch { 0 => false, 1 => true, _ => null };
                if (battery && s.BatteryLifePercent <= 100) percent = s.BatteryLifePercent;
            }
        }
        catch
        {
            // sem a informação de energia do Windows
        }

        double? charge = null;
        double? discharge = null;
        if (battery)
        {
            try
            {
                using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT ChargeRate, DischargeRate FROM BatteryStatus");
                foreach (ManagementBaseObject item in searcher.Get())
                {
                    using (item)
                    {
                        if (ToWatts(item["ChargeRate"]) is { } c && c > 0) charge = (charge ?? 0) + c;
                        if (ToWatts(item["DischargeRate"]) is { } d && d > 0) discharge = (discharge ?? 0) + d;
                    }
                }
            }
            catch
            {
                // a bateria não informa a taxa
            }
        }

        return (chassis, battery, onAc, percent, charge, discharge, ReadBrightness());
    }

    private static List<int> ReadChassis()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\cimv2", "SELECT ChassisTypes FROM Win32_SystemEnclosure");
            foreach (ManagementBaseObject item in searcher.Get())
            {
                using (item)
                {
                    if (item["ChassisTypes"] is ushort[] types) return types.Select(t => (int)t).ToList();
                }
            }
        }
        catch
        {
            // fabricante não informa o chassi
        }

        return new List<int>();
    }

    private static int? ReadBrightness()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT CurrentBrightness FROM WmiMonitorBrightness");
            foreach (ManagementBaseObject item in searcher.Get())
            {
                using (item) return Convert.ToInt32(item["CurrentBrightness"], CultureInfo.InvariantCulture);
            }
        }
        catch
        {
            // sem tela interna que informe o brilho (desktop, monitor externo)
        }

        return null;
    }

    /// <summary>A bateria informa a taxa em miliwatts (às vezes com sinal): vira watts positivos.</summary>
    private static double? ToWatts(object? milliwatts)
    {
        if (milliwatts is null) return null;
        try { return Math.Abs(Convert.ToDouble(milliwatts, CultureInfo.InvariantCulture)) / 1000.0; }
        catch { return null; }
    }
}
