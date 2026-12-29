using Amazon;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.SQS;
using Amazon.SQS.Model;
using Amazon.SimpleNotificationService;
using Amazon.SimpleNotificationService.Model;
using AmazonActivities;
using AmazonActivities.Runner;
using HL7Soup.Integrations.ExtensionBridge;
using Newtonsoft.Json.Linq;
using Popokey.ExtensionRunners;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

internal static class AwsTests
{
    private static int checks;
    private static FakeS3 s3 = new FakeS3();
    private static FakeSqs sqs = new FakeSqs();
    private static FakeSns sns = new FakeSns();
    private static DateTimeOffset now = DateTimeOffset.UtcNow;

    private static int Main()
    {
        try
        {
            AwsCloudOperations.S3Client = _ => s3;
            AwsCloudOperations.SqsClient = _ => sqs;
            AwsCloudOperations.SnsClient = _ => sns;
            AwsCloudOperations.UtcNow = () => now;
            Storage(); Messaging(); SdkVersion4Shapes(); LeaseFailures(); BridgeLifecycle(); AdapterOwnershipLimits(); Reasons(); LoadButtons();
            Console.WriteLine("PASS " + checks + " AWS storage/messaging/bridge checks with SDK fakes; no cloud requests.");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    private static AwsOperationRequest Request()
    {
        return new AwsOperationRequest { Region = "us-west-1", AccessKeyId = "fixture", SecretAccessKey = "fixture",
            BucketName = "bucket", FileName = "folder/object.bin", MaximumBytes = 1024, PageSize = 1,
            QueueUrl = "https://sqs.us-west-1.amazonaws.com/123/queue", TopicArn = "arn:aws:sns:us-west-1:123:topic",
            Body = "fixture body", VisibilitySeconds = 120, RenewalSeconds = 600, LeaseId = Guid.NewGuid().ToString("N") };
    }

    private static void Storage()
    {
        var request = Request(); request.VersionId = "version-1"; request.ExpectedETag = "\"etag-1\"";
        var download = AwsCloudOperations.Execute("download-s3", request);
        Equal("AAH/gA==", download.ContentBase64, "binary bytes preserved");
        Equal("version-1", s3.Download.VersionId, "version forwarded"); Equal("\"etag-1\"", s3.Download.EtagToMatch, "conditional read");
        request.MaximumBytes = 3; Throws(() => AwsCloudOperations.Execute("download-s3", request), "download bound enforced");
        request = Request(); request.Prefix = "folder/";
        var first = AwsCloudOperations.Execute("list-s3", request);
        Equal("page2", first.NextToken, "first page continuation"); Equal("folder/", s3.List.Prefix, "prefix forwarded");
        request.ContinuationToken = first.NextToken;
        var second = AwsCloudOperations.Execute("list-s3", request);
        Equal(null, second.NextToken, "last page has no token"); Equal("b", (string)JObject.Parse(second.Body)["objects"][0]["name"], "second page returned");
        request.VersionId = "version-1"; AwsCloudOperations.Execute("delete-s3", request);
        Equal("version-1", s3.Delete.VersionId, "explicit exact version delete"); Equal(1, s3.Deletes, "download/list never delete");
        Equal("folder/object.bin", s3.Delete.Key, "exact key deleted");
        Equal(false, (bool)JObject.Parse(AwsCloudOperations.Execute("delete-s3", request).Body)["deleteMarker"], "no delete marker is JSON false");
        request.VersionId = null;
        Equal(JTokenType.Boolean, JObject.Parse(AwsCloudOperations.Execute("delete-s3", request).Body)["deleteMarker"].Type, "deleteMarker is JSON true or false, as the sample response shows");
        Equal(true, (bool)JObject.Parse(AwsCloudOperations.Execute("delete-s3", request).Body)["deleteMarker"], "a delete marker is JSON true");
    }

    private static void Messaging()
    {
        var request = Request(); request.QueueUrl += ".fifo";
        Throws(() => AwsCloudOperations.Execute("send-sqs", request), "FIFO group required before send");
        Equal(0, sqs.Sends, "invalid FIFO does not dispatch");
        request.MessageGroupId = "group"; request.MessageDeduplicationId = "dedup";
        request.MessageAttributesJson = "{\"kind\":{\"DataType\":\"String\",\"StringValue\":\"HL7\"},\"bytes\":{\"DataType\":\"Binary\",\"BinaryValue\":\"AP8=\"}}";
        Equal("sent-id", AwsCloudOperations.Execute("send-sqs", request).MessageId, "send result");
        Equal("group", sqs.Send.MessageGroupId, "FIFO group mapping"); Equal("dedup", sqs.Send.MessageDeduplicationId, "FIFO dedup mapping");
        Equal("AP8=", Convert.ToBase64String(sqs.Send.MessageAttributes["bytes"].BinaryValue.ToArray()), "binary message attribute");
        request.Subject = "fixture subject";
        Equal("published-id", AwsCloudOperations.Execute("publish-sns", request).MessageId, "SNS result"); Equal("fixture subject", sns.Request.Subject, "SNS subject");
        request.MessageAttributesJson = "{\"a\":{},\"a\":{}}";
        Throws(() => AwsCloudOperations.Execute("send-sqs", request), "duplicate attributes rejected"); Equal(1, sqs.Sends, "invalid attributes never dispatch");
        request = Request(); sqs.Empty = true;
        Equal(false, AwsCloudOperations.Execute("receive-sqs", request).Found, "empty poll distinguished");
        sqs.Empty = false;
        request.WaitSeconds = 21; Throws(() => AwsCloudOperations.Execute("receive-sqs", request), "bounded polling");
    }

    // AWS SDK for .NET version 4 leaves unset values and collections null rather than false, MinValue or empty.
    private static void SdkVersion4Shapes()
    {
        var request = Request();
        var empty = JObject.Parse(AwsCloudOperations.FormatList(request, new ListObjectsV2Response()).Body);
        Equal(false, (bool)empty["isTruncated"], "unset IsTruncated is a last page");
        Equal(0, ((JArray)empty["objects"]).Count, "unset object list is an empty page");
        var undated = JObject.Parse(AwsCloudOperations.FormatList(request, new ListObjectsV2Response { S3Objects = new List<S3Object> { new S3Object { Key = "k" } } }).Body);
        Equal(JTokenType.Null, undated["objects"][0]["lastModifiedUtc"].Type, "unset LastModified is null, not year 1");
        Equal(JTokenType.Null, undated["objects"][0]["size"].Type, "unset Size is null");
        var download = AwsCloudOperations.Execute("download-s3", request);
        Equal(JTokenType.Null, JObject.Parse(download.MetadataJson)["lastModifiedUtc"].Type, "download without LastModified");
        AwsCloudOperations.Execute("send-sqs", request);
        Equal(null, sqs.Send.MessageAttributes, "no attributes sends no attribute map");
        AwsCloudOperations.Execute("publish-sns", request);
        Equal(null, sns.Request.MessageAttributes, "no attributes publishes no attribute map");
        request = Request(); sqs.Empty = true; AwsCloudOperations.Execute("receive-sqs", request); sqs.Empty = false;
        Equal("All", sqs.Receive.MessageSystemAttributeNames.Single(), "system attributes asked for");
        Equal("All", sqs.Receive.MessageAttributeNames.Single(), "message attributes asked for");
    }

    private static void LeaseFailures()
    {
        var request = Request(); var receive = AwsCloudOperations.Execute("receive-sqs", request);
        Equal(true, receive.Found, "found flag"); Equal("3", receive.DeliveryCount, "delivery count");
        Equal(0, sqs.Deleted.Count, "receive keeps message");
        now = now.AddSeconds(61); AwsCloudOperations.RenewLeases();
        Equal(1, sqs.Renewals, "lease renewal performed");
        AwsCloudOperations.Execute("complete-sqs", request); Equal(receive.ReceiptHandle, sqs.Deleted.Last(), "latest owned receipt acknowledged");
        Throws(() => AwsCloudOperations.Execute("complete-sqs", request), "settlement cannot replay");
        request = Request(); AwsCloudOperations.Execute("receive-sqs", request);
        int before = sqs.Deleted.Count; AwsCloudOperations.Execute("abandon-sqs", request);
        now = now.AddSeconds(61); AwsCloudOperations.RenewLeases(); Equal(1, sqs.Renewals, "rollback stops renewal"); Equal(before, sqs.Deleted.Count, "rollback never deletes");
        request = Request(); AwsCloudOperations.Execute("receive-sqs", request); sqs.FailRenewal = true;
        now = now.AddSeconds(61); AwsCloudOperations.RenewLeases();
        int failedRenewals = sqs.Renewals; AwsCloudOperations.RenewLeases(); Equal(failedRenewals, sqs.Renewals, "uncertain renewal is never retried");
        Throws(() => AwsCloudOperations.Execute("complete-sqs", request), "failed renewal prevents deletion"); Equal(before, sqs.Deleted.Count, "uncertain renewal never deletes"); sqs.FailRenewal = false;
        request = Request(); request.RenewalSeconds = 0; AwsCloudOperations.Execute("receive-sqs", request);
        now = now.AddSeconds(121); Throws(() => AwsCloudOperations.Execute("complete-sqs", request), "expired lease cannot acknowledge");
        Equal(before, sqs.Deleted.Count, "expired handle never deletes");
        request = Request(); AwsCloudOperations.Execute("receive-sqs", request); sqs.FailDelete = true;
        Throws(() => AwsCloudOperations.Execute("complete-sqs", request), "unknown delete outcome propagated");
        int attempts = sqs.DeleteAttempts;
        Throws(() => AwsCloudOperations.Execute("complete-sqs", request), "failed deletion never replayed"); Equal(attempts, sqs.DeleteAttempts, "only one failed delete dispatch"); sqs.FailDelete = false;
    }

    private static void BridgeLifecycle()
    {
        var types = new[] { typeof(S3Sender), typeof(S3Download), typeof(S3List), typeof(S3Delete), typeof(SqsSend), typeof(SqsReceive), typeof(SqsAcknowledge), typeof(SqsRelease), typeof(SnsPublish) };
        var provider = new BridgeProvider("fixture", "AmazonActivities", (op, json) => PersistentRunnerJson.Serialize(AwsCloudOperations.Execute(op, PersistentRunnerJson.Deserialize<AwsOperationRequest>(json))), types);
        var describe = provider.Dispatch(Envelope("extension.describe", new ExtensionDescribeRequest { ProviderId = "fixture" }));
        var catalog = PersistentRunnerJson.Deserialize<ExtensionDescribeResult>(describe.PayloadJson);
        Equal(9, catalog.Extensions.Count, "complete provider catalog");
        var descriptor = catalog.Extensions.Single(d => d.DisplayName == "AWS SQS Receive");
        Equal(true, descriptor.Variables.Any(v => v.Name == "SQS Found"), "found output declared");
        var first = BridgeRequest(descriptor.TypeName, "first"); var second = BridgeRequest(descriptor.TypeName, "second");
        first.Parameters.Add(new ExtensionNamedValue { Name = "Settlement Mode", Value = "On Success" }); // second keeps the default
        Invoke(provider, first); Invoke(provider, second);
        first.Phase = "Process"; second.Phase = "Process";
        var received1 = Invoke(provider, first); var received2 = Invoke(provider, second);
        string receipt1 = received1.VariableUpdates.Single(v => v.Name == "SQS Receipt Handle").Value;
        string receipt2 = received2.VariableUpdates.Single(v => v.Name == "SQS Receipt Handle").Value;
        Equal(false, receipt1 == receipt2, "sessions own distinct receipts");
        Equal("fixture body", received1.ResponseMessage.Text, "received body applied");
        Equal(true, received1.VariableUpdates.All(v => descriptor.Variables.Any(d => d.Name == v.Name)), "all updates declared");
        int count = sqs.Deleted.Count;
        first.Phase = "AllFunctionsSucceeded"; Invoke(provider, first);
        Equal(count + 1, sqs.Deleted.Count, "success acknowledges one session"); Equal(receipt1, sqs.Deleted.Last(), "correct workflow receipt");
        second.Phase = "RollBack"; Invoke(provider, second); Equal(count + 1, sqs.Deleted.Count, "other workflow rollback preserves message");
        first.Phase = "Close"; second.Phase = "Close"; Invoke(provider, first); Invoke(provider, second);

        // The real v5 host prepares one session per activity definition, then reuses it
        // across messages. Queue-mode work has no success/rollback callback.
        var reused = BridgeRequest(descriptor.TypeName, "reused-session");
        Invoke(provider, reused); reused.Phase = "Process";
        reused.Context.InstanceId = 101;
        string queuedReceipt = Invoke(provider, reused).VariableUpdates.Single(v => v.Name == "SQS Receipt Handle").Value;
        reused.Context.InstanceId = 102;
        string currentReceipt = Invoke(provider, reused).VariableUpdates.Single(v => v.Name == "SQS Receipt Handle").Value;
        reused.Phase = "AllFunctionsSucceeded";
        reused.Context.ActivityId = "00000000-0000-0000-0000-000000000099"; // Last workflow activity differs.
        Invoke(provider, reused);
        Equal(currentReceipt, sqs.Deleted.Last(), "reused session settles only current workflow identity");
        Equal(false, sqs.Deleted.Contains(queuedReceipt), "missing callback from prior workflow never causes later deletion");
        reused.Phase = "Close"; Invoke(provider, reused);
        Equal(false, sqs.Deleted.Contains(queuedReceipt), "close leaves skipped-callback message retryable");

        var explicitReceive = BridgeRequest(descriptor.TypeName, "explicit-session");
        explicitReceive.Parameters.Add(new ExtensionNamedValue { Name = "Settlement Mode", Value = "Explicit" });
        Invoke(provider, explicitReceive); explicitReceive.Phase = "Process";
        var explicitResult = Invoke(provider, explicitReceive);
        string explicitToken = explicitResult.VariableUpdates.Single(v => v.Name == "SQS Receipt Token").Value;
        string explicitReceipt = explicitResult.VariableUpdates.Single(v => v.Name == "SQS Receipt Handle").Value;
        count = sqs.Deleted.Count;
        explicitReceive.Phase = "AllFunctionsSucceeded"; Invoke(provider, explicitReceive);
        Equal(count, sqs.Deleted.Count, "Explicit mode never acknowledges on callback");
        explicitReceive.Phase = "Close"; Invoke(provider, explicitReceive);
        var acknowledge = BridgeRequest(catalog.Extensions.Single(d => d.DisplayName == "AWS SQS Acknowledge").TypeName, "ack-session");
        acknowledge.Parameters.Add(new ExtensionNamedValue { Name = "Receipt Token", Value = explicitToken });
        Invoke(provider, acknowledge); acknowledge.Phase = "Process"; Invoke(provider, acknowledge);
        Equal(explicitReceipt, sqs.Deleted.Last(), "explicit acknowledgement works after receive session closes");
        Equal(false, sqs.Deleted.Contains(queuedReceipt), "explicit settlement leaves unrelated automatic receipt intact");

        var releaseReceive = BridgeRequest(descriptor.TypeName, "explicit-release-session");
        releaseReceive.Parameters.Add(new ExtensionNamedValue { Name = "Settlement Mode", Value = "Explicit" });
        Invoke(provider, releaseReceive); releaseReceive.Phase = "Process";
        string releaseToken = Invoke(provider, releaseReceive).VariableUpdates.Single(v => v.Name == "SQS Receipt Token").Value;
        var release = BridgeRequest(catalog.Extensions.Single(d => d.DisplayName == "AWS SQS Release").TypeName, "release-session");
        release.Parameters.Add(new ExtensionNamedValue { Name = "Receipt Token", Value = releaseToken });
        Invoke(provider, release); release.Phase = "Process"; count = sqs.Deleted.Count;
        Equal("{\"acknowledged\":false}", Invoke(provider, release).ResponseMessage.Text, "explicit release reports no acknowledgement");
        Equal(count, sqs.Deleted.Count, "explicit release never deletes");
        Throws(() => AwsCloudOperations.Execute("complete-sqs", new AwsOperationRequest { LeaseId = releaseToken }), "released token cannot acknowledge later");

        var download = BridgeRequest(catalog.Extensions.Single(d => d.DisplayName == "AWS S3 Download").TypeName, "download");
        download.ResponseMessage.MessageType = 14; Invoke(provider, download); download.Phase = "Process";
        Equal("AAH/gA==", Invoke(provider, download).ResponseMessage.Text, "bridge binary download");
        download.ResponseMessage.MessageType = 13;
        var failed = provider.Dispatch(Envelope("extension.invoke", download)); Equal(false, failed.Success, "invalid UTF8 fails text conversion");

        // The largest text download, all control characters, still fits the default envelope after both JSON layers.
        byte[] content = s3.Content;
        s3.Content = Enumerable.Repeat((byte)1, 8 * 1024 * 1024).ToArray();
        var largest = BridgeRequest(catalog.Extensions.Single(d => d.DisplayName == "AWS S3 Download").TypeName, "largest-download");
        Invoke(provider, largest); largest.Phase = "Process";
        var largestResponse = provider.Dispatch(Envelope("extension.invoke", largest));
        Equal(true, largestResponse.Success, "an 8 MiB control-character text download succeeds");
        Equal(true, System.Text.Encoding.UTF8.GetByteCount(PersistentRunnerJson.Serialize(largestResponse)) <= ExtensionBridgeProtocol.DefaultMaxMessageBytes, "the largest text download fits the default envelope");
        largest.Phase = "Close"; Invoke(provider, largest);
        s3.Content = content;

        // A Receive that outlives its deadline holds nothing: its message is not renewed for a token nobody received.
        int leases = AwsCloudOperations.LeaseCount;
        var late = BridgeRequest(descriptor.TypeName, "late-explicit-session");
        late.Parameters.Add(new ExtensionNamedValue { Name = "Settlement Mode", Value = "Explicit" });
        Invoke(provider, late); late.Phase = "Process";
        late.DeadlineUtc = DateTimeOffset.UtcNow.AddMilliseconds(700).ToString("O");
        sqs.ReceiveDelayMilliseconds = 1500;
        var lateResponse = provider.Dispatch(Envelope("extension.invoke", late));
        sqs.ReceiveDelayMilliseconds = 0;
        Equal(false, lateResponse.Success, "a Receive past its deadline fails");
        Equal(leases, AwsCloudOperations.LeaseCount, "a Receive past its deadline leaves no lease being renewed");
    }

    private static void AdapterOwnershipLimits()
    {
        int receives = 0, cleanups = 0;
        string lease = null;
        PersistentRunnerRequestHandler failedBoundary = (op, json) =>
        {
            var request = PersistentRunnerJson.Deserialize<AwsOperationRequest>(json);
            if (op == "receive-sqs")
            {
                receives++; lease = request.LeaseId;
                AwsCloudOperations.Execute(op, request);
                throw new IOException("synthetic response loss after receive");
            }
            cleanups++;
            return PersistentRunnerJson.Serialize(AwsCloudOperations.Execute(op, request));
        };
        var provider = new BridgeProvider("fixture", "AmazonActivities", failedBoundary, typeof(SqsReceive));
        var request1 = BridgeRequest("AmazonActivities.SqsReceive, AmazonActivities", "lost-response");
        Invoke(provider, request1); request1.Phase = "Process";
        Equal(false, provider.Dispatch(Envelope("extension.invoke", request1)).Success, "lost receive response fails bridge call");
        Equal(1, receives, "unknown receive never replayed"); Equal(1, cleanups, "unknown receive stops local renewal");
        Throws(() => AwsCloudOperations.Execute("complete-sqs", new AwsOperationRequest { LeaseId = lease }), "unknown receive ownership cannot later acknowledge");

        receives = 0; cleanups = 0;
        bool expired = false;
        PersistentRunnerRequestHandler retainedBoundary = (op, json) =>
        {
            if (op != "receive-sqs") { cleanups++; return "{}"; }
            receives++;
            var deadline = expired ? DateTimeOffset.UtcNow.AddDays(-2) : DateTimeOffset.UtcNow.AddHours(1);
            return PersistentRunnerJson.Serialize(new AwsOperationResponse { Found = true, Body = "fixture", ReceiptHandle = "receipt-" + receives,
                VisibilityUntilUtc = deadline.ToString("O"), RenewalUntilUtc = deadline.ToString("O"), MetadataJson = "{}" });
        };
        provider = new BridgeProvider("fixture", "AmazonActivities", retainedBoundary, typeof(SqsReceive));
        var capped = BridgeRequest("AmazonActivities.SqsReceive, AmazonActivities", "bounded-retention");
        Invoke(provider, capped); capped.Phase = "Process";
        for (int index = 0; index < 1024; index++)
        {
            capped.Context.InstanceId = index + 1; capped.DeadlineUtc = DateTimeOffset.UtcNow.AddSeconds(30).ToString("O");
            Invoke(provider, capped); // Simulate queue workflows that omit callbacks.
        }
        capped.Context.InstanceId = 1025;
        Equal(false, provider.Dispatch(Envelope("extension.invoke", capped)).Success, "adapter receipt ownership is bounded");
        Equal(1024, receives, "capacity failure occurs before external receive dispatch");
        Equal(1024, cleanups, "failed session close releases retained memory-only ownership");

        receives = 0; expired = true;
        provider = new BridgeProvider("fixture", "AmazonActivities", retainedBoundary, typeof(SqsReceive));
        var stale = BridgeRequest("AmazonActivities.SqsReceive, AmazonActivities", "expired-retention");
        Invoke(provider, stale); stale.Phase = "Process"; Invoke(provider, stale);
        stale.Context.InstanceId = 2;
        Equal(false, provider.Dispatch(Envelope("extension.invoke", stale)).Success, "expired missing-callback owners are pruned with failure");
        Equal(1, receives, "expired ownership failure occurs before another receive");
    }

    // A failed step says why (T46): through the bridge the Host gets only a sentence the library wrote, from the
    // settings and AWS's error code, never the keys or the SDK's text.
    private static void Reasons()
    {
        var types = new[] { typeof(S3Sender), typeof(S3Download), typeof(S3List), typeof(S3Delete), typeof(SqsSend), typeof(SqsReceive), typeof(SqsAcknowledge), typeof(SqsRelease), typeof(SnsPublish) };
        var provider = new BridgeProvider("fixture", "AmazonActivities", (op, json) => PersistentRunnerJson.Serialize(AwsCloudOperations.Execute(op, PersistentRunnerJson.Deserialize<AwsOperationRequest>(json))), types);
        var catalog = PersistentRunnerJson.Deserialize<ExtensionDescribeResult>(provider.Dispatch(Envelope("extension.describe", new ExtensionDescribeRequest { ProviderId = "fixture" })).PayloadJson);
        foreach (var descriptor in catalog.Extensions.Where(d => d.Parameters.Any(p => p.Name == "Secret Access Key")))
            Equal("Secret", descriptor.Parameters.Single(p => p.Name == "Secret Access Key").Purpose, "secret is masked: " + descriptor.DisplayName);
        string Says(string display, Action<ExtensionInvokeRequest> change)
        {
            var request = BridgeRequest(catalog.Extensions.Single(d => d.DisplayName == display).TypeName, Guid.NewGuid().ToString("N"));
            request.Parameters.Single(p => p.Name == "Secret Access Key").Value = "SECRET-MUST-NOT-SHOW";
            Invoke(provider, request); request.Phase = "Process"; change(request);
            var response = provider.Dispatch(Envelope("extension.invoke", request));
            Equal(false, response.Success, display + " fails");
            Equal(false, response.PayloadJson.Contains("SECRET-MUST-NOT-SHOW") || response.PayloadJson.Contains("SDK-TEXT"), display + ": no secret or SDK text");
            if (response.ErrorMessage.StartsWith("Extension execution failed (")) throw new Exception(display + " was masked instead of named: " + response.ErrorMessage);
            return response.ErrorMessage;
        }
        Equal("The parameter 'Bucket Name' is required.", Says("AWS S3 List", r => r.Parameters.RemoveAll(p => p.Name == "Bucket Name")), "a missing parameter is named");
        Equal("Page Size must be between 1 and 1000.", Says("AWS S3 List", r => r.Parameters.Add(new ExtensionNamedValue { Name = "Page Size", Value = "1001" })), "an out-of-range page size is named");
        s3.Fail = new AmazonS3Exception("SDK-TEXT", Amazon.Runtime.ErrorType.Sender, "NoSuchKey", "R1", System.Net.HttpStatusCode.NotFound);
        Equal("The S3 object 'key' was not found in the bucket 'bucket'.", Says("AWS S3 Download", r => { }), "a missing object is named");
        s3.Fail = new AmazonS3Exception("SDK-TEXT", Amazon.Runtime.ErrorType.Sender, "AccessDenied", "R1", System.Net.HttpStatusCode.Forbidden);
        Equal("AWS refused access to the S3 bucket 'bucket' for this Access Key ID.", Says("AWS S3 Download", r => { }), "a refused bucket is named");
        s3.Fail = null; s3.Content = new byte[] { 0xFF };
        Equal("The S3 object is not valid UTF-8 text. Use a Binary response message.", Says("AWS S3 Download", r => { }), "an object that is not text is named");
        s3.Content = new byte[] { 0, 1, 255, 128 };
        sqs.Fail = new AmazonSQSException("SDK-TEXT", Amazon.Runtime.ErrorType.Sender, "AWS.SimpleQueueService.NonExistentQueue", "R1", System.Net.HttpStatusCode.BadRequest);
        Equal("The SQS queue was not found. Check the Queue URL and Region.", Says("AWS SQS Send", r => r.Message.Text = "body"), "a missing queue is named");
        sqs.Fail = null;
        Equal("Message Attributes JSON must be one JSON object with unique attribute names.", Says("AWS SQS Send", r => { r.Message.Text = "body"; r.Parameters.Add(new ExtensionNamedValue { Name = "Message Attributes JSON", Value = "{\"a\":{},\"a\":{}}" }); }), "duplicate attributes are named");
        Equal("Message Group ID for a FIFO queue is required.", Says("AWS SQS Send", r => { r.Message.Text = "body"; r.Parameters.Single(p => p.Name == "Queue URL").Value += ".fifo"; }), "a FIFO queue without a group is named");
        Equal("Settlement Mode must be On Success or Explicit.", Says("AWS SQS Receive", r => r.Parameters.Add(new ExtensionNamedValue { Name = "Settlement Mode", Value = "Later" })), "an unknown settlement mode is named");
        Equal("Settlement Mode must be On Success or Explicit.", Says("AWS SQS Receive", r => r.Parameters.Add(new ExtensionNamedValue { Name = "Settlement Mode", Value = "Workflow Success" })), "the unreleased name Workflow Success is not a mode");
        Equal("This SQS receipt is no longer held, so the message was not acknowledged and may be delivered again.", Says("AWS SQS Acknowledge", r => r.Parameters.Add(new ExtensionNamedValue { Name = "Receipt Token", Value = Guid.NewGuid().ToString("N") })), "an unknown receipt token is named");
    }

    // Load buckets, Load queues and Load topics, through the real bridge as the designer calls them.
    private static void LoadButtons()
    {
        var provider = new BridgeProvider("fixture", "AmazonActivities", (op, json) => throw new Exception("a load button never runs a step"), typeof(S3List), typeof(SqsSend), typeof(SqsReceive), typeof(SqsAcknowledge), typeof(SnsPublish));
        var catalog = PersistentRunnerJson.Deserialize<ExtensionDescribeResult>(provider.Dispatch(Envelope("extension.describe", new ExtensionDescribeRequest { ProviderId = "fixture" })).PayloadJson);
        string region = null, key = null;
        AwsDesigner.Client = (credentials, endpoint) => new FakeS3();
        SqsDesigner.Client = (credentials, endpoint) => { region = endpoint.SystemName; key = credentials.GetCredentials().AccessKey; return new FakeSqs(); };
        SnsDesigner.Client = (credentials, endpoint) => { region = endpoint.SystemName; key = credentials.GetCredentials().AccessKey; return new FakeSns(); };
        ExtensionResponseEnvelope Press(string display, string action, string secret = "SECRET-MUST-NOT-SHOW")
        {
            var descriptor = catalog.Extensions.Single(d => d.DisplayName == display);
            Equal(action, descriptor.Designer.Actions.Single().Id, display + " offers " + action);
            return provider.Dispatch(Envelope("extension.designer", new ExtensionDesignerRequest { ProviderId = "fixture", ProviderVersion = catalog.ProviderVersion, TypeName = descriptor.TypeName,
                EventType = "Action", ControlName = action, Revision = 1, DeadlineUtc = DateTimeOffset.UtcNow.AddSeconds(15).ToString("O"),
                Parameters = new List<ExtensionNamedValue> { new ExtensionNamedValue { Name = "Region", Value = "us-west-1" }, new ExtensionNamedValue { Name = "Access Key ID", Value = "fixture" }, new ExtensionNamedValue { Name = "Secret Access Key", Value = secret } } }));
        }
        ExtensionDesignerFieldUpdate Field(ExtensionResponseEnvelope response, string name)
        {
            if (!response.Success) throw new Exception(response.ErrorMessage);
            Equal(false, response.PayloadJson.Contains("SECRET-MUST-NOT-SHOW") || response.PayloadJson.Contains("SDK-TEXT"), "no secret or SDK text in the reply");
            var field = PersistentRunnerJson.Deserialize<ExtensionDesignerResult>(response.PayloadJson).Fields.Single(f => f.Name == name);
            Equal(null, field.Value, "a load button never changes what was typed");
            return field;
        }
        Equal(null, catalog.Extensions.Single(d => d.DisplayName == "AWS SQS Acknowledge").Designer, "no button on a step without a queue");
        Equal("Load queues", catalog.Extensions.Single(d => d.DisplayName == "AWS SQS Send").Designer.Actions.Single().Label, "queue button label");
        Equal("Load topics", catalog.Extensions.Single(d => d.DisplayName == "AWS SNS Publish").Designer.Actions.Single().Label, "topic button label");

        Listed.Names = new[] { "b", "a" };
        Equal("a,b", string.Join(",", Field(Press("AWS S3 List", "load-buckets"), "Bucket Name").Options), "buckets listed in order");
        foreach (string step in new[] { "AWS SQS Send", "AWS SQS Receive" })
        {
            var queues = Field(Press(step, "load-queues"), "Queue URL");
            Equal("a,b", string.Join(",", queues.Options), step + " lists the queues"); Equal("", queues.ValidationMessage, "no warning on a full list");
        }
        Equal("us-west-1", region, "the step's region is used"); Equal("fixture", key, "the step's key is used");
        Equal("a,b", string.Join(",", Field(Press("AWS SNS Publish", "load-topics"), "Topic ARN").Options), "topics listed");

        Listed.Names = Enumerable.Range(0, 250).Select(i => "n" + i.ToString("000")).ToArray();
        var pages = Field(Press("AWS SNS Publish", "load-topics"), "Topic ARN");
        Equal(250, pages.Options.Count, "topics from every page"); Equal("", pages.ValidationMessage, "a complete list says nothing");
        Listed.Names = Enumerable.Range(0, 900).Select(i => "n" + i.ToString("000")).ToArray();
        foreach (var many in new[] { Field(Press("AWS SNS Publish", "load-topics"), "Topic ARN"), Field(Press("AWS SQS Send", "load-queues"), "Queue URL"), Field(Press("AWS S3 List", "load-buckets"), "Bucket Name") })
        {
            Equal(256, many.Options.Count, "the Host's limit is kept"); Equal(true, many.ValidationMessage.StartsWith("Only 256 of the "), "a cut list says so");
        }
        Listed.Names = null;
        Equal("AWS listed no queues for this account and region. Check the Region, or enter the Queue URL manually.", Field(Press("AWS SQS Send", "load-queues"), "Queue URL").ValidationMessage, "an empty account is named");

        Listed.Fail = "AccessDenied";
        Equal("This access key isn't allowed to list queues (sqs:ListQueues). You can enter the Queue URL manually.", Field(Press("AWS SQS Receive", "load-queues"), "Queue URL").ValidationMessage, "a key that can't list queues");
        Listed.Fail = "AuthorizationError";
        Equal("This access key isn't allowed to list topics (sns:ListTopics). You can enter the Topic ARN manually.", Field(Press("AWS SNS Publish", "load-topics"), "Topic ARN").ValidationMessage, "a key that can't list topics");
        Listed.Fail = "InvalidClientTokenId";
        Equal("AWS did not recognize the Access Key ID. You can enter the Topic ARN manually.", Field(Press("AWS SNS Publish", "load-topics"), "Topic ARN").ValidationMessage, "an unknown key");
        Listed.Fail = "SomethingElse";
        var masked = Press("AWS SQS Send", "load-queues");
        Equal(false, masked.Success || masked.PayloadJson.Contains("SDK-TEXT") || masked.ErrorMessage.Contains("SDK-TEXT"), "any other refusal stays masked");
        Listed.Fail = null; Listed.Names = new[] { "a" };
        var bound = Press("AWS SQS Send", "load-queues", "${AwsSecret}");
        Equal("Enter a literal value to load queues, or enter the Queue URL manually.", Field(bound, "Secret Access Key").ValidationMessage, "a variable can't be used to load");
        Equal(false, PersistentRunnerJson.Deserialize<ExtensionDesignerResult>(bound.PayloadJson).Fields.Any(f => f.Name == "Queue URL"), "nothing is asked of AWS without a literal key");
    }

    // What the account holds for the load buttons, or the error code it answers with.
    private static class Listed
    {
        internal static string[] Names; internal static string Fail;
        internal static List<string> Page(int start, int size) { return Names == null ? null : Names.Skip(start).Take(size).ToList(); }
        internal static string Next(int end) { return Names != null && end < Names.Length ? end.ToString() : null; }
    }

    private static ExtensionInvokeRequest BridgeRequest(string type, string session)
    {
        return new ExtensionInvokeRequest { ProviderId = "fixture", Kind = "Activity", TypeName = type, Phase = "Prepare", SessionId = session,
            DeadlineUtc = DateTimeOffset.UtcNow.AddSeconds(30).ToString("O"), Message = new ExtensionMessage { MessageType = 13, Text = "" },
            ResponseMessage = new ExtensionMessage { MessageType = 13, Text = "" }, Context = new ExtensionInvocationContext { WorkflowId = "00000000-0000-0000-0000-000000000002", InstanceId = 1, ActivityId = "00000000-0000-0000-0000-000000000001" },
            Parameters = new Dictionary<string, string> { { "Region", "us-west-1" }, { "Access Key ID", "fixture" }, { "Secret Access Key", "fixture" },
                { "Queue URL", "https://sqs.us-west-1.amazonaws.com/123/queue" }, { "Bucket Name", "bucket" }, { "File Name", "key" } }.Select(p => new ExtensionNamedValue { Name = p.Key, Value = p.Value }).ToList() };
    }
    private static ExtensionInvokeResult Invoke(BridgeProvider provider, ExtensionInvokeRequest request)
    {
        var result = provider.Dispatch(Envelope("extension.invoke", request)); if (!result.Success) throw new Exception(result.PayloadJson);
        return PersistentRunnerJson.Deserialize<ExtensionInvokeResult>(result.PayloadJson);
    }
    private static ExtensionRequestEnvelope Envelope<T>(string operation, T value) { return new ExtensionRequestEnvelope { Operation = operation, RequestId = Guid.NewGuid().ToString("N"), PayloadJson = PersistentRunnerJson.Serialize(value) }; }
    private static void Equal(object expected, object actual, string label) { if (!object.Equals(expected, actual)) throw new Exception(label + ": expected " + expected + ", got " + actual); checks++; }
    private static void Throws(Action action, string label) { try { action(); } catch { checks++; return; } throw new Exception("Expected failure: " + label); }

    private sealed class FakeS3 : AmazonS3Client
    {
        internal GetObjectRequest Download; internal ListObjectsV2Request List; internal DeleteObjectRequest Delete; internal int Deletes, Discoveries;
        internal Exception Fail; internal byte[] Content = { 0, 1, 255, 128 };
        internal FakeS3() : base("fixture", "fixture", RegionEndpoint.USWest1) { }
        public override Task<ListBucketsResponse> ListBucketsAsync(ListBucketsRequest request, CancellationToken cancellationToken = default(CancellationToken)) { if (Listed.Fail != null) throw new AmazonS3Exception("SDK-TEXT", Amazon.Runtime.ErrorType.Sender, Listed.Fail, "R1", System.Net.HttpStatusCode.Forbidden); return Task.FromResult(new ListBucketsResponse { Buckets = Listed.Page(0, 10000)?.Select(n => new S3Bucket { BucketName = n }).ToList() }); }
        public override Task<GetObjectResponse> GetObjectAsync(GetObjectRequest request, CancellationToken cancellationToken = default(CancellationToken)) { Download = request; if (Fail != null) throw Fail; var response = new GetObjectResponse { ResponseStream = new MemoryStream(Content), ContentLength = Content.Length, ETag = "etag", VersionId = "version-1" }; response.Headers.ContentType = "application/octet-stream"; return Task.FromResult(response); }
        public override Task<ListObjectsV2Response> ListObjectsV2Async(ListObjectsV2Request request, CancellationToken cancellationToken = default(CancellationToken)) { List = request; bool first = request.ContinuationToken == null; return Task.FromResult(new ListObjectsV2Response { IsTruncated = first, NextContinuationToken = first ? "page2" : null, S3Objects = new List<S3Object> { new S3Object { Key = first ? "a" : "b", Size = 4 } } }); }
        public override Task<DeleteObjectResponse> DeleteObjectAsync(DeleteObjectRequest request, CancellationToken cancellationToken = default(CancellationToken)) { Delete = request; Deletes++; return Task.FromResult(new DeleteObjectResponse { VersionId = request.VersionId, DeleteMarker = request.VersionId == null ? "true" : null }); }
    }
    private sealed class FakeSqs : AmazonSQSClient
    {
        internal int ReceiveDelayMilliseconds; internal Exception Fail; internal bool Empty, FailRenewal, FailDelete; internal int Sends, Renewals, Receives, DeleteAttempts, Discoveries; internal SendMessageRequest Send; internal ReceiveMessageRequest Receive;
        internal readonly List<string> Deleted = new List<string>();
        internal FakeSqs() : base("fixture", "fixture", RegionEndpoint.USWest1) { }
        public override Task<ListQueuesResponse> ListQueuesAsync(ListQueuesRequest request, CancellationToken cancellationToken = default(CancellationToken)) { if (Listed.Fail != null) throw new AmazonSQSException("SDK-TEXT", Amazon.Runtime.ErrorType.Sender, Listed.Fail, "R1", System.Net.HttpStatusCode.Forbidden); int size = request.MaxResults.Value; return Task.FromResult(new ListQueuesResponse { QueueUrls = Listed.Page(0, size), NextToken = Listed.Next(size) }); }
        public override Task<SendMessageResponse> SendMessageAsync(SendMessageRequest request, CancellationToken cancellationToken = default(CancellationToken)) { Sends++; Send = request; if (Fail != null) throw Fail; return Task.FromResult(new SendMessageResponse { MessageId = "sent-id" }); }
        public override Task<ReceiveMessageResponse> ReceiveMessageAsync(ReceiveMessageRequest request, CancellationToken cancellationToken = default(CancellationToken)) { Receives++; Receive = request; if (ReceiveDelayMilliseconds > 0) Thread.Sleep(ReceiveDelayMilliseconds); return Task.FromResult(new ReceiveMessageResponse { Messages = Empty ? new List<Message>() : new List<Message> { new Message { Body = "fixture body", MessageId = "id-" + Receives, ReceiptHandle = "receipt-" + Receives, Attributes = new Dictionary<string, string> { { "ApproximateReceiveCount", "3" } } } } }); }
        public override Task<DeleteMessageResponse> DeleteMessageAsync(DeleteMessageRequest request, CancellationToken cancellationToken = default(CancellationToken)) { DeleteAttempts++; if (FailDelete) throw new IOException("synthetic unknown deletion outcome"); Deleted.Add(request.ReceiptHandle); return Task.FromResult(new DeleteMessageResponse()); }
        public override Task<ChangeMessageVisibilityResponse> ChangeMessageVisibilityAsync(ChangeMessageVisibilityRequest request, CancellationToken cancellationToken = default(CancellationToken)) { Renewals++; if (FailRenewal) throw new IOException("synthetic renewal failure"); return Task.FromResult(new ChangeMessageVisibilityResponse()); }
    }
    private sealed class FakeSns : AmazonSimpleNotificationServiceClient
    {
        internal PublishRequest Request; internal int Discoveries;
        internal FakeSns() : base("fixture", "fixture", RegionEndpoint.USWest1) { }
        public override Task<ListTopicsResponse> ListTopicsAsync(ListTopicsRequest request, CancellationToken cancellationToken = default(CancellationToken)) { if (Listed.Fail != null) throw new AmazonSimpleNotificationServiceException("SDK-TEXT", Amazon.Runtime.ErrorType.Sender, Listed.Fail, "R1", System.Net.HttpStatusCode.Forbidden); int start = request.NextToken == null ? 0 : int.Parse(request.NextToken); return Task.FromResult(new ListTopicsResponse { Topics = Listed.Page(start, 100)?.Select(n => new Topic { TopicArn = n }).ToList(), NextToken = Listed.Next(start + 100) }); }
        public override Task<PublishResponse> PublishAsync(PublishRequest request, CancellationToken cancellationToken = default(CancellationToken)) { Request = request; return Task.FromResult(new PublishResponse { MessageId = "published-id" }); }
    }
}
