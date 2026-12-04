using System.Net;
using GitExtensions.Extensibility.Extensions;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using GitUIPluginInterfaces;

namespace ResourceManager.CommitDataRenders;

/// <summary>
/// Provides the ability to render the body of a commit message.
/// </summary>
public interface ICommitDataBodyRenderer
{
    /// <summary>
    /// Render the body of a commit message.
    /// </summary>
    string Render(CommitData commitData, bool showRevisionsAsLinks);
}

/// <summary>
/// Renders the body of a commit message.
/// </summary>
public sealed class CommitDataBodyRenderer : ICommitDataBodyRenderer
{
    private readonly IServiceProvider _serviceProvider;
    private readonly ILinkFactory _linkFactory;

    public CommitDataBodyRenderer(IServiceProvider serviceProvider, ILinkFactory linkFactory)
    {
        _serviceProvider = serviceProvider;
        _linkFactory = linkFactory;
    }

    /// <summary>
    /// Render the body of a commit message.
    /// </summary>
    public string Render(CommitData commitData, bool showRevisionsAsLinks)
    {
        ArgumentNullException.ThrowIfNull(commitData);

        string body = WebUtility.HtmlEncode((UIExtensions.FormatBodyAndNotes(commitData.Body, commitData.Notes) ?? "").Trim());

        if (showRevisionsAsLinks && _serviceProvider.GetService<ICurrentGitModuleProvider>()?.Get() is { } module)
        {
            body = GitRevision.Sha1HashShortRegex.Replace(body, match => ProcessHashCandidate(module, match.Value));
        }

        return body;
    }

    private string ProcessHashCandidate(IGitModule module, string hash)
    {
        if (!module.TryResolvePartialCommitId(hash, out ObjectId fullHash))
        {
            return hash;
        }

        return _linkFactory.CreateCommitLink(fullHash, hash, true);
    }
}
