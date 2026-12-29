using HL7Soup.Integrations;
using Popokey.ExtensionRunners;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Text;

namespace AmazonActivities
{
    // S3 Download, List and Delete, SQS Send, Receive, Acknowledge and Release, and SNS Publish (XD9M).
    public abstract class AwsCloudActivityBase : AwsActivityBase
    {
        // Version 5's bridge shows the Host only a sentence the library wrote on purpose; version 4 shows the message as before.
        private protected static Exception Reason(string sentence)
        {
#if EXTENSION_BRIDGE_RUNNER
            return new ExtensionReasonException(sentence);
#else
            return new ArgumentException(sentence);
#endif
        }

        private protected static string Optional(Dictionary<string, string> parameters, string name)
        {
            string value;
            return parameters != null && parameters.TryGetValue(name, out value) ? value ?? string.Empty : string.Empty;
        }

        private protected static string Required(Dictionary<string, string> parameters, string name)
        {
            string value = Optional(parameters, name);
            if (string.IsNullOrWhiteSpace(value)) throw Reason("The parameter '" + name + "' is required.");
            return value;
        }

        private protected static int Number(Dictionary<string, string> parameters, string name, int fallback, int minimum, int maximum)
        {
            string value = Optional(parameters, name);
            if (string.IsNullOrWhiteSpace(value)) return fallback;
            int parsed;
            if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) || parsed < minimum || parsed > maximum)
                throw Reason(name + " must be between " + minimum + " and " + maximum + ".");
            return parsed;
        }

        private protected static AwsOperationRequest Connection(Dictionary<string, string> parameters)
        {
            return new AwsOperationRequest { Region = Required(parameters, "Region").Trim(),
                AccessKeyId = Required(parameters, "Access Key ID").Trim(), SecretAccessKey = Required(parameters, "Secret Access Key") };
        }

        private protected static AwsOperationRequest ObjectRequest(Dictionary<string, string> parameters)
        {
            var request = Connection(parameters);
            request.BucketName = Required(parameters, "Bucket Name");
            request.FileName = Required(parameters, "File Name");
            request.VersionId = Optional(parameters, "Version ID");
            return request;
        }

        private protected static void SetBytes(IMessage message, string base64)
        {
            byte[] bytes = Convert.FromBase64String(base64 ?? string.Empty);
            Type type = message.GetType();
            string kind = type.GetProperty("MessageType")?.GetValue(message)?.ToString();
            bool binary = message is IDicomMessage || type.Name == "BinaryMessage" || string.Equals(kind, "Binary", StringComparison.OrdinalIgnoreCase) || string.Equals(kind, "Dicom", StringComparison.OrdinalIgnoreCase);
            if (binary) { message.SetText(Convert.ToBase64String(bytes)); return; }
            try { message.SetText(new UTF8Encoding(false, true).GetString(bytes)); }
            catch (DecoderFallbackException) { throw Reason("The S3 object is not valid UTF-8 text. Use a Binary response message."); }
        }

        private protected static void Variable(IWorkflowInstance workflow, string name, string value) { workflow.SetVariable(name, value ?? string.Empty); }
    }

    [DisplayName("AWS S3 Download")]
    [Description("Downloads one exact object. Binary/DICOM responses contain base64; text responses require valid UTF-8.")]
    [Parameter("Bucket Name", "S3 bucket name.", isRequired: true)]
    [Parameter("File Name", "Exact object key, including any prefix.", isRequired: true)]
    [Parameter("Region", "AWS region system name, for example us-west-1.", isRequired: true)]
    [Parameter("Access Key ID", "AWS access key ID.", isRequired: true)]
    [Parameter("Secret Access Key", "AWS secret access key.", isRequired: true)]
    [ParameterUi("Secret Access Key", Purpose = "Secret")]
    [Parameter("Version ID", "Optional exact object version to download.", isRequired: false)]
    [Parameter("Expected ETag", "Optional ETag from listing. Fails if the object changed.", isRequired: false)]
    [Parameter("Maximum Download MB", "Maximum object size in MiB: 1 to 8. Blank uses 8 to allow for encoded bridge responses.", isRequired: false)]
    [ParameterUi("Maximum Download MB", EditorType = "Integer")]
    [Variable("S3 Metadata", "{\"bucket\":\"incoming\",\"name\":\"orders/message.hl7\",\"size\":128,\"contentType\":\"text/plain\",\"etag\":\"sample-etag\",\"versionId\":\"sample-version\",\"lastModifiedUtc\":\"2026-01-01T00:00:00Z\"}")]
    [Variable("S3 ETag", "")]
    [Variable("S3 Version ID", "")]
    [Variable("S3 Content Type", "application/octet-stream")]
    [Variable("S3 Size", "0")]
    [InMessage("", TypeOfMessages.Text)]
    [OutMessage("U2FtcGxlIG9iamVjdCBjb250ZW50", TypeOfMessages.UserDefined, TypeOfMessages.Binary)]
#if EXTENSION_BRIDGE_RUNNER
    [Popokey.ExtensionRunners.ExtensionDesigner(typeof(Popokey.ExtensionRunners.AwsDesigner))]
#endif
    public sealed class S3Download : AwsCloudActivityBase
    {
        public override void Process(IWorkflowInstance workflow, IActivityInstance activity, Dictionary<string, string> parameters)
        {
            EnsureActivityInstanceReady(activity);
            var request = ObjectRequest(parameters);
            request.ExpectedETag = Optional(parameters, "Expected ETag");
            request.MaximumBytes = Number(parameters, "Maximum Download MB", 8, 1, 8) * 1024 * 1024;
            var response = AwsActivitySupport.Execute("download-s3", request);
            SetBytes(activity.ResponseMessage, response.ContentBase64);
            Variable(workflow, "S3 Metadata", response.MetadataJson);
            Variable(workflow, "S3 ETag", response.ETag);
            Variable(workflow, "S3 Version ID", response.VersionId);
            Variable(workflow, "S3 Content Type", response.ContentType);
            Variable(workflow, "S3 Size", response.Size.ToString(CultureInfo.InvariantCulture));
        }
    }

    [DisplayName("AWS S3 List")]
    [Description("Returns one JSON page. Pass S3 Next Token to the next invocation until it is empty.")]
    [Parameter("Bucket Name", "S3 bucket name.", isRequired: true)]
    [Parameter("Region", "AWS region system name, for example us-west-1.", isRequired: true)]
    [Parameter("Access Key ID", "AWS access key ID.", isRequired: true)]
    [Parameter("Secret Access Key", "AWS secret access key.", isRequired: true)]
    [ParameterUi("Secret Access Key", Purpose = "Secret")]
    [Parameter("Prefix", "Optional object key prefix. Not a local folder path.", isRequired: false)]
    [Parameter("Page Size", "Maximum objects in this page, 1 to 1000. Default 100.", isRequired: false)]
    [ParameterUi("Page Size", EditorType = "Integer")]
    [Parameter("Continuation Token", "Opaque nextToken returned by the previous page, or blank for the first page.", isRequired: false)]
    [Variable("S3 Next Token", "")]
    [InMessage("", TypeOfMessages.Text)]
    [OutMessage("{\"bucket\":\"incoming\",\"objects\":[{\"name\":\"orders/message.hl7\",\"size\":128,\"lastModifiedUtc\":\"2026-01-01T00:00:00Z\",\"etag\":\"sample-etag\"}],\"nextToken\":null,\"isTruncated\":false}", TypeOfMessages.JSON)]
#if EXTENSION_BRIDGE_RUNNER
    [Popokey.ExtensionRunners.ExtensionDesigner(typeof(Popokey.ExtensionRunners.AwsDesigner))]
#endif
    public sealed class S3List : AwsCloudActivityBase
    {
        public override void Process(IWorkflowInstance workflow, IActivityInstance activity, Dictionary<string, string> parameters)
        {
            EnsureActivityInstanceReady(activity);
            var request = Connection(parameters);
            request.BucketName = Required(parameters, "Bucket Name");
            request.Prefix = Optional(parameters, "Prefix");
            request.PageSize = Number(parameters, "Page Size", 100, 1, 1000);
            request.ContinuationToken = Optional(parameters, "Continuation Token");
            var response = AwsActivitySupport.Execute("list-s3", request);
            activity.ResponseMessage.SetText(response.Body);
            Variable(workflow, "S3 Next Token", response.NextToken);
        }
    }

    [DisplayName("AWS S3 Delete")]
    [Description("Explicitly deletes the supplied key/version. Place after successful downstream processing. No automatic deletion is performed by Download or List.")]
    [Parameter("Bucket Name", "S3 bucket name.", isRequired: true)]
    [Parameter("File Name", "Exact object key to delete.", isRequired: true)]
    [Parameter("Region", "AWS region system name, for example us-west-1.", isRequired: true)]
    [Parameter("Access Key ID", "AWS access key ID.", isRequired: true)]
    [Parameter("Secret Access Key", "AWS secret access key.", isRequired: true)]
    [ParameterUi("Secret Access Key", Purpose = "Secret")]
    [Parameter("Version ID", "Optional exact version to delete, for example from S3 Download. Blank deletes the current key (creates a delete marker in versioned buckets).", isRequired: false)]
    [InMessage("", TypeOfMessages.Text)]
    [OutMessage("{\"deleted\":true,\"bucket\":\"incoming\",\"name\":\"orders/message.hl7\",\"versionId\":\"sample-version\",\"deleteMarker\":false}", TypeOfMessages.JSON)]
#if EXTENSION_BRIDGE_RUNNER
    [Popokey.ExtensionRunners.ExtensionDesigner(typeof(Popokey.ExtensionRunners.AwsDesigner))]
#endif
    public sealed class S3Delete : AwsCloudActivityBase
    {
        public override void Process(IWorkflowInstance workflow, IActivityInstance activity, Dictionary<string, string> parameters)
        {
            EnsureActivityInstanceReady(activity);
            activity.ResponseMessage.SetText(AwsActivitySupport.Execute("delete-s3", ObjectRequest(parameters)).Body);
        }
    }

    [DisplayName("AWS SQS Send")]
    [Parameter("Queue URL", "Full SQS queue URL.", isRequired: true)]
    [Parameter("Region", "AWS region system name, for example us-west-1.", isRequired: true)]
    [Parameter("Access Key ID", "AWS access key ID.", isRequired: true)]
    [Parameter("Secret Access Key", "AWS secret access key.", isRequired: true)]
    [ParameterUi("Secret Access Key", Purpose = "Secret")]
    [Parameter("Message Group ID", "Required for FIFO queues.", isRequired: false)]
    [Parameter("Message Deduplication ID", "FIFO deduplication ID. Required unless content-based deduplication is enabled on the queue.", isRequired: false)]
    [Parameter("Message Attributes JSON", "Optional object of attributes, e.g. {\"kind\":{\"DataType\":\"String\",\"StringValue\":\"HL7\"}}. BinaryValue is base64.", isRequired: false)]
    [Variable("SQS Message ID", "")]
    [InMessage("", TypeOfMessages.UserDefined)]
    [OutMessage("{\"messageId\":\"sample-message-id\",\"sequenceNumber\":null,\"md5OfBody\":\"sample-checksum\"}", TypeOfMessages.JSON)]
#if EXTENSION_BRIDGE_RUNNER
    [Popokey.ExtensionRunners.ExtensionDesigner(typeof(Popokey.ExtensionRunners.SqsDesigner))]
#endif
    public sealed class SqsSend : AwsCloudActivityBase
    {
        public override void Process(IWorkflowInstance workflow, IActivityInstance activity, Dictionary<string, string> parameters)
        {
            EnsureActivityInstanceReady(activity);
            var request = Connection(parameters);
            request.QueueUrl = Required(parameters, "Queue URL");
            request.Body = activity.Message.Text ?? string.Empty;
            request.MessageGroupId = Optional(parameters, "Message Group ID");
            request.MessageDeduplicationId = Optional(parameters, "Message Deduplication ID");
            request.MessageAttributesJson = Optional(parameters, "Message Attributes JSON");
            var response = AwsActivitySupport.Execute("send-sqs", request);
            activity.ResponseMessage.SetText(response.Body);
            Variable(workflow, "SQS Message ID", response.MessageId);
        }
    }

    [DisplayName("AWS SQS Receive")]
    [Description("Receives at most one message and keeps it until the run that received it succeeds. Rollback/close stops renewal and leaves the message to reappear after visibility expires. Consumers must tolerate duplicates.")]
    [Parameter("Queue URL", "Full SQS queue URL.", isRequired: true)]
    [Parameter("Region", "AWS region system name, for example us-west-1.", isRequired: true)]
    [Parameter("Access Key ID", "AWS access key ID.", isRequired: true)]
    [Parameter("Secret Access Key", "AWS secret access key.", isRequired: true)]
    [ParameterUi("Secret Access Key", Purpose = "Secret")]
    [Parameter("Wait Seconds", "Bounded long poll, 0 to 20 seconds. Default 0.", isRequired: false)]
    [ParameterUi("Wait Seconds", EditorType = "Integer")]
    [Parameter("Visibility Seconds", "Visibility for processing, 30 to 43200 seconds. Default 120.", isRequired: false)]
    [ParameterUi("Visibility Seconds", EditorType = "Integer")]
    [Parameter("Maximum Renewal Seconds", "Maximum time to renew visibility after receiving, 0 to 43200 seconds. Default 3600. Zero disables renewal. Success after expiry or renewal failure fails without deleting.", isRequired: false)]
    [ParameterUi("Maximum Renewal Seconds", EditorType = "Integer")]
    [Parameter("Settlement Mode", "On Success (default) deletes the message when the run that received it succeeds. Use Explicit for activity/response queues, which do not receive that callback; add SQS Acknowledge after successful processing.", isRequired: false)]
    [ParameterUi("Settlement Mode", Options = new[] { "On Success", "Explicit" })]
    [Variable("SQS Found", "False")]
    [Variable("SQS Message ID", "")]
    [Variable("SQS Receipt Handle", "")]
    [Variable("SQS Receipt Token", "")]
    [Variable("SQS Delivery Count", "0")]
    [Variable("SQS Visibility Until UTC", "")]
    [Variable("SQS Renewal Until UTC", "")]
    [Variable("SQS Metadata", "{\"found\":true,\"messageId\":\"sample-message-id\",\"receiptHandle\":\"sample-receipt\",\"deliveryCount\":\"1\",\"visibilitySeconds\":120,\"visibilityUntilUtc\":\"2026-01-01T00:02:00Z\",\"renewalUntilUtc\":\"2026-01-01T01:00:00Z\",\"attributes\":{},\"messageAttributes\":{}}")]
    [InMessage("", TypeOfMessages.Text)]
    [OutMessage("Sample received message", TypeOfMessages.UserDefined, TypeOfMessages.Text)]
#if EXTENSION_BRIDGE_RUNNER
    [Popokey.ExtensionRunners.ExtensionDesigner(typeof(Popokey.ExtensionRunners.SqsDesigner))]
#endif
    public sealed class SqsReceive : AwsCloudActivityBase
    {
        private readonly object gate = new object();
        private readonly List<ReceiptOwner> receipts = new List<ReceiptOwner>();

        public override void Process(IWorkflowInstance workflow, IActivityInstance activity, Dictionary<string, string> parameters)
        {
            EnsureActivityInstanceReady(activity);
            var request = Connection(parameters);
            request.QueueUrl = Required(parameters, "Queue URL");
            request.WaitSeconds = Number(parameters, "Wait Seconds", 0, 0, 20);
            request.VisibilitySeconds = Number(parameters, "Visibility Seconds", 120, 30, 43200);
            request.RenewalSeconds = Number(parameters, "Maximum Renewal Seconds", 3600, 0, 43200);
            string mode = Optional(parameters, "Settlement Mode").Trim();
            bool automatic = string.IsNullOrEmpty(mode) || string.Equals(mode, "On Success", StringComparison.OrdinalIgnoreCase);
            if (!automatic && !string.Equals(mode, "Explicit", StringComparison.OrdinalIgnoreCase)) throw Reason("Settlement Mode must be On Success or Explicit.");
            request.LeaseId = Guid.NewGuid().ToString("N");
            var owner = CreateOwner(workflow, request.LeaseId);
            // Record before dispatch so failed response/application still receives cleanup.
            lock (gate)
            {
                int expired = receipts.RemoveAll(r => r.ForgetAfterUtc <= DateTimeOffset.UtcNow || !OwnerAlive(r));
                if (expired > 0) throw Reason("An earlier SQS message was never settled and its receipt has expired. Use Explicit settlement where there is no success callback, such as activity or response queues.");
                if (receipts.Count >= 1024) throw Reason("Too many SQS messages are waiting to be settled. Settle them before receiving more.");
                receipts.Add(owner);
            }
            try
            {
                var response = AwsActivitySupport.Execute("receive-sqs", request);
#if EXTENSION_BRIDGE_RUNNER
                // A cancelled or late call's result is discarded, so its message must not stay held for a token nobody gets.
                Popokey.ExtensionRunners.SourceAdapterDispatch.Cancellation.ThrowIfCancellationRequested();
#endif
                if (!response.Found) lock (gate) receipts.Remove(owner);
                if (response.Found)
                {
                    DateTimeOffset visibility, renewal;
                    if (DateTimeOffset.TryParse(response.VisibilityUntilUtc, out visibility) && DateTimeOffset.TryParse(response.RenewalUntilUtc, out renewal))
                    {
                        var latest = renewal.AddSeconds(request.VisibilitySeconds);
                        if (visibility > latest) latest = visibility;
                        var absolute = visibility.AddSeconds(43200 - request.VisibilitySeconds);
                        if (latest > absolute) latest = absolute;
                        lock (gate) owner.ForgetAfterUtc = latest.AddSeconds(5);
                    }
                }
                activity.ResponseMessage.SetText(response.Body ?? string.Empty);
                Variable(workflow, "SQS Found", response.Found ? "True" : "False");
                Variable(workflow, "SQS Message ID", response.MessageId);
                Variable(workflow, "SQS Receipt Handle", response.ReceiptHandle);
                Variable(workflow, "SQS Receipt Token", response.Found ? request.LeaseId : string.Empty);
                Variable(workflow, "SQS Delivery Count", response.DeliveryCount);
                Variable(workflow, "SQS Visibility Until UTC", response.VisibilityUntilUtc);
                Variable(workflow, "SQS Renewal Until UTC", response.RenewalUntilUtc);
                Variable(workflow, "SQS Metadata", response.MetadataJson);
                // Explicit settlement belongs to the downstream Acknowledge/Release activity.
                // Its bounded runner lease survives the receive activity's success callback.
                if (!automatic) lock (gate) receipts.Remove(owner);
            }
            catch
            {
                lock (gate) receipts.Remove(owner);
                // Cleanup changes only in-memory ownership; it never repeats Receive or
                // acknowledges a message after an uncertain result.
                try { AwsActivitySupport.Execute("abandon-sqs", new AwsOperationRequest { LeaseId = request.LeaseId }); } catch { }
                throw;
            }
        }

        public override void AllFunctionsSucceded(IWorkflowInstance workflow, IActivityInstance activity) { Finish(workflow, activity, true); }
        public override void RollBack(IWorkflowInstance workflow, IActivityInstance activity) { Finish(workflow, activity, false); }

        private void Finish(IWorkflowInstance workflow, IActivityInstance activity, bool success)
        {
            List<ReceiptOwner> owned;
            lock (gate)
            {
                // v4 supplies the LAST activity as callback activity; it is not the receive
                // activity. A v5 activity session is reused across workflow instances.
                owned = receipts.FindAll(r => Owns(r, workflow));
                foreach (var receipt in owned) receipts.Remove(receipt);
            }
            Exception failure = null;
            foreach (var receipt in owned)
            {
                try { AwsActivitySupport.Execute(success ? "complete-sqs" : "abandon-sqs", new AwsOperationRequest { LeaseId = receipt.LeaseId }); }
                catch (Exception ex) { if (failure == null) failure = ex; }
            }
            if (failure != null) throw Reason("SQS settlement failed, so a message may be delivered again. It was not retried.");
        }

        public override void Close()
        {
            List<ReceiptOwner> owned;
            lock (gate) { owned = new List<ReceiptOwner>(receipts); receipts.Clear(); }
            foreach (var receipt in owned)
                try { AwsActivitySupport.Execute("abandon-sqs", new AwsOperationRequest { LeaseId = receipt.LeaseId }); } catch { /* Visibility expiry remains the fallback. */ }
        }

        private sealed class ReceiptOwner
        {
#if !EXTENSION_BRIDGE_RUNNER
            internal WeakReference<IWorkflowInstance> Workflow;
#endif
            internal string LeaseId;
            internal DateTimeOffset ForgetAfterUtc = DateTimeOffset.MaxValue;
#if EXTENSION_BRIDGE_RUNNER
            internal string WorkflowId;
            internal int WorkflowInstanceId;
#endif
        }

        private static ReceiptOwner CreateOwner(IWorkflowInstance workflow, string leaseId)
        {
            var owner = new ReceiptOwner { LeaseId = leaseId };
#if EXTENSION_BRIDGE_RUNNER
            var context = (Popokey.ExtensionRunners.SourceAdapterContext)workflow;
            owner.WorkflowId = context.WorkflowId;
            owner.WorkflowInstanceId = context.WorkflowInstanceId;
            if (string.IsNullOrWhiteSpace(owner.WorkflowId)) throw Reason("SQS Receive needs the workflow's identity to own its receipt.");
#else
            owner.Workflow = new WeakReference<IWorkflowInstance>(workflow);
#endif
            return owner;
        }

        private static bool Owns(ReceiptOwner owner, IWorkflowInstance workflow)
        {
#if EXTENSION_BRIDGE_RUNNER
            var context = (Popokey.ExtensionRunners.SourceAdapterContext)workflow;
            return owner.WorkflowId == context.WorkflowId && owner.WorkflowInstanceId == context.WorkflowInstanceId;
#else
            IWorkflowInstance target;
            return owner.Workflow.TryGetTarget(out target) && ReferenceEquals(target, workflow);
#endif
        }

        private static bool OwnerAlive(ReceiptOwner owner)
        {
#if EXTENSION_BRIDGE_RUNNER
            return true;
#else
            IWorkflowInstance target;
            return owner.Workflow.TryGetTarget(out target);
#endif
        }
    }

    [DisplayName("AWS SQS Acknowledge")]
    [Description("Explicitly acknowledges the message owned by SQS Receipt Token. Use after successful processing when Receive uses Explicit settlement, including activity/response queue workflows.")]
    [Parameter("Receipt Token", "Opaque SQS Receipt Token returned by AWS SQS Receive in Explicit settlement mode. Valid only while the same runner and visibility ownership remain alive.", isRequired: true)]
    [InMessage("", TypeOfMessages.Text)]
    [OutMessage("{\"acknowledged\":true}", TypeOfMessages.JSON)]
    public sealed class SqsAcknowledge : AwsCloudActivityBase
    {
        public override void Process(IWorkflowInstance workflow, IActivityInstance activity, Dictionary<string, string> parameters)
        {
            EnsureActivityInstanceReady(activity);
            activity.ResponseMessage.SetText(AwsActivitySupport.Execute("complete-sqs", new AwsOperationRequest { LeaseId = Required(parameters, "Receipt Token") }).Body);
        }
    }

    [DisplayName("AWS SQS Release")]
    [Description("Stops renewing the message owned by SQS Receipt Token. It becomes available for retry when its current visibility period expires; it is not deleted.")]
    [Parameter("Receipt Token", "Opaque SQS Receipt Token returned by AWS SQS Receive in Explicit settlement mode.", isRequired: true)]
    [InMessage("", TypeOfMessages.Text)]
    [OutMessage("{\"acknowledged\":false}", TypeOfMessages.JSON)]
    public sealed class SqsRelease : AwsCloudActivityBase
    {
        public override void Process(IWorkflowInstance workflow, IActivityInstance activity, Dictionary<string, string> parameters)
        {
            EnsureActivityInstanceReady(activity);
            activity.ResponseMessage.SetText(AwsActivitySupport.Execute("abandon-sqs", new AwsOperationRequest { LeaseId = Required(parameters, "Receipt Token") }).Body ?? "{\"acknowledged\":false}");
        }
    }

    [DisplayName("AWS SNS Publish")]
    [Parameter("Topic ARN", "Full ARN of the SNS topic.", isRequired: true)]
    [Parameter("Region", "AWS region system name, for example us-west-1.", isRequired: true)]
    [Parameter("Access Key ID", "AWS access key ID.", isRequired: true)]
    [Parameter("Secret Access Key", "AWS secret access key.", isRequired: true)]
    [ParameterUi("Secret Access Key", Purpose = "Secret")]
    [Parameter("Subject", "Optional subject for email subscribers.", isRequired: false)]
    [Parameter("Message Group ID", "Required for FIFO topics.", isRequired: false)]
    [Parameter("Message Deduplication ID", "FIFO deduplication ID, unless topic content-based deduplication is enabled.", isRequired: false)]
    [Parameter("Message Attributes JSON", "Optional object of attributes with DataType and StringValue, or base64 BinaryValue.", isRequired: false)]
    [Variable("SNS Message ID", "")]
    [InMessage("", TypeOfMessages.UserDefined)]
    [OutMessage("{\"messageId\":\"sample-message-id\",\"sequenceNumber\":null}", TypeOfMessages.JSON)]
#if EXTENSION_BRIDGE_RUNNER
    [Popokey.ExtensionRunners.ExtensionDesigner(typeof(Popokey.ExtensionRunners.SnsDesigner))]
#endif
    public sealed class SnsPublish : AwsCloudActivityBase
    {
        public override void Process(IWorkflowInstance workflow, IActivityInstance activity, Dictionary<string, string> parameters)
        {
            EnsureActivityInstanceReady(activity);
            var request = Connection(parameters);
            request.TopicArn = Required(parameters, "Topic ARN");
            request.Body = activity.Message.Text ?? string.Empty;
            request.Subject = Optional(parameters, "Subject");
            request.MessageGroupId = Optional(parameters, "Message Group ID");
            request.MessageDeduplicationId = Optional(parameters, "Message Deduplication ID");
            request.MessageAttributesJson = Optional(parameters, "Message Attributes JSON");
            var response = AwsActivitySupport.Execute("publish-sns", request);
            activity.ResponseMessage.SetText(response.Body);
            Variable(workflow, "SNS Message ID", response.MessageId);
        }
    }
}
