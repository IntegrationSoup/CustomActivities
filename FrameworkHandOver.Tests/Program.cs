using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Threading;
using HL7Soup.Integrations.ExtensionBridge;
using Popokey.ExtensionRunners;

namespace FrameworkHandOver.Tests
{
    // Runs the built Validate runner, as a host does, against a parser built for .NET Framework.
    // Arguments: the runner's executable and the folder that holds the stand-in parser.
    internal static class Checks
    {
        private const string Id = "popokey.validatehl7transformer";
        private const string Message = "MSH|^~\\&|A|B|C|D|20260101||ADT^A01|1|P|2.5\rPID|1||made-up";
        private static int checks;

        private static int Main(string[] args)
        {
            try
            {
                string executable = Path.GetFullPath(args[0]), parser = Path.GetFullPath(args[1]);

                using (Process runner = Start(executable, parser, out string pipe))
                {
                    int child = Validate(pipe, "Default", null);
                    Check(child != runner.Id, "another process answers for the .NET 10 runner");
                    using Process answering = Process.GetProcessById(child);
                    Check(answering.MainModule.FileName.EndsWith(@"\framework\ValidateTransformerRunner.exe", StringComparison.OrdinalIgnoreCase), "it is the .NET Framework form");
                    Validate(pipe, "No Such Profile", "The validation profile 'No Such Profile' was not found.");
                    runner.Kill();
                    Check(answering.WaitForExit(5000), "the .NET Framework form ends when the runner ends");
                }

                using (Process runner = Start(executable, parser, out string pipe))
                {
                    int child = Validate(pipe, "Default", null);
                    using Process answering = Process.GetProcessById(child);
                    answering.Kill();
                    Check(runner.WaitForExit(5000), "the runner ends when its .NET Framework form ends, so the host starts a new one");
                }
                Console.WriteLine($"Framework hand-over checks PASS: {checks} checks.");
                return 0;
            }
            catch (Exception exception) { Console.Error.WriteLine(exception); return 1; }
        }

        private static Process Start(string executable, string parser, out string pipe)
        {
            pipe = "popokey-extension-test-" + Guid.NewGuid().ToString("N");
            var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
            foreach (string argument in new[] { "--server", "--pipe-name", pipe, "--parent-pid", Environment.ProcessId.ToString(), "--bridge-version", "1", "--runtime-directory", parser })
                start.ArgumentList.Add(argument);
            return Process.Start(start);
        }

        // Prepares, processes and closes one step, and returns the process that answered.
        private static int Validate(string pipe, string profile, string expectedError)
        {
            var describe = Call(pipe, ExtensionBridgeProtocol.Describe, new ExtensionDescribeRequest { ProviderId = Id }, out _);
            var step = PersistentRunnerJson.Deserialize<ExtensionDescribeResult>(describe.PayloadJson).Extensions.Single(item => item.DisplayName == "Validate HL7 Message");
            var request = new ExtensionInvokeRequest
            {
                ProviderId = Id, TypeName = step.TypeName, Kind = "Activity", SessionId = Guid.NewGuid().ToString("N"), Phase = "Prepare",
                DeadlineUtc = DateTimeOffset.UtcNow.AddSeconds(60).ToString("O"),
                Message = new ExtensionMessage { MessageType = 1, Text = Message }, ResponseMessage = new ExtensionMessage { MessageType = 11, Text = "" }
            };
            Check(Call(pipe, ExtensionBridgeProtocol.Invoke, request, out _).Success, "the step prepares");
            request.Phase = "Process";
            request.Parameters = new List<ExtensionNamedValue> { new ExtensionNamedValue { Name = "Profile", Value = profile } };
            var response = Call(pipe, ExtensionBridgeProtocol.Invoke, request, out int answeredBy);
            Check(response.Success == (expectedError == null) && (expectedError == null || response.ErrorMessage == expectedError), "profile '" + profile + "' answered: " + (response.ErrorMessage ?? "success"));
            if (response.Success) { request.Phase = "Close"; Check(Call(pipe, ExtensionBridgeProtocol.Invoke, request, out _).Success, "the step closes"); }
            return answeredBy;
        }

        private static ExtensionResponseEnvelope Call<T>(string pipe, string operation, T payload, out int answeredBy)
        {
            var envelope = new ExtensionRequestEnvelope { RequestId = Guid.NewGuid().ToString("N"), Operation = operation, PayloadJson = PersistentRunnerJson.Serialize(payload) };
            using var client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut);
            client.Connect(30000);
            if (!GetNamedPipeServerProcessId(client.SafePipeHandle, out answeredBy)) throw new System.ComponentModel.Win32Exception();
            BridgeWire.WriteFrame(client, Encoding.UTF8.GetBytes(PersistentRunnerJson.Serialize(envelope)), ExtensionBridgeProtocol.DefaultMaxMessageBytes);
            return PersistentRunnerJson.Deserialize<ExtensionResponseEnvelope>(Encoding.UTF8.GetString(BridgeWire.ReadFrame(client, ExtensionBridgeProtocol.DefaultMaxMessageBytes)));
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out int processId);

        private static void Check(bool success, string description) { if (!success) throw new Exception("Failed: " + description); checks++; }
    }
}
