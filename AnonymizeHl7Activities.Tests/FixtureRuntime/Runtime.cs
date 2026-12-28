using System;
using System.Collections.Generic;

namespace HL7Soup.Functions
{
    public class EnvironmentFunctionsWithoutUI
    {
        public virtual string ProgramDataPath { get; set; } = "/fixture-default-program-data";
        public virtual string LocalApplicationDataPath { get; set; } = "/fixture-default-local-data";
        public virtual string ApplicationDataPath { get; set; } = "/fixture-default-app-data";
    }

    public static class EnvironmentFunctions
    {
        public static EnvironmentFunctionsWithoutUI Current { get; private set; }
        public static void SetInstance(EnvironmentFunctionsWithoutUI environment) { Current = environment; }
    }
}

namespace HL7Soup
{
    public class Message : IDisposable
    {
        internal string Text;
        public Message(string text, bool isShown) { Text = text; }
        public override string ToString() => Text;
        public void Dispose() { }
    }
}

namespace HL7Soup.Workflow.Anon
{
    // The runner looks for this type: product versions without it leave parts of names in place.
    internal static class AnonymizerRuleCompletion { }

    // Replaces PID-5 (patient name) with a numbered synthetic name, as the real anonymizer advances its table rows.
    public sealed class Anonymizer
    {
        private int used;
        public static Anonymizer Instance { get; } = new Anonymizer();
        public Dictionary<string, List<string>> Replacements => Environment.GetEnvironmentVariable("FIXTURE_ANONYMIZER_RULES") == "none"
            ? new Dictionary<string, List<string>>()
            : new Dictionary<string, List<string>> { ["PID-5"] = new List<string> { "Sample^Person" } };

        public void Anonymize(Message message)
        {
            if (Environment.GetEnvironmentVariable("FIXTURE_ANONYMIZER_THROW") == "yes")
                throw new FormatException("Cannot parse " + message.Text);
            used++;
            string[] segments = message.Text.Split('\r');
            for (int index = 0; index < segments.Length; index++)
            {
                if (!segments[index].StartsWith("PID|", StringComparison.Ordinal)) continue;
                string[] fields = segments[index].Split('|');
                if (fields.Length > 5) fields[5] = "Sample^Person" + used;
                segments[index] = string.Join("|", fields);
            }
            message.Text = string.Join("\r", segments);
        }
    }
}
