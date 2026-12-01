using Popokey.ExtensionRunners;
using System;
using System.Runtime.Serialization;

namespace AnonymizeHl7Activities
{
    internal static class AnonymizeHl7ActivitySupport
    {
        private static readonly PersistentRunnerClient Runner = new PersistentRunnerClient("Anonymize HL7 runner");

        internal static string Anonymize(string message)
        {
            if (string.IsNullOrWhiteSpace(message))
#if EXTENSION_BRIDGE_RUNNER
                throw new HL7Soup.Integrations.ExtensionReasonException("An inbound HL7 message is required.");
#else
                throw new ArgumentException("An inbound HL7 message is required.");
#endif

            string executable = PersistentRunnerExecutableResolver.ResolveExecutablePath(
                typeof(AnonymizeHl7Activity), "ANONYMIZEHL7_RUNNER_PATH",
                "AnonymizeHl7Runner", "AnonymizeHl7Runner.exe", "Anonymize HL7 runner");
            Response response = Runner.Invoke<Request, Response>(executable, "anonymize-hl7",
                new Request { Message = message }, 600000);
            if (response == null || response.Message == null)
                throw new InvalidOperationException("The Anonymize HL7 runner did not return a message.");
            return response.Message;
        }

        [DataContract]
        internal sealed class Request
        {
            [DataMember(Order = 1)]
            public string Message { get; set; }
        }

        [DataContract]
        internal sealed class Response
        {
            [DataMember(Order = 1)]
            public string Message { get; set; }
        }
    }
}
