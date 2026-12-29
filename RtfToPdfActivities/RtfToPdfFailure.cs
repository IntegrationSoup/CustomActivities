#if EXTENSION_BRIDGE_RUNNER
using System;

namespace RtfToPdfActivities
{
    // The bridge shows the Host only a sentence this library wrote on purpose. The renderer's own
    // failures are recognized here and put in fixed words: no path, document text or LibreOffice output.
    internal static class RtfToPdfFailure
    {
        internal static string Describe(string message)
        {
            message = message ?? string.Empty;
            if (message.StartsWith("A compatible LibreOffice executable could not be found.", StringComparison.Ordinal))
                return "LibreOffice was not found. Install LibreOffice on this server, or set the RTFTOPDF_LIBREOFFICE_PATH environment variable to its soffice.com or soffice.exe.";
            if (message.StartsWith("LibreOffice configured by ", StringComparison.Ordinal))
                return "LibreOffice was not found at the path in the RTFTOPDF_LIBREOFFICE_PATH environment variable.";
            if (!message.StartsWith("LibreOffice", StringComparison.Ordinal)) return null;
            if (message.Contains("LibreOffice did not finish within "))
                return "LibreOffice did not finish the conversion in time.";
            if (message.Contains("LibreOffice exited without creating a PDF file.") || message.StartsWith("LibreOffice completed without creating ", StringComparison.Ordinal))
                return "LibreOffice did not create a PDF. Check that the message is a valid RTF document.";
            if (message.Contains("LibreOffice exited with an error."))
                return "LibreOffice could not convert the RTF document.";
            return null;
        }
    }
}
#endif
