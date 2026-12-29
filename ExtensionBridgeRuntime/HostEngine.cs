using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Popokey.ExtensionRunners
{
    // Finds the folder that holds the installed product's engine for the runners that use it.
    // A 64-bit product is under "Program Files" and these runners are under "Program Files (x86)",
    // so the runner's own place says nothing about the product's. The program that started the runner does.
    internal static class HostEngine
    {
        internal const string FileName = "HL7SoupWorkflow.dll";

        // The folder of the program that started this runner, when the engine lies beside that program. Otherwise null.
        internal static string FromParent(IReadOnlyList<string> arguments)
        {
            for (int index = 0; index + 1 < arguments.Count; index++)
            {
                if (!string.Equals(arguments[index], "--parent-pid", StringComparison.OrdinalIgnoreCase)) continue;
                return int.TryParse(arguments[index + 1], out int parent) && parent > 0 ? BesideProgram(ProgramOf(parent)) : null;
            }
            return null;
        }

        internal static string BesideProgram(string program)
        {
            if (string.IsNullOrEmpty(program)) return null;
            string directory = Path.GetDirectoryName(program);
            return !string.IsNullOrEmpty(directory) && File.Exists(Path.Combine(directory, FileName)) ? directory : null;
        }

        private static string ProgramOf(int processId)
        {
            try
            {
#if !NETFRAMEWORK
                if (!OperatingSystem.IsWindows())
                {
                    using (Process process = Process.GetProcessById(processId)) return process.MainModule?.FileName;
                }
#endif
                // Process.MainModule reads the other process's memory. This asks for its path only, which a
                // service account may do for the service that started it, whether either is 32-bit or 64-bit.
                IntPtr handle = OpenProcess(QueryLimitedInformation, false, processId);
                if (handle == IntPtr.Zero) return null;
                try
                {
                    var path = new StringBuilder(32768);
                    int length = path.Capacity;
                    return QueryFullProcessImageName(handle, 0, path, ref length) ? path.ToString(0, length) : null;
                }
                finally { CloseHandle(handle); }
            }
            // A parent that has ended or can't be asked leaves the runner's own place as the only guide.
            catch (Exception exception) when (exception is ArgumentException || exception is InvalidOperationException ||
                exception is System.ComponentModel.Win32Exception || exception is NotSupportedException) { return null; }
        }

        private const int QueryLimitedInformation = 0x1000;
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(int access, bool inherit, int processId);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW")]
        private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder path, ref int length);
    }
}
