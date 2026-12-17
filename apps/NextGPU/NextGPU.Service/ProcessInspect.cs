using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace NextGPU.Service;

internal static class ProcessInspect
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint ProcessVmRead = 0x0010;
    private const uint ProcessQueryInformation = 0x0400;
    private const int ProcessBasicInformation = 0;
    private const int ProcessCommandLineInformation = 60;

    public static string? TryGetImagePath(int pid)
    {
        if (pid <= 0)
            return null;

        IntPtr handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (handle == IntPtr.Zero)
            return null;

        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            if (!QueryFullProcessImageName(handle, 0, sb, ref size))
                return null;
            return sb.ToString();
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    public static int TryGetParentPid(int pid)
    {
        IntPtr handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (handle == IntPtr.Zero)
            return 0;

        try
        {
            var info = new PROCESS_BASIC_INFORMATION();
            int status = NtQueryInformationProcess(handle, ProcessBasicInformation, ref info, Marshal.SizeOf<PROCESS_BASIC_INFORMATION>(), out _);
            if (status != 0)
                return 0;
            return info.InheritedFromUniqueProcessId.ToInt32();
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    public static string? TryGetCommandLine(int pid)
    {
        IntPtr handle = OpenProcess(ProcessQueryLimitedInformation | ProcessVmRead | ProcessQueryInformation, false, pid);
        if (handle == IntPtr.Zero)
            handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (handle == IntPtr.Zero)
            return null;

        try
        {
            int status = NtQueryInformationProcessBuffer(handle, ProcessCommandLineInformation, IntPtr.Zero, 0, out int needed);
            if (needed <= 0)
                needed = 32 * 1024;

            IntPtr buffer = Marshal.AllocHGlobal(needed);
            try
            {
                status = NtQueryInformationProcessBuffer(handle, ProcessCommandLineInformation, buffer, needed, out needed);
                if (status != 0)
                    return null;

                var unicode = Marshal.PtrToStructure<UNICODE_STRING>(buffer);
                if (unicode.Buffer == IntPtr.Zero || unicode.Length == 0)
                    return "";
                return Marshal.PtrToStringUni(unicode.Buffer, unicode.Length / 2);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch
        {
            return null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    public static string? TryGetCurrentDirectory(int pid)
    {
        IntPtr handle = OpenProcess(ProcessQueryInformation | ProcessVmRead, false, pid);
        if (handle == IntPtr.Zero)
            return null;

        try
        {
            var info = new PROCESS_BASIC_INFORMATION();
            int status = NtQueryInformationProcess(handle, ProcessBasicInformation, ref info, Marshal.SizeOf<PROCESS_BASIC_INFORMATION>(), out _);
            if (status != 0 || info.PebBaseAddress == IntPtr.Zero)
                return null;

            // PEB.ProcessParameters is at 0x20 on x64.
            if (!ReadPointer(handle, IntPtr.Add(info.PebBaseAddress, 0x20), out IntPtr parameters) || parameters == IntPtr.Zero)
                return null;

            // RTL_USER_PROCESS_PARAMETERS.CurrentDirectory.DosPath is UNICODE_STRING at 0x38 on x64.
            var dosPath = new UNICODE_STRING();
            if (!ReadStruct(handle, IntPtr.Add(parameters, 0x38), ref dosPath))
                return null;
            if (dosPath.Buffer == IntPtr.Zero || dosPath.Length == 0 || dosPath.Length > 2048)
                return null;

            byte[] chars = new byte[dosPath.Length];
            if (!ReadProcessMemory(handle, dosPath.Buffer, chars, chars.Length, out _))
                return null;
            string cwd = Encoding.Unicode.GetString(chars).TrimEnd('\0');
            return string.IsNullOrWhiteSpace(cwd) ? null : cwd;
        }
        catch
        {
            return null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    public static IntPtr TryOpenForExit(int pid)
    {
        const uint synchronize = 0x00100000;
        return OpenProcess(ProcessQueryLimitedInformation | synchronize, false, pid);
    }

    public static void Close(IntPtr handle)
    {
        if (handle != IntPtr.Zero)
            CloseHandle(handle);
    }

    public static bool TryGetExitCode(IntPtr handle, out int exitCode)
    {
        exitCode = -1;
        if (handle == IntPtr.Zero)
            return false;
        if (!GetExitCodeProcess(handle, out uint code))
            return false;
        if (code == 259)
            return false;
        exitCode = unchecked((int)code);
        return true;
    }

    public static bool TryGetExitCode(int pid, out int exitCode)
    {
        exitCode = -1;
        IntPtr handle = TryOpenForExit(pid);
        if (handle == IntPtr.Zero)
            return false;
        try
        {
            return TryGetExitCode(handle, out exitCode);
        }
        finally
        {
            Close(handle);
        }
    }

    private static bool ReadPointer(IntPtr process, IntPtr address, out IntPtr value)
    {
        value = IntPtr.Zero;
        byte[] buf = new byte[IntPtr.Size];
        if (!ReadProcessMemory(process, address, buf, buf.Length, out _))
            return false;
        value = IntPtr.Size == 8
            ? new IntPtr(BitConverter.ToInt64(buf, 0))
            : new IntPtr(BitConverter.ToInt32(buf, 0));
        return true;
    }

    private static bool ReadStruct<T>(IntPtr process, IntPtr address, ref T value) where T : struct
    {
        int size = Marshal.SizeOf<T>();
        byte[] buf = new byte[size];
        if (!ReadProcessMemory(process, address, buf, size, out _))
            return false;
        IntPtr tmp = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.Copy(buf, 0, tmp, size);
            value = Marshal.PtrToStructure<T>(tmp);
            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(tmp);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_BASIC_INFORMATION
    {
        public IntPtr Reserved1;
        public IntPtr PebBaseAddress;
        public IntPtr Reserved2_0;
        public IntPtr Reserved2_1;
        public IntPtr UniqueProcessId;
        public IntPtr InheritedFromUniqueProcessId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UNICODE_STRING
    {
        public ushort Length;
        public ushort MaximumLength;
        public IntPtr Buffer;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "QueryFullProcessImageNameW")]
    private static extern bool QueryFullProcessImageName(IntPtr hProcess, int dwFlags, StringBuilder lpExeName, ref int lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, int dwSize, out IntPtr lpNumberOfBytesRead);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(
        IntPtr processHandle,
        int processInformationClass,
        ref PROCESS_BASIC_INFORMATION processInformation,
        int processInformationLength,
        out int returnLength);

    [DllImport("ntdll.dll", EntryPoint = "NtQueryInformationProcess")]
    private static extern int NtQueryInformationProcessBuffer(
        IntPtr processHandle,
        int processInformationClass,
        IntPtr processInformation,
        int processInformationLength,
        out int returnLength);
}
