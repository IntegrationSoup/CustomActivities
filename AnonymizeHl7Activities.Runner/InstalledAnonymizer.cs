using Popokey.ExtensionRunners;
using System;
using System.Collections;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
#if !NETFRAMEWORK
using System.Runtime.Loader;
#endif

namespace AnonymizeHl7Activities.Runner
{
    internal sealed class InstalledAnonymizer
    {
        private readonly object gate = new object();
        private readonly string requestedRuntimeDirectory;
        private readonly string programDataDirectory;
        private readonly string hostDirectory;
        private Assembly runtime;
        private ConstructorInfo messageConstructor;
        private MethodInfo anonymize;
        private object anonymizer;

        internal InstalledAnonymizer(string runtimeDirectory, string programDataDirectory, string hostDirectory = null)
        {
            requestedRuntimeDirectory = runtimeDirectory;
            this.programDataDirectory = programDataDirectory;
            this.hostDirectory = hostDirectory;
        }

        internal string Anonymize(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Length < 8 || !text.StartsWith("MSH", StringComparison.Ordinal))
                throw new HL7Soup.Integrations.ExtensionReasonException("An HL7 message beginning with an MSH segment is required.");

            lock (gate)
            {
                EnsureRuntime();
                object message = null;
                try
                {
                    message = messageConstructor.Invoke(new object[] { text, false });
                    anonymize.Invoke(anonymizer, new[] { message });
                    return message.ToString();
                }
                catch (TargetInvocationException ex)
                {
                    ExceptionDispatchInfo.Capture(ex.InnerException ?? ex).Throw();
                    throw;
                }
                finally { (message as IDisposable)?.Dispose(); }
            }
        }

        private void EnsureRuntime()
        {
            if (anonymizer != null) return;
            string directory = ResolveRuntimeDirectory();
            string path = Path.Combine(directory, "HL7SoupWorkflow.dll");
            try
            {
                if (runtime == null)
                {
#if NETFRAMEWORK
                    AppDomain.CurrentDomain.AssemblyResolve += (_, name) =>
                    {
                        string dependency = Path.Combine(directory, new AssemblyName(name.Name).Name + ".dll");
                        return File.Exists(dependency) ? Assembly.LoadFrom(dependency) : null;
                    };
                    runtime = Assembly.LoadFrom(path);
#else
                    AssemblyLoadContext.Default.Resolving += (_, name) =>
                    {
                        string dependency = Path.Combine(directory, name.Name + ".dll");
                        return File.Exists(dependency) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(dependency) : null;
                    };
                    runtime = AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
#endif
                }

                RequireCompleteRules(runtime);

                Type environmentType = runtime.GetType("HL7Soup.Functions.EnvironmentFunctionsWithoutUI", true);
                object environment = Activator.CreateInstance(environmentType);
                if (programDataDirectory != null)
                {
                    environmentType.GetProperty("ProgramDataPath").SetValue(environment, programDataDirectory);
                    environmentType.GetProperty("LocalApplicationDataPath").SetValue(environment, programDataDirectory);
                    environmentType.GetProperty("ApplicationDataPath").SetValue(environment, programDataDirectory);
                }
                string dataRoot = (string)environmentType.GetProperty("ProgramDataPath").GetValue(environment);
                if (!Directory.Exists(Path.Combine(dataRoot, "Popokey", "DataTables")))
                    throw new BridgeFault("Unavailable", "NotStarted", "The existing HL7 Soup data-table directory is unavailable. Initialize the product's data tables and allow the service account to read them.");
                runtime.GetType("HL7Soup.Functions.EnvironmentFunctions", true).GetMethod("SetInstance").Invoke(null, new[] { environment });

                Type messageType = runtime.GetType("HL7Soup.Message", true);
                messageConstructor = messageType.GetConstructor(new[] { typeof(string), typeof(bool) });
                Type anonymizerType = runtime.GetType("HL7Soup.Workflow.Anon.Anonymizer", true);
                object candidate = anonymizerType.GetProperty("Instance").GetValue(null);
                IDictionary rules = anonymizerType.GetProperty("Replacements").GetValue(candidate) as IDictionary;
                if (rules == null || rules.Count == 0)
                    throw new BridgeFault("Unavailable", "NotStarted", "The configured HL7 Soup anonymizer has no replacement rules. Check its existing configuration.");
                anonymize = anonymizerType.GetMethod("Anonymize", new[] { messageType });
                if (messageConstructor == null || anonymize == null)
                    throw new BridgeFault("Unavailable", "NotStarted", "The installed HL7 Soup runtime does not expose the supported anonymizer API.");
                anonymizer = candidate;
            }
            catch (TargetInvocationException ex)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException ?? ex).Throw();
                throw;
            }
        }

        // Older product versions leave parts of names, telephone numbers and addresses in place. The type that
        // completes the rules came with the correction, so its absence means an older version, version 4 included.
        internal static void RequireCompleteRules(Assembly product)
        {
            if (product.GetType("HL7Soup.Workflow.Anon.AnonymizerRuleCompletion", false) == null)
                throw new BridgeFault("Unavailable", "NotStarted", "Anonymize HL7 needs Integration Soup version 5 beta update 4 or later. The anonymizer in the installed version can leave parts of names, telephone numbers and addresses in place.");
        }

        private string ResolveRuntimeDirectory()
        {
            if (requestedRuntimeDirectory != null)
            {
                if (File.Exists(Path.Combine(requestedRuntimeDirectory, "HL7SoupWorkflow.dll"))) return requestedRuntimeDirectory;
            }
            else
            {
                // The Host that started this runner has the engine beside it, wherever each of them is installed.
                if (hostDirectory != null) return hostDirectory;
                // Legacy runners are two levels below the host; registered v5
                // payloads are four levels below it. Never copy the runtime here.
                DirectoryInfo directory = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
                for (int depth = 0; directory != null && depth <= 4; depth++, directory = directory.Parent)
                    if (File.Exists(Path.Combine(directory.FullName, "HL7SoupWorkflow.dll"))) return directory.FullName;
            }
            throw new BridgeFault("Unavailable", "NotStarted", "The installed HL7 Soup runtime was not found. Install this Extension Library on the same machine as Integration Soup.");
        }
    }
}
