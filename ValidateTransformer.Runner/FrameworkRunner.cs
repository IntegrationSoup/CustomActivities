#if !NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Threading;
using System.Threading.Tasks;

namespace ValidateTransformer.Runner
{
    // The registered runner is a .NET 10 program. A version 4 host's HL7 parser is built for .NET
    // Framework, which .NET 10 cannot run. On such a host this program starts its own .NET Framework
    // form, which serves the same pipe, and stays as its parent until it ends.
    internal static class FrameworkRunner
    {
        internal static string ExecutablePath => Path.Combine(AppContext.BaseDirectory, "framework", "ValidateTransformerRunner.exe");

        // Reads the assembly's metadata only. Nothing from the host is loaded or run here.
        internal static bool IsFrameworkAssembly(string path)
        {
            if (!File.Exists(path)) return false;
            using var file = File.OpenRead(path);
            using var image = new PEReader(file);
            if (!image.HasMetadata) return false;
            MetadataReader reader = image.GetMetadataReader();
            foreach (CustomAttributeHandle handle in reader.GetAssemblyDefinition().GetCustomAttributes())
            {
                CustomAttribute attribute = reader.GetCustomAttribute(handle);
                if (attribute.Constructor.Kind != HandleKind.MemberReference) continue;
                EntityHandle parent = reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent;
                if (parent.Kind != HandleKind.TypeReference ||
                    !reader.StringComparer.Equals(reader.GetTypeReference((TypeReferenceHandle)parent).Name, "TargetFrameworkAttribute")) continue;
                BlobReader value = reader.GetBlobReader(attribute.Value);
                return value.ReadUInt16() == 1 && (value.ReadSerializedString() ?? "").StartsWith(".NETFramework,", StringComparison.Ordinal);
            }
            // The assembly does not name its framework: only .NET Framework assemblies are built on mscorlib alone.
            var references = reader.AssemblyReferences.Select(item => reader.GetString(reader.GetAssemblyReference(item).Name)).ToList();
            return references.Contains("mscorlib") && !references.Contains("System.Runtime") && !references.Contains("netstandard");
        }

        // The child watches this process, not the host, so it also ends when the host ends only this one.
        internal static List<string> ChildArguments(IReadOnlyList<string> arguments, int ownProcessId, string runtimeDirectory, out int hostProcessId)
        {
            var child = new List<string>(arguments);
            int index = child.IndexOf("--parent-pid");
            if (index < 0 || index + 1 >= child.Count || !int.TryParse(child[index + 1], out hostProcessId) || hostProcessId <= 0)
                throw new ArgumentException("Bridge mode requires the host's process identifier.");
            child[index + 1] = ownProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            child.Add("--runtime-directory");
            child.Add(runtimeDirectory);
            return child;
        }

        internal static int Run(IReadOnlyList<string> arguments, string runtimeDirectory)
        {
            List<string> childArguments = ChildArguments(arguments, Environment.ProcessId, runtimeDirectory, out int hostProcessId);
            if (!File.Exists(ExecutablePath)) throw new FileNotFoundException("The .NET Framework form of this runner is missing. Repair the Validate HL7 extension.");
            using Process host = Process.GetProcessById(hostProcessId);
            var start = new ProcessStartInfo(ExecutablePath) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(ExecutablePath) };
            foreach (string argument in childArguments) start.ArgumentList.Add(argument);
            using Process child = Process.Start(start) ?? throw new InvalidOperationException("The .NET Framework form of this runner did not start.");
            Task.WaitAny(child.WaitForExitAsync(), host.WaitForExitAsync());
            // The host has gone first: the child sees this process end and stops by itself.
            return child.HasExited ? child.ExitCode : 0;
        }
    }
}
#endif
