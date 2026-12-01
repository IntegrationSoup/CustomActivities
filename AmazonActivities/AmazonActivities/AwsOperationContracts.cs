using System.Runtime.Serialization;

namespace AmazonActivities
{
    // Shared by the dependency-light v4 adapter and the source-linked runner.
    [DataContract]
    internal sealed class AwsOperationRequest
    {
        [DataMember] public string Region { get; set; }
        [DataMember] public string AccessKeyId { get; set; }
        [DataMember] public string SecretAccessKey { get; set; }
        [DataMember] public string BucketName { get; set; }
        [DataMember] public string FileName { get; set; }
        [DataMember] public string VersionId { get; set; }
        [DataMember] public string ExpectedETag { get; set; }
        [DataMember] public string Prefix { get; set; }
        [DataMember] public int PageSize { get; set; }
        [DataMember] public string ContinuationToken { get; set; }
        [DataMember] public int MaximumBytes { get; set; }
        [DataMember] public string QueueUrl { get; set; }
        [DataMember] public string TopicArn { get; set; }
        [DataMember] public string Body { get; set; }
        [DataMember] public string Subject { get; set; }
        [DataMember] public string MessageGroupId { get; set; }
        [DataMember] public string MessageDeduplicationId { get; set; }
        [DataMember] public string MessageAttributesJson { get; set; }
        [DataMember] public int WaitSeconds { get; set; }
        [DataMember] public int VisibilitySeconds { get; set; }
        [DataMember] public int RenewalSeconds { get; set; }
        [DataMember] public string LeaseId { get; set; }
    }

    [DataContract]
    internal sealed class AwsOperationResponse
    {
        [DataMember] public string Body { get; set; }
        [DataMember] public string ContentBase64 { get; set; }
        [DataMember] public string MetadataJson { get; set; }
        [DataMember] public string NextToken { get; set; }
        [DataMember] public string ETag { get; set; }
        [DataMember] public string VersionId { get; set; }
        [DataMember] public string ContentType { get; set; }
        [DataMember] public long Size { get; set; }
        [DataMember] public bool Found { get; set; }
        [DataMember] public string MessageId { get; set; }
        [DataMember] public string ReceiptHandle { get; set; }
        [DataMember] public string VisibilityUntilUtc { get; set; }
        [DataMember] public string RenewalUntilUtc { get; set; }
        [DataMember] public string DeliveryCount { get; set; }
    }
}
