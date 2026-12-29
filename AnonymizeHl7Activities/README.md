# Anonymize HL7 Extension Library

The **Anonymize HL7** activity accepts an HL7 message and returns an HL7 message
processed by the installed HL7 Soup anonymizer. Bind the inbound message and
consume the response message in the next workflow step. The activity has no
configuration parameters.

The runner calls `HL7Soup.Workflow.Anon.Anonymizer.Instance.Anonymize(Message)`
from the product runtime. It uses that runtime's existing replacement rules and
data tables, including configured replacements. It does not maintain another
anonymization algorithm or replacement-data collection. As in HL7 Soup, used
table rows advance after each message and state lasts for the runner process.

The activity needs Integration Soup version 5 beta update 4 or later. In earlier
versions, version 4 included, the product's anonymizer can leave parts of names,
telephone numbers and addresses in place, so the runner refuses to use it and
the step fails with a message that says so.

The installed product runtime and its existing data-table resources must be
available to the server/service account. An inaccessible runtime or data table
fails the operation; the activity does not return the original message as a
successful fallback.

Version 4 loads the lightweight `AnonymizeHl7Activities.dll` and sends synchronous
requests to a .NET Framework runner in `Custom Libraries/AnonymizeHl7Runner`.
Version 5 uses the registered .NET 10 runner and its bridge descriptor; the
designer does not load the activity DLL. Both runners load their matching
installed HL7 Soup runtime lazily. Catalog discovery does not initialize the
anonymizer or read message data. The installer does not distribute
`HL7SoupIntegrations.dll` or a copy of the product runtime.

Requests use the shared persistent named-pipe implementation, which serializes
calls, keeps queued callers waiting for their own complete response, monitors
the parent process, and never replays a dispatched request automatically.

For manual troubleshooting, the runner accepts an optional absolute
`--runtime-directory` followed by request and response JSON file paths. A request
has a `Message` property containing the HL7 input; the response has a `Message`
property containing the result. This command-line mode is not a DLL fallback.
The optional `--program-data-directory` override isolates manual verification
from production settings; provide the product's replacement data tables in
`Popokey/DataTables` under that directory before invoking the runner.

The anonymizer replaces the fields covered by the product's rules. Uncovered
fields, including free text and custom segments, can retain identifying data.
Review the output against the requirements of your intended use; the activity
does not guarantee complete medical de-identification.

Installer: `IntegrationSoup.AnonymizeHl7Activities.msi`.
