# Azure Blob Download, List, Delete and container creation

The Azure Activities Extension Library includes **Azure Blob Upload**, **Azure Blob Download**, **Azure Blob List** and **Azure Blob Delete**. The thin host DLL calls the paired .NET Framework runner synchronously over the existing named pipe. Version 5 discovers all four activities through the same runner's extension bridge. This package does not add an Azure Function host or change the bridge session contract.

## Download contract

- No input message is needed. Supply **Connection String**, **Container Name** and the exact **File Name** (blob key, not a URL). File Name preserves case, Unicode, prefixes, leading/trailing slashes and significant whitespace, including when a Version ID is supplied.
- Keys that the URI stack would normalize to a different path, such as `a/../b`, are rejected before any Azure request. Upload applies the same exact-identity check before optional container creation.
- A connection string containing a read-only SAS works. The download performs only blob properties and content reads; it does not list, create, upload, delete or change access policies.
- The response defaults to **Binary**. Binary and DICOM preserve file bytes. Select a text response and **Text Encoding** to decode it. Blank encoding uses strict UTF-8; invalid bytes fail. A UTF-8 BOM is preserved as U+FEFF, not removed. HTTP content type is reported as metadata and does not choose a decoder or trigger decompression.
- **Maximum Download MB** defaults to 8 MiB and accepts 1–8. Both the initial properties and streamed byte count enforce the bound. The conservative limit allows base64 and nested JSON escaping inside the default 64 MiB version 5 envelope. Large files must use another transfer path.
- Optional **Version ID** selects a stored version. **Expected ETag** rejects a changed object and must identify a specific object; wildcard `*` is rejected. The GET is pinned to the ETag read by HEAD even without an explicit Expected ETag. Incomplete reads fail.
- **AzureBlobMetadataJson** contains `name`, `size`, `etag`, `contentType`, `versionId` and `lastModifiedUtc`. The activity does not persist a polling checkpoint or delete a processed blob.
- HTTP request retries are disabled. The pinned SDK can resume an interrupted response body at most five times, preserving the exact key, version and inspected ETag. This is continuation of one read, never replay of the activity. One 120-second cancellation budget covers HEAD, GET and all body reads/resumes; an earlier v5 bridge deadline or cancellation also stops I/O. Cancelled or exhausted downloads fail without returning partial content. Missing/denied objects, expired credentials, invalid encodings, exceeded bounds and transport failures fail the workflow invocation. Version 5 returns its existing sanitized execution failure.

## List contract

- No input message is needed. Supply **Connection String** and **Container Name**. The credential needs list permission on the container.
- Optional **Prefix** lists only blob names that start with it, for example `inbound/`. Spaces and case in the prefix are kept. Blank lists every blob.
- **Page Size** defaults to 500 and accepts 1–1000. One activity run makes one List Blobs request and returns one page.
- The response is JSON: `items` holds each blob's `name`, `size`, `etag`, `lastModifiedUtc` and `contentType`, and `nextToken` is the token for the next page, or `null` on the last page. Put `nextToken` in **Continuation Token** to read the next page.
- Listing only reads. It does not create containers, read blob content, upload, delete or change access policies.

## Delete contract

- No input message is needed. Supply **Connection String**, **Container Name** and the exact **File Name**. File Name has the same exact-identity rules as Download.
- Place Delete after the steps that need the blob, so a failed step earlier in the workflow leaves the blob in place.
- Optional **Version ID** deletes one stored version. Optional **Expected ETag**, for example from Download's **AzureBlobMetadataJson** or a List item, deletes the blob only if it has not changed. Wildcard `*` is rejected.
- Snapshots are never deleted implicitly. A blob that has snapshots, or an active lease, is kept and the step fails.
- A connection string whose blob endpoint selects a snapshot or version (`?snapshot=` or `?versionid=`) is refused before any request; use Version ID to delete a version.
- A blob that is already gone is not a failure. The JSON response says which happened: `deleted` is `true` or `false`, with `name` and `versionId`.
- A delete is one request and is never retried. A lost response may mean the delete completed.

List and Delete use the same failure rules as Download: HTTP request retries are off, one 120-second budget covers the request, an earlier v5 bridge deadline or cancellation stops it, and a failure names Azure's HTTP status without Azure's response body or the credential.

## Upload creation access and compatibility

**New Container Access** is optional: blank or `Private` requests a private ACL when creating a container; `Blob` explicitly requests anonymous blob reads in that new container. It does not request anonymous container listing. Azure can reject `Blob` when account policy disallows public access; the activity fails without weakening that policy or falling back to a different ACL.

**Create Container If Missing** defaults to blank/`False`, so normal uploads only write to an existing container. Select `True` to provision a missing container and permit the creation request; only this mode uses New Container Access. `Blob` access without explicit creation is rejected. Keeping creation off lets the storage account be provisioned separately and the workflow use narrower write credentials.

The creation request is atomic via `CreateIfNotExists(publicAccessType)`. No subsequent `SetAccessPolicy` call is made. Existing containers retain their permissions, including public containers. Azure's `$web` static website endpoint has separate public-serving semantics: this option is not a guarantee that content in `$web` or an existing public container is private.

Existing saved workflows contain none of the creation or public-access options. An omitted creation option requires an existing container. To create future new containers, explicitly select Create Container If Missing=True; they request private creation unless Blob access is also selected. No saved workflow or existing Azure ACL is migrated automatically.

**Overwrite Existing Blob** defaults to blank/`False`. The upload uses `If-None-Match: *` to fail if the blob already exists. Select `True` deliberately to replace content; optional **Expected ETag** then requires an atomic specific ETag match. Wildcard Expected ETag and Expected ETag without explicit replacement are rejected. SDK failure messages returned through either bridge do not include Azure response bodies or credentials.

Uploads accept at most 8 MiB of content and use a known-length single PUT. Larger input is rejected before any Azure request, rather than using staged-block uploads or OpenWrite. No blob or snapshot is deleted before replacement. The resulting ETag and version ID are returned in **AzureBlobETag** and **AzureBlobVersionId**.

Replacement writes content using the upload's default HTTP properties and empty metadata; it does not merge the old metadata, properties or tags. No tag-preservation guarantee is made: ETags do not detect tag-only changes. Snapshots are retained by Azure. A lost response may mean a write completed; inspect the blob before manually retrying, and never interpret a later 412 as proof that an earlier attempt did not write.

Existing workflows that omit the new replacement option fail on duplicate blob names. Set `Overwrite Existing Blob=True` only where replacement is intended. No workflow configuration is migrated automatically.

## Verification

Run `dotnet run --project AzureActivities.Tests -c Release -f net48`, and `-f net10.0` for the runner a Linux host starts. The executable uses a synthetic Azure HTTP transport and the real SDK/bridge serializer. It tests exact identity, read-only SAS, listing pages and tokens, deletes with ETag and version guards, ETag/version guards, empty/binary/DICOM/text content, explicit encoding and BOM behavior, oversized/incomplete streams, control-heavy serialized envelopes, failures, and default/explicit creation access for both new and existing containers. No real cloud data or customer workflows are read or modified.

The suite also exercises slash-bearing version-qualified keys, SAS/shared-key request construction, cumulative body resumes, changed-object rejection, active read/request cancellation and response disposal. `dotnet run --project BridgeTransport.Tests -c Release` runs the shared bridge's real child-process/control-pipe, parent-lifetime and synthetic loopback HTTP fixtures independently of other activity adapters. Test projects require the .NET SDK; product installation requires only the runtimes documented above.

Use the existing signed installer workflow and verify its actual embedded payloads before release. Installers exclude `HL7SoupIntegrations.dll`, copy the activity DLL to all three product folders and place the paired runner only under the Integration Host Server folder. .NET Framework 4.8 or later is required.
