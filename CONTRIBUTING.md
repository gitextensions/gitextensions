# Contributing to Git Extensions

:exclamation: As of 23 January 2019 all submissions to this project must be done under [The Developer Certificate of Origin](contributors.txt). You must sign it with your pull request, if you've not done so before.

Git Extensions is a project with a long history, made possible by [hundreds of contributors](https://github.com/gitextensions/gitextensions/graphs/contributors).

We welcome contributions including:

- Ideas for improvements
- Bug reports
- Bug fixes
- New features

To help the project maintainers be as effective as possible, please follow the simple guidelines below.

## Reporting Issues

[Search the issue tracker](https://github.com/gitextensions/gitextensions/issues?&q=) for an
existing or closely related issue before creating a new one. Be sure to include closed issues
in your search.

If an open issue already exists, read through the discussion. If you can add something helpful, do so.
Add a 👍 if you'd like to see it prioritized. Subscribe to the issue for updates.

If a closed issue already exists and the issue was addressed, you may like to try one of the
[CI builds](https://github.com/gitextensions/gitextensions/wiki/Canary-Builds).

If no issue exists, create one. Complete the template, and add any further information that
could be relevant such as steps to reproduce, stack traces, screenshots, git/OS version, etc.

## Pull Requests

Want to contribute some code? Great! In addition to the regular GitHub Pull Request workflow,
you'll want to browse our [wiki](https://github.com/gitextensions/gitextensions/wiki).

Good places to start contributing include:

- Open [bugs](https://github.com/gitextensions/gitextensions/labels/type%3A%20bug)
- Open issues marked [good first issue](https://github.com/gitextensions/gitextensions/labels/good%20first%20issue)
- Open issues marked [up-for-grabs](https://github.com/gitextensions/gitextensions/labels/up-for-grabs)

It's a good idea to mention that you're picking something up by commenting on its issue.

If no issue exists, create one before making a PR. This creates the opportunity to discuss
the issue before you spend time on its implementation. You will likely be more effective
this way, and have a greater chance of satisfaction in the end.

Pull requests will be reviewed by one or more team members. To improve the chance of your
pull request being merged, your contribution should be as easy to review as possible.
Specifically:

- Be focused in scope
- Be comprised of clear commits (use interactive rebase to tidy things up if needed)
- Include a clear description of the changes and why they should be made
- Be accompanied by unit tests
- Be consistent with the current code style
  Most style guides etc are referred to in [Copilot instructions](https://github.com/gitextensions/gitextensions/blob/master/.github/copilot-instructions.md).

When filing a pull request, you should be prepared to answer questions about your changes
and to perform additional work on the changes in response to review feedback.

[Learn how we deal with translations](https://github.com/gitextensions/gitextensions/wiki/Translations).

## Running tests

Build the solution in Visual Studio 2026 and use Test Explorer, or run `dotnet test` from the
repository root with the .NET 10 SDK. Both use NUnit on Microsoft.Testing.Platform.
See the [testing guide](.github/copilot-docs/L2-core-platform/testing-guide.md) for filtering and reporting options.

### Running integration tests in worktrees

From each worktree's root, initialize its submodules and build its own test binaries:

```powershell
git submodule update --init --recursive
dotnet build -c Release
```

Run the fixture you're changing, or omit `--filter` to run the whole UI integration project:

```powershell
$uiTests = '.\tests\app\IntegrationTests\UI.IntegrationTests\UI.IntegrationTests.csproj'
dotnet test --project $uiTests -c Release --no-build --filter 'FullyQualifiedName~RunCommandTests'
```

Before discovery, each test process selects private Git Extensions settings files, registry storage,
and a temporary directory (`TEMP`/`TMP`). The UI integration host also has its own global Git config.
You can run the same command in two
worktrees at once. Keep WinForms cases sequential **within** each host: they share the UI thread,
open forms, and static settings.

## Git Blame

This repository includes a `.git-blame-ignore-revs` file that lists commits with
large-scale, non-functional changes (e.g. formatting, namespace style). GitHub's
blame view can use this file. To enable the same behavior locally, run this once per clone:

```
git config blame.ignoreRevsFile .git-blame-ignore-revs
```

## Conduct

Please review our [code of conduct](CODE_OF_CONDUCT.md).
