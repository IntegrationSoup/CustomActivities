using System;

namespace HL7Soup.Functions
{
    public interface IEnvironmentFunctions { }
    public class EnvironmentFunctionsWithoutUI : IEnvironmentFunctions { }

    public static class EnvironmentFunctions
    {
        private static IEnvironmentFunctions instance;
        public static void SetInstance(IEnvironmentFunctions value) { instance = value; }
        public static IEnvironmentFunctions Instance { get { return instance ?? throw new Exception("Not set."); } }
    }

    // The base type exists only in .NET Framework's own System.dll, so .NET 10 cannot load this class.
    public sealed class FrameworkOnlySettings : System.Configuration.ApplicationSettingsBase { }

    public sealed class HL7V2MessageType : IDisposable
    {
        private static readonly FrameworkOnlySettings Settings = new FrameworkOnlySettings();
        public HL7V2MessageType(string text, object options) { GC.KeepAlive(Settings); GC.KeepAlive(EnvironmentFunctions.Instance); }
        public string ValidateWithHighlighters(string profileName)
        {
            if (profileName != "Default") throw new Exception("No highlighters found for profile " + profileName);
            return "{\"Errors\":[]}";
        }
        public object GetSegment(string name) { return null; }
        public void Dispose() { }
    }
}
