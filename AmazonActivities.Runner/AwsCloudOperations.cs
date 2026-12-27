using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.SimpleNotificationService;
using Amazon.SimpleNotificationService.Model;
using Amazon.SQS;
using Amazon.SQS.Model;
using AmazonActivities;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace AmazonActivities.Runner
{
    internal static class AwsCloudOperations
    {
        private static readonly Dictionary<string, IAmazonS3> s3Clients = new Dictionary<string, IAmazonS3>(StringComparer.Ordinal);
        private static readonly Dictionary<string, IAmazonSQS> sqsClients = new Dictionary<string, IAmazonSQS>(StringComparer.Ordinal);
        private static readonly Dictionary<string, IAmazonSimpleNotificationService> snsClients = new Dictionary<string, IAmazonSimpleNotificationService>(StringComparer.Ordinal);
        private static readonly Dictionary<string, SqsLease> leases = new Dictionary<string, SqsLease>(StringComparer.Ordinal);
        private static readonly Timer renewalTimer = new Timer(_ => RenewLeases(), null, 1000, 1000);
        // Factories enable deterministic SDK fakes without changing production URLs or credentials.
        internal static Func<AwsOperationRequest, IAmazonS3> S3Client = GetS3Client;
        internal static Func<AwsOperationRequest, IAmazonSQS> SqsClient = GetSqsClient;
        internal static Func<AwsOperationRequest, IAmazonSimpleNotificationService> SnsClient = GetSnsClient;
        internal static Func<DateTimeOffset> UtcNow = () => DateTimeOffset.UtcNow;
        internal static int LeaseCount { get { lock (leases) return leases.Count; } }

        internal static AwsOperationResponse Execute(string operation, AwsOperationRequest request)
        {
            if (request == null) throw Program.Reason("AWS request is required.");
            switch (operation)
            {
                case "complete-sqs": return FinishLease(request.LeaseId, true);
                case "abandon-sqs": return FinishLease(request.LeaseId, false);
            }
            Require(request.Region, "Region");
            Require(request.AccessKeyId, "Access Key ID");
            Require(request.SecretAccessKey, "Secret Access Key");
            switch (operation)
            {
                case "download-s3": return Download(request);
                case "list-s3": return List(request);
                case "delete-s3": return Delete(request);
                case "send-sqs": return Send(request);
                case "receive-sqs": return Receive(request);
                case "publish-sns": return Publish(request);
                default: throw new InvalidOperationException("Unsupported AWS runner operation.");
            }
        }

        private static AwsOperationResponse Download(AwsOperationRequest request)
        {
            RequireObject(request);
            // 8 MiB stays inside the default 64 MiB version 5 envelope even when text is JSON-escaped twice.
            Range(request.MaximumBytes, 1, 8 * 1024 * 1024, "Maximum download bytes");
            using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60)))
            using (var response = S3Client(request).GetObjectAsync(new GetObjectRequest { BucketName = request.BucketName, Key = request.FileName,
                VersionId = EmptyToNull(request.VersionId), EtagToMatch = EmptyToNull(request.ExpectedETag) }, deadline.Token).GetAwaiter().GetResult())
            {
                if (response.ContentLength > request.MaximumBytes) throw Program.Reason("The S3 object exceeds Maximum Download MB.");
                using (var output = new MemoryStream())
                {
                    var buffer = new byte[81920];
                    int read;
                    while ((read = response.ResponseStream.ReadAsync(buffer, 0, buffer.Length, deadline.Token).GetAwaiter().GetResult()) > 0)
                    {
                        if (output.Length + read > request.MaximumBytes) throw Program.Reason("The S3 object exceeds Maximum Download MB.");
                        output.Write(buffer, 0, read);
                    }
                    return new AwsOperationResponse { ContentBase64 = Convert.ToBase64String(output.ToArray()), Size = output.Length, ETag = response.ETag,
                        VersionId = response.VersionId, ContentType = response.Headers.ContentType,
                        MetadataJson = JsonConvert.SerializeObject(new { bucket = request.BucketName, name = request.FileName, size = output.Length,
                            contentType = response.Headers.ContentType, etag = response.ETag, versionId = response.VersionId, lastModifiedUtc = response.LastModified?.ToUniversalTime().ToString("O") }) };
                }
            }
        }

        private static AwsOperationResponse List(AwsOperationRequest request)
        {
            Require(request.BucketName, "Bucket Name");
            Range(request.PageSize, 1, 1000, "Page size");
            var response = S3Client(request).ListObjectsV2Async(new ListObjectsV2Request { BucketName = request.BucketName, Prefix = request.Prefix,
                MaxKeys = request.PageSize, ContinuationToken = EmptyToNull(request.ContinuationToken) }).GetAwaiter().GetResult();
            return FormatList(request, response);
        }

        internal static AwsOperationResponse FormatList(AwsOperationRequest request, ListObjectsV2Response response)
        {
            bool truncated = response.IsTruncated == true;
            if (truncated && string.IsNullOrEmpty(response.NextContinuationToken)) throw Program.Reason("S3 returned a partial page without a continuation token.");
            string next = truncated ? response.NextContinuationToken : null;
            return new AwsOperationResponse { NextToken = next, Body = JsonConvert.SerializeObject(new { bucket = request.BucketName,
                objects = (response.S3Objects ?? new List<S3Object>()).Select(o => new { name = o.Key, size = o.Size, lastModifiedUtc = o.LastModified?.ToUniversalTime().ToString("O"), etag = o.ETag }),
                nextToken = next, isTruncated = truncated }) };
        }

        private static AwsOperationResponse Delete(AwsOperationRequest request)
        {
            RequireObject(request);
            var response = S3Client(request).DeleteObjectAsync(new DeleteObjectRequest { BucketName = request.BucketName, Key = request.FileName,
                VersionId = EmptyToNull(request.VersionId) }).GetAwaiter().GetResult();
            return new AwsOperationResponse { Body = JsonConvert.SerializeObject(new { deleted = true, bucket = request.BucketName, name = request.FileName, versionId = response.VersionId, deleteMarker = string.Equals(response.DeleteMarker, "true", StringComparison.OrdinalIgnoreCase) }) };
        }

        private static AwsOperationResponse Send(AwsOperationRequest request)
        {
            RequireQueue(request.QueueUrl);
            Require(request.Body, "Message body");
            if (request.QueueUrl.EndsWith(".fifo", StringComparison.OrdinalIgnoreCase)) Require(request.MessageGroupId, "Message Group ID for a FIFO queue");
            var attributes = Attributes(request.MessageAttributesJson);
            var response = SqsClient(request).SendMessageAsync(new SendMessageRequest { QueueUrl = request.QueueUrl, MessageBody = request.Body,
                MessageGroupId = EmptyToNull(request.MessageGroupId), MessageDeduplicationId = EmptyToNull(request.MessageDeduplicationId),
                MessageAttributes = attributes.Count == 0 ? null : attributes.ToDictionary(p => p.Key, p => new Amazon.SQS.Model.MessageAttributeValue { DataType = p.Value.DataType, StringValue = p.Value.StringValue, BinaryValue = p.Value.BinaryValue }) }).GetAwaiter().GetResult();
            return new AwsOperationResponse { MessageId = response.MessageId, Body = JsonConvert.SerializeObject(new { messageId = response.MessageId, sequenceNumber = response.SequenceNumber, md5OfBody = response.MD5OfMessageBody }) };
        }

        private static AwsOperationResponse Publish(AwsOperationRequest request)
        {
            Require(request.TopicArn, "Topic ARN");
            Require(request.Body, "Message body");
            if (request.TopicArn.EndsWith(".fifo", StringComparison.OrdinalIgnoreCase)) Require(request.MessageGroupId, "Message Group ID for a FIFO topic");
            var attributes = Attributes(request.MessageAttributesJson);
            var response = SnsClient(request).PublishAsync(new PublishRequest { TopicArn = request.TopicArn, Message = request.Body, Subject = EmptyToNull(request.Subject),
                MessageGroupId = EmptyToNull(request.MessageGroupId), MessageDeduplicationId = EmptyToNull(request.MessageDeduplicationId),
                MessageAttributes = attributes.Count == 0 ? null : attributes.ToDictionary(p => p.Key, p => new Amazon.SimpleNotificationService.Model.MessageAttributeValue { DataType = p.Value.DataType, StringValue = p.Value.StringValue, BinaryValue = p.Value.BinaryValue }) }).GetAwaiter().GetResult();
            return new AwsOperationResponse { MessageId = response.MessageId, Body = JsonConvert.SerializeObject(new { messageId = response.MessageId, sequenceNumber = response.SequenceNumber }) };
        }

        private static AwsOperationResponse Receive(AwsOperationRequest request)
        {
            RequireQueue(request.QueueUrl);
            Range(request.WaitSeconds, 0, 20, "Wait seconds");
            Range(request.VisibilitySeconds, 30, 43200, "Visibility seconds");
            Range(request.RenewalSeconds, 0, 43200, "Maximum renewal seconds");
            Guid leaseId;
            if (!Guid.TryParseExact(request.LeaseId, "N", out leaseId)) throw Program.Reason("A unique receipt ownership identifier is required.");
            lock (leases)
            {
                if (leases.ContainsKey(request.LeaseId)) throw Program.Reason("Receive cannot be replayed for an existing receipt owner.");
                if (leases.Count >= 1024) throw Program.Reason("Too many SQS messages are waiting to be settled. Settle them before receiving more.");
            }
            var client = SqsClient(request);
            DateTimeOffset started = UtcNow();
            // Counting from request start conservatively handles long polling and network latency.
            var response = client.ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = request.QueueUrl, MaxNumberOfMessages = 1,
                WaitTimeSeconds = request.WaitSeconds, VisibilityTimeout = request.VisibilitySeconds,
                MessageSystemAttributeNames = new List<string> { "All" }, MessageAttributeNames = new List<string> { "All" } }).GetAwaiter().GetResult();
            var message = response.Messages?.SingleOrDefault();
            if (message == null) return new AwsOperationResponse { Found = false, Body = string.Empty, MetadataJson = "{\"found\":false}", DeliveryCount = "0" };
            Require(message.ReceiptHandle, "SQS receipt handle");
            var lease = new SqsLease { Client = client, QueueUrl = request.QueueUrl, ReceiptHandle = message.ReceiptHandle,
                VisibilitySeconds = request.VisibilitySeconds, Expires = started.AddSeconds(request.VisibilitySeconds),
                RenewalUntil = started.AddSeconds(Math.Min(request.RenewalSeconds, 43190)), AbsoluteUntil = started.AddSeconds(43190) };
            lock (leases) leases.Add(request.LeaseId, lease);
            string count;
            if (message.Attributes == null || !message.Attributes.TryGetValue("ApproximateReceiveCount", out count)) count = string.Empty;
            var result = new AwsOperationResponse { Found = true, Body = message.Body ?? string.Empty, MessageId = message.MessageId, ReceiptHandle = message.ReceiptHandle,
                DeliveryCount = count, VisibilityUntilUtc = lease.Expires.ToString("O"), RenewalUntilUtc = lease.RenewalUntil.ToString("O") };
            result.MetadataJson = JsonConvert.SerializeObject(new { found = true, messageId = result.MessageId, receiptHandle = result.ReceiptHandle,
                deliveryCount = count, visibilitySeconds = request.VisibilitySeconds, visibilityUntilUtc = result.VisibilityUntilUtc,
                renewalUntilUtc = result.RenewalUntilUtc, attributes = message.Attributes,
                messageAttributes = (message.MessageAttributes ?? new Dictionary<string, Amazon.SQS.Model.MessageAttributeValue>()).ToDictionary(p => p.Key,
                    p => new { dataType = p.Value.DataType, stringValue = p.Value.StringValue, binaryValue = p.Value.BinaryValue == null ? null : Convert.ToBase64String(p.Value.BinaryValue.ToArray()) }) });
            return result;
        }

        private static AwsOperationResponse FinishLease(string identifier, bool complete)
        {
            Require(identifier, "Receipt ownership identifier");
            SqsLease lease;
            lock (leases)
            {
                if (!leases.TryGetValue(identifier, out lease))
                {
                    if (complete) throw Program.Reason("This SQS receipt is no longer held, so the message was not acknowledged and may be delivered again.");
                    return new AwsOperationResponse();
                }
                leases.Remove(identifier);
            }
            lock (lease)
            {
                lease.Stopped = true;
                if (complete)
                {
                    // Never acknowledge after uncertain renewal or known expiry, even if SQS
                    // would return success for an old receipt handle.
                    if (lease.Failed || UtcNow() >= lease.Expires) throw Program.Reason("The SQS message's visibility expired or could not be renewed, so it was not acknowledged and may be delivered again.");
                    lease.Client.DeleteMessageAsync(new DeleteMessageRequest { QueueUrl = lease.QueueUrl, ReceiptHandle = lease.ReceiptHandle }).GetAwaiter().GetResult();
                }
                // Rollback/close deliberately leaves retryable: stop renewal without an
                // extra mutation or unsafe replay. SQS restores visibility on expiry.
                return new AwsOperationResponse { Body = complete ? "{\"acknowledged\":true}" : "{\"acknowledged\":false}" };
            }
        }

        internal static void RenewLeases()
        {
            KeyValuePair<string, SqsLease>[] snapshot;
            lock (leases) snapshot = leases.ToArray();
            foreach (var entry in snapshot)
            {
                var lease = entry.Value;
                // Timer ticks must not queue behind a previous network renewal.
                if (!Monitor.TryEnter(lease)) continue;
                try
                {
                    DateTimeOffset now = UtcNow();
                    if (lease.Stopped) continue;
                    if (now >= lease.Expires)
                    {
                        lease.Failed = true;
                        lock (leases) leases.Remove(entry.Key);
                        continue;
                    }
                    if (lease.Failed || now >= lease.RenewalUntil || (lease.Expires - now).TotalSeconds > Math.Max(15, lease.VisibilitySeconds / 2)) continue;
                    int seconds = Math.Min(lease.VisibilitySeconds, (int)Math.Floor((lease.AbsoluteUntil - now).TotalSeconds));
                    if (seconds < 30) continue;
                    try
                    {
                        lease.Client.ChangeMessageVisibilityAsync(new ChangeMessageVisibilityRequest { QueueUrl = lease.QueueUrl, ReceiptHandle = lease.ReceiptHandle, VisibilityTimeout = seconds }).GetAwaiter().GetResult();
                        if (UtcNow() >= lease.Expires) { lease.Failed = true; continue; }
                        lease.Expires = now.AddSeconds(seconds);
                    }
                    catch { lease.Failed = true; } // Unknown outcome is never retried.
                }
                finally { Monitor.Exit(lease); }
            }
        }

        // Its own clients with retries off: Upload's client and behaviour are unchanged.
        private static IAmazonS3 GetS3Client(AwsOperationRequest request)
        {
            string key = request.Region + "\n" + request.AccessKeyId + "\n" + request.SecretAccessKey + "\n" + Program.ServiceUrlOverride;
            lock (s3Clients)
            {
                IAmazonS3 client;
                if (!s3Clients.TryGetValue(key, out client))
                {
                    RegionEndpoint region = RegionEndpoint.GetBySystemName(request.Region);
                    var configuration = Program.ServiceUrlOverride == null ? new AmazonS3Config { RegionEndpoint = region }
                        : new AmazonS3Config { ServiceURL = Program.ServiceUrlOverride, ForcePathStyle = true, AuthenticationRegion = region.SystemName };
                    client = new AmazonS3Client(new BasicAWSCredentials(request.AccessKeyId, request.SecretAccessKey), Configure(configuration, 60));
                    s3Clients.Add(key, client);
                }
                return client;
            }
        }

        private static IAmazonSQS GetSqsClient(AwsOperationRequest request)
        {
            string key = request.Region + "\n" + request.AccessKeyId + "\n" + request.SecretAccessKey;
            lock (sqsClients)
            {
                IAmazonSQS client;
                if (!sqsClients.TryGetValue(key, out client))
                {
                    client = new AmazonSQSClient(new BasicAWSCredentials(request.AccessKeyId, request.SecretAccessKey), Configure(new AmazonSQSConfig {
                        RegionEndpoint = RegionEndpoint.GetBySystemName(request.Region) }, 35));
                    sqsClients.Add(key, client);
                }
                return client;
            }
        }

        private static IAmazonSimpleNotificationService GetSnsClient(AwsOperationRequest request)
        {
            string key = request.Region + "\n" + request.AccessKeyId + "\n" + request.SecretAccessKey;
            lock (snsClients)
            {
                IAmazonSimpleNotificationService client;
                if (!snsClients.TryGetValue(key, out client))
                {
                    client = new AmazonSimpleNotificationServiceClient(new BasicAWSCredentials(request.AccessKeyId, request.SecretAccessKey), Configure(new AmazonSimpleNotificationServiceConfig {
                        RegionEndpoint = RegionEndpoint.GetBySystemName(request.Region) }, 35));
                    snsClients.Add(key, client);
                }
                return client;
            }
        }

        internal static T Configure<T>(T configuration, int seconds) where T : ClientConfig
        {
            configuration.MaxErrorRetry = 0;
            configuration.Timeout = TimeSpan.FromSeconds(seconds);
#if NETFRAMEWORK
            configuration.ReadWriteTimeout = TimeSpan.FromSeconds(seconds);
#endif
            return configuration;
        }

        private static Dictionary<string, AttributeValue> Attributes(string json)
        {
            try
            {
                var result = new Dictionary<string, AttributeValue>(StringComparer.Ordinal);
                if (string.IsNullOrWhiteSpace(json)) return result;
                if (Encoding.UTF8.GetByteCount(json) > 256 * 1024) throw Program.Reason("Message attributes JSON is too large.");
                JObject parsed;
                using (var reader = new JsonTextReader(new StringReader(json)) { MaxDepth = 8, DateParseHandling = DateParseHandling.None })
                {
                    parsed = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                    if (reader.Read()) throw Program.Reason("Message attributes must be one JSON object.");
                }
                if (parsed.Count > 10) throw Program.Reason("At most ten message attributes are supported.");
                foreach (var property in parsed.Properties())
                {
                    var value = property.Value as JObject;
                    if (value == null) throw Program.Reason("Each message attribute must be an object with DataType and StringValue or BinaryValue.");
                    if (value.Properties().Any(p => p.Name != "DataType" && p.Name != "StringValue" && p.Name != "BinaryValue")) throw Program.Reason("Unknown message attribute field.");
                    if (value.Properties().Any(p => p.Value.Type != JTokenType.String)) throw Program.Reason("Message attribute fields must be JSON strings.");
                    string dataType = (string)value["DataType"];
                    Require(dataType, "Attribute DataType");
                    string type = dataType.Split('.')[0];
                    bool binary = type == "Binary";
                    if (!binary && type != "String" && type != "Number" && type != "String.Array") throw Program.Reason("Unsupported message attribute DataType.");
                    if (binary ? value["BinaryValue"] == null || value["StringValue"] != null : value["StringValue"] == null || value["BinaryValue"] != null)
                        throw Program.Reason("Message attribute requires exactly one correctly typed value.");
                    result.Add(property.Name, new AttributeValue { DataType = dataType, StringValue = binary ? null : (string)value["StringValue"],
                        BinaryValue = binary ? new MemoryStream(Convert.FromBase64String((string)value["BinaryValue"]), false) : null });
                }
                return result;
            }
            catch (JsonException) { throw Program.Reason("Message Attributes JSON must be one JSON object with unique attribute names."); }
            catch (FormatException) { throw Program.Reason("A Binary message attribute's BinaryValue must be base64."); }
        }

        private static void RequireObject(AwsOperationRequest request) { Require(request.BucketName, "Bucket Name"); Require(request.FileName, "File Name"); }
        private static void Require(string value, string name) { if (string.IsNullOrWhiteSpace(value)) throw Program.Reason(name + " is required."); }
        private static void Range(int value, int min, int max, string name) { if (value < min || value > max) throw Program.Reason(name + " must be between " + min + " and " + max + "."); }
        private static string EmptyToNull(string value) { return string.IsNullOrEmpty(value) ? null : value; }
        private static void RequireQueue(string value)
        {
            Uri uri;
            if (!Uri.TryCreate(value, UriKind.Absolute, out uri) || uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.UserInfo)) throw Program.Reason("Queue URL must be an HTTPS URL.");
        }
        private sealed class AttributeValue { internal string DataType; internal string StringValue; internal MemoryStream BinaryValue; }
        private sealed class SqsLease
        {
            internal IAmazonSQS Client;
            internal string QueueUrl;
            internal string ReceiptHandle;
            internal int VisibilitySeconds;
            internal DateTimeOffset Expires;
            internal DateTimeOffset RenewalUntil;
            internal DateTimeOffset AbsoluteUntil;
            internal bool Failed;
            internal bool Stopped;
        }
    }
}
