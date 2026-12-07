using PowerMonitor.Core.Models;

namespace PowerMonitor.Core.Estimation;

public sealed record RestBreakdown(double BoardW, double RamW, double DisksW, double FansW, double FixedW)
{
    public double TotalW => BoardW + RamW + DisksW + FansW + FixedW;
}

/// <summary>Estima o "resto" (placa-mãe, RAM, discos, ventoinhas) a partir do inventário detectado.</summary>
public static class RestEstimator
{
    public static RestBreakdown Estimate(HardwareInventory inv, EstimationConfig cfg)
    {
        var ram = inv.Ram.Modules.Sum(m => m.Type switch
        {
            "DDR5" => cfg.RamDdr5W,
            "DDR3" => cfg.RamDdr3W,
            _ => cfg.RamDdr4W
        });

        var disks = inv.Disks.Sum(d => d.Kind switch
        {
            "SSD NVMe" => cfg.NvmeW,
            "HDD" => cfg.HddW,
            "Externo (USB)" => cfg.UsbDiskW,
            _ => cfg.SataSsdW
        });

        return new RestBreakdown(cfg.BoardW, ram, disks, inv.Board.FanCount * cfg.FanW, cfg.FixedW);
    }
}
