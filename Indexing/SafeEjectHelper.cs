
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Bazaq.Native;
using Microsoft.Win32.SafeHandles;

namespace Bazaq.Indexing;

public static class SafeEjectHelper
{
    public static bool IsUsbOrRemovableDrive(char driveLetter, DriveType driveType)
    {
        if (driveType == DriveType.Removable)
            return true;

        driveLetter = char.ToUpperInvariant(driveLetter);
        try
        {
            using SafeFileHandle volHandle = Win32Native.CreateFileW(
                $"\\\\.\\{driveLetter}:",
                0,
                Win32Native.FILE_SHARE_READ | Win32Native.FILE_SHARE_WRITE | Win32Native.FILE_SHARE_DELETE,
                IntPtr.Zero,
                Win32Native.OPEN_EXISTING,
                0,
                IntPtr.Zero);

            if (!volHandle.IsInvalid)
            {
                var query = new Win32Native.STORAGE_PROPERTY_QUERY { PropertyId = 0, QueryType = 0 };
                const int outSize = 1024;
                IntPtr outBuf = Marshal.AllocHGlobal(outSize);
                try
                {
                    if (Win32Native.DeviceIoControl(
                        volHandle,
                        Win32Native.IOCTL_STORAGE_QUERY_PROPERTY,
                        ref query,
                        Marshal.SizeOf<Win32Native.STORAGE_PROPERTY_QUERY>(),
                        outBuf,
                        outSize,
                        out int bytesReturned,
                        IntPtr.Zero) &&
                        bytesReturned >= Marshal.SizeOf<Win32Native.STORAGE_DEVICE_DESCRIPTOR_HEADER>())
                    {
                        var desc = Marshal.PtrToStructure<Win32Native.STORAGE_DEVICE_DESCRIPTOR_HEADER>(outBuf);
                        if (desc.BusType is Win32Native.StorageBusTypeUsb or Win32Native.StorageBusTypeSd or Win32Native.StorageBusTypeMmc or Win32Native.StorageBusType1394 || desc.RemovableMedia != 0)
                            return true;
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(outBuf);
                }
            }
        }
        catch
        {
            // Fall back safely to DriveType
        }

        return false;
    }
    public static (bool Success, string Message) EjectDrive(char driveLetter, Action<char> releaseHandlesCallback)
    {
        driveLetter = char.ToUpperInvariant(driveLetter);

        // 1. Always release any index/watch/scan state for this drive first
        releaseHandlesCallback(driveLetter);

        // Give GC/OS a tiny moment to finalize any recently closed objects
        GC.Collect();
        GC.WaitForPendingFinalizers();

        // 2. Try PnP CM_Request_Device_EjectW (proper Windows "Safely Remove Hardware" behavior)
        try
        {
            if (TryPnPEject(driveLetter, out string? pnpError))
                return (true, $"הכונן {driveLetter}: נותק בבטחה — ניתן להוציא מהמחשב.");

            // 3. Fallback: Volume Lock + Dismount + IOCTL_STORAGE_EJECT_MEDIA
            if (TryIoctlEject(driveLetter))
                return (true, $"הכונן {driveLetter}: נותק בבטחה — ניתן להוציא מהמחשב.");

            // 4. Final fallback: Windows Shell Eject verb
            if (TryShellEject(driveLetter))
                return (true, $"הבקשה לניתוק כונן {driveLetter}: נשלחה למערכת.");

            return (false, pnpError ?? $"לא ניתן היה לנתק את כונן {driveLetter}: — ייתכן שתוכנה אחרת (כמו סייר הקבצים) פתוחה על הכונן.");
        }
        catch (Exception ex)
        {
            return (false, $"שגיאה בניתוק כונן {driveLetter}: — {ex.Message}");
        }
    }

    private static bool TryPnPEject(char driveLetter, out string? errorMessage)
    {
        errorMessage = null;
        uint devNumber;
        uint devType;

        using (SafeFileHandle volHandle = Win32Native.CreateFileW(
            $"\\\\.\\{driveLetter}:",
            Win32Native.GENERIC_READ,
            Win32Native.FILE_SHARE_READ | Win32Native.FILE_SHARE_WRITE,
            IntPtr.Zero,
            Win32Native.OPEN_EXISTING,
            0,
            IntPtr.Zero))
        {
            if (volHandle.IsInvalid)
                return false;

            if (!Win32Native.DeviceIoControl(
                volHandle,
                Win32Native.IOCTL_STORAGE_GET_DEVICE_NUMBER,
                IntPtr.Zero,
                0,
                out Win32Native.STORAGE_DEVICE_NUMBER sdn,
                Marshal.SizeOf<Win32Native.STORAGE_DEVICE_NUMBER>(),
                out _,
                IntPtr.Zero))
            {
                return false;
            }

            devNumber = sdn.DeviceNumber;
            devType = sdn.DeviceType;
        }

        Guid diskGuid = Win32Native.GUID_DEVINTERFACE_DISK;
        IntPtr hDevInfo = Win32Native.SetupDiGetClassDevsW(
            ref diskGuid,
            IntPtr.Zero,
            IntPtr.Zero,
            Win32Native.DIGCF_PRESENT | Win32Native.DIGCF_DEVICEINTERFACE);

        if (hDevInfo == new IntPtr(-1))
            return false;

        try
        {
            var ifData = new Win32Native.SP_DEVICE_INTERFACE_DATA
            {
                cbSize = (uint)Marshal.SizeOf<Win32Native.SP_DEVICE_INTERFACE_DATA>()
            };

            uint index = 0;
            while (Win32Native.SetupDiEnumDeviceInterfaces(hDevInfo, IntPtr.Zero, ref diskGuid, index++, ref ifData))
            {
                var devInfoData = new Win32Native.SP_DEVINFO_DATA
                {
                    cbSize = (uint)Marshal.SizeOf<Win32Native.SP_DEVINFO_DATA>()
                };

                Win32Native.SetupDiGetDeviceInterfaceDetailW(
                    hDevInfo, ref ifData, IntPtr.Zero, 0, out uint reqSize, ref devInfoData);

                if (reqSize == 0) continue;

                IntPtr detailBuf = Marshal.AllocHGlobal((int)reqSize);
                try
                {
                    Marshal.WriteInt32(detailBuf, IntPtr.Size == 8 ? 8 : 6);
                    if (!Win32Native.SetupDiGetDeviceInterfaceDetailW(
                        hDevInfo, ref ifData, detailBuf, reqSize, out _, ref devInfoData))
                        continue;

                    string? devicePath = Marshal.PtrToStringUni(detailBuf + 4);
                    if (string.IsNullOrEmpty(devicePath)) continue;

                    using SafeFileHandle diskHandle = Win32Native.CreateFileW(
                        devicePath,
                        0,
                        Win32Native.FILE_SHARE_READ | Win32Native.FILE_SHARE_WRITE,
                        IntPtr.Zero,
                        Win32Native.OPEN_EXISTING,
                        0,
                        IntPtr.Zero);

                    if (diskHandle.IsInvalid) continue;

                    if (!Win32Native.DeviceIoControl(
                        diskHandle,
                        Win32Native.IOCTL_STORAGE_GET_DEVICE_NUMBER,
                        IntPtr.Zero,
                        0,
                        out Win32Native.STORAGE_DEVICE_NUMBER diskSdn,
                        Marshal.SizeOf<Win32Native.STORAGE_DEVICE_NUMBER>(),
                        out _,
                        IntPtr.Zero))
                        continue;

                    if (diskSdn.DeviceNumber != devNumber || diskSdn.DeviceType != devType)
                        continue;
                }
                finally
                {
                    Marshal.FreeHGlobal(detailBuf);
                }

                // Walk up one level to USB Disk/Mass Storage parent DevInst
                uint targetDevInst = devInfoData.DevInst;
                if (Win32Native.CM_Get_Parent(out uint parentDevInst, targetDevInst, 0) == 0)
                    targetDevInst = parentDevInst;

                var vetoName = new StringBuilder(260);
                int cr = Win32Native.CM_Request_Device_EjectW(targetDevInst, out int vetoType, vetoName, 260, 0);
                if (cr == 0)
                    return true;

                // Retry on direct DevInst if parent vetoed
                cr = Win32Native.CM_Request_Device_EjectW(devInfoData.DevInst, out vetoType, vetoName, 260, 0);
                if (cr == 0)
                    return true;

                if (vetoName.Length > 0)
                    errorMessage = $"Windows דיווח שהכונן בשימוש ({vetoName}). סגור קבצים פתוחים מהכונן ונסה שוב.";

                return false;
            }
        }
        finally
        {
            Win32Native.SetupDiDestroyDeviceInfoList(hDevInfo);
        }

        return false;
    }

    private static bool TryIoctlEject(char driveLetter)
    {
        using SafeFileHandle handle = Win32Native.CreateFileW(
            $"\\\\.\\{driveLetter}:",
            Win32Native.GENERIC_READ | Win32Native.GENERIC_WRITE,
            Win32Native.FILE_SHARE_READ | Win32Native.FILE_SHARE_WRITE,
            IntPtr.Zero,
            Win32Native.OPEN_EXISTING,
            0,
            IntPtr.Zero);

        if (handle.IsInvalid)
            return false;

        bool locked = Win32Native.DeviceIoControl(
            handle, Win32Native.FSCTL_LOCK_VOLUME, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);
        if (!locked)
            return false;

        Win32Native.DeviceIoControl(
            handle, Win32Native.FSCTL_DISMOUNT_VOLUME, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);

        bool ejected = Win32Native.DeviceIoControl(
            handle, Win32Native.IOCTL_STORAGE_EJECT_MEDIA, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);

        return ejected;
    }

    private static bool TryShellEject(char driveLetter)
    {
        try
        {
            Type? shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType is null) return false;
            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic computer = shell.NameSpace(17); // ssfDRIVES
            dynamic item = computer.ParseName($"{driveLetter}:\\");
            if (item is null) return false;
            item.InvokeVerb("Eject");
            return !Directory.Exists($"{driveLetter}:\\");
        }
        catch
        {
            return false;
        }
    }
}

