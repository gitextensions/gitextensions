namespace GitExtensions.Platform.Host;

/// <summary>
///  A program found on the host: the executable and the arguments that come before the caller's own,
///  for example <c>flatpak</c> with <c>run org.example.App</c>.
/// </summary>
public sealed record HostProgram(string Executable, IReadOnlyList<string> PrefixArguments)
{
    public HostProgram(string executable)
        : this(executable, [])
    {
    }

    public bool Equals(HostProgram? other)
        => other is not null && Executable == other.Executable && PrefixArguments.SequenceEqual(other.PrefixArguments);

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(Executable);
        foreach (string argument in PrefixArguments)
        {
            hash.Add(argument);
        }

        return hash.ToHashCode();
    }
}
