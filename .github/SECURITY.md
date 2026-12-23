# Security Policy

## Supported Versions

The supported line is the latest release on NuGet.org; nightly packages from `master` get fixes as they land. Security patches are prioritized by CVSS v3.0 rating:

### Security Patch Policy

| CVSS v3.0 | Latest release |
| --------- | ------------- |
| 9.0-10.0  | ✅ Fixed and released as soon as a fix exists |
| 4.0-8.9   | ✅ Most recent release |
| < 4.0     | ⚠️ Best effort |

## Reporting a Vulnerability

We take security bugs seriously. We appreciate your efforts to disclose findings responsibly, and
will make every effort to acknowledge your contribution.

**Security Infrastructure**: this repository has GitHub secret scanning and push protection
enabled, so credentials committed by mistake are caught at push time.

### Preferred Method: GitHub Security Advisories

1. Go to the [Security tab](https://github.com/opencode-dotnet/opencode-sdk-dotnet/security) of this
   repository
2. Click **"Report a vulnerability"**
3. Fill out the security advisory form with details about the vulnerability

This keeps the report private between you and the maintainer until a fix is available.

### Public Issues

For **non-security** bugs, please use the
[GitHub Issues](https://github.com/opencode-dotnet/opencode-sdk-dotnet/issues) tracker. Never file a
suspected vulnerability as a public issue.

## Scope

This policy covers the SDK packages in this repository — `OpenCodeDotNet.Sdk`,
`OpenCodeDotNet.Sdk.Extensions` and, once it is published, `OpenCodeDotNet.Sdk.Machines` — and the repository's own tooling and workflows.

Two things are explicitly **out of scope**:

- **The opencode server itself.** This is an unofficial client; vulnerabilities in the opencode
  server, CLI, or protocol belong to [that project](https://github.com/anomalyco/opencode). If you
  are unsure which side a finding lands on, report it here and we will help route it.
- **The read-only upstream checkouts under `external/`.** They are vendored evidence and test
  fixtures, not shipped code.

Reports we are particularly interested in: credential handling in the client and launcher, the
process lifetime and termination path of `OpenCodeServer`, the WebSocket terminal doors, and
anything that lets a malicious server response reach unintended code in a consuming application.

## Response Timeline

We will respond to security vulnerability reports within **48 hours** and will keep you informed
throughout the process of fixing the vulnerability.

## Security Updates

Security updates are released as soon as possible after a vulnerability is confirmed and a fix is
available. We will:

1. Confirm the problem and determine the affected versions
2. Audit the code for similar problems
3. Prepare fixes for all supported versions
4. Release new versions as quickly as possible

## Comments on this Policy

If you have suggestions on how this process could be improved, please submit a pull request or open
an issue to discuss.
