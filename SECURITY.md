# Security Policy

## Supported Versions

Security fixes are provided for the latest minor release line of `Celly.Json`, `Celly.Json.AspNetCore`, and `Celly.Json.Query`.

| Version | Supported |
| :--- | :--- |
| `1.x` | Yes |
| `< 1.0` | No |

## Reporting a Vulnerability

**Please do not report security vulnerabilities through public GitHub issues.**

Because `Celly.Json` is used for authorization policies, untrusted JSON evaluation, and database query translation, please report suspected vulnerabilities privately using **[GitHub Security Advisories](https://github.com/bradwestness/Celly.Json/security/advisories/new)**.

When reporting, please include:
- Affected package(s) and version(s)
- A concise reproduction (e.g., CEL expression, JSON payload, or query dialect/entity setup)
- Impact assessment (e.g., SQL/NoSQL injection, authorization bypass, unbounded resource exhaustion)

We will acknowledge receipt promptly and coordinate a fix and disclosure timeline with you.
