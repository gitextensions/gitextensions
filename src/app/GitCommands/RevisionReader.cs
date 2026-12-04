using System.Buffers.Text;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using GitUI;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;

namespace GitCommands;

public sealed class RevisionReader
{
    private const string _fullFormat =

        // These header entries can all be decoded from the bytes (ASCII compatible) directly.

        /* Object ID       */ "%H" +
        /* Tree ID         */ "%T" +
        /* Parent IDs      */ "%P%n" +
        /* Author date     */ "%at%n" +
        /* Commit date     */ "%ct%n" +

        // Items below here must be decoded
        /* Author name     */ "%aN%n" +
        /* Author email    */ "%aE%n" +
        /* Committer name  */ "%cN%n" +
        /* Committer email */ "%cE%n" +
        /* Reflog selector placeholder */ "{0}" +
        /* Commit raw body */ "%B" +
        /* Notes placeholder */ "{1}";

    private const string _reflogSelectorFormat = "%gD%n";
    private const string _notesPrefix = "\u039d\u043et\u0435\u0282:"; // Unicode l00k-alikes, Νоtеʂ:
    internal const string NotesMarkerWithoutTrailingLF = $"\n{_notesPrefix}";
    internal const string NotesFormat = $"%n{_notesPrefix}%n%N";

    // Trace info for parse errors
    private int _noOfParseError = 0;

    private readonly IGitModule _module;
    private readonly Encoding _logOutputEncoding;
    private readonly long _oldestBody;
    private const int _offsetDaysForOldestBody = 6 * 30; // about 6 months

    // reflog selector to identify stashes
    private bool _hasReflogSelector;

    // Include Git Notes for the commit
    private bool _hasNotes;

    // Reusable buffer for decoding byte spans to chars (names, emails, subject, body)
    private char[] _decodeBuffer = new char[4096];

    // Per-instance string pool for deduplicating author/committer names and emails
    private readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> _stringPool
        = new HashSet<string>(StringComparer.Ordinal).GetAlternateLookup<ReadOnlySpan<char>>();

    public RevisionReader(IGitModule module, bool allBodies = false)
        : this(module, module.LogOutputEncoding, allBodies ? 0 : GetUnixTimeForOffset(_offsetDaysForOldestBody))
    {
    }

    private RevisionReader(IGitModule module, Encoding logOutputEncoding, long oldestBody)
    {
        _module = module;
        _logOutputEncoding = logOutputEncoding;
        _oldestBody = oldestBody;
    }

    /// <summary>
    /// Return the git-log format and set the reflogSelector flag
    /// (used when parsing the buffer).
    /// </summary>
    private string GetLogFormat(bool hasReflogSelector = false, bool hasNotes = false)
    {
        _hasReflogSelector = hasReflogSelector;
        _hasNotes = hasNotes;

        return string.Format(_fullFormat, hasReflogSelector ? _reflogSelectorFormat : "", hasNotes ? NotesFormat : "");
    }

    private static long GetUnixTimeForOffset(int days)
        => new DateTimeOffset(DateTime.Now.ToUniversalTime() - TimeSpan.FromDays(days)).ToUnixTimeSeconds();

    /// <summary>
    /// Get the git-stash GitRevisions.
    /// </summary>
    /// <param name="cancellationToken">Cancellation cancellationToken.</param>
    /// <returns>List with GitRevisions.</returns>
    public IReadOnlyCollection<GitRevision> GetStashes(CancellationToken cancellationToken)
    {
        GitArgumentBuilder arguments = new("stash")
        {
            "list",
            "-z",
            $"--pretty=format:\"{GetLogFormat(hasReflogSelector: true)}\""
        };

        return GetRevisionsFromArguments(arguments, cancellationToken);
    }

    /// <summary>
    /// Get the GitRevisions for the listed files, excluding commits without changes.
    /// </summary>
    /// <param name="untracked">commit list.</param>
    /// <param name="cancellationToken">Cancellation cancellationToken.</param>
    /// <returns>List with GitRevisions.</returns>
    public IReadOnlyCollection<GitRevision> GetRevisionsFromList(IList<ObjectId> untracked, CancellationToken cancellationToken)
    {
        if (untracked.Count == 0)
        {
            return [];
        }

        GitArgumentBuilder arguments = new("log")
        {
            "-z",
            $"--pretty=format:\"{GetLogFormat()}\"",
            "--dirstat=files",
            string.Join(" ", untracked),
            ".",
        };

        return GetRevisionsFromArguments(arguments, cancellationToken);
    }

    /// <summary>
    /// Retrieves the git history in the requested range (boundaries included).
    /// </summary>
    /// <param name="olderCommitHash">The first (older) commit hash.</param>
    /// <param name="newerCommitHash">The last (newer) commit hash.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The retrieved git history.</returns>
    public IReadOnlyCollection<GitRevision> GetRevisionsFromRange(string olderCommitHash, string newerCommitHash, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(olderCommitHash) || string.IsNullOrWhiteSpace(newerCommitHash))
        {
            return [];
        }

        GitArgumentBuilder arguments = new("log")
        {
            "-z",
            $"--pretty=format:\"{GetLogFormat()}\"",
            $"{olderCommitHash}~..{newerCommitHash}".Quote()
        };

        return GetRevisionsFromArguments(arguments, cancellationToken);
    }

    /// <summary>
    ///  Retrieves the <see cref="GitRevision"/> for a real commit.
    /// </summary>
    /// <param name="commitHash">The Git commit hash.</param>
    /// <param name="hasNotes">Specifies whether Git Notes should be retrieved.</param>
    /// <param name="throwOnError">Specifies whether an <see cref="ExternalOperationException"/> shall be thrown if the revision does not exist.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The retrieved git revision or <see langword="null"/> if it does not exist.</returns>
    public GitRevision? GetRevision(string commitHash, bool hasNotes, bool throwOnError, CancellationToken cancellationToken)
        => ThreadHelper.JoinableTaskFactory.Run(async () =>
            {
                await TaskScheduler.Default;
                return await GetRevisionAsync(commitHash, hasNotes, throwOnError, cancellationToken);
            });

    /// <summary>
    ///  Retrieves the <see cref="GitRevision"/> for a real commit.
    /// </summary>
    /// <param name="commitHash">The Git commit hash.</param>
    /// <param name="hasNotes">Specifies whether Git Notes should be retrieved.</param>
    /// <param name="throwOnError">Specifies whether an <see cref="ExternalOperationException"/> shall be thrown if the revision does not exist.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The retrieved git revision or <see langword="null"/> if it does not exist.</returns>
    public async Task<GitRevision?> GetRevisionAsync(string commitHash, bool hasNotes, bool throwOnError, CancellationToken cancellationToken)
    {
        // output can be cached if git-notes is not included and hash is a sha.
        bool isValidSha = ObjectId.TryParse(commitHash, out ObjectId objectId);
        if (isValidSha && objectId.IsArtificial)
        {
            throw new InvalidOperationException(nameof(commitHash));
        }

        GitArgumentBuilder arguments = new("log")
        {
            "-z",
            "-1",
            $"--pretty=format:\"{GetLogFormat(hasNotes: hasNotes)}\"",

            // commit hash is either an ObjectId or empty, QuoteNE() should not be needed and may even fail
            commitHash
        };

        // Even immutable commit IDs need not exist in another repository.
        string? cacheKey = isValidSha && !hasNotes ? $"{arguments} #{_module.WorkingDir}::revision" : null;
        ReadOnlyMemory<byte> commandBytes;
        if (cacheKey is not null && GitModule.GitCommandCache.TryGet(cacheKey, out string? commandOutput, out _))
        {
            commandBytes = new ReadOnlyMemory<byte>(Convert.FromBase64String(commandOutput));

            // Already cached, reading adds it first to the MRU cache
            cacheKey = null;
        }
        else
        {
#if DEBUG
            Debug.WriteLine($"git {arguments}");
#endif
            using IProcess process = _module.GitCommandRunner.RunDetached(cancellationToken, arguments, redirectOutput: true, outputEncoding: null, throwOnErrorExit: false);

            // StandardError.CopyToAsync - done by the IProcess instance - may become unresponsive if lengthy StandardOutput is not consumed in parallel. So, buffer the StandardOutput.
            using MemoryStream standardOutputBuffer = new();
            Task standardOutputTask = process.StandardOutput.BaseStream.CopyToAsync(standardOutputBuffer, cancellationToken);

            await process.WaitForExitAsync(cancellationToken);
            string errorOutput = process.StandardError;
            if (!string.IsNullOrWhiteSpace(errorOutput) && throwOnError)
            {
                throw new ExternalOperationException(AppSettings.GitCommand, arguments.ToString(), innerException: new Exception(errorOutput));
            }

            await standardOutputTask;
            standardOutputBuffer.Position = 0;
            commandBytes = GetFirstLogRecord(standardOutputBuffer);
        }

        GitRevision? revision;
        if (commandBytes.Length == 0)
        {
            // Note: allow store in cache also if empty
            revision = null;
        }
        else if (!TryParseRevision(commandBytes, out revision))
        {
            cacheKey = null;
            revision = null;
        }

        if (revision is null && throwOnError)
        {
            throw new ExternalOperationException(AppSettings.GitCommand, arguments.ToString(),
                innerException: new Exception($"invalid revision{Environment.NewLine}{commandBytes}"));
        }

        if (cacheKey is not null)
        {
            // store the byte stream as a Base64 string to allow that it can be converted back.
            commandOutput = Convert.ToBase64String(commandBytes.ToArray());
            GitModule.GitCommandCache.Add(cacheKey, output: commandOutput, error: "");
        }

        return revision;
    }

    /// <summary>
    /// Get the GitRevisions for Git argument.
    /// </summary>
    /// <param name="arguments">Git command arguments.</param>
    /// <param name="cancellationToken">Cancellation cancellationToken.</param>
    /// <returns>List with GitRevisions.</returns>
    private IReadOnlyCollection<GitRevision> GetRevisionsFromArguments(GitArgumentBuilder arguments, CancellationToken cancellationToken)
    {
        List<GitRevision> revisions = [];

        using IProcess process = _module.GitCommandRunner.RunDetached(cancellationToken, arguments, redirectOutput: true, outputEncoding: GitModule.LosslessEncoding);
        foreach (ReadOnlyMemory<byte> chunk in process.StandardOutput.BaseStream.SplitLogOutput())
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (TryParseRevision(chunk, out GitRevision? revision))
            {
                revisions.Add(revision);
            }
        }

        return revisions;
    }

    /// <summary>
    /// Get the git-log revisions for the revision grid.
    /// </summary>
    /// <param name="subject">Observer to update the revision grid when the revisions are available.</param>
    /// <param name="revisionFilter">Revision filter, including branch filter.</param>
    /// <param name="pathFilter">Pathfilter.</param>
    /// <param name="hasNotes">Include Git Notes.</param>
    /// <param name="cancellationToken">Cancellation cancellationToken.</param>
    public void GetLog(
        IObserver<IReadOnlyList<GitRevision>> subject,
        string revisionFilter,
        string pathFilter,
        bool hasNotes,
        string autostashLabel,
        CancellationToken cancellationToken)
    {
        if (AppSettings.ShowStashes)
        {
            AddAutoStash(_module.WorkingDirGitDir, subject, autostashLabel);
        }

#if TRACE_REVISIONREADER
        int revisionCount = 0;
        Stopwatch sw = Stopwatch.StartNew();
#endif
        ArgumentBuilder arguments = BuildArguments(revisionFilter, pathFilter, hasNotes);
#if DEBUG
        Debug.WriteLine($"git {arguments}");
#endif
        using IProcess process = _module.GitCommandRunner.RunDetached(cancellationToken, arguments, redirectOutput: true, outputEncoding: GitModule.LosslessEncoding);
        cancellationToken.ThrowIfCancellationRequested();

        // Initial buffer to give very quick feedback to user
        const int initialCommitsBatchSize = 100;
        const int furtherCommitsBatchSize = 25_000;
        const int maxUpdateDelayMs = 500;
        int recentUpdateTimeStamp = Environment.TickCount;
        List<GitRevision> revisions = new(capacity: initialCommitsBatchSize);
        foreach (ReadOnlyMemory<byte> chunk in process.StandardOutput.BaseStream.SplitLogOutput())
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (TryParseRevision(chunk, out GitRevision? revision))
            {
#if TRACE_REVISIONREADER
                revisionCount++;
#endif
                revisions.Add(revision);
                int now = Environment.TickCount;
                if (revisions.Count == revisions.Capacity || (now - recentUpdateTimeStamp) >= maxUpdateDelayMs)
                {
                    subject.OnNext(revisions);

                    // ... then use big buffer to load all the remaining revisions with better performance
                    // by creating another array to avoid "Collection was modified" exception
                    revisions = new(furtherCommitsBatchSize);
                    recentUpdateTimeStamp = now;
                }
            }
        }

        subject.OnNext(revisions);

#if TRACE_REVISIONREADER
        // TODO Make it possible to explicitly activate Trace printouts like this
        Trace.WriteLine($"**** [{nameof(RevisionReader)}] Emitted {revisionCount} revisions in {sw.Elapsed.TotalMilliseconds:#,##0.#} ms. parseErrors={_noOfParseError}");
#endif

        if (!cancellationToken.IsCancellationRequested)
        {
            subject.OnCompleted();
        }
    }

    private static void AddAutoStash(string workingDirGitDir, IObserver<IReadOnlyList<GitRevision>> subject, string autostashLabel)
    {
        string autoStashFileName = Path.Join(workingDirGitDir, "rebase-merge/autostash");
        if (!File.Exists(autoStashFileName)
            || !ObjectId.TryParse(File.ReadLines(autoStashFileName).FirstOrDefault(), out ObjectId autoStashCommitId))
        {
            return;
        }

        long now = DateTimeUtils.ToUnixTime(File.GetLastWriteTime(autoStashFileName));
        GitRevision autoStashRevision = new(autoStashCommitId)
        {
            AuthorUnixTime = now,
            CommitUnixTime = now,
            IsAutostash = true,
            Subject = autostashLabel
        };

        string origHeadFileName = Path.Join(workingDirGitDir, "rebase-merge/orig-head");
        if (File.Exists(origHeadFileName)
            && ObjectId.TryParse(File.ReadLines(origHeadFileName).FirstOrDefault(), out ObjectId origHeadCommitId))
        {
            autoStashRevision.ParentIds = [origHeadCommitId];
        }

        subject.OnNext([autoStashRevision]);
    }

    private ArgumentBuilder BuildArguments(string revisionFilter, string pathFilter, bool hasNotes)
    {
        return new GitArgumentBuilder("log")
        {
            "-z",
            $"--pretty=format:\"{GetLogFormat(hasNotes: hasNotes)}\"",

            // sorting
            { AppSettings.RevisionSortOrder == RevisionSortOrder.AuthorDate, "--author-date-order" },
            { AppSettings.RevisionSortOrder == RevisionSortOrder.Topology, "--topo-order" },

            revisionFilter,
            "--",
            { !string.IsNullOrWhiteSpace(pathFilter), pathFilter }
        };
    }

    private (ReadOnlyMemory<byte> buffer, ObjectId objectId)? _cache = null;

    [SuppressMessage("Style", "IDE0057:Use range operator", Justification = "Performance")]
    private bool TryParseRevision(in ReadOnlyMemory<byte> buffer, [NotNullWhen(returnValue: true)] out GitRevision? revision)
    {
        // The 'chunk' of data contains a complete git log item, encoded.
        // This method decodes that chunk and produces a revision object.

        // All values which can be read directly from the byte array are arranged
        // at the beginning of the chunk. The latter part of the chunk will require
        // decoding as a string.

        if (buffer.Length < ObjectId.Sha1CharCount * 2)
        {
            ParseAssert($"Log parse error, not enough data: {buffer.Length}");
            revision = default;
            return false;
        }

        #region Object ID, Tree ID, Parent IDs

        // The first 40 bytes are the revision ID and the tree ID back to back
        ReadOnlyMemory<byte> commitHash = buffer.Slice(0, ObjectId.Sha1CharCount);
        ReadOnlySpan<byte> commitHashSpan = commitHash.Span;
        ObjectId objectId;
        if (_cache is not null && commitHashSpan.SequenceEqual(_cache.Value.buffer.Span))
        {
            objectId = _cache.Value.objectId;
        }
        else
        {
            if (!ObjectId.TryParse(commitHashSpan, out objectId))
            {
                ParseAssert($"Log parse error, object id: {buffer.Length}({commitHash}");
                revision = default;
                return false;
            }
        }

        ReadOnlyMemory<byte> parentCommitHash = buffer.Slice(ObjectId.Sha1CharCount, ObjectId.Sha1CharCount);
        if (!ObjectId.TryParse(parentCommitHash.Span, out ObjectId treeId))
        {
            ParseAssert($"Log parse error, object id: {buffer.Length}({parentCommitHash}");
            revision = default;
            return false;
        }

        int offset = ObjectId.Sha1CharCount * 2;
        ReadOnlySpan<byte> bufferSpan = buffer.Span;

        // Next we have zero or more parent IDs separated by ' ' and terminated by '\n'
        int noParents = CountParents(in bufferSpan, offset);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        int CountParents(in ReadOnlySpan<byte> array, int baseOffset)
        {
            int count = 0;
            while (baseOffset < array.Length && array[baseOffset] != '\n')
            {
                if (count > 0)
                {
                    // Except for the first parent, advance after the space
                    baseOffset++;
                }

                baseOffset += ObjectId.Sha1CharCount;
                count++;

                if (baseOffset >= array.Length || ((char)array[baseOffset] is not ('\n' or ' ')))
                {
                    // Parse error, not using ParseAssert (or increasing _noOfParseError)
                    ParseAssert($"Log parse error, unexpected contents in the parent array: {baseOffset - offset} for {objectId}");
                    return -1;
                }
            }

            return count;
        }

        ObjectId[] parentIds;
        if (noParents <= 0)
        {
            offset++;
            parentIds = [];
        }
        else
        {
            parentIds = new ObjectId[noParents];

            for (int parentIndex = 0; parentIndex < noParents; parentIndex++)
            {
                ReadOnlyMemory<byte> hashParent = buffer.Slice(offset, ObjectId.Sha1CharCount);
                if (!ObjectId.TryParse(hashParent.Span, out ObjectId parentId))
                {
                    ParseAssert($"Log parse error, parent {parentIndex} for {objectId}");
                    revision = default;
                    return false;
                }
                else
                {
                    _cache = (hashParent, parentId);
                }

                parentIds[parentIndex] = parentId;
                offset += ObjectId.Sha1CharCount + 1;
            }
        }

        #endregion

        #region Timestamps

        // Decimal ASCII seconds since the unix epoch
        if (!Utf8Parser.TryParse(bufferSpan.Slice(offset), out long authorUnixTime, out int bytesConsumed))
        {
            ParseAssert($"Log parse error, not enough data for authortime: {buffer.Length} {offset} {buffer.Slice(offset)}");
            revision = default;
            return false;
        }

        offset += bytesConsumed + 1;
        if (!Utf8Parser.TryParse(bufferSpan.Slice(offset), out long commitUnixTime, out bytesConsumed))
        {
            ParseAssert($"Log parse error, not enough data for committime: {buffer.Length} {offset} {buffer.Slice(offset)}");
            revision = default;
            return false;
        }

        offset += bytesConsumed + 1;

        #endregion

        #region Encoded string values (names, emails, subject, body)

        // The remaining must be decoded (for above utf8/ascii must work)
        // First records are decoded on the stack
        // The attributes are decoded in the order they are defined in the format string
        revision = new GitRevision(objectId)
        {
            ParentIds = parentIds,
            TreeId = treeId,

            Author = GetNextLine(bufferSpan),
            AuthorEmail = GetNextLine(bufferSpan),
            AuthorUnixTime = authorUnixTime,
            Committer = GetNextLine(bufferSpan),
            CommitterEmail = GetNextLine(bufferSpan),
            CommitUnixTime = commitUnixTime
        };

        // Body is occasionally big, like linux repo has 35K bytes, the buffer is over 100K
        // Use a backing buffer on the heap
        int maxChars = _logOutputEncoding.GetMaxByteCount(buffer.Slice(offset).Length);
        EnsureDecodeBufferSize(maxChars);

        int decodedLength = _logOutputEncoding.GetChars(bufferSpan.Slice(offset), _decodeBuffer);
        Span<char> decoded = _decodeBuffer.AsSpan(0, decodedLength).TrimEnd();

        // reflogSelector are only used when listing stashes
        if (_hasReflogSelector)
        {
            int lineLength = decoded.IndexOf('\n');
            if (lineLength == -1)
            {
                ParseAssert($"Log parse error, parent no reflogselector for {objectId}");
                revision = default;
                return false;
            }

            revision.ReflogSelector = lineLength > 0 ? decoded.Slice(0, lineLength).ToString() : null;
            decoded = decoded.Slice(lineLength + 1);
        }

        // Keep a full multi-line message body within the last six months (by default).
        // Note also that if body and subject are identical (single line), the body never need to be stored
        bool keepBody = commitUnixTime >= _oldestBody;

        // Subject can also be defined as the contents before empty line (%s for --pretty),
        // this uses the alternative definition of first line in body.
        int firstLineEnd = decoded.IndexOfAny(Delimiters.LineAndVerticalFeed);
        if (firstLineEnd < 0)
        {
            revision.Subject = decoded.ToString();
            revision.HasMultiLineMessage = false;
        }
        else
        {
            revision.Subject = decoded[..firstLineEnd].TrimEnd().ToString();
            Split(decoded, out ReadOnlySpan<char> body, out ReadOnlySpan<char> notes);
            revision.HasMultiLineMessage = revision.Subject.Length < body.Length;

            if (keepBody)
            {
                // Handle '\v' (Shift-Enter) as '\n' for users that by habit avoid Enter to 'send'
                int currentOffset = firstLineEnd;
                int verticalFeedIndex;
                while ((verticalFeedIndex = decoded.Slice(currentOffset).IndexOf('\v')) >= 0)
                {
                    currentOffset += verticalFeedIndex;
                    decoded[currentOffset] = '\n';
                    currentOffset++;
                }

                if (revision.HasMultiLineMessage)
                {
                    revision.Body = body.ToString();
                }

                if (_hasNotes)
                {
                    revision.Notes = notes.ToString();
                }
            }
            else if (_hasNotes && notes.Length == 0)
            {
                revision.Notes = "";
            }
        }

#if DEBUG
        if (revision.Author is null || revision.AuthorEmail is null || revision.Committer is null || revision.CommitterEmail is null || revision.Subject is null || (keepBody && revision.HasMultiLineMessage && revision.Body is null) || (keepBody && _hasNotes && revision.Notes is null))
        {
            ParseAssert($"Log parse error, decoded fields ({revision.Subject}::{revision.Body}) for {objectId}");
            revision = default;
            return false;
        }
#endif

        #endregion

        return true;

        // Authors etc are limited, use a per-instance string pool to deduplicate
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        string? GetNextLine(in ReadOnlySpan<byte> s)
        {
            if (offset >= s.Length)
            {
                return null;
            }

            int lineLength = s.Slice(offset).IndexOf((byte)'\n');
            if (lineLength == -1)
            {
                // A line must be terminated
                return null;
            }

            ReadOnlySpan<byte> r = s.Slice(offset, lineLength);
            offset += lineLength + 1;

            int maxCharCount = _logOutputEncoding.GetMaxCharCount(r.Length);
            EnsureDecodeBufferSize(maxCharCount);

            int charCount = _logOutputEncoding.GetChars(r, _decodeBuffer);
            ReadOnlySpan<char> decoded = _decodeBuffer.AsSpan(0, charCount);

            if (_stringPool.TryGetValue(decoded, out string? existing))
            {
                return existing;
            }

            string newStr = new(decoded);
            _stringPool.Add(newStr);
            return newStr;
        }

        void ParseAssert(string message)
        {
            _noOfParseError++;
            DebugHelpers.Assert(!Debugger.IsAttached || _noOfParseError > 1, message);
            Trace.WriteLineIf(_noOfParseError < 10, message);
        }

        void Split(ReadOnlySpan<char> decoded, out ReadOnlySpan<char> body, out ReadOnlySpan<char> notes)
        {
            if (_hasNotes && decoded.LastIndexOf(NotesMarkerWithoutTrailingLF, StringComparison.Ordinal) is int splitPos and >= 0)
            {
                body = decoded[..splitPos].TrimEnd();
                splitPos += NotesMarkerWithoutTrailingLF.Length + /*LF*/ 1;
                notes = decoded.Slice(Math.Min(splitPos, decoded.Length));
                return;
            }

            body = decoded;
            notes = [];
        }
    }

    internal TestAccessor GetTestAccessor()
        => new(this);

    private static ReadOnlyMemory<byte> GetFirstLogRecord(Stream standardOutput)
    {
        ReadOnlyMemory<byte> firstRecord = ReadOnlyMemory<byte>.Empty;
        bool isFirst = true;
        foreach (ReadOnlyMemory<byte> record in standardOutput.SplitLogOutput())
        {
            // Copy: SplitLogOutput reuses its buffer, so yielded memory may be overwritten by later reads
            if (isFirst)
            {
                firstRecord = record.ToArray();
                isFirst = false;
            }
            else
            {
                string trailingOutput = GitModule.LosslessEncoding.GetString(record.ToArray());
                if (!string.IsNullOrWhiteSpace(trailingOutput))
                {
                    Trace.WriteLine($"Ignoring unexpected trailing git log output: {trailingOutput}");
                }
            }
        }

        return firstRecord;
    }

    private void EnsureDecodeBufferSize(int requiredLength)
    {
        if (requiredLength <= _decodeBuffer.Length)
        {
            return;
        }

        int newSize = _decodeBuffer.Length;
        while (newSize < requiredLength)
        {
            newSize *= 2;
        }

        _decodeBuffer = new char[newSize];
    }

    internal readonly struct TestAccessor
    {
        private readonly RevisionReader _revisionReader;

        internal TestAccessor(RevisionReader revisionReader)
        {
            _revisionReader = revisionReader;
        }

        internal static RevisionReader RevisionReader(IGitModule module, Encoding logOutputEncoding, long sixMonths)
        {
            RevisionReader reader = new(module, logOutputEncoding, sixMonths);
            return reader;
        }

        internal void SetParserAttributes(bool hasReflogSelector, bool hasNotes)
        {
            _revisionReader._hasReflogSelector = hasReflogSelector;
            _revisionReader._hasNotes = hasNotes;
        }

        internal ArgumentBuilder BuildArguments(string revisionFilter, string pathFilter) =>
            _revisionReader.BuildArguments(revisionFilter, pathFilter, hasNotes: false);

        internal bool TryParseRevision(ReadOnlyMemory<byte> chunk, [NotNullWhen(returnValue: true)] out GitRevision? revision) =>
            _revisionReader.TryParseRevision(chunk, out revision);

        internal static ReadOnlyMemory<byte> ReadFirstLogRecord(Stream standardOutput) =>
            GetFirstLogRecord(standardOutput);

        internal int NoOfParseError
        {
            get { return _revisionReader._noOfParseError; }
            set { _revisionReader._noOfParseError = value; }
        }
    }
}
