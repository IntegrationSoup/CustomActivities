using System;

namespace SftpActivities
{
    // The bridge shows the Host only a sentence this library wrote on purpose. Known failures are
    // recognized here and put in fixed words with the host, port and remote path from the step.
    // The SFTP client's own text never passes: it can hold the user name or the server's output.
    internal static class SftpFailure
    {
        internal static Exception Parameter(string sentence)
        {
#if EXTENSION_BRIDGE_RUNNER
            return new HL7Soup.Integrations.ExtensionReasonException(sentence);
#else
            return new ArgumentException(sentence);
#endif
        }

#if EXTENSION_BRIDGE_RUNNER
        internal static string Describe(Exception exception, string hostName, int port, string remotePath)
        {
            string text = string.Empty;
            for (Exception current = exception; current != null; current = current.InnerException)
                text += current.Message + "\n";
            string server = hostName + " on port " + (port > 0 ? port : 22);

            if (Has(text, "Provide either a Password or a Private Key Path."))
                return "Provide either a Password or a Private Key Path.";
            if (Has(text, "Host key does not match", "Host key wasn't verified", "host key fingerprint"))
                return "The SFTP server's host key does not match the SSH Host Key Fingerprint in this step (" + server + ").";
            if (Has(text, "private key") && Has(text, "does not contain private key", "in deprecated SSH-1 format", "supports only PuTTY format", "Unable to use key file", "does not exist or cannot be read"))
                return "The private key file could not be used. Check the Private Key Path and that the key is in PuTTY (.ppk) format.";
            if (Has(text, "Wrong passphrase"))
                return "The Private Key Passphrase is wrong.";
            if (Has(text, "Authentication failed", "Access denied", "No supported authentication methods available"))
                return "The SFTP server did not accept the sign-in (" + server + "). Check the User Name and the Password or private key.";
            if (Has(text, "Permission denied"))
                return "The SFTP server refused access to '" + remotePath + "'.";
            if (Has(text, "refused"))
                return "The SFTP server refused the connection (" + server + ").";
            if (Has(text, "\" timed out", "Connection timed out", "Timeout detected"))
                return "The SFTP server did not answer in time (" + server + ").";
            if (Has(text, "Host \"" + hostName + "\" does not exist", "Host does not exist"))
                return "The SFTP server name '" + hostName + "' could not be found.";
            if (Has(text, "No such file or directory", "File or folder '"))
                return "The remote path '" + remotePath + "' was not found on the SFTP server.";
            if (Has(text, "Network error:", "Connection has been unexpectedly closed"))
                return "The connection to the SFTP server failed (" + server + ").";
            return null;
        }

        private static bool Has(string text, params string[] phrases)
        {
            foreach (string phrase in phrases)
                if (text.IndexOf(phrase, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }
#endif
    }
}
