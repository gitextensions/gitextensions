using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CommonTestUtils;
using GitCommands;
using GitCommands.Git;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitUIPluginInterfaces;

namespace GitCommandsTests;
public sealed class RevisionReaderTests
{
    private readonly Encoding _logOutputEncoding = Encoding.UTF8;
    private readonly long _sixMonths = new DateTimeOffset(new DateTime(2021, 01, 01)).ToUnixTimeSeconds();

    [SetUp]
    public void Setup()
    {
    }

    [Test]
    public void BuildArguments_should_be_NUL_terminated()
    {
        RevisionReader reader = RevisionReader.TestAccessor.RevisionReader(new GitModule(new GitExecutorProvider(new GitDirectoryResolver()), ""), _logOutputEncoding, _sixMonths);
        ArgumentBuilder args = reader.GetTestAccessor().BuildArguments("", "");

        args.ToString().Should().Contain(" log -z ");
    }

    [Test]
    public void GetFirstLogRecord_should_return_first_record()
    {
        using MemoryStream stream = new(Encoding.UTF8.GetBytes("record\0"));

        ReadOnlyMemory<byte> record = RevisionReader.TestAccessor.ReadFirstLogRecord(stream);

        Encoding.UTF8.GetString(record.ToArray()).Should().Be("record");
    }

    [Test]
    public void GetFirstLogRecord_should_ignore_trailing_records()
    {
        using MemoryStream stream = new(Encoding.UTF8.GetBytes("record\0\0extra\0"));

        ReadOnlyMemory<byte> record = RevisionReader.TestAccessor.ReadFirstLogRecord(stream);

        Encoding.UTF8.GetString(record.ToArray()).Should().Be("record");
    }

    [Test]
    public void GetLog_shall_add_Autostash()
    {
        const string autostashLabel = nameof(autostashLabel);
        List<GitRevision> allRevisions = [];

        ObjectId autostashId = ObjectId.Random();
        using ReferenceRepository repo = new(createCommit: true);
        string commitHash = repo.CommitHash ?? throw new ArgumentNullException(nameof(repo.CommitHash));
        string rebaseMergeDir = Path.Combine(repo.Module.WorkingDirGitDir, "rebase-merge");
        string autostashFilename = Path.Combine(rebaseMergeDir, "autostash");
        Directory.CreateDirectory(rebaseMergeDir);
        File.WriteAllText(autostashFilename, autostashId.ToString());
        File.WriteAllText(Path.Combine(rebaseMergeDir, "orig-head"), commitHash);
        long unixTime = DateTimeUtils.ToUnixTime(File.GetLastWriteTime(autostashFilename));

        RevisionReader reader = RevisionReader.TestAccessor.RevisionReader(repo.Module, _logOutputEncoding, _sixMonths);
        Subject<IReadOnlyList<GitRevision>> observeRevisions = new();
        IDisposable revisionSubscription = observeRevisions.Subscribe(OnNextRevisions);
        reader.GetLog(observeRevisions, revisionFilter: "", pathFilter: "", hasNotes: false, autostashLabel, cancellationToken: default);

        allRevisions.Count.Should().Be(2);
        GitRevision autostash = allRevisions[0];
        GitRevision head = allRevisions[1];

        autostash.IsArtificial.Should().BeFalse();
        autostash.IsAutostash.Should().BeTrue();
        autostash.IsStash.Should().BeFalse();
        autostash.ObjectId.Should().Be(autostashId);
        autostash.ParentIds.Should().BeEquivalentTo([head.ObjectId]);
        autostash.Subject.Should().Be(autostashLabel);
        autostash.AuthorUnixTime.Should().Be(unixTime);
        autostash.CommitUnixTime.Should().Be(unixTime);
        autostash.Author.Should().BeNull();
        autostash.AuthorEmail.Should().BeNull();
        autostash.Committer.Should().BeNull();
        autostash.CommitterEmail.Should().BeNull();

        head.ObjectId.ToString().Should().Be(commitHash);
        head.IsArtificial.Should().BeFalse();
        head.IsAutostash.Should().BeFalse();
        head.IsStash.Should().BeFalse();

        CommitData commitData = new CommitDataManager(new PinnedGitModuleProvider(repo.Module)).CreateFromRevision(autostash, children: [head.ObjectId]);
        commitData.Author.Should().BeNull();
        commitData.Committer.Should().BeNull();
        commitData.ObjectId.Should().Be(autostashId);
        commitData.Body.Should().Be(autostashLabel);

        return;

        void OnNextRevisions(IReadOnlyList<GitRevision> revisions)
        {
            allRevisions.AddRange(revisions);
        }
    }

    [Test]
    public void GetRevision_should_return_null_if_objectid_does_not_exist()
    {
        RevisionReader reader = RevisionReader.TestAccessor.RevisionReader(new GitModule(new GitExecutorProvider(new GitDirectoryResolver()), ""), _logOutputEncoding, _sixMonths);
        GitRevision? revision = reader.GetRevision(ObjectId.Random().ToString(), hasNotes: false, throwOnError: false, cancellationToken: default);

        revision.Should().BeNull();
    }

    [Test]
    public void GetRevision_should_return_null_if_revision_does_not_exist()
    {
        RevisionReader reader = RevisionReader.TestAccessor.RevisionReader(new GitModule(new GitExecutorProvider(new GitDirectoryResolver()), ""), _logOutputEncoding, _sixMonths);
        GitRevision? revision = reader.GetRevision("non/existing/ref", hasNotes: false, throwOnError: false, cancellationToken: default);

        revision.Should().BeNull();
    }

    [Test]
    public void GetRevision_should_throw_if_revision_is_artificial()
    {
        RevisionReader reader = RevisionReader.TestAccessor.RevisionReader(new GitModule(new GitExecutorProvider(new GitDirectoryResolver()), ""), _logOutputEncoding, _sixMonths);
        ((Action)(() =>
            reader.GetRevision(GitRevision.WorkTreeGuid, hasNotes: false, throwOnError: true, cancellationToken: default))).Should().Throw<InvalidOperationException>();
    }

    [Test]
    public void TryParseRevisionshould_return_false_if_argument_is_invalid()
    {
        ArraySegment<byte> chunk = null!;
        RevisionReader reader = RevisionReader.TestAccessor.RevisionReader(new GitModule(new GitExecutorProvider(new GitDirectoryResolver()), ""), _logOutputEncoding, _sixMonths);

        // Set to a high value so Debug.Assert do not raise exceptions
        reader.GetTestAccessor().NoOfParseError = 100;
        bool res = reader.GetTestAccessor().TryParseRevision(chunk, out _);
        res.Should().BeFalse();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]

    // Avoid launching the difftool at differences
    // APPVEYOR should be detected automatically, this forces the setting (also in local tests)
    // The popup will hang the tests without failure information
    [Test]
    [TestCase("bad_parentid", false)]
    [TestCase("bad_parentid_length", false)]
    [TestCase("bad_sha", false)]
    [TestCase("empty", false)]
    [TestCase("illegal_timestamp", false)]
    [TestCase("multi_pathfilter", true)]
    [TestCase("no_subject", true)]
    [TestCase("normal", true)]
    [TestCase("short_sha", false)]
    [TestCase("simple_pathfilter", true)]
    [TestCase("subject_no_body", true)]
    [TestCase("empty_commit", true)]
    [TestCase("vertical_tab", true)]
    [TestCase("reflogselector", true, true, false)]
    [TestCase("reflogselector_empty", true, true)]
    [TestCase("notes_data", true, false, true, true)]
    [TestCase("notes_empty", true, false, true, true)]
    [TestCase("subject_starts_with_newline", true)]
    public async Task TryParseRevision_test(string testName, bool expectedReturn, bool hasReflogSelector = false, bool hasEmptyReflogSelector = true, bool hasNotes = false)
    {
        string path = Path.Combine(TestContext.CurrentContext.TestDirectory, "TestData/RevisionReader", testName + ".bin");
        ArraySegment<byte> chunk = File.ReadAllBytes(path);
        RevisionReader reader = RevisionReader.TestAccessor.RevisionReader(new GitModule(new GitExecutorProvider(new GitDirectoryResolver()), ""), _logOutputEncoding, _sixMonths);
        reader.GetTestAccessor().SetParserAttributes(hasReflogSelector, hasNotes);

        // Set to a high value so Debug.Assert do not raise exceptions
        reader.GetTestAccessor().NoOfParseError = 100;
        reader.GetTestAccessor().TryParseRevision(chunk, out GitRevision? rev)
            .Should().Be(expectedReturn);

        if (!expectedReturn)
        {
            return;
        }

        // No LocalTime for the time stamps
        JsonSerializerOptions timeZoneOptions = new()
        {
            Converters =
            {
                new UtcDateTimeJsonConverter(),
                new EncodingJsonConverter(),
            },
            ReferenceHandler = ReferenceHandler.IgnoreCycles,
        };

        if (hasEmptyReflogSelector)
        {
            rev!.ReflogSelector.Should().BeNull();
        }
        else
        {
            rev!.ReflogSelector.Should().NotBeNull();
        }

        await Verifier.VerifyJson(JsonSerializer.Serialize(rev, timeZoneOptions))
            .UseParameters(testName);
    }

    /// <summary>
    ///  Serializes <see cref="DateTime"/> values as UTC to keep snapshot output stable across time zones.
    /// </summary>
    private sealed class UtcDateTimeJsonConverter : JsonConverter<DateTime>
    {
        public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => reader.GetDateTime();

        public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options)
            => writer.WriteStringValue(DateTime.SpecifyKind(value, DateTimeKind.Utc));
    }

    // STJ cannot serialize Encoding (contains ReadOnlySpan<byte> Preamble). Serialize as name string.
    private sealed class EncodingJsonConverter : JsonConverter<Encoding>
    {
        public override Encoding Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => Encoding.GetEncoding(reader.GetString()!);

        public override void Write(Utf8JsonWriter writer, Encoding value, JsonSerializerOptions options)
            => writer.WriteStringValue(value.WebName);
    }
}
