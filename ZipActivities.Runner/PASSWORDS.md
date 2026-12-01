# ZIP passwords

**Create ZIP File**, **Create ZIP Message** and **Extract ZIP File** each have an optional **Password** field. The designer masks it as a secret.

## Creating

- An empty password makes a standard ZIP, exactly as before.
- A password makes a ZIP whose file entries are encrypted with WinZip AES-256. Folder entries hold no data and are not encrypted.
- The password is used exactly as typed. Spaces at the start or end are part of it.
- File names and the folder structure stay readable in the ZIP, because the ZIP format does not encrypt its directory. Put nothing secret in a file or folder name.
- Whoever opens the ZIP needs a tool that supports WinZip AES, such as 7-Zip or WinZip. The ZIP support built into some operating systems cannot open it.

## Extracting

- A password opens ZIPs encrypted with WinZip AES or the older ZipCrypto. It also opens a ZIP that has no password.
- Before anything is written, the ZIP's directory is checked: at most 10,000 entries, 1 GiB per entry and 10 GiB in all. The bytes actually decompressed are checked against the same limits.
- Each file is decrypted and checked in full into a temporary file beside its destination before it replaces an existing file. A wrong password or a damaged entry leaves an existing file unchanged. Each AES entry's authentication code is checked before the file is moved into place. On Linux, a replaced file keeps its permissions.
- Extraction is not all-or-nothing: if a later entry fails, entries extracted before it stay.
- The same path rules as a standard ZIP apply: no entry may leave the destination folder, and duplicate paths are refused.

## Errors

Through version 5, a wrong password, a damaged ZIP and an unsafe entry give the same message. Version 4 names an unsafe entry, as it does for a ZIP without a password; entry names are never encrypted in a ZIP. No message, log line or error includes the password.

## Library

Password ZIPs use [SharpZipLib](https://github.com/icsharpcode/SharpZipLib) 1.4.2 (MIT). Only the runner uses it; the host-loaded activity DLL is unchanged. Its license notice, `SharpZipLib.NOTICE.txt`, is installed with the runner.

## Tests

- `dotnet test ZipActivities.Runner.Tests -c Release`: AES-256 entries, binary and empty files, the base folder, a wrong password, ZipCrypto input, a tampered AES entry (also one that ends on the library's buffer boundary), unencrypted folder entries, permissions kept on Linux, the size limit and traversal.
- `dotnet run --project ZipActivities.Bridge.Tests -c Release`: the secret Password field on all three activities, and create, extract and a wrong password through the version 5 bridge.

All tests use synthetic files only.
