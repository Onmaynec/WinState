# WinState Security Policy

WinState modifies Windows and workspace configuration only after building a plan and receiving explicit confirmation. Reversible operations use checkpoints and result verification. Irreversible changes require separate authorization.

## Reporting a vulnerability

Do not disclose vulnerability details or real secrets in public issues. Use [GitHub Security Advisories](https://github.com/Onmaynec/WinState/security/advisories).

Please include the affected version, the relevant scenario, the expected impact, and a safe reproduction method. Do not attach tokens, passwords, private keys, or logs containing confidential data.

## Security boundaries

- Use trusted profiles and review every plan before applying it.
- WinState checkpoints are not a substitute for a complete Windows backup.
- Rollback cannot guarantee reversal of irreversible operations or changes made by third-party software.

See the detailed [security model](docs/SECURITY.md).
