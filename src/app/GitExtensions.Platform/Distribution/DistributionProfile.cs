using System.Collections.Immutable;

namespace GitExtensions.Platform.Distribution;

/// <summary>
///  Describes how the application was installed and what that installation allows.
/// </summary>
/// <remarks>
///  A profile starts from <see cref="DistributionDefaults.For(DistributionKind)"/> for the detected or declared kind.
///  A packager's <c>packaging.json</c> may override single answers; see <see cref="DistributionDetector"/>.
/// </remarks>
public sealed record DistributionProfile
{
    public required OperatingSystemFamily Os { get; init; }

    public required DistributionKind Kind { get; init; }

    public required SandboxKind Sandbox { get; init; }

    public required GitSource GitSource { get; init; }

    public required HostBridge HostBridge { get; init; }

    /// <summary>
    ///  The credential storage choices offered to the user, in display order.
    /// </summary>
    public required ImmutableArray<CredentialChoice> CredentialChoices { get; init; }

    /// <summary>
    ///  The choice used until the user picks another one. It is always one of <see cref="CredentialChoices"/>.
    /// </summary>
    public required CredentialChoice DefaultCredentialChoice { get; init; }

    public required BuiltInCredentialStore BuiltInCredentialStore { get; init; }

    public required CredentialHelperLaunch HelperLaunch { get; init; }

    public required AskPassMode AskPass { get; init; }

    public bool Equals(DistributionProfile? other)
        => other is not null
            && Os == other.Os
            && Kind == other.Kind
            && Sandbox == other.Sandbox
            && GitSource == other.GitSource
            && HostBridge == other.HostBridge
            && CredentialChoices.SequenceEqual(other.CredentialChoices)
            && DefaultCredentialChoice == other.DefaultCredentialChoice
            && BuiltInCredentialStore == other.BuiltInCredentialStore
            && HelperLaunch == other.HelperLaunch
            && AskPass == other.AskPass;

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(Os);
        hash.Add(Kind);
        hash.Add(Sandbox);
        hash.Add(GitSource);
        hash.Add(HostBridge);
        foreach (CredentialChoice choice in CredentialChoices)
        {
            hash.Add(choice);
        }

        hash.Add(DefaultCredentialChoice);
        hash.Add(BuiltInCredentialStore);
        hash.Add(HelperLaunch);
        hash.Add(AskPass);
        return hash.ToHashCode();
    }

    /// <summary>
    ///  Returns why this profile is inconsistent, or <see langword="null"/> when it is usable.
    /// </summary>
    internal string? GetInconsistency()
    {
        if (DistributionDefaults.GetOperatingSystem(Kind) != Os)
        {
            return $"the kind {Kind} does not run on {Os}";
        }

        if (CredentialChoices.IsDefaultOrEmpty)
        {
            return "no credential choice is offered";
        }

        if (CredentialChoices.Distinct().Count() != CredentialChoices.Length)
        {
            return "a credential choice is listed twice";
        }

        if (!CredentialChoices.Contains(DefaultCredentialChoice))
        {
            return $"the default credential choice {DefaultCredentialChoice} is not offered";
        }

        return null;
    }
}
