using System.Management;
using HandwritingIme.Core.Services;

namespace HandwritingIme.App.Services;

/// <summary>
/// 从 Windows WMI 采集稳定的硬件标识，交给 <see cref="MachineId"/> 算机器码。
/// 只采主板 UUID / CPU ID / 系统盘序列号三类；不采网卡（易漂移），不采外接存储。
/// 任何一项采集失败都返回 null 让核心算法按"有效标识不足"处理，不抛异常打断启动。
/// </summary>
public static class HardwareIdProvider
{
    public static HardwareSnapshot Collect()
    {
        return new HardwareSnapshot
        {
            BoardUuid = QueryFirst("Win32_ComputerSystemProduct", "UUID"),
            CpuId = QueryFirst("Win32_Processor", "ProcessorId"),
            DiskSerial = QuerySystemDiskSerial(),
        };
    }

    public static MachineIdResult ComputeMachineId() => MachineId.Compute(Collect());

    private static string? QuerySystemDiskSerial()
    {
        // 找到系统盘（DriveLetter = C:）对应的物理磁盘，只取这一块的序列号，
        // 避免插拔数据盘导致机器码漂移。
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT DeviceID FROM Win32_LogicalDiskToPartition WHERE Antecedent LIKE '%Disk Drive%' AND Dependent LIKE '%C:%'");
            using var partitions = searcher.Get();
            foreach (var partition in partitions.Cast<ManagementObject>())
            {
                var deviceId = partition["Antecedent"]?.ToString() ?? string.Empty;
                var match = System.Text.RegularExpressions.Regex.Match(deviceId, @"Disk #\d+");
                if (!match.Success)
                {
                    continue;
                }

                var serial = QueryWql(
                    $"SELECT SerialNumber FROM Win32_DiskDrive WHERE DeviceID LIKE '%{match.Value}%'",
                    "SerialNumber");
                if (!string.IsNullOrWhiteSpace(serial))
                {
                    return serial;
                }
            }
        }
        catch
        {
            // 某些权限环境无法查询磁盘分区映射，回退到第一块物理盘。
        }

        return QueryFirst("Win32_DiskDrive", "SerialNumber");
    }

    private static string? QueryFirst(string className, string propertyName) => QueryWql($"SELECT {propertyName} FROM {className}", propertyName);

    private static string? QueryWql(string wql, string propertyName)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(wql);
            using var objects = searcher.Get();
            foreach (var obj in objects.Cast<ManagementObject>())
            {
                var value = obj[propertyName]?.ToString();
                if (!string.IsNullOrWhiteSpace(value))
                {
                    return value;
                }
            }
        }
        catch
        {
            // WMI 不可用（权限/服务异常）时返回 null，交给上层按"标识不足"处理。
        }

        return null;
    }
}
