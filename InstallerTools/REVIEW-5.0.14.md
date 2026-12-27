# Extension Library installer release 5.0.14

Published on 27 December 2026 (UTC). All ten public MSIs match the signed release built from source commit `df29a71434602af2411a7fef5eab8f962b471232`. Anonymize HL7 is not part of this release.

## What changed

- AWS Activities: S3 Download, List and Delete, SQS Send, Receive, Acknowledge and Release, and SNS Publish. The runner uses AWS SDK for .NET v4.
- Azure Activities: Blob List and Blob Delete.
- ZIP Activities: optional passwords when creating and extracting (AES-256).
- All ten installers recognize the 64-bit version 5 Integration Soup Host, so a library that is not installed yet can be added while that Host is running. Upgrade, repair and removal still need the version 5 Host stopped, and the message says how.
- All ten installers set explicit rights on the provider registration folders.

On a new version 5 installation, the libraries load from version 5 beta update 4 onwards.

## Acceptance evidence

| Environment | Result |
| --- | --- |
| Version 5 Host, beta update 4, clean Windows guest | All ten installed with exit code 0 while the Host was running, and the Host process was not restarted. The catalog showed ten providers and no load errors. One ZIP step completed. |
| The same Host, upgrade from public AWS 5.0.9, Azure 5.0.12 and ZIP 5.0.9, Host stopped | One entry each at 5.0.14, all in the catalog after the Host started. |
| The same Host, removing ZIP with the Host stopped | Only ZIP was removed. |
| Version 4.0 Host running, clean and upgrade | ZIP, AWS and Azure installed. Setup stopped and restarted the service. One ZIP step completed. S3 and Blob uploads without a network failed with a plain connection error. |

All ten packages passed signature and timestamp verification, the service-policy check, the bridge packaging check and the 57 service-policy tests. After publication, every public URL was downloaded and matched the signed release's SHA256.

## Scope and limits

No live AWS or Azure account was used. The AWS operations were run through the SDK against a local server, and Blob List and Delete against the Azurite emulator. On the version 5 Host only a ZIP step was run to the end; the other nine libraries were confirmed as loaded. The other seven installers were not installed on a version 4 Host.

## SHA256

| Installer | SHA256 |
| --- | --- |
| AwsActivities | `4f5c47fa6cc03fbf7c2b07c04b68732dc0780446e65db4e89f4c1799966e6aba` |
| AzureActivities | `ceb3a3b5694d996a86b93022dea6112a555a67a91024757d1ca21fe2f196b79f` |
| DataFromPdfActivities | `8d7512eaa96ff781432280a94f77e1cb9b9dfbec507f4badee8578d21fe33776` |
| EncryptionActivities | `8a639f0f8c931284cc1ddade4462d6bf7d5b4bcb8ac02ffc9d6ff8091820eab4` |
| HL7ValueTransformers | `a6c5a6d5bbe6dadb38e8b79947219ad3cd349bb7561a7bcc7476d0300889ff89` |
| HtmlToPdfActivities | `b24111e7f347757b606e37db190111cc9c471c36366d4358523a82dde3dd363f` |
| RtfToPdfActivities | `ec3783814102e5d542935b419f0dce1c4d3a5167fe3c539e8bf01fdb7c5724ea` |
| SftpActivities | `26165798ab31afa4a2914753d675d79377b1c838bc8f12342b4edafd00ba888e` |
| ValidateHl7Transformer | `6ab69c791cb8e39fbfc92da6a330d7f4cec866d81579e89c13b180cd67eb5bb4` |
| ZipActivities | `3992427b4f51d52320d680b1f061868602ac1b578cd1f1f21eb889210d2e33fe` |
