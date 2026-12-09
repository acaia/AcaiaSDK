# Acaia Open Protocol

This directory holds the Acaia Open Protocol specification and its test vectors. Developers who prefer to implement their own connection can use them instead of the SDK.

| Path | Content | License |
| --- | --- | --- |
| [`acaia-open-protocol.md`](acaia-open-protocol.md) | The specification: Bluetooth service, frame format, connection sequence, commands, and messages for weight, tare, timer, and battery. | [CC BY 4.0](LICENSE) |
| [`vectors/`](vectors/) | Test data in JSON for checking an implementation against the specification. | [Apache 2.0](../LICENSE) |

## Licenses

The specification and the SDK have different licenses.

- The specification is licensed under the Creative Commons Attribution 4.0 International License. You can share and adapt it, including commercially, if you give credit to Acaia Corp.
- The test vectors are licensed under the Apache License, Version 2.0, the same license as the SDK, so that they can be copied into test suites together with code.
