using System;
using System.Collections.Generic;
using System.Management;
using System.Runtime.InteropServices;

namespace Lightility;

internal interface IMonitorBrightness
{
    string Name { get; }
    int Min { get; }
    int Max { get; }
    int GetBrightness();
    bool SetBrightness(int value);
}

internal static class ClampUtil
{
    public static int Clamp(int value, int min, int max)
    {
        if (value < min)
        {
            return min;
        }

        if (value > max)
        {
            return max;
        }

        return value;
    }
}

internal sealed class MonitorManager : IDisposable
{
    private readonly List<IMonitorBrightness> _monitors = new();

    public IReadOnlyList<IMonitorBrightness> Refresh()
    {
        DisposeMonitors();
        _monitors.Clear();
        _monitors.AddRange(WmiMonitor.Enumerate());
        _monitors.AddRange(DdcMonitor.Enumerate());
        EnsureUniqueNames();
        return _monitors;
    }

    public void Dispose()
    {
        DisposeMonitors();
        _monitors.Clear();
    }

    private void DisposeMonitors()
    {
        foreach (var monitor in _monitors)
        {
            if (monitor is IDisposable disposable)
            {
                try
                {
                    disposable.Dispose();
                }
                catch (Exception ex)
                {
                    Logger.Error("Failed to dispose monitor handle.", ex);
                }
            }
        }
    }

    private void EnsureUniqueNames()
    {
        if (_monitors.Count == 0)
        {
            return;
        }

        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var monitor in _monitors)
        {
            counts.TryGetValue(monitor.Name, out var count);
            counts[monitor.Name] = count + 1;
        }

        var anyDuplicates = false;
        foreach (var pair in counts)
        {
            if (pair.Value > 1)
            {
                anyDuplicates = true;
                break;
            }
        }

        if (!anyDuplicates)
        {
            return;
        }

        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < _monitors.Count; i++)
        {
            var monitor = _monitors[i];
            if (counts.TryGetValue(monitor.Name, out var total) && total > 1)
            {
                seen.TryGetValue(monitor.Name, out var index);
                index += 1;
                seen[monitor.Name] = index;
                if (index > 1)
                {
                    var alias = $"{monitor.Name} #{index}";
                    _monitors[i] = new NamedMonitor(monitor, alias);
                }
            }
        }
    }

    private sealed class NamedMonitor : IMonitorBrightness, IDisposable
    {
        private readonly IMonitorBrightness _inner;

        public NamedMonitor(IMonitorBrightness inner, string name)
        {
            _inner = inner;
            Name = name;
        }

        public string Name { get; }
        public int Min => _inner.Min;
        public int Max => _inner.Max;
        public int GetBrightness() => _inner.GetBrightness();
        public bool SetBrightness(int value) => _inner.SetBrightness(value);

        public void Dispose()
        {
            if (_inner is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
    }

}

internal sealed class WmiMonitor : IMonitorBrightness
{
    private static readonly object WmiLock = new();
    private static bool _wmiAvailable = true;
    private static bool _loggedWmiUnsupported;

    public string Name { get; }
    public int Min => 0;
    public int Max => 100;

    private int _current;
    private readonly string _instanceName;

    private WmiMonitor(string name, string instanceName, int current)
    {
        Name = name;
        _instanceName = instanceName;
        _current = current;
    }

    public static IEnumerable<IMonitorBrightness> Enumerate()
    {
        var list = new List<IMonitorBrightness>();

        if (!IsWmiAvailable())
        {
            return list;
        }

        try
        {
            var scope = new ManagementScope("root\\wmi");
            scope.Connect();
            using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM WmiMonitorBrightness"));
            foreach (ManagementObject obj in searcher.Get())
            {
                if (obj["Active"] is bool active && !active)
                {
                    continue;
                }

                var instanceName = obj["InstanceName"]?.ToString();
                if (string.IsNullOrWhiteSpace(instanceName))
                {
                    continue;
                }

                var brightness = obj["Brightness"] is byte value ? value : (byte)0;
                var nonNullInstance = instanceName!;
                var name = ToFriendlyName(nonNullInstance);
                list.Add(new WmiMonitor(name, nonNullInstance, brightness));
            }
        }
        catch (ManagementException ex)
        {
            HandleWmiException(ex);
        }
        catch (Exception ex)
        {
            Logger.Error("Failed to enumerate WMI monitors.", ex);
        }

        return list;
    }

    public int GetBrightness() => _current;

    public bool SetBrightness(int value)
    {
        value = ClampUtil.Clamp(value, Min, Max);

        try
        {
            var scope = new ManagementScope("root\\wmi");
            scope.Connect();
            var escaped = _instanceName.Replace("\\", "\\\\");
            using var searcher = new ManagementObjectSearcher(
                scope,
                new ObjectQuery($"SELECT * FROM WmiMonitorBrightnessMethods WHERE InstanceName='{escaped}'"));

            foreach (ManagementObject obj in searcher.Get())
            {
                obj.InvokeMethod("WmiSetBrightness", new object[] { 1, (byte)value });
                _current = value;
                return true;
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Failed to set WMI brightness.", ex);
            return false;
        }

        return false;
    }

    private static string ToFriendlyName(string instanceName)
    {
        var parts = instanceName.Split('\\');
        if (parts.Length >= 2)
        {
            return $"{Strings.InternalPrefix} {parts[1]}";
        }

        return Strings.InternalDisplay;
    }

    private static bool IsWmiAvailable()
    {
        lock (WmiLock)
        {
            return _wmiAvailable;
        }
    }

    private static void HandleWmiException(ManagementException ex)
    {
        if (ex.ErrorCode == ManagementStatus.NotSupported)
        {
            lock (WmiLock)
            {
                _wmiAvailable = false;
                if (_loggedWmiUnsupported)
                {
                    return;
                }

                _loggedWmiUnsupported = true;
            }

            return;
        }

        Logger.Error("Failed to enumerate WMI monitors.", ex);
    }
}

internal static class NativeMethods
{
    internal delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    [StructLayout(LayoutKind.Sequential)]
    internal struct RECT
    {
        public int left;
        public int top;
        public int right;
        public int bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    internal struct PHYSICAL_MONITOR
    {
        public IntPtr hPhysicalMonitor;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szPhysicalMonitorDescription;
    }

    [DllImport("user32.dll")]
    internal static extern bool EnumDisplayMonitors(
        IntPtr hdc,
        IntPtr lprcClip,
        MonitorEnumProc lpfn,
        IntPtr dwData);

    [DllImport("dxva2.dll", SetLastError = true)]
    internal static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(
        IntPtr hMonitor,
        out uint pdwNumberOfPhysicalMonitors);

    [DllImport("dxva2.dll", SetLastError = true)]
    internal static extern bool GetPhysicalMonitorsFromHMONITOR(
        IntPtr hMonitor,
        uint dwPhysicalMonitorArraySize,
        [Out] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

    [DllImport("dxva2.dll", SetLastError = true)]
    internal static extern bool DestroyPhysicalMonitors(
        uint dwPhysicalMonitorArraySize,
        [In] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

    [DllImport("dxva2.dll", SetLastError = true)]
    internal static extern bool GetMonitorBrightness(
        IntPtr hMonitor,
        out uint pdwMinimumBrightness,
        out uint pdwCurrentBrightness,
        out uint pdwMaximumBrightness);

    [DllImport("dxva2.dll", SetLastError = true)]
    internal static extern bool SetMonitorBrightness(
        IntPtr hMonitor,
        uint dwNewBrightness);
}

internal sealed class DdcMonitor : IMonitorBrightness, IDisposable
{
    public string Name { get; }
    public int Min => _min;
    public int Max => _max;

    private readonly NativeMethods.PHYSICAL_MONITOR _physicalMonitor;
    private int _min;
    private int _max;
    private int _current;
    private bool _disposed;

    private DdcMonitor(NativeMethods.PHYSICAL_MONITOR physicalMonitor, int min, int max, int current)
    {
        _physicalMonitor = physicalMonitor;
        _min = min;
        _max = max;
        _current = current;
        Name = string.IsNullOrWhiteSpace(physicalMonitor.szPhysicalMonitorDescription)
            ? Strings.ExternalMonitor
            : physicalMonitor.szPhysicalMonitorDescription.Trim();
    }

    public static IEnumerable<IMonitorBrightness> Enumerate()
    {
        var list = new List<IMonitorBrightness>();

        try
        {
            NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero,
                (IntPtr hMonitor, IntPtr hdcMonitor, ref NativeMethods.RECT lprcMonitor, IntPtr dwData) =>
                {
                    if (!NativeMethods.GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out var count) || count == 0)
                    {
                        return true;
                    }

                    var monitors = new NativeMethods.PHYSICAL_MONITOR[count];
                    if (!NativeMethods.GetPhysicalMonitorsFromHMONITOR(hMonitor, count, monitors))
                    {
                        return true;
                    }

                    foreach (var physical in monitors)
                    {
                        if (NativeMethods.GetMonitorBrightness(physical.hPhysicalMonitor, out var min, out var current, out var max))
                        {
                            list.Add(new DdcMonitor(physical, (int)min, (int)max, (int)current));
                        }
                        else
                        {
                            NativeMethods.DestroyPhysicalMonitors(1, new[] { physical });
                        }
                    }

                    return true;
                },
                IntPtr.Zero);
        }
        catch (Exception ex)
        {
            Logger.Error("Failed to enumerate DDC monitors.", ex);
        }

        return list;
    }

    public int GetBrightness() => _current;

    public bool SetBrightness(int value)
    {
        value = ClampUtil.Clamp(value, Min, Max);

        if (_disposed)
        {
            return false;
        }

        if (!NativeMethods.SetMonitorBrightness(_physicalMonitor.hPhysicalMonitor, (uint)value))
        {
            Logger.Error("Failed to set DDC brightness.");
            return false;
        }

        _current = value;
        return true;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        NativeMethods.DestroyPhysicalMonitors(1, new[] { _physicalMonitor });
    }
}
