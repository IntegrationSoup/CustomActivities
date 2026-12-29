# Extension Library installer release 5.0.15

Published on 29 December 2026 (UTC). The five public MSIs match the signed release built from source commit `52b2974b73a383777024b31673da4e18ac6cf81c`. The other six libraries stay at 5.0.14.

## What changed

- Anonymize HL7 is new. It replaces patient names, addresses, phone numbers and other fields in HL7 messages, to make test data. It needs an engine from version 5 beta update 4 or later and refuses older ones, version 4 included.
- AWS Activities: **Load queues** on SQS Send and SQS Receive, and **Load topics** on SNS Publish, in the version 5 designer.
- Validate HL7 Transformer: works on a 64-bit version 5 Host. The runner uses the engine beside the Host that started it (`HostEngine.cs`). In 5.0.14 it looked above its own folder and did not find it.
- SFTP Activities and RTF to PDF Activities: a failed step says why.

## Acceptance evidence, signed files

| Environment | Result |
| --- | --- |
| Version 5 Host, beta update 4, clean Windows guest | Four upgraded from 5.0.14 with the Host stopped. Anonymize HL7 installed while the Host was running, and the Host process was not restarted. Five providers and no load errors, also after a Host restart. |
| The same Host, steps | Anonymize HL7 replaced the name, address, phones and patient number of an invented message. Validate HL7 passed a good message and reported the fault of a bad one, to JSON and to an ACK. |
| The same Host, removal with the Host stopped | Nothing of the five was left. |
| Version 4.0 Host | All five installed. Validate HL7 gave the same results. Anonymize HL7 refused and passed nothing on. |
| Both, without the service they need | AWS with invented keys, SFTP without a server and RTF to PDF without LibreOffice each named the reason. |

All five packages passed signature and timestamp verification and the bridge packaging check. After publication, every public URL was downloaded and matched the signed release's SHA256.

## Scope and limits

No live AWS account was used, and no RTF file was converted. With the unsigned build of the same source, or the one before it, upgrade and removal were refused while the version 5 Host was running, as designed.

## SHA256

| Installer | SHA256 |
| --- | --- |
| AnonymizeHl7Activities | `1a0a621a080edeb534554c1d4135f3e1e5a578ebbab94a27c9117a2508cb40b4` |
| AwsActivities | `5fa44fc741e0f062a08b0684e1e01240da1d4ea946fb145227fac9b5b11d8b25` |
| RtfToPdfActivities | `6a35609f19789ab20bdbaa7ec6996cff5cdf9ae9afbb24d85b54251e6756cc94` |
| SftpActivities | `e440323232fa3a6d8a81753291765453b24fe5edf254542d2be361583044ca0d` |
| ValidateHl7Transformer | `424aac171b8350f62088eaac71adff9747232ab61f3570d8a541c97aa9866159` |
