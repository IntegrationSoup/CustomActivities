using Azure;
using Azure.Core;
using Azure.Core.Pipeline;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using AzureActivities;
using Newtonsoft.Json;
using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace AzureActivities.Runner
{
    // Azure Blob List and Azure Blob Delete. Like Download, every sentence a failure gives is this runner's own,
    // built from the settings and Azure's HTTP status, never from the SDK's text or Azure's response body.
    internal static class BlobListDeleteOperation
    {
        internal static Func<string, string, BlobClientOptions, BlobContainerClient> ContainerClientFactory { get; set; }

        internal static BlobCommandResponse List(BlobListRequest request, CancellationToken cancellation = default)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.ConnectionString) || string.IsNullOrWhiteSpace(request.ContainerName))
                throw Program.Reason("Connection String and Container Name are required.");
            if (request.ContainerName.Length > 63 || request.ConnectionString.Length > 16384 || request.Prefix?.Length > 1024 || request.ContinuationToken?.Length > 4096)
                throw Program.Reason("A container, prefix, token or connection setting exceeds its supported length.");
            // 1000 names of up to 1024 characters stay well inside the default 64 MiB bridge envelope,
            // even when control characters expand in the nested JSON strings.
            if (request.PageSize < 1 || request.PageSize > BlobList.MaximumPageSize)
                throw Program.Reason("Page Size must be between 1 and " + BlobList.MaximumPageSize + ".");
            return Run(request.ConnectionString, request.ContainerName, null, false, "Azure Blob list failed.", status =>
                status == 404 ? "The container was not found." : status == 403 ? "List access was denied. Check the container list permission and credential expiry." : null,
                cancellation, (container, token) =>
            {
                // Read-only: one List Blobs request. No container creation, read, upload, delete or access-policy calls.
                Page<BlobItem> page = container.GetBlobs(BlobTraits.None, BlobStates.None, string.IsNullOrEmpty(request.Prefix) ? null : request.Prefix, token)
                    .AsPages(string.IsNullOrEmpty(request.ContinuationToken) ? null : request.ContinuationToken, request.PageSize).FirstOrDefault();
                return JsonConvert.SerializeObject(new
                {
                    items = page?.Values.Select(item => (object)new
                    {
                        name = item.Name,
                        size = item.Properties.ContentLength,
                        etag = item.Properties.ETag?.ToString(),
                        lastModifiedUtc = item.Properties.LastModified?.UtcDateTime.ToString("o"),
                        contentType = item.Properties.ContentType
                    }).ToArray() ?? new object[0],
                    nextToken = string.IsNullOrEmpty(page?.ContinuationToken) ? null : page.ContinuationToken
                });
            });
        }

        internal static BlobCommandResponse Delete(BlobDeleteRequest request, CancellationToken cancellation = default)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.ConnectionString) || string.IsNullOrWhiteSpace(request.ContainerName) || string.IsNullOrEmpty(request.FileName))
                throw Program.Reason("Connection String, Container Name and File Name are required.");
            if (request.FileName.Length > 1024 || request.ContainerName.Length > 63 || request.ConnectionString.Length > 16384 || request.VersionId?.Length > 256 || request.ExpectedETag?.Length > 256)
                throw Program.Reason("A blob identity or connection setting exceeds its supported length.");
            if (request.ExpectedETag?.Trim() == "*") throw Program.Reason("Expected ETag must identify a specific blob; wildcard * is not supported.");
            return Run(request.ConnectionString, request.ContainerName, request.VersionId, true, "Azure Blob delete failed.", status =>
                status == 404 ? "The container was not found." : status == 403 ? "Delete access was denied. Check the blob delete permission and credential expiry."
                : status == 409 ? "The blob has snapshots or an active lease, so it was not deleted." : status == 412 ? "The blob changed or Expected ETag did not match." : null,
                cancellation, (container, token) =>
            {
                BlobClient blob = AzureBlobIdentity.ExactClient(container, request.FileName);
                // An endpoint that selects a snapshot or version would delete that one instead of the named blob.
                var address = new BlobUriBuilder(blob.Uri);
                if (!string.IsNullOrEmpty(address.Snapshot) || !string.IsNullOrEmpty(address.VersionId))
                    throw Program.Reason(SelectorRefused);
                var conditions = string.IsNullOrWhiteSpace(request.ExpectedETag) ? null : new BlobRequestConditions { IfMatch = new ETag(request.ExpectedETag) };
                // Snapshots are never deleted implicitly: a blob that has them fails with 409 and is kept.
                // A blob that is already gone is not a failure; deleted says which happened.
                bool deleted = blob.DeleteIfExists(DeleteSnapshotsOption.None, conditions, token).Value;
                return JsonConvert.SerializeObject(new { deleted, name = request.FileName, versionId = string.IsNullOrWhiteSpace(request.VersionId) ? null : request.VersionId });
            });
        }

        private const string SelectorRefused = "The connection string's blob endpoint selects a snapshot or version, so nothing was deleted. Remove it from the endpoint, and use Version ID to delete a version.";

        private sealed class EndpointSelectorGuard : HttpPipelineSynchronousPolicy
        {
            private readonly bool versionRequested;
            internal EndpointSelectorGuard(string versionId) { versionRequested = !string.IsNullOrWhiteSpace(versionId); }
            public override void OnSendingRequest(HttpMessage message)
            {
                foreach (string part in (message.Request.Uri.Query ?? string.Empty).TrimStart('?').Split('&'))
                {
                    string key = Uri.UnescapeDataString(part.Split('=')[0]);
                    if (string.Equals(key, "snapshot", StringComparison.OrdinalIgnoreCase) || (!versionRequested && string.Equals(key, "versionid", StringComparison.OrdinalIgnoreCase)))
                        throw Program.Reason(SelectorRefused);
                }
            }
        }

        private static BlobCommandResponse Run(string connectionString, string containerName, string versionId, bool deleting, string failed, Func<int, string> reasonFor,
            CancellationToken cancellation, Func<BlobContainerClient, CancellationToken, string> call)
        {
            cancellation.ThrowIfCancellationRequested();
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            using (var policy = new BlobDownloadOperation.DownloadRequestPolicy(versionId))
            {
                // One 120-second budget, and an earlier bridge deadline or cancellation, stop the request.
                deadline.CancelAfter(TimeSpan.FromSeconds(120));
                try
                {
                    var options = new BlobClientOptions { TrimBlobNameSlashes = false };
                    options.Retry.MaxRetries = 0;
                    options.Retry.NetworkTimeout = TimeSpan.FromSeconds(30);
                    // Adds only the version query, keeping the exact path (see BlobDownloadOperation).
                    options.AddPolicy(policy, HttpPipelinePosition.PerCall);
                    // Last check before a delete reaches the wire: the request itself must not select a snapshot, or a version nobody asked for.
                    if (deleting) options.AddPolicy(new EndpointSelectorGuard(versionId), HttpPipelinePosition.PerCall);
                    var container = ContainerClientFactory != null ? ContainerClientFactory(connectionString, containerName, options)
                        : new BlobContainerClient(connectionString, containerName, options);
                    return new BlobCommandResponse { Json = call(container, deadline.Token) };
                }
                catch (RequestFailedException exception)
                {
                    // SDK error bodies may contain signed URLs or resource details.
                    string reason = reasonFor(exception.Status);
                    throw Program.Reason((reason ?? failed) + " Azure HTTP status: " + exception.Status + ".");
                }
                catch (ArgumentException) { throw Program.Reason(failed + " Check the connection string and resource names."); }
                catch (FormatException) { throw Program.Reason(failed + " Check the connection string and resource names."); }
                catch (System.Net.Http.HttpRequestException) { throw Program.Reason(failed + " Check the storage connection and network."); }
                catch (IOException) { throw Program.Reason(failed + " Check the storage connection and network."); }
                catch (AggregateException) { throw Program.Reason(failed + " Check the storage connection and network."); }
            }
        }
    }
}
