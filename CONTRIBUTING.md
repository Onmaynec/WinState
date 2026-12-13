# Contributing to WinState

[Home](README.md) · [Documentation](docs/README.md)

Thank you for your interest in contributing. Please follow these guidelines:

1. Create a dedicated branch for each change.
2. Keep UI code separate from system and business logic.
3. Do not introduce destructive behavior without risk classification, explicit confirmation, and tests.
4. Document public APIs with XML comments.
5. Do not leave empty `catch` blocks, critical `TODO` markers, or pseudocode.
6. Run `dotnet build` and `dotnet test` before submitting a change.
7. Describe security implications and rollback behavior in every pull request.
8. Keep user-facing documentation, comments, examples, and messages in English.
9. Update relevant documentation and tests whenever behavior or public interfaces change.

## Pull request checklist

- [ ] The change has a clear scope and rationale.
- [ ] Existing profile and data compatibility has been considered.
- [ ] Risky and destructive behavior has explicit policy gates.
- [ ] Tests cover success, failure, and relevant recovery paths.
- [ ] Documentation and examples are written in English.
- [ ] No secrets, credentials, or personal data are included.
