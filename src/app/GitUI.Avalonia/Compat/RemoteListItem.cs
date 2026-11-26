using GitCommands.Remotes;

namespace GitUI.Compat;

internal sealed record RemoteListItem(string? Header, ConfigFileRemote? Remote);
