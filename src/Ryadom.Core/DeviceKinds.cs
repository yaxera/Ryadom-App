using System.Runtime.InteropServices;

namespace Ryadom.Core;

public static class DeviceKinds
{
    public const string Desktop = "desktop";
    public const string Laptop = "laptop";
    public const string Phone = "phone";
    public const string Tv = "tv";

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    public static string Normalize(string? value)
    {
        if (string.Equals(value, Phone, StringComparison.OrdinalIgnoreCase))
        {
            return Phone;
        }

        if (string.Equals(value, Laptop, StringComparison.OrdinalIgnoreCase))
        {
            return Laptop;
        }

        if (string.Equals(value, Tv, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(value, "television", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(value, "androidtv", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(value, "yaos", StringComparison.OrdinalIgnoreCase))
        {
            return Tv;
        }

        return Desktop;
    }

    public static string Current()
    {
        if (OperatingSystem.IsAndroid())
        {
            return Phone;
        }

        if (!OperatingSystem.IsWindows())
        {
            return Desktop;
        }

        try
        {
            if (GetSystemPowerStatus(out var status))
            {
                // 128 means "no system battery"; 255 means unknown.
                if (status.BatteryFlag is not 128 and not 255)
                {
                    return Laptop;
                }
            }
        }
        catch
        {
        }

        return Desktop;
    }
}
