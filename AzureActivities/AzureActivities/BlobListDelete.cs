using HL7Soup.Integrations;
using Popokey.ExtensionRunners;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.Serialization;

namespace AzureActivities
{
    [DisplayName("Azure Blob List")]
    [Parameter("Connection String", "Azure Blob Storage connection string. The credential needs list permission on the container.", isRequired: true)]
    [ParameterUi("Connection String", Purpose = "ConnectionString")]
    [Parameter("Container Name", "Container to list.", isRequired: true)]
    [Parameter("Prefix", "Optional blob name prefix, for example inbound/. Blank lists every blob.", isRequired: false)]
    [Parameter("Page Size", "Most blobs in one page: 1 to 1000. Blank uses 500.", isRequired: false)]
    [ParameterUi("Page Size", EditorType = "Integer")]
    [Parameter("Continuation Token", "The nextToken from the previous page. Blank starts at the first page.", isRequired: false)]
    [InMessage("", TypeOfMessages.Text)]
    [OutMessage(@"{""items"":[{""name"":""inbound/message.hl7"",""size"":123,""etag"":""example"",""lastModifiedUtc"":""2026-01-01T00:00:00.0000000Z"",""contentType"":""text/plain""}],""nextToken"":null}", TypeOfMessages.JSON)]
    public sealed class BlobList : CustomActivity
    {
        internal const int MaximumPageSize = 1000;

        public override void Process(IWorkflowInstance workflow, IActivityInstance activity, Dictionary<string, string> parameters)
        {
            if (activity?.ResponseMessage == null) throw new InvalidOperationException("A response message is required.");
            string size = BlobCommandParameters.Value(parameters, "Page Size");
            int pageSize = 500;
            if (!string.IsNullOrWhiteSpace(size) && (!int.TryParse(size, NumberStyles.Integer, CultureInfo.InvariantCulture, out pageSize) || pageSize < 1 || pageSize > MaximumPageSize))
                throw BlobCommandParameters.Reason("Page Size must be between 1 and " + MaximumPageSize + ".");
            var request = new BlobListRequest
            {
                ConnectionString = BlobCommandParameters.Required(parameters, "Connection String").Trim(),
                ContainerName = BlobCommandParameters.Required(parameters, "Container Name").Trim(),
                // A prefix is part of a blob name, so its spaces and case are kept.
                Prefix = BlobCommandParameters.Value(parameters, "Prefix"),
                PageSize = pageSize,
                ContinuationToken = BlobCommandParameters.Value(parameters, "Continuation Token")?.Trim()
            };
            activity.ResponseMessage.SetText(AzureActivitySupport.List(request).Json);
        }
    }

    [DisplayName("Azure Blob Delete")]
    [Parameter("Connection String", "Azure Blob Storage connection string. The credential needs delete permission.", isRequired: true)]
    [ParameterUi("Connection String", Purpose = "ConnectionString")]
    [Parameter("Container Name", "Container containing the blob.", isRequired: true)]
    [Parameter("File Name", "Exact, case-sensitive blob name to delete, including any prefix. Place this step after the work that needs the blob.", isRequired: true)]
    [Parameter("Version ID", "Optional exact stored blob version to delete.", isRequired: false)]
    [Parameter("Expected ETag", "Optional ETag from Download or List; fail if the blob has changed.", isRequired: false)]
    [InMessage("", TypeOfMessages.Text)]
    [OutMessage(@"{""deleted"":true,""name"":""inbound/message.hl7"",""versionId"":null}", TypeOfMessages.JSON)]
    public sealed class BlobDelete : CustomActivity
    {
        public override void Process(IWorkflowInstance workflow, IActivityInstance activity, Dictionary<string, string> parameters)
        {
            if (activity?.ResponseMessage == null) throw new InvalidOperationException("A response message is required.");
            var request = new BlobDeleteRequest
            {
                ConnectionString = BlobCommandParameters.Required(parameters, "Connection String").Trim(),
                ContainerName = BlobCommandParameters.Required(parameters, "Container Name").Trim(),
                // Spaces, slashes and case are part of the blob identity.
                FileName = BlobCommandParameters.Required(parameters, "File Name"),
                VersionId = BlobCommandParameters.Value(parameters, "Version ID"),
                ExpectedETag = BlobCommandParameters.Value(parameters, "Expected ETag")
            };
            activity.ResponseMessage.SetText(AzureActivitySupport.Delete(request).Json);
        }
    }

    internal static class BlobCommandParameters
    {
        internal static string Value(Dictionary<string, string> parameters, string name) => parameters != null && parameters.TryGetValue(name, out string value) ? value : null;

        internal static string Required(Dictionary<string, string> parameters, string name)
        {
            string value = Value(parameters, name);
            if (name == "File Name" ? string.IsNullOrEmpty(value) : string.IsNullOrWhiteSpace(value)) throw Reason("The parameter '" + name + "' is required.");
            return value;
        }

        // Version 5's bridge shows the Host only a sentence the library wrote on purpose.
        internal static Exception Reason(string sentence)
        {
#if EXTENSION_BRIDGE_RUNNER
            return new ExtensionReasonException(sentence);
#else
            return new ArgumentException(sentence);
#endif
        }
    }

    [DataContract]
    internal sealed class BlobListRequest
    {
        [DataMember(Order = 1)] public string ConnectionString { get; set; }
        [DataMember(Order = 2)] public string ContainerName { get; set; }
        [DataMember(Order = 3)] public string Prefix { get; set; }
        [DataMember(Order = 4)] public int PageSize { get; set; }
        [DataMember(Order = 5)] public string ContinuationToken { get; set; }
    }

    [DataContract]
    internal sealed class BlobDeleteRequest
    {
        [DataMember(Order = 1)] public string ConnectionString { get; set; }
        [DataMember(Order = 2)] public string ContainerName { get; set; }
        [DataMember(Order = 3)] public string FileName { get; set; }
        [DataMember(Order = 4)] public string VersionId { get; set; }
        [DataMember(Order = 5)] public string ExpectedETag { get; set; }
    }

    [DataContract]
    internal sealed class BlobCommandResponse
    {
        [DataMember(Order = 1)] public string Json { get; set; }
    }
}
