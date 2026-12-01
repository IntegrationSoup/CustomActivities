using HL7Soup.Integrations;
using System;
using System.Collections.Generic;
using System.ComponentModel;

namespace AnonymizeHl7Activities
{
    [DisplayName("Anonymize HL7")]
    [Description("Replace configured HL7 fields using the HL7 Soup anonymizer and its existing data tables.")]
    [InMessage("MSH|^~\\&|Sample|Sender|Sample|Receiver|20260101120000||ADT^A01|SAMPLE|P|2.5.1\rPID|1||12345^^^Sample^MR||Example^Patient||19800101|U\r", TypeOfMessages.HL7)]
    [OutMessage("MSH|^~\\&|Sample|Sender|Sample|Receiver|20260101120000|HL7SoupAnon|ADT^A01|SAMPLE|P|2.5.1\rPID|1||10001^^^Sample^MR||Sample^Person||19700101|U\r", TypeOfMessages.HL7)]
    public class AnonymizeHl7Activity : CustomActivity
    {
        public override void Process(IWorkflowInstance workflowInstance, IActivityInstance activityInstance, Dictionary<string, string> parameters)
        {
            if (activityInstance == null) throw new ArgumentNullException(nameof(activityInstance));
            if (activityInstance.Message == null) throw new InvalidOperationException("An inbound HL7 message is required.");
            if (activityInstance.ResponseMessage == null) throw new InvalidOperationException("A response message is required.");

            string result = AnonymizeHl7ActivitySupport.Anonymize(activityInstance.Message.Text);
            activityInstance.ResponseMessage.SetText(result);
        }
    }
}
