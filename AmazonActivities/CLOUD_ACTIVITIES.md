# AWS cloud activities

The AWS library offers S3 Upload, Download, List and Delete; SQS Send, Receive, Acknowledge and Release; and SNS Publish. Each connection uses the same Region, Access Key ID and Secret Access Key settings as S3 Upload, and the designer masks the Secret Access Key. The runner uses the AWS SDK for .NET version 4. The SDK stays in `AwsActivitiesRunner`: the version 4 activity DLL is still a thin .NET Framework 4.8 adapter with its net48 runner, and the same activity sources make the version 5 provider. The new activities' SDK clients have automatic retries turned off; S3 Upload is unchanged.

## S3

- **AWS S3 Download** reads one exact object: Bucket Name and File Name (the key). Optional **Version ID** reads that version, and optional **Expected ETag** fails the read if the object has changed. **Maximum Download MB** defaults to 8 and accepts 1–8, so that text escaped in the version 5 response still fits its 64 MiB limit. A Binary or DICOM response keeps the bytes, as base64. A text, HL7 or JSON response must be valid UTF-8; invalid bytes fail instead of being replaced. Variables give **S3 Metadata** (JSON), **S3 ETag**, **S3 Version ID**, **S3 Content Type** and **S3 Size**.
- **AWS S3 List** returns one JSON page: `objects` (each with `name`, `size`, `lastModifiedUtc` and `etag`), `nextToken` and `isTruncated`. **Prefix** is optional. **Page Size** is 1–1000 (default 100). Put the previous `nextToken` in **Continuation Token** for the next page, with the same bucket and prefix, and stop when it is empty. **S3 Next Token** gives the same token. A listing is not a snapshot across pages and keeps no checkpoint.
- **AWS S3 Delete** deletes the exact key given. Place it after the steps that need the object. Give the **Version ID** from Download to delete exactly the version you read. Without it, the current key is deleted (in a versioned bucket, a delete marker is added). Download and List never delete.

A simple inbox workflow lists one page, downloads each key with Expected ETag, does its work, and then deletes the version it read. Keep any checkpoint in the workflow's own storage: the runner keeps none.

## SQS and SNS

**AWS SQS Send** sends the activity's input text to **Queue URL** and returns JSON with the message ID, sequence number and body MD5. **SQS Message ID** gives the ID. A FIFO queue needs **Message Group ID**; give **Message Deduplication ID** unless the queue has content-based deduplication.

**AWS SNS Publish** publishes the input text to **Topic ARN** and returns JSON with the message ID and sequence number; **SNS Message ID** gives the ID. **Subject** is optional, and the FIFO settings work as for SQS.

Both accept **Message Attributes JSON**, with at most ten uniquely named attributes:

```json
{"kind":{"DataType":"String","StringValue":"HL7"},"bytes":{"DataType":"Binary","BinaryValue":"AP8="}}
```

Use `StringValue` for String and Number attributes, and a base64 `BinaryValue` for Binary ones.

**AWS SQS Receive** receives at most one message each time it runs. It is a workflow step, not a receiver that polls on its own. **Wait Seconds** is 0–20 (default 0). When there is no message, the body is empty and **SQS Found** is `False`. A message becomes the response body, and variables give Found, Message ID, Receipt Handle, Delivery Count, Visibility Until UTC, Renewal Until UTC and Metadata JSON (system and message attributes). The visibility times describe the first receipt; later renewals do not update them.

### Settling a received message

With the default **Workflow Success** settlement, the library holds the receipt itself, not in an editable variable, for the workflow run that received it. When that run succeeds, the message is deleted. When it rolls back or closes, renewal stops and the message reappears after its visibility ends; nothing is deleted or retried. A run that receives several times keeps all its receipts until it succeeds. One run's success never deletes another run's message.

**Activity and response queue workflows get no success or rollback callback, so use Explicit settlement there.** Receive then also gives **SQS Receipt Token**. Place **AWS SQS Acknowledge** after all the work has succeeded, with that token, to delete the message. **AWS SQS Release** stops renewal, and the message reappears when its visibility ends. A token works only in the same runner, until it is acknowledged, released or expires, or the runner stops. Check **SQS Found** is `True` before acknowledging, and keep each token separately if a run receives more than one message.

**Visibility Seconds** is 30–43200 (default 120). **Maximum Renewal Seconds** is 0–43200 (default 3600); 0 turns renewal off. While the runner is running it renews visibility before it ends, up to that limit and never beyond SQS's 12-hour limit for a receipt. After visibility ends, or a renewal whose result is unknown, settlement fails and nothing is deleted. If the runner or host stops, renewal stops and the message reappears. SQS can deliver a message more than once, so the work that follows must cope with duplicates.

A send, delete or renewal that times out may still have happened. Nothing is retried automatically, and a dispatched request is never replayed. One long poll can briefly delay another AWS step waiting on the same runner; renewal runs inside the runner and does not wait in that queue.

## Designer

On S3 Download, List and Delete, **Load buckets** fills the bucket list, as on S3 Upload. It needs literal credentials and the list-buckets permission; a variable expression in a field still works when you type the bucket name yourself. SQS and SNS have no loading actions: type the Queue URL or Topic ARN.

## Tests

`AwsActivities.Tests` targets .NET Framework 4.8 and .NET 10. It runs the real operation code and bridge provider against SDK client fakes, with no network and no account. It covers download limits and binary content, version and ETag mapping, list pages, exact deletes, FIFO and attribute checks, empty polls, receipt ownership across sessions and across workflow runs in one reused session, skipped callbacks, Explicit settlement, renewal, expiry and failure, no delete after an unknown result, and the sentences a failed step gives through the bridge.
