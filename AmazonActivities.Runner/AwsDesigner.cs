using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.SimpleNotificationService;
using Amazon.SimpleNotificationService.Model;
using Amazon.SQS;
using Amazon.SQS.Model;
using HL7Soup.Integrations.ExtensionBridge;

namespace Popokey.ExtensionRunners
{
    // One button that fills one field's suggestions from the account. The field stays free text, so a key that
    // may not list still works: the reason is shown under the field and the person types the value.
    public abstract class AwsListDesigner : IExtensionDesigner
    {
        internal const int Limit = 256; // The most suggestions the Host accepts for one field.
        private readonly string field, items, permission;

        internal AwsListDesigner(string field, string items, string permission) { this.field = field; this.items = items; this.permission = permission; }

        public ExtensionDesignerCapabilities Describe() => new ExtensionDesignerCapabilities { Actions = new List<ExtensionDesignerAction> { new ExtensionDesignerAction { Id = "load-" + items, Label = "Load " + items } } };

        public ExtensionDesignerResult Update(ExtensionDesignerRequest request, CancellationToken cancellation)
        {
            string Value(string name) => request.Parameters.FirstOrDefault(p => p.Name == name)?.Value;
            var result = new ExtensionDesignerResult();
            bool missingSettings = false;
            foreach (string name in new[] { "Access Key ID", "Secret Access Key", "Region" })
            {
                string value = Value(name);
                bool missing = string.IsNullOrWhiteSpace(value) || value.Contains("${");
                missingSettings |= missing;
                result.Fields.Add(new ExtensionDesignerFieldUpdate { Name = name, ValidationMessage = missing ? "Enter a literal value to load " + items + ", or enter the " + field + " manually." : string.Empty });
            }
            if (missingSettings) return result;

            var update = new ExtensionDesignerFieldUpdate { Name = field, ValidationMessage = string.Empty };
            result.Fields.Add(update);
            try
            {
                bool more;
                var found = List(new BasicAWSCredentials(Value("Access Key ID"), Value("Secret Access Key")), RegionEndpoint.GetBySystemName(Value("Region")), cancellation, out more);
                update.Options = found.OrderBy(n => n, StringComparer.Ordinal).Take(Limit).ToList();
                if (update.Options.Count == 0) update.ValidationMessage = "AWS listed no " + items + " for this account and region. Check the Region, or enter the " + field + " manually.";
                else if (more || found.Count > Limit) update.ValidationMessage = "Only " + Limit + " of the " + items + " are listed. If yours is missing, enter the " + field + " manually.";
            }
            catch (AmazonServiceException refused)
            {
                // From AWS's error code only: the SDK's text can hold account details.
                string reason = Reason(refused.ErrorCode);
                if (reason == null) throw;
                update.Options = new List<string>();
                update.ValidationMessage = reason + " You can enter the " + field + " manually.";
            }
            return result;
        }

        private string Reason(string code)
        {
            switch (code)
            {
                case "AccessDenied":
                case "AccessDeniedException":
                case "AuthorizationError":
                    return "This access key isn't allowed to list " + items + " (" + permission + ").";
                case "InvalidAccessKeyId":
                case "InvalidClientTokenId":
                case "UnrecognizedClientException":
                    return "AWS did not recognize the Access Key ID.";
                case "SignatureDoesNotMatch":
                case "InvalidSignatureException":
                    return "AWS could not verify the request's signature. Check the Secret Access Key.";
                default: return null;
            }
        }

        internal abstract List<string> List(AWSCredentials credentials, RegionEndpoint region, CancellationToken cancellation, out bool more);

        internal static T Configure<T>(T configuration, RegionEndpoint region) where T : ClientConfig
        {
            configuration.RegionEndpoint = region;
            configuration.Timeout = TimeSpan.FromSeconds(12);
            return configuration;
        }
    }

    public sealed class AwsDesigner : AwsListDesigner
    {
        // The factories let the checks run on SDK fakes, without a network or an account.
        internal static Func<AWSCredentials, RegionEndpoint, IAmazonS3> Client = (credentials, region) => new AmazonS3Client(credentials, Configure(new AmazonS3Config(), region));
        public AwsDesigner() : base("Bucket Name", "buckets", "s3:ListAllMyBuckets") { }
        internal override List<string> List(AWSCredentials credentials, RegionEndpoint region, CancellationToken cancellation, out bool more)
        {
            more = false;
            using (var client = Client(credentials, region))
                return (client.ListBucketsAsync(new ListBucketsRequest(), cancellation).GetAwaiter().GetResult().Buckets ?? new List<S3Bucket>()).Select(b => b.BucketName).ToList();
        }
    }

    public sealed class SqsDesigner : AwsListDesigner
    {
        internal static Func<AWSCredentials, RegionEndpoint, IAmazonSQS> Client = (credentials, region) => new AmazonSQSClient(credentials, Configure(new AmazonSQSConfig(), region));
        public SqsDesigner() : base("Queue URL", "queues", "sqs:ListQueues") { }
        internal override List<string> List(AWSCredentials credentials, RegionEndpoint region, CancellationToken cancellation, out bool more)
        {
            using (var client = Client(credentials, region))
            {
                // SQS reports that there are more queues only when a page size is asked for.
                var response = client.ListQueuesAsync(new ListQueuesRequest { MaxResults = Limit }, cancellation).GetAwaiter().GetResult();
                more = !string.IsNullOrEmpty(response.NextToken);
                return response.QueueUrls ?? new List<string>();
            }
        }
    }

    public sealed class SnsDesigner : AwsListDesigner
    {
        internal static Func<AWSCredentials, RegionEndpoint, IAmazonSimpleNotificationService> Client = (credentials, region) => new AmazonSimpleNotificationServiceClient(credentials, Configure(new AmazonSimpleNotificationServiceConfig(), region));
        public SnsDesigner() : base("Topic ARN", "topics", "sns:ListTopics") { }
        internal override List<string> List(AWSCredentials credentials, RegionEndpoint region, CancellationToken cancellation, out bool more)
        {
            var topics = new List<string>();
            string next = null;
            using (var client = Client(credentials, region))
            {
                // SNS lists 100 topics at a time.
                do
                {
                    var response = client.ListTopicsAsync(new ListTopicsRequest { NextToken = next }, cancellation).GetAwaiter().GetResult();
                    topics.AddRange((response.Topics ?? new List<Topic>()).Select(t => t.TopicArn));
                    next = response.NextToken;
                } while (!string.IsNullOrEmpty(next) && topics.Count < Limit);
            }
            more = !string.IsNullOrEmpty(next);
            return topics;
        }
    }
}
