using HL7Soup.Integrations;
using HL7Soup.Integrations.ExtensionBridge;
using Popokey.ExtensionRunners;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;

namespace ZipActivities.Bridge.Tests
{
    // A failed extension step says why (T46): only a sentence that a library wrote on purpose
    // reaches the Host, cleaned and capped; every other failure stays masked.
    internal static class Checks
    {
        private static int checks;

        private static int Main()
        {
            string root = Path.Combine(Path.GetTempPath(), "zip-bridge-checks-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                Runtime();
                Zip(root);
                Console.WriteLine($"ZIP bridge checks PASS: {checks} checks.");
                return 0;
            }
            catch (Exception exception) { Console.Error.WriteLine(exception); return 1; }
            finally { try { Directory.Delete(root, true); } catch { } }
        }

        private static void Runtime()
        {
            var provider = new BridgeProvider("fixture", "Fixture", (operation, payload) => throw new NotSupportedException(), typeof(Explains), typeof(Hides));

            var explained = Fail(provider, "fixture", "Explains", Params("Reason", "The folder 'C:\\in'\r\n\twas\u0007 not\u202E found."));
            Check(explained.ErrorMessage == "The folder 'C:\\in' was not found.", "a library's own sentence passes through, with control and format characters removed and white space made single");
            var failure = PersistentRunnerJson.Deserialize<ExtensionFailure>(explained.PayloadJson);
            Check(failure.Message == explained.ErrorMessage && failure.Code == "ExecutionFailed" && failure.ExecutionState == "Unknown", "code and state are unchanged, so the Host treats the failure as before");

            var long_ = Fail(provider, "fixture", "Explains", Params("Reason", new string('x', 1000)));
            Check(long_.ErrorMessage == new string('x', BridgeProvider.ReasonLimit) + "\u2026", "a long sentence is cut at the limit with an ellipsis");

            var blank = Fail(provider, "fixture", "Explains", Params("Reason", " \r\n\t "));
            Check(blank.ErrorMessage == "Extension execution failed (ExtensionReasonException).", "an empty sentence stays masked");

            var hidden = Fail(provider, "fixture", "Hides", Params());
            Check(hidden.ErrorMessage == "Extension execution failed (InvalidOperationException)." && !hidden.PayloadJson.Contains("hunter2"), "any other exception stays masked, its text never sent");

            string surrogate = new string('y', BridgeProvider.ReasonLimit - 1) + "\U0001F600";
            Check(BridgeProvider.CleanReason(surrogate) == new string('y', BridgeProvider.ReasonLimit - 1) + "\u2026", "the cut never splits a surrogate pair");
            Check(typeof(ExtensionReasonException).GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).All(c => c.GetParameters().Length == 1 && c.GetParameters()[0].ParameterType == typeof(string)),
                "the reason exception takes only a sentence, never an inner exception");
        }

        private static void Zip(string root)
        {
            var handler = (PersistentRunnerRequestHandler)Delegate.CreateDelegate(typeof(PersistentRunnerRequestHandler), typeof(ZipActivities.Runner.Program).GetMethod("HandleServerRequest", BindingFlags.Static | BindingFlags.NonPublic));
            var provider = new BridgeProvider("popokey.zipactivities", "ZipActivities", handler, typeof(CreateZipFile), typeof(CreateZipMessage), typeof(ExtractZipFile));
            const string id = "popokey.zipactivities";

            string source = Path.Combine(root, "source"); Directory.CreateDirectory(source);
            File.WriteAllText(Path.Combine(source, "a.txt"), "a");
            string missing = Path.Combine(root, "no-such-folder");
            string zip = Path.Combine(root, "out.zip");

            Check(Fail(provider, id, "Create ZIP File", Params("ZIP File Path", zip)).ErrorMessage == "The parameter 'Source Directory' is required.", "a missing required parameter is named");
            Check(Fail(provider, id, "Create ZIP File", Params("Source Directory", source, "ZIP File Path", zip, "Overwrite Existing File", "maybe")).ErrorMessage == "The parameter 'Overwrite Existing File' must be true or false.", "a yes/no parameter that is neither is named");
            Check(Fail(provider, id, "Create ZIP File", Params("Source Directory", missing, "ZIP File Path", zip)).ErrorMessage == $"The source directory '{missing}' was not found.", "a missing source folder is named");
            Check(Fail(provider, id, "Create ZIP Message", Params("Source Directory", missing)).ErrorMessage == $"The source directory '{missing}' was not found.", "a missing source folder is named for a ZIP message");

            Check(Succeed(provider, id, "Create ZIP File", Params("Source Directory", source, "ZIP File Path", zip)), "a ZIP file is still created through the bridge");
            Check(Fail(provider, id, "Create ZIP File", Params("Source Directory", source, "ZIP File Path", zip)).ErrorMessage == $"The ZIP file '{zip}' already exists. Turn on Overwrite Existing File to replace it.", "an existing ZIP file is named");
            Check(Succeed(provider, id, "Create ZIP File", Params("Source Directory", source, "ZIP File Path", zip, "Overwrite Existing File", "true")), "overwrite still replaces it");

            string absent = Path.Combine(root, "absent.zip");
            Check(Fail(provider, id, "Extract ZIP File", Params("ZIP File Path", absent, "Destination Directory", Path.Combine(root, "x"))).ErrorMessage == $"The ZIP file '{absent}' was not found.", "a missing ZIP file is named");

            string folderNamedZip = Path.Combine(root, "folder.zip"); Directory.CreateDirectory(folderNamedZip);
            Check(Fail(provider, id, "Extract ZIP File", Params("ZIP File Path", folderNamedZip, "Destination Directory", Path.Combine(root, "w"))).ErrorMessage.StartsWith("Extension execution failed ("),
                "a folder where the ZIP file should be is not called missing; it stays masked");
            string fileNamedSource = Path.Combine(root, "file-not-folder"); File.WriteAllText(fileNamedSource, "x");
            Check(Fail(provider, id, "Create ZIP Message", Params("Source Directory", fileNamedSource)).ErrorMessage.StartsWith("Extension execution failed ("),
                "a file where the source folder should be is not called missing; it stays masked");
            string deep = Path.Combine(root, "no-parent", "child", "in.zip");
            Check(Fail(provider, id, "Extract ZIP File", Params("ZIP File Path", deep, "Destination Directory", Path.Combine(root, "v"))).ErrorMessage == $"The ZIP file '{deep}' was not found.",
                "a ZIP file under a folder that does not exist is named missing");
            Refused(provider, id, root);

            string damaged = Path.Combine(root, "damaged.zip"); File.WriteAllText(damaged, "not a zip");
            Check(Fail(provider, id, "Extract ZIP File", Params("ZIP File Path", damaged, "Destination Directory", Path.Combine(root, "y"))).ErrorMessage == $"The ZIP file '{damaged}' is damaged, or holds an entry that cannot be extracted safely.", "a damaged ZIP file is named, without .NET's own text");

            string unsafeZip = Path.Combine(root, "unsafe.zip");
            using (var archive = ZipFile.Open(unsafeZip, ZipArchiveMode.Create)) archive.CreateEntry("../escape.txt");
            Check(Fail(provider, id, "Extract ZIP File", Params("ZIP File Path", unsafeZip, "Destination Directory", Path.Combine(root, "z"))).ErrorMessage == $"The ZIP file '{unsafeZip}' is damaged, or holds an entry that cannot be extracted safely.", "an entry that would leave the destination is named");
            Check(!File.Exists(Path.Combine(root, "escape.txt")), "and nothing was written outside the destination");

            string destination = Path.Combine(root, "dest"); Directory.CreateDirectory(destination);
            File.WriteAllText(Path.Combine(destination, "a.txt"), "already here");
            Check(Fail(provider, id, "Extract ZIP File", Params("ZIP File Path", zip, "Destination Directory", destination)).ErrorMessage == "Extension execution failed (InvalidOperationException).",
                "a failure the library does not name for certain (an existing destination file) stays masked");
            Check(Succeed(provider, id, "Extract ZIP File", Params("ZIP File Path", zip, "Destination Directory", destination, "Overwrite Existing Files", "true")), "extraction still works through the bridge");
            Passwords(provider, id, root, source);
        }

        // Password ZIPs (XD9M): an optional secret field on all three activities, never echoed.
        private static void Passwords(BridgeProvider provider, string id, string root, string source)
        {
            var catalog = PersistentRunnerJson.Deserialize<ExtensionDescribeResult>(Call(provider, ExtensionBridgeProtocol.Describe, new ExtensionDescribeRequest { ProviderId = id }).PayloadJson);
            foreach (string name in new[] { "Create ZIP File", "Create ZIP Message", "Extract ZIP File" })
            {
                var password = catalog.Extensions.Single(d => d.DisplayName == name).Parameters.SingleOrDefault(p => p.Name == "Password");
                Check(password != null && password.Purpose == "Secret" && !password.IsRequired, name + " has an optional Password field marked secret");
            }

            const string secret = " synthetic p\u00e4ss ";
            string encrypted = Path.Combine(root, "encrypted.zip");
            Check(Succeed(provider, id, "Create ZIP File", Params("Source Directory", source, "ZIP File Path", encrypted, "Password", secret)), "a password ZIP is created through the bridge");
            using (var archive = new ICSharpCode.SharpZipLib.Zip.ZipFile(File.OpenRead(encrypted)))
            {
                Check(archive.Cast<ICSharpCode.SharpZipLib.Zip.ZipEntry>().Where(e => e.IsFile).All(e => e.IsCrypted && e.AESKeySize == 256), "every file entry is AES-256 encrypted");
            }

            var wrong = Fail(provider, id, "Extract ZIP File", Params("ZIP File Path", encrypted, "Destination Directory", Path.Combine(root, "wrong"), "Password", "synthetic-wrong"));
            Check(wrong.ErrorMessage == $"The ZIP file '{encrypted}' could not be opened with this password, is damaged, or holds an entry that cannot be extracted safely.", "a wrong password is named");
            Check(!wrong.PayloadJson.Contains("synthetic-wrong") && !wrong.PayloadJson.Contains("p\u00e4ss"), "and no password is sent back");
            Check(!File.Exists(Path.Combine(root, "wrong", "a.txt")), "and nothing is extracted");

            string trimmed = Path.Combine(root, "trimmed");
            Check(!Process(provider, id, "Extract ZIP File", Params("ZIP File Path", encrypted, "Destination Directory", trimmed, "Password", secret.Trim())).Success, "a password's spaces are part of it");
            string opened = Path.Combine(root, "opened");
            Check(Succeed(provider, id, "Extract ZIP File", Params("ZIP File Path", encrypted, "Destination Directory", opened, "Password", secret)), "the right password extracts");
            Check(File.ReadAllText(Path.Combine(opened, "a.txt")) == "a", "with the original content");

            Check(Fail(provider, id, "Extract ZIP File", Params("ZIP File Path", encrypted, "Destination Directory", Path.Combine(root, "none"))).ErrorMessage.StartsWith($"The ZIP file '{encrypted}' is damaged"),
                "a password ZIP without a password still fails as before");
            Check(Succeed(provider, id, "Create ZIP Message", Params("Source Directory", source, "Password", secret)), "a password ZIP message is created through the bridge");
        }

        // A folder the runner may not read: its contents must never be called missing. Needs Unix
        // permissions and an account they bind (not root); elsewhere it says so and counts nothing.
        private static void Refused(BridgeProvider provider, string id, string root)
        {
            string locked = Path.Combine(root, "locked"); Directory.CreateDirectory(locked);
            string inside = Path.Combine(locked, "in.zip"); File.WriteAllText(inside, "x");
            if (OperatingSystem.IsWindows()) { Console.WriteLine("NOT RUN: refused-access check (needs Unix permissions)."); return; }
            File.SetUnixFileMode(locked, UnixFileMode.None);
            try
            {
                bool binds = true;
                try { Directory.EnumerateFileSystemEntries(locked).GetEnumerator().MoveNext(); binds = false; } catch (UnauthorizedAccessException) { }
                if (!binds) { Console.WriteLine("NOT RUN: refused-access check (this account is not bound by folder permissions)."); return; }
                Check(Fail(provider, id, "Extract ZIP File", Params("ZIP File Path", inside, "Destination Directory", Path.Combine(root, "u"))).ErrorMessage.StartsWith("Extension execution failed ("),
                    "a ZIP file in a folder the runner may not read is not called missing; it stays masked");
                Check(Fail(provider, id, "Create ZIP Message", Params("Source Directory", Path.Combine(locked, "sub"))).ErrorMessage.StartsWith("Extension execution failed ("),
                    "a source folder inside a folder the runner may not read is not called missing; it stays masked");
            }
            finally { File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
        }

        private static ExtensionResponseEnvelope Fail(BridgeProvider provider, string providerId, string name, List<ExtensionNamedValue> values)
        {
            var response = Process(provider, providerId, name, values);
            Check(!response.Success, name + " fails");
            return response;
        }

        private static bool Succeed(BridgeProvider provider, string providerId, string name, List<ExtensionNamedValue> values)
        {
            var response = Process(provider, providerId, name, values);
            if (!response.Success) throw new Exception("Failed: " + name + " should succeed: " + response.ErrorMessage);
            return true;
        }

        private static ExtensionResponseEnvelope Process(BridgeProvider provider, string providerId, string name, List<ExtensionNamedValue> values)
        {
            var catalog = PersistentRunnerJson.Deserialize<ExtensionDescribeResult>(Call(provider, ExtensionBridgeProtocol.Describe, new ExtensionDescribeRequest { ProviderId = providerId }).PayloadJson);
            var request = new ExtensionInvokeRequest { ProviderId = providerId, TypeName = catalog.Extensions.Single(d => d.DisplayName == name).TypeName, Kind = "Activity",
                SessionId = Guid.NewGuid().ToString("N"), Phase = "Prepare", DeadlineUtc = DateTimeOffset.UtcNow.AddSeconds(60).ToString("O"), ResponseMessage = new ExtensionMessage { MessageType = 13, Text = "" } };
            Call(provider, ExtensionBridgeProtocol.Invoke, request);
            request.Phase = "Process"; request.Parameters = values;
            var response = provider.Dispatch(Envelope(ExtensionBridgeProtocol.Invoke, request));
            if (response.Success) { request.Phase = "Close"; Call(provider, ExtensionBridgeProtocol.Invoke, request); }
            return response;
        }

        private static List<ExtensionNamedValue> Params(params string[] pairs)
        {
            var values = new List<ExtensionNamedValue>();
            for (int i = 0; i < pairs.Length; i += 2) values.Add(new ExtensionNamedValue { Name = pairs[i], Value = pairs[i + 1] });
            return values;
        }

        private static ExtensionRequestEnvelope Envelope<T>(string operation, T value) => new ExtensionRequestEnvelope { RequestId = Guid.NewGuid().ToString("N"), Operation = operation, PayloadJson = PersistentRunnerJson.Serialize(value) };

        private static ExtensionResponseEnvelope Call<T>(BridgeProvider provider, string operation, T value)
        {
            var response = provider.Dispatch(Envelope(operation, value)); if (!response.Success) throw new Exception(response.ErrorMessage); return response;
        }

        private static void Check(bool success, string description) { if (!success) throw new Exception("Failed: " + description); checks++; }

        [System.ComponentModel.DisplayName("Explains")]
        public sealed class Explains : CustomActivity
        {
            public override void Process(IWorkflowInstance workflow, IActivityInstance activity, Dictionary<string, string> parameters)
            {
                throw new ExtensionReasonException(parameters["Reason"]);
            }
        }

        [System.ComponentModel.DisplayName("Hides")]
        public sealed class Hides : CustomActivity
        {
            public override void Process(IWorkflowInstance workflow, IActivityInstance activity, Dictionary<string, string> parameters)
            {
                throw new InvalidOperationException("password=hunter2");
            }
        }
    }
}
