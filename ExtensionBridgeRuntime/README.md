# Version 5 Extension Library runners

This directory is source-linked into the isolated executables, never into the
version 4 activity DLLs. `ExtensionRunnerHosting/ExtensionBridgeContract.cs` is
an exact normalized copy of the canonical HL7SoupIntegrations DTO source. Run
`InstallerTools/VerifyBridgeContract.ps1` before builds when either repository
changes. Envelope version 1 and extension schema 1 are independent.

## Execution and compatibility

Each runner explicitly lists its supported adapter classes. Describe derives
metadata from the unchanged adapter attributes and returns their saved legacy
assembly-qualified identifiers as data. No host CLR extension loading is needed.
The narrow `SourceAdapterApi.cs` is a runner-private source compilation boundary,
not a binary-compatible replacement for HL7SoupIntegrations. Unsupported API
usage fails compilation instead of silently pretending to implement host objects.
The actual v4 DLL uses the real host API and its existing synchronous pipe client.

Eight existing runners accept their original command-line and persistent-pipe
operations. `--bridge-version 1` selects the new operations. HL7 Value Transformers
and Validate HL7 have new bridge executables; their v4 DLL execution stays in the
v4 host. Nine bridge executables target net48. Validate targets net10.0-windows
because its actual parsing/highlighter business engine is the installed v5
`HL7SoupWorkflow.dll`; it is not reimplemented or bundled in this MSI.
A version 4 host's `HL7SoupWorkflow.dll` is built for .NET Framework, which .NET 10
cannot run. The Validate payload therefore also carries a net48 form of the runner in
its `framework` folder. The registered runner reads the target framework from the
parser's metadata, and on a version 4 host it starts the net48 form with the same pipe
name and stays as its parent. The net48 form ends when that parent ends.

Validation loads the trusted server runtime lazily on invocation. The installed
payload uses the directory of the program in `--parent-pid`, which is the server
that started it, when `HL7SoupWorkflow.dll` is there (`HostEngine.cs`). A 64-bit
server is under `Program Files` while these MSIs install under
`Program Files (x86)`, so the runner's own location can't be used for that. Where
the engine isn't beside the parent, the versioned payload falls back to the
directory four levels above itself. Anonymize HL7 finds the engine the same way. A
trusted manual launch may specify `--runtime-directory <absolute-server-path>`.
Describe neither loads the parser nor reads validation profiles. Profiles and
service account access use the real installed engine. Invalid JSON validation
returns its report and workflow error. Invalid ACK validation also signals the
canonical `PromoteResponseToWorkflow` flag, with `workflow-response-v1` declared.
The host validates and promotes the ACK before applying the workflow error.

Activities retain one object per Prepare-to-Close session. Transformers use fresh
objects. Business calls serialize; cancellation bypasses that lock via `.control`.
Acknowledging cancel does not mean external work stopped. Late results are
discarded, outcome is Unknown, and the session is invalidated. No request is
replayed after dispatch. Memory-only session/request capacity is bounded.

Named pipes use strict length-prefixed UTF-8, bounded envelopes, launch-identity
and SYSTEM ACLs, a network-logon deny ACE, bounded frame I/O and parent monitoring.
`BridgeWire.DispatchJson` is the same unframed JSON seam for an HTTP host. The
shipping executable does not expose an HTTP listener. Deploying that seam behind
HTTP requires administrator-owned HTTPS/authentication before dispatch; the
loopback test host is only a synthetic test fixture, not a deployable server.

## Linux hosts

Seven runners also build for net10.0 so that a Linux host can start them as
`dotnet <Runner>.dll` with the same bridge arguments: ZIP, Encryption, HL7 Value
Transformers, Validate HL7, AWS, Azure and Data from PDF. The MSIs still package
the net48 output, and net10.0-windows for Validate. SFTP, HTML to PDF and RTF to
PDF remain Windows only.

On Unix a named pipe is a socket file, and `BridgeRunner.cs` differs there in
three ways. `--pipe-name` may be the full path of a socket in a directory that
the host created for its own user. Unix has no pipe ACLs, so the socket is opened
with `PipeOptions.CurrentUserOnly`; a caller that is another user is refused and
the runner carries on. A socket goes away with its last listener, so one listener
for each pipe is held open while the runner lives, the control pipe first.
Framing, bounded frame I/O, the `.control` bypass and parent monitoring are the
same on both. `dotnet run --project BridgeTransport.Tests -c Release` runs the
transport fixtures on either system. On Unix they also connect as another user,
through `sudo -n`, and check that this caller gets no answer on either pipe and
that the runner goes on answering its own user. Where sudo would ask for a
password, or the fixtures run as root, that part is skipped and says so;
`BRIDGE_FIXTURE_OTHER_USER=required` makes the skip a failure, and the pull
request check sets it.

The same program first checks, without a pipe, what an ended call reports:
`DeadlineExceeded` when its deadline ended it, `Cancelled` when a cancel did and
the deadline is far off, and `DeadlineExceeded` when a cancel came first and the
call was still unwinding as its deadline passed. Its probe stops the moment it is
cancelled, so the answer does not depend on how fast a call unwinds. The check
runs twice. First the provider's clock, `BridgeProvider.Clock`, is held still, so
the clock never reaches a deadline and only the timer can say that it ended a
call: a provider that asks the clock alone then answers `Cancelled` every time.
Then it runs with the real clock.

## Building review artifacts

With the canonical API already built, run from PowerShell:

```powershell
./InstallerTools/BuildBridgeReview.ps1 -HL7SoupRoot D:/source/repos/HL7Soup
```

This serially builds ten v4 adapters and ten runners, runs synthetic compatibility
and runtime tests, then builds ten unsigned MSIs. It only stages review copies in
`artifacts/bridge-review/<version>` and records SHA-256 hashes. It does not sign,
install, deploy, contact customer services, or run the download-copy helper.
The full solution includes other historical projects and an adjacent host source
reference; the dedicated script supports a separate worktree without host edits.

`BridgeCompatibility.Tests` invokes real compiled v4 DLLs through the real API and
the updated legacy runners, then compares v5 operations. `BridgeRuntime.Tests`
tests framing, ACLs, actual child/.control behavior, parent death, a loopback HTTP
auth fixture, mocked cloud/SFTP boundaries and the actual host validation engine
with synthetic in-memory profiles. Fixture scope must not be described as a
customer deployment, live cloud/SFTP test, or full host integration test.

## Installer ownership and upgrades

The existing MSI UpgradeCodes and legacy component GUIDs are preserved. Legacy
DLLs go to all three product Custom Libraries directories; runner dependencies
only go under the server. No MSI includes HL7SoupIntegrations.dll.

Bridge payloads use `Custom Libraries/ExtensionProviders/<id>/<revision>/`.
Revision defaults to the generated MSI version (or explicit BridgeRevision).
Every released payload change must advance the version/revision. Do not reuse a
revision to overwrite a running generation. From activity MSI 5.0.6, only an
initially running confirmed V4 host is automatically drained and restarted. V5
destructive maintenance requires the host to be closed; new-provider discovery
does not restart it. Unknown hosts never default to V4. Corrected 5.0.7 installers
allow stopped legacy V4/V5/unknown host upgrades without active target runners;
the speculative legacy-control veto in the 5.0.6 review set is removed. See
[host service policy](../InstallerTools/HostServiceActions/README.md) for state
preservation, rollback and acceptance gates. Seamless hot replacement is not promised.

The protected manifest is installed to
`%ProgramData%/Popokey/ExtensionProviders/<id>/<id>.json`. Its exact path is stored
in the installer's own 64-bit HKLM provider key. MSI resolves the executable path;
a deferred writer atomically replaces the disabled template before service start.
Separate rollback and commit actions restore/discard its backup. Early
RemoveExistingProducts runs after InstallInitialize, inside the MSI transaction,
so the old product cannot subsequently remove the new registration.

`VerifyBridgeInstallers.ps1` reads MSI databases without installing. It verifies
key ownership/bitness, protected manifest ACLs, v4 copies, excluded host API and
transaction ordering. This does not establish actual install/upgrade/rollback or
survival of a host-v5 upgrade. Those acceptance checks require a disposable
Windows host with both product versions; never install these review packages
over the user's existing v4 packages merely to obtain that evidence.

Manifest custom actions use formatted EXE targets, not a DLL-style
CustomActionData property. See [Microsoft's Type 2 action contract](https://learn.microsoft.com/en-us/windows/win32/msi/custom-action-type-2).

## Optional designer assistance

The version 5 browser sends `extension.designer` only when the selected declaration
opts in through `Designer`. Runner-only `ExtensionDesignerAttribute` chooses an
`IExtensionDesigner`; the v4 DLL keeps its original host API and manual fields.
The callback receives schema/provider/type identity, a revision, deadline,
`Initialize`, `FieldChanged` or `Action`, and declared parameter values. Values
include hidden fields so hiding a field never erases its saved configuration.
Expressions are passed as authored strings, not evaluated workflow data.

A result contains only declared field patches: optional value, visibility,
enabled state, choices and validation text. Null leaves that property alone;
an empty string clears a value or validation message. The browser debounces
field changes, rejects outdated replies and records returned value changes as
one undoable draft edit. Presentation state is not stored in the workflow.
Callbacks are deadline-bounded, serialized with business calls, and never replayed.

SFTP uses field changes to show the passphrase field when a private-key path is
present. AWS S3 and Azure Blob offer explicit Load buckets / Load containers
buttons; those read-only requests need literal connection settings and execute
under the extension host's network permissions. Manual names and credentials
remain sufficient in every supported designer. Version 4 does not need callbacks
or additional buttons to configure or run these activities.

Output samples are read-only unless the runner-only
`EditableResponseTemplateAttribute` opts in. Data from PDF opts in to an editable
JSON design sample; its binary input and actual extracted JSON are unchanged.
Data from PDF declares an **Upload sample PDF** action. The browser accepts one
PDF up to 4 MiB, sends its bytes as transient base64 to the authenticated designer
callback, and the runner uses the same extractor as normal activity execution.
The returned JSON replaces the editable response sample and its message type as
one undoable draft edit. Its fields immediately become available to later bindings.
Users can also paste or edit JSON directly, without first running a workflow.

The optional `ResponseTemplateUpdates` capability requires an editable output.
An action's optional `FileUpload` declares allowed filename extensions and a
positive byte limit (at most `MaximumDesignerFileBytes`). Only that action may
receive `ExtensionDesignerRequest.File`; file inputs are never stored as workflow
parameters or resolved as server paths. `ExtensionDesignerResult.ResponseTemplate`
is optional and contains the sample's message type and text. Null preserves the
existing sample. The host validates opt-in, size, output type and JSON before the
browser applies the reply. Selection, draft/session or revision changes discard
late replies. The host stops waiting after the callback's deadline (up to 30 seconds)
and never automatically replays it. Extraction checks cancellation between pages
and major stages; a synchronous PDF parser call already in progress may finish
later and retains the runner's business lock until it returns.

The version 4 DLL has no upload/designer attributes or callbacks. The same package
contains its legacy DLL/runner plus the version 5 provider. Install the updated
package on v4 once; upgrading the host to v5 later exposes its designer features
without another extension installation. Older packages lacking the upload action
need the updated package to obtain it. PDFs containing only scanned images still
require OCR elsewhere; this activity preserves the existing extraction behavior.

For a signed distribution use `InstallerTools/BuildBridgeSignedRelease.ps1` with
a new installer version. It signs the v4 adapter, v5 runner, manifest helper and
MSI, verifies publisher/timestamps and records the signed artifact hashes.
Review-build MSIs are unsigned and must not be used as signed release downloads.
