using AnonymizeHl7Activities;
using Popokey.ExtensionRunners;
using System;
using System.Collections.Generic;
using System.IO;

namespace AnonymizeHl7Activities.Runner
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            try
            {
                var arguments = new List<string>(args);
                string runtimeDirectory = TakeDirectory(arguments, "--runtime-directory");
                string programDataDirectory = TakeDirectory(arguments, "--program-data-directory");
                var anonymizer = new InstalledAnonymizer(runtimeDirectory, programDataDirectory, HostEngine.FromParent(arguments));
                PersistentRunnerRequestHandler handler = (operation, json) => Handle(anonymizer, operation, json);

                int? serverResult = BridgeRunner.RunIfRequested(arguments.ToArray(), handler, () => new BridgeProvider(
                    "popokey.anonymizehl7activities", "AnonymizeHl7Activities", handler, typeof(AnonymizeHl7Activity)));
                if (serverResult.HasValue) return serverResult.Value;

                if (arguments.Count != 2)
                {
                    Console.Error.WriteLine("Usage: AnonymizeHl7Runner [--runtime-directory <absolute directory>] [--program-data-directory <absolute directory>] <request.json> <response.json>");
                    return 2;
                }
                string requestPath = Path.GetFullPath(arguments[0]);
                string responsePath = Path.GetFullPath(arguments[1]);
                string response = handler("anonymize-hl7", File.ReadAllText(requestPath));
                Directory.CreateDirectory(Path.GetDirectoryName(responsePath));
                File.WriteAllText(responsePath, response);
                return 0;
            }
            catch (Exception ex)
            {
                // Messages and replacement values must not be written to diagnostic output.
                Console.Error.WriteLine("Anonymize HL7 failed (" + ex.GetType().Name + "). Check the installed product runtime, anonymizer rules, and data-table access.");
                return 1;
            }
        }

        private static string Handle(InstalledAnonymizer anonymizer, string operation, string json)
        {
            if (operation != "anonymize-hl7") throw new InvalidOperationException("Unsupported Anonymize HL7 operation.");
            try
            {
                var request = PersistentRunnerJson.Deserialize<AnonymizeHl7ActivitySupport.Request>(json);
                if (request == null || string.IsNullOrWhiteSpace(request.Message)) throw new HL7Soup.Integrations.ExtensionReasonException("An inbound HL7 message is required.");
                return PersistentRunnerJson.Serialize(new AnonymizeHl7ActivitySupport.Response { Message = anonymizer.Anonymize(request.Message) });
            }
            catch (HL7Soup.Integrations.ExtensionReasonException) { throw; }
            catch (BridgeFault) { throw; }
            catch (Exception ex)
            {
                // The version 4 pipe passes an exception's text to the Host, and the product's parser or anonymizer
                // can put message content in it. Only this library's own sentence goes back.
                throw new HL7Soup.Integrations.ExtensionReasonException("The installed HL7 Soup anonymizer could not process this message (" + ex.GetType().Name + "). Check the message and the anonymizer's configuration.");
            }
        }

        private static string TakeDirectory(List<string> arguments, string option)
        {
            int index = arguments.IndexOf(option);
            if (index < 0) return null;
            if (index + 1 == arguments.Count || !Path.IsPathRooted(arguments[index + 1]) || (Path.DirectorySeparatorChar == '\\' && Path.GetPathRoot(arguments[index + 1]).Length < 3))
                throw new ArgumentException("Directory overrides must be absolute paths.");
            string value = Path.GetFullPath(arguments[index + 1]);
            arguments.RemoveRange(index, 2);
            if (arguments.Contains(option)) throw new ArgumentException("A directory override cannot be repeated.");
            return value;
        }
    }
}
