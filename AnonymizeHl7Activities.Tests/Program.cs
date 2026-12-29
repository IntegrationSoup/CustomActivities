using AnonymizeHl7Activities.Runner;
using HL7Soup.Integrations.ExtensionBridge;
using Popokey.ExtensionRunners;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace AnonymizeHl7Activities.Tests
{
    // Anonymize HL7 through the real bridge provider and runner code, with a synthetic stand-in for the
    // installed HL7 Soup runtime. No real messages, data tables or product installation are used.
    internal static class Checks
    {
        private const string Id = "popokey.anonymizehl7activities";
        private const string Input = "MSH|^~\\&|Sender|Facility|Receiver|Facility|20260101120000||ADT^A01|FIXTURE1|P|2.5.1\rPID|1||12345^^^Fixture^MR||SYNTHETIC^NAME-MUST-NOT-ECHO||19800101|U\r";
        private static int checks;

        private static int Main()
        {
            string root = Path.Combine(Path.GetTempPath(), "anonymize-hl7-checks-" + Guid.NewGuid().ToString("N"));
            try
            {
                string runtime = Directory.CreateDirectory(Path.Combine(root, "runtime")).FullName;
                string fixture = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "FixtureRuntime", "bin",
                    new DirectoryInfo(AppContext.BaseDirectory).Parent.Name, new DirectoryInfo(AppContext.BaseDirectory).Name, "HL7SoupWorkflow.dll");
                if (!File.Exists(fixture)) throw new FileNotFoundException("Build FixtureRuntime first.", fixture);
                File.Copy(fixture, Path.Combine(runtime, "HL7SoupWorkflow.dll"));
                string data = Directory.CreateDirectory(Path.Combine(root, "data")).FullName;
                Directory.CreateDirectory(Path.Combine(data, "Popokey", "DataTables"));
                string noTables = Directory.CreateDirectory(Path.Combine(root, "no-tables")).FullName;
                string noRuntime = Directory.CreateDirectory(Path.Combine(root, "no-runtime")).FullName;

                var provider = Provider(runtime, data);
                var catalog = PersistentRunnerJson.Deserialize<ExtensionDescribeResult>(Call(provider, ExtensionBridgeProtocol.Describe, new ExtensionDescribeRequest { ProviderId = Id }).PayloadJson);
                Check(catalog.Extensions.Count == 1 && catalog.Extensions[0].DisplayName == "Anonymize HL7" && catalog.Extensions[0].Parameters.Count == 0, "one activity, with no settings");

                string first = Succeed(provider, Input);
                Check(first.StartsWith("MSH|^~\\&|Sender|", StringComparison.Ordinal) && first.Contains("PID|1||12345^^^Fixture^MR||Sample^Person1||19800101|U"), "the installed anonymizer's replacement comes back as the response");
                Check(!first.Contains("NAME-MUST-NOT-ECHO"), "the replaced field is gone");
                Check(Succeed(provider, Input).Contains("||Sample^Person2||"), "the anonymizer's state lasts between messages, as in HL7 Soup");
                Check(Environment.GetEnvironmentVariable("FIXTURE_ANONYMIZER_RULES") == null, "fixture uses its rules");

                Says(provider, "PID|1||x", "An HL7 message beginning with an MSH segment is required.", "a message without MSH is named");
                Says(provider, "", "An inbound HL7 message is required.", "an empty message is named");

                Says(Provider(noRuntime, data), Input, "The installed HL7 Soup runtime was not found. Install this Extension Library on the same machine as Integration Soup.", "a missing product runtime is named");
                Says(Provider(runtime, noTables), Input, "The existing HL7 Soup data-table directory is unavailable. Initialize the product's data tables and allow the service account to read them.", "missing data tables are named, and the message is not returned as if it were anonymized");
                HostEngineIsFound(runtime, data, noRuntime);
                Environment.SetEnvironmentVariable("FIXTURE_ANONYMIZER_RULES", "none");
                try { Says(Provider(runtime, data), Input, "The configured HL7 Soup anonymizer has no replacement rules. Check its existing configuration.", "an anonymizer with no rules is refused"); }
                finally { Environment.SetEnvironmentVariable("FIXTURE_ANONYMIZER_RULES", null); }

 
                string older = null;
                try { InstalledAnonymizer.RequireCompleteRules(typeof(Checks).Assembly); } catch (BridgeFault fault) { older = fault.Message; }
                Check(older != null && older.StartsWith("Anonymize HL7 needs Integration Soup version 5 beta update 4 or later."), "a product version with the incomplete anonymizer is refused, not used");

                // An exception from the product runtime can carry message text. Neither the version 4 handler nor the bridge passes it on.
                Environment.SetEnvironmentVariable("FIXTURE_ANONYMIZER_THROW", "yes");
                try
                {
                    const string fixed_ = "The installed HL7 Soup anonymizer could not process this message (FormatException). Check the message and the anonymizer's configuration.";
                    MethodInfo handle = typeof(Program).GetMethod("Handle", BindingFlags.Static | BindingFlags.NonPublic);
                    string legacy = null;
                    try { Invoke(handle, new InstalledAnonymizer(runtime, data), "anonymize-hl7", PersistentRunnerJson.Serialize(new AnonymizeHl7Activities.AnonymizeHl7ActivitySupport.Request { Message = Input })); }
                    catch (Exception exception) { legacy = exception.Message; }
                    Check(legacy == fixed_, "the version 4 handler gives its own sentence for a runtime failure (got: " + legacy + ")");
                    Says(Provider(runtime, data), Input, fixed_, "the bridge gives the same sentence for a runtime failure");
                }
                finally { Environment.SetEnvironmentVariable("FIXTURE_ANONYMIZER_THROW", null); }

                Console.WriteLine("Anonymize HL7 checks PASS: " + checks + " checks.");
                return 0;
            }
            catch (Exception exception) { Console.Error.WriteLine(exception); return 1; }
            finally { try { Directory.Delete(root, true); } catch { } }
        }

        // A 64-bit Host is not above this runner's folder: the engine is beside the program that started the runner.
        // This process stands in for the Host, so its path is really asked of the operating system.
        private static void HostEngineIsFound(string runtime, string data, string empty)
        {
            string program = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
            string engine = Path.Combine(program, HostEngine.FileName);
            string[] bridge = { "--server", "--pipe-name", "fixture", "--parent-pid", Environment.ProcessId.ToString(), "--bridge-version", "1" };
            File.Delete(engine);
            Check(HostEngine.FromParent(bridge) == null, "a parent without the engine beside it is not taken for the Host");
            File.Copy(Path.Combine(runtime, HostEngine.FileName), engine);
            try { Check(HostEngine.FromParent(bridge) == program, "the engine beside the program that started the runner is found"); }
            finally { File.Delete(engine); }
            Check(HostEngine.FromParent(new[] { "request.json", "response.json" }) == null, "a runner started by hand has no Host");
            Check(HostEngine.FromParent(new[] { "--parent-pid" }) == null && HostEngine.FromParent(new[] { "--parent-pid", "x" }) == null &&
                HostEngine.FromParent(new[] { "--parent-pid", int.MaxValue.ToString() }) == null, "a missing, unreadable or ended parent is no Host, and no error");
            Check(HostEngine.BesideProgram(Path.Combine(runtime, "Host.exe")) == runtime && HostEngine.BesideProgram(Path.Combine(empty, "Host.exe")) == null &&
                HostEngine.BesideProgram(null) == null, "only a folder that really holds the engine counts");

            Check(Succeed(Provider(null, data, runtime), Input).Contains("||Sample^Person"), "the Host's engine is used although it is nowhere above the runner");
            Says(Provider(null, data), Input, "The installed HL7 Soup runtime was not found. Install this Extension Library on the same machine as Integration Soup.", "without a Host the runner looks above itself, as before");
            Says(Provider(empty, data, runtime), Input, "The installed HL7 Soup runtime was not found. Install this Extension Library on the same machine as Integration Soup.", "a folder named with --runtime-directory still comes first");
        }

        private static BridgeProvider Provider(string runtime, string data, string host = null)
        {
            var anonymizer = new InstalledAnonymizer(runtime, data, host);
            MethodInfo handle = typeof(Program).GetMethod("Handle", BindingFlags.Static | BindingFlags.NonPublic);
            PersistentRunnerRequestHandler handler = (operation, json) => (string)Invoke(handle, anonymizer, operation, json);
            return new BridgeProvider(Id, "AnonymizeHl7Activities", handler, typeof(AnonymizeHl7Activity));
        }

        private static object Invoke(MethodInfo method, params object[] arguments)
        {
            try { return method.Invoke(null, arguments); }
            catch (TargetInvocationException exception) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception.InnerException).Throw(); throw; }
        }

        private static string Succeed(BridgeProvider provider, string text)
        {
            var response = Process(provider, text);
            if (!response.Success) throw new Exception("Failed: anonymize should succeed: " + response.ErrorMessage);
            return PersistentRunnerJson.Deserialize<ExtensionInvokeResult>(response.PayloadJson).ResponseMessage.Text;
        }

        private static void Says(BridgeProvider provider, string text, string sentence, string description)
        {
            var response = Process(provider, text);
            Check(!response.Success && response.ErrorMessage == sentence, description + " (got: " + response.ErrorMessage + ")");
            Check(!response.PayloadJson.Contains("NAME-MUST-NOT-ECHO"), description + ": the message is not echoed");
        }

        private static ExtensionResponseEnvelope Process(BridgeProvider provider, string text)
        {
            var catalog = PersistentRunnerJson.Deserialize<ExtensionDescribeResult>(Call(provider, ExtensionBridgeProtocol.Describe, new ExtensionDescribeRequest { ProviderId = Id }).PayloadJson);
            var request = new ExtensionInvokeRequest { ProviderId = Id, TypeName = catalog.Extensions.Single().TypeName, Kind = "Activity",
                SessionId = Guid.NewGuid().ToString("N"), Phase = "Prepare", DeadlineUtc = DateTimeOffset.UtcNow.AddSeconds(60).ToString("O"),
                Message = new ExtensionMessage { MessageType = 1, Text = text }, ResponseMessage = new ExtensionMessage { MessageType = 1, Text = "" } };
            Call(provider, ExtensionBridgeProtocol.Invoke, request);
            request.Phase = "Process"; request.Parameters = new List<ExtensionNamedValue>();
            var response = provider.Dispatch(Envelope(ExtensionBridgeProtocol.Invoke, request));
            if (response.Success) { request.Phase = "Close"; Call(provider, ExtensionBridgeProtocol.Invoke, request); }
            return response;
        }

        private static ExtensionRequestEnvelope Envelope<T>(string operation, T value) => new ExtensionRequestEnvelope { RequestId = Guid.NewGuid().ToString("N"), Operation = operation, PayloadJson = PersistentRunnerJson.Serialize(value) };

        private static ExtensionResponseEnvelope Call<T>(BridgeProvider provider, string operation, T value)
        {
            var response = provider.Dispatch(Envelope(operation, value)); if (!response.Success) throw new Exception(response.ErrorMessage); return response;
        }

        private static void Check(bool success, string description) { if (!success) throw new Exception("Failed: " + description); checks++; }
    }
}
