# Security Policy

## Supported Versions

Git Extensions is maintained by volunteers. Security fixes are made in the `master` branch and, where practical, released as a patch for the latest stable minor release.

| Version                                       | Supported          |
| --------------------------------------------- | ------------------ |
| Latest stable minor release (currently 7.2.x) | :white_check_mark: |
| `master` / CI builds                          | :white_check_mark: |
| Older releases                                | :x:                |

The latest stable release is always available from the [releases page](https://github.com/gitextensions/gitextensions/releases/latest). Builds of `master` are available from [GitHub Actions](https://github.com/gitextensions/gitextensions/actions/workflows/pr-build.yml?query=branch%3Amaster).

If you are running an older version, please upgrade to the latest release and confirm the issue still exists before reporting it.

## Reporting a Vulnerability

**Please do not report security vulnerabilities through public GitHub issues, discussions, or pull requests.**

Instead, report them privately using GitHub's [private vulnerability reporting](https://github.com/gitextensions/gitextensions/security/advisories/new) (the **Report a vulnerability** button on the [Security tab](https://github.com/gitextensions/gitextensions/security)).

Please include as much of the following as you can:

- the affected Git Extensions version(s) and Windows version;
- the type of issue (e.g. command injection, arbitrary code execution, path traversal, credential exposure);
- step-by-step instructions to reproduce the issue, including any repository, configuration, or files needed;
- a proof of concept or exploit code, if available;
- the impact of the issue, including how an attacker might exploit it.

Vulnerabilities in Git itself, or in third-party tools Git Extensions launches (e.g. diff/merge tools, SSH clients, credential helpers), should be reported to the respective upstream projects.

## What to Expect

Git Extensions is a volunteer-run project, so we handle reports on a best-effort basis and cannot guarantee specific response or fix times. We will:

1. acknowledge your report and, if needed, ask for further details;
2. confirm whether the issue is a vulnerability and assess its severity;
3. work on a fix in a private fork and coordinate the release timing with you;
4. publish a [GitHub Security Advisory](https://github.com/gitextensions/gitextensions/security/advisories) once a fix is released, crediting you unless you prefer to remain anonymous.

Please give us a reasonable amount of time to address the issue before disclosing it publicly.
