using RtfToPdfActivities;
using SftpActivities;
using System;

// A failed SFTP or RTF to PDF step says why, in the library's own words. The SFTP client's and
// LibreOffice's text never passes. The sample texts are those of WinSCP 6.5.5 and of the renderer.
int checks = 0;
void Check(string actual, string expected, string what) { if (actual != expected) throw new Exception(what + ": " + (actual ?? "(masked)")); checks++; }
string Sftp(string text, Exception inner = null) => SftpFailure.Describe(new InvalidOperationException(text, inner), "sftp.example.test", 2222, "/in/a.hl7");
const string server = "sftp.example.test on port 2222";

Check(Sftp("Network error: Connection to \"sftp.example.test\" refused."), "The SFTP server refused the connection (" + server + ").", "refused");
Check(Sftp("Connection failed.", new Exception("Network error: Connection to \"sftp.example.test\" refused.")), "The SFTP server refused the connection (" + server + ").", "refused, in the inner exception");
Check(Sftp("Network error: Connection to \"sftp.example.test\" timed out."), "The SFTP server did not answer in time (" + server + ").", "timed out");
Check(Sftp("Host \"sftp.example.test\" does not exist."), "The SFTP server name 'sftp.example.test' could not be found.", "unknown name");
Check(Sftp("Host key does not match configured key fingerprint ssh-rsa 2048 secretprint."), "The SFTP server's host key does not match the SSH Host Key Fingerprint in this step (" + server + ").", "host key");
Check(Sftp("Using username \"maria\". Access denied. Authentication failed."), "The SFTP server did not accept the sign-in (" + server + "). Check the User Name and the Password or private key.", "sign-in");
Check(Sftp("Cannot create remote file '/in/a.hl7'. Permission denied. Error code: 3"), "The SFTP server refused access to '/in/a.hl7'.", "permission");
Check(Sftp("Can't get attributes of file '/in/a.hl7'. No such file or directory. Error code: 2"), "The remote path '/in/a.hl7' was not found on the SFTP server.", "missing path");
Check(Sftp("Provide either a Password or a Private Key Path."), "Provide either a Password or a Private Key Path.", "no credential");
Check(Sftp("Something else with password=hunter2"), null, "anything else stays masked");
Check(SftpFailure.Parameter("Parameter 'Host Name' is required.").GetType().Name, "ExtensionReasonException", "a parameter fault is passed on");

Check(RtfToPdfFailure.Describe("A compatible LibreOffice executable could not be found. Install LibreOffice, or set RTFTOPDF_LIBREOFFICE_PATH to soffice.com or soffice.exe."),
    "LibreOffice was not found. Install LibreOffice on this server, or set the RTFTOPDF_LIBREOFFICE_PATH environment variable to its soffice.com or soffice.exe.", "no LibreOffice");
Check(RtfToPdfFailure.Describe("LibreOffice configured by RTFTOPDF_LIBREOFFICE_PATH was not found at 'C:\\private\\soffice.exe'."),
    "LibreOffice was not found at the path in the RTFTOPDF_LIBREOFFICE_PATH environment variable.", "wrong setting");
Check(RtfToPdfFailure.Describe("LibreOffice path: C:\\x; reason: LibreOffice did not finish within 120 seconds."), "LibreOffice did not finish the conversion in time.", "too slow");
Check(RtfToPdfFailure.Describe("LibreOffice path: C:\\x; exit code: 0; reason: LibreOffice exited without creating a PDF file.; stdout: patient"), "LibreOffice did not create a PDF. Check that the message is a valid RTF document.", "no PDF");
Check(RtfToPdfFailure.Describe("LibreOffice path: C:\\x; exit code: 1; reason: LibreOffice exited with an error.; stderr: patient"), "LibreOffice could not convert the RTF document.", "an error");
Check(RtfToPdfFailure.Describe("Access to the path 'C:\\private' is denied."), null, "anything else stays masked");
Check(RtfToPdfFailure.Describe(null), null, "no text stays masked");
Console.WriteLine("Failure reason checks PASS: " + checks + " checks.");
