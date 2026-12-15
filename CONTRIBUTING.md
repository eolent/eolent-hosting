# Contributing to eolent-hosting

This repository follows the contribution rules of the hub: [CONTRIBUTING.md in eolent/eolent](https://github.com/eolent/eolent/blob/main/CONTRIBUTING.md). The points that matter here:

1. Keep pull requests small and focused on one thing.
2. Sign off every commit with `git commit -s`. The DCO check in CI rejects commits without a `Signed-off-by` line ([ADR 0002](https://github.com/eolent/eolent/blob/main/docs/adr/0002-developer-certificate-of-origin.md)).
3. Change the requirements and the data design of a module before its code, and name tests after the requirement they check.
4. Never commit secrets, credentials, internal host names or addresses, or personal data. A CI check ("Leak check") looks for known internal names; on a pull request from a fork it asks a maintainer to run it before the pull request can merge.

By contributing, you agree that your contributions are licensed under the Apache License 2.0.
