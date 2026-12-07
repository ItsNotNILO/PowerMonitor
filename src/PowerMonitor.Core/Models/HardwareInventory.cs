namespace PowerMonitor.Core.Models;

public sealed record CpuInfo(string Name, string Vendor, int Cores, int Threads, double? TdpWatts, string TdpSource);

public sealed record GpuInfo(string Name, string Vendor, string Kind, double? VramMb);

public sealed record RamModule(double CapacityGb, string Type, int? SpeedMhz, string Manufacturer, string PartNumber);

public sealed record RamInfo(int ModuleCount, double TotalGb, string Type, IReadOnlyList<RamModule> Modules);

public sealed record DiskInfo(string Model, string Kind, double SizeGb);

public sealed record MotherboardInfo(string Manufacturer, string Model, int FanCount);

public sealed record HardwareInventory(
    DateTime ScannedAt,
    CpuInfo Cpu,
    IReadOnlyList<GpuInfo> Gpus,
    MotherboardInfo Board,
    RamInfo Ram,
    IReadOnlyList<DiskInfo> Disks);
