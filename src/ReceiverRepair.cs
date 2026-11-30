using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using FILETIME = System.Runtime.InteropServices.ComTypes.FILETIME;

internal static class ReceiverRepair
{
    private const string ReceiverPrefix = @"USB\VID_045E&PID_0291\";
    private const string InboxReceiverModel = @"USB\VID_045E&PID_0719";
    private const string InboxInf = "xusb22.inf";
    private const uint FailedInstall = 28;
    private const int NoMoreItems = 259;
    private const uint PresentUsbDevices = 0x06; // DIGCF_PRESENT | DIGCF_ALLCLASSES
    private const uint ClassDriver = 1;           // SPDIT_CLASSDRIVER
    private const uint EnumerateSingleInf = 0x10000;
    private const uint AllowExcludedDrivers = 0x800;

    private static int Main(string[] args)
    {
        bool checkOnly = args.Length == 1 && args[0] == "--check";
        if (args.Length != 0 && !checkOnly)
        {
            Console.Error.WriteLine("Usage: ReceiverRepair.exe [--check]");
            return 2;
        }

        try
        {
            List<string> receivers = FindReceivers(checkOnly);
            if (checkOnly && receivers.Count == 0)
            {
                Console.WriteLine("No USB receiver with hardware ID 045E:0291 is present.");
                return 1;
            }

            bool failed = false;
            bool needsReboot = false;
            foreach (string receiver in receivers)
            {
                try
                {
                    needsReboot |= BindInboxDriver(receiver, checkOnly);
                }
                catch (Exception error)
                {
                    Console.Error.WriteLine("{0}: {1}", receiver, error.Message);
                    failed = true;
                }
            }
            return failed ? 1 : (needsReboot ? 3010 : 0);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    private static List<string> FindReceivers(bool checkOnly)
    {
        IntPtr set = SetupDiGetClassDevsW(IntPtr.Zero, "USB", IntPtr.Zero, PresentUsbDevices);
        Require(set != new IntPtr(-1), "SetupDiGetClassDevs");
        var receivers = new List<string>();
        try
        {
            for (uint index = 0; ; index++)
            {
                var device = new DeviceInfo { Size = Marshal.SizeOf(typeof(DeviceInfo)) };
                if (!SetupDiEnumDeviceInfo(set, index, ref device))
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error == NoMoreItems)
                        return receivers;
                    throw new Win32Exception(error, "SetupDiEnumDeviceInfo");
                }

                uint status, problem;
                if (CM_Get_DevNode_Status(out status, out problem, device.Instance, 0) != 0 ||
                    (!checkOnly && problem != FailedInstall))
                    continue;

                var id = new StringBuilder(200);
                uint needed;
                if (!SetupDiGetDeviceInstanceIdW(set, ref device, id, id.Capacity, out needed))
                {
                    int error = Marshal.GetLastWin32Error();
                    // A USB device can disappear while the list is being enumerated.
                    if (error == 433 || error == unchecked((int)0xE000020B))
                        continue;
                    throw new Win32Exception(error, "SetupDiGetDeviceInstanceId");
                }
                string instanceId = id.ToString();
                if (instanceId.StartsWith(ReceiverPrefix, StringComparison.OrdinalIgnoreCase))
                    receivers.Add(instanceId);
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(set);
        }
    }

    private static bool BindInboxDriver(string instanceId, bool checkOnly)
    {
        uint instance, status, problem;
        if (CM_Locate_DevNodeW(out instance, instanceId, 0) != 0 ||
            CM_Get_DevNode_Status(out status, out problem, instance, 0) != 0 ||
            (!checkOnly && problem != FailedInstall))
            return false;

        string inf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF", InboxInf);
        if (!File.Exists(inf))
            throw new FileNotFoundException("The Windows inbox receiver INF is missing.", inf);

        IntPtr set = SetupDiCreateDeviceInfoList(IntPtr.Zero, IntPtr.Zero);
        Require(set != new IntPtr(-1), "SetupDiCreateDeviceInfoList");
        try
        {
            var device = new DeviceInfo { Size = Marshal.SizeOf(typeof(DeviceInfo)) };
            Require(SetupDiOpenDeviceInfoW(set, instanceId, IntPtr.Zero, 0, ref device), "SetupDiOpenDeviceInfo");
            if (device.Instance != instance)
                return false;

            var parameters = new InstallParameters { Size = Marshal.SizeOf(typeof(InstallParameters)) };
            Require(SetupDiGetDeviceInstallParamsW(set, ref device, ref parameters), "SetupDiGetDeviceInstallParams");
            parameters.Flags |= EnumerateSingleInf;
            parameters.FlagsEx |= AllowExcludedDrivers;
            parameters.DriverPath = inf;
            Require(SetupDiSetDeviceInstallParamsW(set, ref device, ref parameters), "SetupDiSetDeviceInstallParams");
            Require(SetupDiBuildDriverInfoList(set, ref device, ClassDriver), "SetupDiBuildDriverInfoList");

            for (uint index = 0; ; index++)
            {
                var driver = new DriverInfo { Size = Marshal.SizeOf(typeof(DriverInfo)) };
                if (!SetupDiEnumDriverInfoW(set, ref device, ClassDriver, index, ref driver))
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error == NoMoreItems)
                        throw new InvalidOperationException("The expected Microsoft receiver entry was not found in " + InboxInf + ".");
                    throw new Win32Exception(error, "SetupDiEnumDriverInfo");
                }
                if (!IsInboxReceiverDriver(set, ref device, ref driver))
                    continue;

                if (checkOnly)
                {
                    Console.WriteLine("{0}: problem code {1}; eligible driver: {2} ({3}).",
                        instanceId, problem, driver.Description, InboxInf);
                    return false;
                }

                // Recheck the same device immediately before changing its driver.
                uint currentInstance;
                if (CM_Locate_DevNodeW(out currentInstance, instanceId, 0) != 0 ||
                    currentInstance != instance ||
                    CM_Get_DevNode_Status(out status, out problem, currentInstance, 0) != 0 ||
                    problem != FailedInstall)
                    return false;

                bool reboot;
                Require(DiInstallDevice(IntPtr.Zero, set, ref device, ref driver, 0, out reboot), "DiInstallDevice");
                Console.WriteLine("{0}: selected {1} ({2}).", instanceId, driver.Description, InboxInf);
                return reboot;
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(set);
        }
    }

    private static bool IsInboxReceiverDriver(IntPtr set, ref DeviceInfo device, ref DriverInfo driver)
    {
        if (!string.Equals(driver.Provider, "Microsoft", StringComparison.OrdinalIgnoreCase))
            return false;

        const int BufferSize = 4096;
        IntPtr buffer = Marshal.AllocHGlobal(BufferSize);
        try
        {
            Marshal.WriteInt32(buffer, Marshal.SizeOf(typeof(DriverDetail)));
            uint needed;
            Require(SetupDiGetDriverInfoDetailW(set, ref device, ref driver, buffer, BufferSize, out needed),
                "SetupDiGetDriverInfoDetail");
            var detail = (DriverDetail)Marshal.PtrToStructure(buffer, typeof(DriverDetail));
            if (detail.CompatibleIdsOffset <= 1)
                return false;

            int idOffset = Marshal.OffsetOf(typeof(DriverDetail), "HardwareId").ToInt32();
            int idLength = checked((int)detail.CompatibleIdsOffset - 1);
            if (idLength > (BufferSize - idOffset) / sizeof(char))
                return false;

            string id = Marshal.PtrToStringUni(IntPtr.Add(buffer, idOffset), idLength);
            return string.Equals(id, InboxReceiverModel, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(Path.GetFileName(detail.InfFile), InboxInf, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(detail.Section, "CC_Install", StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static void Require(bool success, string operation)
    {
        if (!success)
        {
            int error = Marshal.GetLastWin32Error();
            throw new Win32Exception(error, operation + " (0x" + error.ToString("X8") + "): " +
                new Win32Exception(error).Message);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceInfo
    {
        public int Size;
        public Guid ClassGuid;
        public uint Instance;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct InstallParameters
    {
        public int Size;
        public uint Flags, FlagsEx;
        public IntPtr Parent, Handler, Context, Queue, ClassReserved;
        public uint Reserved;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DriverPath;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DriverInfo
    {
        public int Size;
        public uint DriverType;
        public IntPtr Reserved;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Description;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Manufacturer;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Provider;
        public FILETIME Date;
        public ulong Version;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DriverDetail
    {
        public int Size;
        public FILETIME Date;
        public uint CompatibleIdsOffset, CompatibleIdsLength;
        public IntPtr Reserved;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Section;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string InfFile;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Description;
        public ushort HardwareId;
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Locate_DevNodeW(out uint instance, string id, uint flags);
    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_DevNode_Status(out uint status, out uint problem, uint instance, uint flags);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(IntPtr classGuid, string enumerator, IntPtr parent, uint flags);
    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern IntPtr SetupDiCreateDeviceInfoList(IntPtr classGuid, IntPtr parent);
    [DllImport("setupapi.dll")]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref DeviceInfo device);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInstanceIdW(IntPtr set, ref DeviceInfo device,
        StringBuilder instanceId, int size, out uint needed);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool SetupDiOpenDeviceInfoW(IntPtr set, string id, IntPtr parent, uint flags, ref DeviceInfo device);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInstallParamsW(IntPtr set, ref DeviceInfo device, ref InstallParameters parameters);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool SetupDiSetDeviceInstallParamsW(IntPtr set, ref DeviceInfo device, ref InstallParameters parameters);
    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiBuildDriverInfoList(IntPtr set, ref DeviceInfo device, uint type);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool SetupDiEnumDriverInfoW(IntPtr set, ref DeviceInfo device, uint type, uint index, ref DriverInfo driver);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool SetupDiGetDriverInfoDetailW(IntPtr set, ref DeviceInfo device, ref DriverInfo driver,
        IntPtr detail, uint size, out uint needed);
    [DllImport("newdev.dll", SetLastError = true)]
    private static extern bool DiInstallDevice(IntPtr parent, IntPtr set, ref DeviceInfo device, ref DriverInfo driver,
        uint flags, out bool reboot);
}
