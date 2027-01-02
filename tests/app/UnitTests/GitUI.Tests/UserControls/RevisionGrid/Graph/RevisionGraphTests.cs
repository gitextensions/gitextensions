using System.Runtime.CompilerServices;
using GitCommands;
using GitExtensions.Extensibility.Git;
using GitUI.UserControls.RevisionGrid;
using GitUI.UserControls.RevisionGrid.Columns;
using GitUI.UserControls.RevisionGrid.Graph;
using GitUI.UserControls.RevisionGrid.Graph.Rendering;
using GitUIPluginInterfaces;
using NSubstitute;

namespace GitUITests.UserControls.RevisionGrid;

[Apartment(ApartmentState.STA)]
public class RevisionGraphTests
{
    private RevisionGraph _revisionGraph = null!;

    [SetUp]
    public void Setup()
    {
        AppSettings.MergeGraphLanesHavingCommonParent.Value = false;
        AppSettings.StraightenGraphDiagonals.Value = false;
        AppSettings.ReservedLanesBranchNames.Value = "main[^/]*|master[^/]*;dev[^/]*";
    }

    private void Setup(bool mergeGraphLanesHavingCommonParent, bool finishLoading = false, IEnumerable<GitRevision>? revisions = null)
    {
        AppSettings.MergeGraphLanesHavingCommonParent.Value = mergeGraphLanesHavingCommonParent;

        _revisionGraph = new RevisionGraph();

        foreach (GitRevision revision in revisions ?? Revisions)
        {
            // Mark the first revision as the current checkout
            if (_revisionGraph.Count == 0)
            {
                _revisionGraph.HeadId = revision.ObjectId;
            }

            _revisionGraph.Add(revision);
        }

        if (finishLoading)
        {
            _revisionGraph.LoadingCompleted();
            int lastRowIndex = _revisionGraph.Count - 1;
            _revisionGraph.CacheTo(lastRowIndex, lastRowIndex);
        }
    }

    [Test]
    public void ShouldBeAbleToCacheGraphTo([Values] bool mergeGraphLanesHavingCommonParent)
    {
        Setup(mergeGraphLanesHavingCommonParent);

        _revisionGraph.GetCachedCount().Should().Be(0);
        _revisionGraph.CacheTo(4, 2);
        _revisionGraph.GetCachedCount().Should().Be(mergeGraphLanesHavingCommonParent ? 3 : 0);
        _revisionGraph.CacheTo(4, 4);
        _revisionGraph.GetCachedCount().Should().Be(mergeGraphLanesHavingCommonParent ? 5 : 0);
        _revisionGraph.CacheTo(400, 400);
        _revisionGraph.GetCachedCount().Should().Be(mergeGraphLanesHavingCommonParent ? 6 : 0);
        _revisionGraph.LoadingCompleted();
        _revisionGraph.GetCachedCount().Should().Be(mergeGraphLanesHavingCommonParent ? 6 : 0);
        _revisionGraph.CacheTo(400, 400);
        _revisionGraph.GetCachedCount().Should().Be(6 + LookAhead);
    }

    [Test]
    public void ShouldBeAbleToClear([Values] bool mergeGraphLanesHavingCommonParent)
    {
        Setup(mergeGraphLanesHavingCommonParent);

        _revisionGraph.Count.Should().Be(6 + LookAhead);
        _revisionGraph.Clear();
        _revisionGraph.Count.Should().Be(0);
    }

    [Test]
    public void ShouldBeAbleToHighlightBranch([Values] bool mergeGraphLanesHavingCommonParent)
    {
        Setup(mergeGraphLanesHavingCommonParent);

        _revisionGraph.CacheTo(_revisionGraph.Count, _revisionGraph.Count);
        _revisionGraph.GetNodeForRow(0)!.IsRelative.Should().BeTrue();
        _revisionGraph.GetNodeForRow(1)!.IsRelative.Should().BeTrue();
        _revisionGraph.GetNodeForRow(4)!.IsRelative.Should().BeTrue();
        _revisionGraph.HighlightBranch(_revisionGraph.GetNodeForRow(1)!.Objectid);
        _revisionGraph.GetNodeForRow(0)!.IsRelative.Should().BeFalse();
        _revisionGraph.GetNodeForRow(1)!.IsRelative.Should().BeTrue();
        _revisionGraph.GetNodeForRow(4)!.IsRelative.Should().BeTrue();
    }

    [Test]
    public void ShouldBeAbleToGetLaneCount([Values] bool mergeGraphLanesHavingCommonParent)
    {
        Setup(mergeGraphLanesHavingCommonParent);

        if (!mergeGraphLanesHavingCommonParent)
        {
            _revisionGraph.LoadingCompleted();
        }

        _revisionGraph.CacheTo(_revisionGraph.Count, _revisionGraph.Count);
        _revisionGraph.GetSegmentsForRow(0)!.GetLaneCount().Should().Be(1);
        _revisionGraph.GetSegmentsForRow(1)!.GetLaneCount().Should().Be(1);
        _revisionGraph.GetSegmentsForRow(2)!.GetLaneCount().Should().Be(2);
        _revisionGraph.GetSegmentsForRow(3)!.GetLaneCount().Should().Be(2);
        _revisionGraph.GetSegmentsForRow(4)!.GetLaneCount().Should().Be(1);
        _revisionGraph.GetSegmentsForRow(5)!.GetLaneCount().Should().Be(1);
    }

    [Test]
    public void ShouldReorderInTopoOrder([Values] bool mergeGraphLanesHavingCommonParent)
    {
        Setup(mergeGraphLanesHavingCommonParent);

        _revisionGraph.CacheTo(_revisionGraph.Count, _revisionGraph.Count);
        _revisionGraph.GetTestAccessor().ValidateTopoOrder().Should().BeTrue();

        GitRevision commit1 = new(ObjectId.Random());

        GitRevision commit2 = new(ObjectId.Random());
        commit1.ParentIds = new ObjectId[] { commit2.ObjectId };
        commit2.ParentIds = new ObjectId[] { _revisionGraph.GetNodeForRow(4)!.Objectid };

        _revisionGraph.Add(commit2); // This commit is now dangling

        _revisionGraph.CacheTo(_revisionGraph.Count, _revisionGraph.Count);
        _revisionGraph.GetTestAccessor().ValidateTopoOrder().Should().BeTrue();

        _revisionGraph.Add(commit1); // Add the connecting commit

        _revisionGraph.CacheTo(_revisionGraph.Count, _revisionGraph.Count);
        _revisionGraph.GetTestAccessor().ValidateTopoOrder().Should().BeTrue();

        // Add a new head
        GitRevision newHead = new(ObjectId.Random())
        {
            ParentIds = new ObjectId[] { _revisionGraph.GetNodeForRow(0)!.Objectid }
        };
        _revisionGraph.Add(newHead); // Add commit that has the current top node as parent.

        _revisionGraph.CacheTo(_revisionGraph.Count, _revisionGraph.Count); // Call to cache fix the order
        _revisionGraph.GetTestAccessor().ValidateTopoOrder().Should().BeTrue();
    }

    [Test]
    public async Task Add_should_reorder_out_of_order_parent_within_timeout()
    {
        /* A chain of merges, loaded in topo order, newest first:
         *
         *   m0 ---------.
         *   |           b0 -- r0
         *   m1 <-------´
         *   |  ...
         *   mN
         *
         * Every mainline merge m(i) reaches m(i+1) both directly and via the branch commit b(i),
         * which merges the unrelated root r(i).
         * A new head which has m0 as parent requires the scores of all existing revisions to be raised.
         * If the direct path is followed first, the remainder of the chain is traversed again
         * for every merge, i.e. O(N^2) instead of O(N).
         */
        const int mergeCount = 50_000;

        List<GitRevision> mainline = [.. Enumerable.Range(0, mergeCount + 1).Select(_ => new GitRevision(ObjectId.Random()) { ParentIds = [] })];
        List<GitRevision> revisions = [];
        List<GitRevision> roots = [];
        for (int i = 0; i < mergeCount; ++i)
        {
            GitRevision root = new(ObjectId.Random()) { ParentIds = [] };
            GitRevision branchCommit = new(ObjectId.Random()) { ParentIds = [mainline[i + 1].ObjectId, root.ObjectId] };
            mainline[i].ParentIds = [branchCommit.ObjectId, mainline[i + 1].ObjectId];
            revisions.Add(mainline[i]);
            revisions.Add(branchCommit);
            roots.Add(root);
        }

        revisions.Add(mainline[mergeCount]);
        revisions.AddRange(roots);

        RevisionGraph revisionGraph = new();
        foreach (GitRevision revision in revisions)
        {
            revisionGraph.Add(revision);
        }

        GitRevision newHead = new(ObjectId.Random()) { ParentIds = [mainline[0].ObjectId] };

        await Task.Run(() => revisionGraph.Add(newHead)).WaitAsync(TimeSpan.FromSeconds(10));

        revisionGraph.GetTestAccessor().ValidateTopoOrder().Should().BeTrue();
    }

    [Test] // https://github.com/gitextensions/gitextensions/issues/6193
    public void CacheEmptyGraph([Values] bool mergeGraphLanesHavingCommonParent)
    {
        Setup(mergeGraphLanesHavingCommonParent);

        _revisionGraph.Clear();
        _revisionGraph.CacheTo(100, 100);
        _revisionGraph.CacheTo(100, 100);
    }

    [Test] // https://github.com/gitextensions/gitextensions/issues/6210
    public async Task DetachedSingleRevision([Values] bool mergeGraphLanesHavingCommonParent)
    {
        Setup(mergeGraphLanesHavingCommonParent);

        _revisionGraph.Clear();

        /* Visualization of commit graph:
         *     Commit1
         *        |
         *        |       Commit2 (detached)
         *        |
         *     Commit3
         */

        GitRevision commit1 = new(ObjectId.Random());

        GitRevision commit2 = new(ObjectId.Random());

        GitRevision commit3 = new(ObjectId.Random());
        commit1.ParentIds = new ObjectId[] { commit3.ObjectId };

        _revisionGraph.Add(commit1);
        _revisionGraph.Add(commit2);
        _revisionGraph.Add(commit3);
        _revisionGraph.LoadingCompleted();

        _revisionGraph.CacheTo(_revisionGraph.Count, _revisionGraph.Count);

        _revisionGraph.GetSegmentsForRow(1)!.GetCurrentRevisionLane().Should().Be(1);

        await VerifyGraphLayoutAsync(_revisionGraph);
    }

    [Test]
    public async Task SegmentsAreStraightened([Values] bool mergeGraphLanesHavingCommonParent)
    {
        AppSettings.MergeGraphLanesHavingCommonParent.Value = mergeGraphLanesHavingCommonParent;

        await VerifyGraphLayoutAsync(" 1  2:1  3:1  4:1,3  5:4  6:5  7:5,6  8:7,2 ");
    }

    [Test]
    public async Task SegmentsWithCommitsAreStraightened([Values] bool mergeGraphLanesHavingCommonParent)
    {
        AppSettings.MergeGraphLanesHavingCommonParent.Value = mergeGraphLanesHavingCommonParent;

        await VerifyGraphLayoutAsync(" 1  2:1  3:1  4:1,3  5:2  6:5  7:4  8:4,7  9:8,6 ");
    }

    [Test]
    public async Task SegmentsWithOutgoingSecondaryMergesAreNotStraightened([Values] bool mergeGraphLanesHavingCommonParent)
    {
        AppSettings.MergeGraphLanesHavingCommonParent.Value = mergeGraphLanesHavingCommonParent;

        await VerifyGraphLayoutAsync(" 1  2:1  3:1  4:1,3  5:2  6:4,5  7:6  8:6,7  9:8,5 ");
    }

    [Test]
    public async Task SegmentsWithIncomingMergesAreStraightened([Values] bool mergeGraphLanesHavingCommonParent)
    {
        AppSettings.MergeGraphLanesHavingCommonParent.Value = mergeGraphLanesHavingCommonParent;

        await VerifyGraphLayoutAsync(" 1  2:1  3:1  4:1,3  5:2,4  6:4  7:4,6  8:7,5 ");
    }

    [Test]
    public async Task SegmentsAreStraightenedAlthoughThisCausesWidthIncrease([Values] bool mergeGraphLanesHavingCommonParent)
    {
        AppSettings.MergeGraphLanesHavingCommonParent.Value = mergeGraphLanesHavingCommonParent;

        await VerifyGraphLayoutAsync(" 1  2:1  3:1  4:1  5:1,4  6:2  7:2,6  8:5  9:5,8,3,7 ");
    }

    [Test]
    public async Task SegmentsAreStraightened_WithFixedLanes([Values] bool mergeGraphLanesHavingCommonParent)
    {
        AppSettings.MergeGraphLanesHavingCommonParent.Value = mergeGraphLanesHavingCommonParent;

        AppSettings.ReservedLanesBranchNames.Value = "A;B;C;D";
        await VerifyGraphLayoutAsync(" 1  2:1  3:1,2  4:1:D  5:3 6:5:B 7:5:A 8:1:C ");
    }

    [Test]
    public async Task SegmentsWithOutgoingPrimaryMergesAreStraightened([Values] bool mergeGraphLanesHavingCommonParent)
    {
        AppSettings.MergeGraphLanesHavingCommonParent.Value = mergeGraphLanesHavingCommonParent;

        await VerifyGraphLayoutAsync(" 1  2:1  3:1  6:1  7:1,6  8:3,2  9:7  10:7,9,8 ");
    }

    [Test]
    public async Task SegmentsAreNotStraightenedIfThisCausesAShiftForPrimarySegment([Values] bool mergeGraphLanesHavingCommonParent)
    {
        AppSettings.MergeGraphLanesHavingCommonParent.Value = mergeGraphLanesHavingCommonParent;

        // Two segments cross at the 'X'. The one going '/' could be straightened,
        // but then it would shift the parent node causing an unwanted gap.
        await VerifyGraphLayoutAsync(" 1  a:1  b:1  2:1  3:1  4:1  5:4,1  6:3  7:5,6  8:7,2,6  c:8  d:8  e:8  9:8,e,d,c,b,a ");
    }

    [Test]
    public async Task MainGetsTheLeftmostLane()
    {
        await VerifyGraphLayoutAsync(" 1  m:1:main  3:1  4:3 ");
    }

    [Test]
    public async Task MainGetsTheLeftmostLane2()
    {
        await VerifyGraphLayoutAsync(" 1  m:1:main 3:1 4:3 5:m 6:m 7:m");
    }

    [Test]
    public async Task MainGetsTheLeftmostLane3([Values] bool mergeGraphLanesHavingCommonParent, [Values] bool straightenGraphDiagonals)
    {
        AppSettings.MergeGraphLanesHavingCommonParent.Value = mergeGraphLanesHavingCommonParent;
        AppSettings.StraightenGraphDiagonals.Value = straightenGraphDiagonals;

        await VerifyGraphLayoutAsync(" 1 2:1 b:1 c:2 m:1,b:main _i:m _w:_i 4:c,m 5:4");
    }

    [Test]
    public async Task MainGetsTheLeftmostLane4([Values] bool mergeGraphLanesHavingCommonParent, [Values] bool straightenGraphDiagonals)
    {
        AppSettings.MergeGraphLanesHavingCommonParent.Value = mergeGraphLanesHavingCommonParent;
        AppSettings.StraightenGraphDiagonals.Value = straightenGraphDiagonals;

        await VerifyGraphLayoutAsync(" 1 2:1 b:1 c:2 m:b:main _i:m _w:_i 4:c,m 5:4");
    }

    [Test]
    public async Task MainGetsTheLeftmostLane_ArtificialCommitsInsertedAfterCaching([Values] bool mergeGraphLanesHavingCommonParent,
        [Values(null, "4", "m")] string? headParent)
    {
        AppSettings.MergeGraphLanesHavingCommonParent.Value = mergeGraphLanesHavingCommonParent;

        // Insert() is used when HEAD is not in the graph (e.g. filtered history), like RevisionGridControl does
        // after the last revision has been added, before loading is completed.
        // The worktree and index rows are inserted before the parent of HEAD if it is in the graph, otherwise first.
        // This shifts the row index of the main tip.
        await VerifyGraphLayoutAsync(" 1 2:1 m:1:main 3:2 4:3 ", onLoadingProgress: (graph, commitCount, loadingCompleted) =>
        {
            if (!loadingCompleted && graph.Count == commitCount)
            {
                ObjectId headId = ObjectId.Random();
                graph.HeadId = headId;
                GitRevision indexRev = new(ObjectId.IndexId) { Subject = "_i", ParentIds = [headId] };
                GitRevision workTreeRev = new(ObjectId.WorkTreeId) { Subject = "_w", ParentIds = [ObjectId.IndexId] };
                graph.Insert(workTreeRev, indexRev, headParent is null ? [] : [GetObjectId(graph, headParent)]);
            }
        });
    }

    [Test]
    public async Task MainGetsTheLeftmostLane_ParentAddedBeforeChild([Values] bool mergeGraphLanesHavingCommonParent)
    {
        AppSettings.MergeGraphLanesHavingCommonParent.Value = mergeGraphLanesHavingCommonParent;

        // p and m are added (in that order), then c is added after its parent p.
        // This moves p below c and shifts the row index of the main tip m.
        await VerifyGraphLayoutAsync(" m::main p ", onLoadingProgress: (graph, commitCount, loadingCompleted) =>
        {
            if (!loadingCompleted && graph.Count == commitCount)
            {
                graph.Add(new GitRevision(ObjectId.Random()) { Subject = "c", ParentIds = [GetObjectId(graph, "p")] });
            }
        });
    }

    [Test]
    public void Add_should_invalidate_the_graph_only_for_the_first_ref_of_a_reserved_lane()
    {
        // No reordering look-ahead, so that rows can be cached up to the last added revision
        AppSettings.MergeGraphLanesHavingCommonParent.Value = true;

        IGitModule module = Substitute.For<IGitModule>();
        ObjectId[] ids = [.. Enumerable.Range(0, 4).Select(_ => ObjectId.Random())];
        RevisionGraph graph = new();

        AddRevision(0, "main");
        CacheAll();

        // Another ref for the main lane, below its first node: the reserved lanes are not changed
        AddRevision(1, "main-old").Should().BeFalse();
        graph.GetSegmentsForRow(0).Should().NotBeNull();
        CacheAll();

        // The first ref for the dev lane: the reserved lanes are changed
        AddRevision(2, "dev").Should().BeTrue();
        graph.GetSegmentsForRow(0).Should().BeNull();
        CacheAll();

        // No reserved lane ref
        AddRevision(3, "feature").Should().BeFalse();
        graph.GetSegmentsForRow(0).Should().NotBeNull();

        bool AddRevision(int index, string branchName)
        {
            GitRevision revision = new(ids[index])
            {
                Subject = $"{index}",
                ParentIds = index + 1 < ids.Length ? [ids[index + 1]] : [],
                Refs = [new GitRef(module, ids[index], $"{GitRefName.RefsHeadsPrefix}{branchName}", remote: "")]
            };
            return graph.Add(revision);
        }

        void CacheAll()
        {
            graph.CacheTo(graph.Count - 1, graph.Count - 1);
            graph.GetSegmentsForRow(graph.Count - 1).Should().NotBeNull();
        }
    }

    [Test]
    public async Task MainGetsTheLeftmostLane_AddedConcurrentlyWithCacheTo([Values] bool mergeGraphLanesHavingCommonParent)
    {
        AppSettings.MergeGraphLanesHavingCommonParent.Value = mergeGraphLanesHavingCommonParent;

        // The main tip m is added (by the loading thread) after CacheTo() has fetched the ordered nodes (without m),
        // but before the row cache is built from them. m must get the reserved lane anyway.
        await VerifyGraphLayoutAsync(" 1 2:1 3:2 4:3 ", onLoadingProgress: (graph, commitCount, loadingCompleted) =>
        {
            if (!loadingCompleted && graph.Count == 2)
            {
                graph.GetTestAccessor().CacheTo(graph.Count - 1, graph.Count - 1, afterOrderedNodesCacheAcquired: () =>
                {
                    GitRevision main = new(ObjectId.Random()) { Subject = "m", ParentIds = [] };
                    main.Refs = [new GitRef(Substitute.For<IGitModule>(), main.ObjectId, $"{GitRefName.RefsHeadsPrefix}main", remote: "")];
                    graph.Add(main);
                });
            }
        });
    }

    [Test]
    public void ReservedLanesOfClearedGraphAreNotUsedForNewGraph([Values] bool mergeGraphLanesHavingCommonParent)
    {
        AppSettings.MergeGraphLanesHavingCommonParent.Value = mergeGraphLanesHavingCommonParent;

        RevisionGraph graph = new();
        AddRevisions(graph, ("o1", [], null), ("o2", ["o1"], null), ("o3", ["o2"], "main"));
        graph.LoadingCompleted();

        // The graph is cleared and reloaded (without a reserved lane) while CacheTo() of the old graph is still running.
        // The old CacheTo() then computes the reserved lanes of the old graph.
        graph.GetTestAccessor().CacheTo(graph.Count - 1, graph.Count - 1, afterOrderedNodesCacheAcquired: () =>
        {
            graph.Clear();
            AddRevisions(graph, ("n1", [], null), ("n2", ["n1"], null));
            graph.LoadingCompleted();
        });

        int lastRowIndex = graph.Count - 1;
        graph.CacheTo(lastRowIndex, lastRowIndex);

        graph.GetCachedCount().Should().Be(2);
        for (int rowIndex = 0; rowIndex < graph.Count; ++rowIndex)
        {
            IRevisionGraphRow row = graph.GetSegmentsForRow(rowIndex)!;
            row.Segments.Should().NotContain(segment => segment.IsReservedLanePlaceholder, $"the new graph has no reserved lanes (row {rowIndex})");
            row.GetCurrentRevisionLane().Should().Be(0);
        }

        static void AddRevisions(RevisionGraph graph, params (string Subject, string[] Parents, string? Branch)[] specs)
        {
            // The revisions are added newest first, like in the log
            Dictionary<string, ObjectId> ids = specs.ToDictionary(spec => spec.Subject, _ => ObjectId.Random());
            foreach ((string subject, string[] parents, string? branch) in specs.Reverse())
            {
                ObjectId id = ids[subject];
                GitRevision revision = new(id) { Subject = subject, ParentIds = [.. parents.Select(parent => ids[parent])] };
                if (branch is not null)
                {
                    revision.Refs = [new GitRef(Substitute.For<IGitModule>(), id, $"{GitRefName.RefsHeadsPrefix}{branch}", remote: "")];
                }

                graph.Add(revision);
            }
        }
    }

    [Test]
    public void ReorderBeyondCachedRowsDoesNotGiveReservedLaneTwoOwners([Values] bool mergeGraphLanesHavingCommonParent)
    {
        AppSettings.MergeGraphLanesHavingCommonParent.Value = mergeGraphLanesHavingCommonParent;
        AppSettings.ReservedLanesBranchNames.Value = "A.*";

        Dictionary<string, ObjectId> ids = [];
        RevisionGraph graph = new();
        AddRevisions(graph, cacheBeforeReorder: true);
        RevisionGraph expectedGraph = new();
        AddRevisions(expectedGraph, cacheBeforeReorder: false);

        VerifyGraphConsistency(graph);
        graph.GetSegmentsForRow(0)!.Segments.Single(s => s.IsReservedLanePlaceholder).Parent.GitRevision!.Subject.Should().Be("Y");
        AsciiGraphFor(graph).Should().Equal(AsciiGraphFor(expectedGraph));

        void AddRevisions(RevisionGraph graph, bool cacheBeforeReorder)
        {
            // Log order, newest first. Enough commits on top so that X and Y are not cached by the first CacheTo().
            const int topCount = 100;
            for (int i = 0; i < topCount; ++i)
            {
                Add(graph, $"t{i}", i < topCount - 1 ? [$"t{i + 1}"] : []);
            }

            Add(graph, "X", ["Xp"], "A1");
            Add(graph, "Y", ["Yp"], "A2");
            Add(graph, "Yp", []);
            Add(graph, "Xp", []);
            if (cacheBeforeReorder)
            {
                graph.CacheTo(0, 0);
                graph.GetSegmentsForRow(0)!.Segments.Single(s => s.IsReservedLanePlaceholder).Parent.GitRevision!.Subject.Should().Be("X");
            }

            // R is out of order: Its parent X is moved below it, so Y becomes the first revision for the reserved lane
            Add(graph, "R", ["X"]);
            graph.LoadingCompleted();
            graph.CacheTo(graph.Count - 1, graph.Count - 1);
        }

        void Add(RevisionGraph graph, string subject, string[] parents, string? branch = null)
        {
            GitRevision revision = new(Id(subject)) { Subject = subject, ParentIds = [.. parents.Select(Id)] };
            if (branch is not null)
            {
                revision.Refs = [new GitRef(Substitute.For<IGitModule>(), revision.ObjectId, $"{GitRefName.RefsHeadsPrefix}{branch}", remote: "")];
            }

            graph.Add(revision);
        }

        ObjectId Id(string subject) => ids.TryGetValue(subject, out ObjectId id) ? id : ids[subject] = ObjectId.Random();
    }

    [Test]
    public async Task MainGetsTheLeftmostLane_WithIsolatedNodes()
    {
        await VerifyGraphLayoutAsync(" 1  2::main  3 ");
    }

    [Test]
    public async Task IsolatedNodeInTopRowDoesNotCrash([Values("main;dev", "dev;main")] string reservedLanes)
    {
        AppSettings.ReservedLanesBranchNames.Value = reservedLanes;

        await VerifyGraphLayoutAsync(" 1 2:1 3:2:dev 4:3 5::main ");
    }

    [Test]
    public async Task MainRootStaysInMainLaneAboveUnrelatedDevHistory()
    {
        // main's root is above dev's first node, so the dev lane is still reserved there
        await VerifyGraphLayoutAsync(" d1 d2:d1 d3:d2:dev m1 m2:m1 m3:m2:main ");
    }

    [Test]
    public async Task DevGetsTheSecondLane()
    {
        await VerifyGraphLayoutAsync(" 1  m:1:main d:1:dev 3:1  4:3 ");
    }

    [Test]
    public async Task DevGetsTheSecondLane2()
    {
        await VerifyGraphLayoutAsync(" 1  d:1:dev m:1:main 3:1  4:3 ");
    }

    [Test]
    public async Task DevGetsTheSecondLane3()
    {
        await VerifyGraphLayoutAsync(" 1  m:1:main d:1:dev 3:1 4:3 5:m 6:d 7:m");
    }

    [Test]
    public async Task DevGetsTheSecondLane4([Values] bool mergeGraphLanesHavingCommonParent, [Values] bool straightenGraphDiagonals)
    {
        AppSettings.MergeGraphLanesHavingCommonParent.Value = mergeGraphLanesHavingCommonParent;
        AppSettings.StraightenGraphDiagonals.Value = straightenGraphDiagonals;
        await VerifyGraphLayoutAsync(" 1  m:1:main 2:1 d:1,2:dev 3:d 4:3 5:1");
    }

    [Test]
    public async Task DevGetsTheSecondLane_DespiteDiagonalStraightening([Values] bool mergeCommonParents, [Values] bool straightenGraphDiagonals)
    {
        AppSettings.MergeGraphLanesHavingCommonParent.Value = mergeCommonParents;
        AppSettings.StraightenGraphDiagonals.Value = straightenGraphDiagonals;

        await VerifyGraphLayoutAsync(" 1 2:1:main 3:2:feature 4:2,3:dev 5:4 6:5 ");
    }

    [Test]
    public async Task DevGetsTheSecondLane_DespiteDiagonalStraightening_2([Values] bool mergeCommonParents, [Values] bool straightenGraphDiagonals)
    {
        AppSettings.MergeGraphLanesHavingCommonParent.Value = mergeCommonParents;
        AppSettings.StraightenGraphDiagonals.Value = straightenGraphDiagonals;

        await VerifyGraphLayoutAsync(" 1 2:1 3:1 4:1,2 5:3:dev 6:5:feat 7:4,6:main _w:7 ");
    }

    [Test]
    public async Task DevGetsTheSecondLane_DespiteDiagonalStraightening_3([Values] bool mergeCommonParents, [Values] bool straightenGraphDiagonals)
    {
        AppSettings.MergeGraphLanesHavingCommonParent.Value = mergeCommonParents;
        AppSettings.StraightenGraphDiagonals.Value = straightenGraphDiagonals;

        await VerifyGraphLayoutAsync(" 1 2:1 3:1 4:1,2 5:3:dev 8:4 6:5:feat 7:8,6:main _w:7 ");
    }

    [Test]
    public async Task CGetsTheThirdLane_DespiteDiagonalStraightening([Values] bool mergeGraphLanesHavingCommonParent, [Values] bool straightenGraphDiagonals)
    {
        AppSettings.MergeGraphLanesHavingCommonParent.Value = mergeGraphLanesHavingCommonParent;
        AppSettings.StraightenGraphDiagonals.Value = straightenGraphDiagonals;

        AppSettings.ReservedLanesBranchNames.Value = "A;B;C;D";
        await VerifyGraphLayoutAsync(" 1 2:1 3:2 4:2,3 5:1:C 6:4 7:6 8:6,7 9:8:A 10:1:B 11:1:D ");
    }

    [Test]
    public async Task DevGetsTheFirstLaneIfMainIsMissing()
    {
        await VerifyGraphLayoutAsync(" 1  d:1:dev 3:1  4:3 ");
    }

    [Test]
    public async Task DevAndMainGetSameLaneIfSameNode()
    {
        await VerifyGraphLayoutAsync(" 1  2:1:dev,main 3:1  4:3 ");
    }

    [Test]
    public async Task OnlyBranchesGetReservedLanes()
    {
        AppSettings.ReservedLanesBranchNames.Value = "A.*;B.*;C.*;D.*";
        await VerifyGraphLayoutAsync(" 1::A(local)  2::refs/remotes/origin/B  3::refs/tags/C(tag)  4::refs/stash/D  5::E ");
    }

    [Test]
    public async Task ReservedLaneCanBeReusedBelowFirstOccupation([Values] bool mergeGraphLanesHavingCommonParent, [Values] bool straightenGraphDiagonals)
    {
        AppSettings.MergeGraphLanesHavingCommonParent.Value = mergeGraphLanesHavingCommonParent;
        AppSettings.StraightenGraphDiagonals.Value = straightenGraphDiagonals;

        AppSettings.ReservedLanesBranchNames.Value = "A;B;C;D";
        await VerifyGraphLayoutAsync(" 1 2:1 A:2:A D:A:D 3:2 4:3 b:1 B:b:B 5:b C:5:C 6:4 7:6 ");
    }

    [Test]
    public async Task ReservedLaneCanBeReusedWhenNoLongerNeeded([Values] bool mergeGraphLanesHavingCommonParent, [Values] bool straightenGraphDiagonals)
    {
        AppSettings.MergeGraphLanesHavingCommonParent.Value = mergeGraphLanesHavingCommonParent;
        AppSettings.StraightenGraphDiagonals.Value = straightenGraphDiagonals;

        AppSettings.ReservedLanesBranchNames.Value = "A;B;C;D";
        await VerifyGraphLayoutAsync(" 1 2:1 3:1 4:2 A:3:A D:A:D 5:4 6:1 B:6:B C:6:C 7:5 ");
    }

    [Test]
    public async Task CGetsTheThirdLane_DespiteLaneReuse([Values] bool mergeGraphLanesHavingCommonParent, [Values] bool straightenGraphDiagonals)
    {
        AppSettings.MergeGraphLanesHavingCommonParent.Value = mergeGraphLanesHavingCommonParent;
        AppSettings.StraightenGraphDiagonals.Value = straightenGraphDiagonals;

        AppSettings.ReservedLanesBranchNames.Value = "A;B;C";
        await VerifyGraphLayoutAsync(" 1 2:1:C 3:1:B 4:1:A ");
    }

    [Test]
    public async Task ReservedLaneIsRespected([Values] bool mergeGraphLanesHavingCommonParent, [Values] bool straightenGraphDiagonals)
    {
        AppSettings.MergeGraphLanesHavingCommonParent.Value = mergeGraphLanesHavingCommonParent;
        AppSettings.StraightenGraphDiagonals.Value = straightenGraphDiagonals;

        // Lane C is reserved until bottom of graph and should be empty also after reserved lanes A,B have collapsed to common history
        AppSettings.ReservedLanesBranchNames.Value = "A;B;C;D";
        await VerifyGraphLayoutAsync(" 1 c:1:C  2:1   3:1 4:1,3    5:4 6:4,5   7:2  8:6,7 b:8:B  a:8,b:A  d:a:D ");
    }

    [Test]
    public async Task MergesCanUseReservedLaneBeforeFirstNode_1()
    {
        AppSettings.ReservedLanesBranchNames.Value = "A;B;C";
        await VerifyGraphLayoutAsync(" 1 2:1 3:1 4:1 5:3:B 6:2 7:4 8:6,5:A 9:7:C");
    }

    [Test]
    public async Task MergesCanUseReservedLaneBeforeFirstNode_2([Values] bool mergeGraphLanesHavingCommonParent,
        [Values("A;B;C", "A;C;B", "B;A;C", "B;C;A", "C;A;B", "C;B;A", "A;B", "B;A", "B;C", "C;B", "B")] string reservedLanes)
    {
        AppSettings.MergeGraphLanesHavingCommonParent.Value = mergeGraphLanesHavingCommonParent;
        AppSettings.ReservedLanesBranchNames.Value = reservedLanes;

        // Reserved lane B is merged into A and C.
        // When MergeGraphLanesHavingCommonParent is true, both merges should use B's lane above B.
        // When false, only one may: the one whose destination is most counter-clockwise from B.
        await VerifyGraphLayoutAsync(" 1 2:1 3:1 4:1 5:3:B 6:2 7:4 8:6,5:A 9:7,5:C", title: reservedLanes);
    }

    [Test]
    public async Task MergesCanUseReservedLaneBeforeFirstNode_3(
        [Values("A;B;C", "A;C;B", "B;A;C", "B;C;A", "C;A;B", "C;B;A")] string reservedLanes)
    {
        AppSettings.MergeGraphLanesHavingCommonParent.Value = false;
        AppSettings.ReservedLanesBranchNames.Value = reservedLanes;

        // When A is on the next line above, the merge from B to A does not actually occupy B's lane.
        // So, we can let the merge to C use B's lane.
        await VerifyGraphLayoutAsync(" 1 2:1 3:1 4:1:B 5:2,4:A 6:3,4:C");
    }

    [Test]
    public async Task MergesCanUseReservedLaneBeforeFirstNode_ChildInInheritedLane()
    {
        AppSettings.MergeGraphLanesHavingCommonParent.Value = false;
        AppSettings.ReservedLanesBranchNames.Value = "A;B";

        // B is merged by 6 (A's first node) and by 4 (in A's lane by inheritance along the first parent chain).
        // Both merge destinations are in the lane to the left of B, so the lower one (4) is the most counter-clockwise from B
        // and may use B's lane.
        await VerifyGraphLayoutAsync(" 1 2:1:B 3:1 4:3,2 5:4 6:5,2:A ");
    }

    [Test]
    public async Task MergeFromReservedNodeFollowsCorrectLane([Values] bool mergeGraphLanesHavingCommonParent)
    {
        AppSettings.MergeGraphLanesHavingCommonParent.Value = mergeGraphLanesHavingCommonParent;
        AppSettings.StraightenGraphDiagonals.Value = true;
        AppSettings.ReservedLanesBranchNames.Value = "A;B;C;D";

        await VerifyGraphLayoutAsync(" 1::A 2 3 4:1 5:1 6:4,1 7::D 8:5:C 9:7,6:B ");
    }

    [Test]
    public async Task MergesCanUseReservedLaneBeforeFirstNode_SelectionChangedByLaterRef([Values] bool mergeGraphLanesHavingCommonParent)
    {
        AppSettings.MergeGraphLanesHavingCommonParent.Value = mergeGraphLanesHavingCommonParent;
        AppSettings.ReservedLanesBranchNames.Value = "A;B;C";

        // Reserved lane B is merged into C. Then A, which also merges B, is added above B and C.
        // So B moves from the first to the second lane and the merge from B to A is selected instead.
        // The previous selection must not keep its reserved lane.
        // The older history p0..p54 lets the row cache be built during loading also if graph crossings are reduced (which needs a look-ahead).
        string olderHistory = string.Join(" ", Enumerable.Range(0, 55).Select(i => i == 0 ? "p0" : $"p{i}:p{i - 1}"));
        await VerifyGraphLayoutAsync($" {olderHistory} 1:p54 2:1 3:1 4:1 5:3:B 6:2 7:4 9:7,5:C ", onLoadingProgress: (graph, commitCount, loadingCompleted) =>
        {
            if (!loadingCompleted && graph.Count == commitCount)
            {
                GitRevision a = new(ObjectId.Random()) { Subject = "8", ParentIds = [GetObjectId(graph, "6"), GetObjectId(graph, "5")] };
                a.Refs = [new GitRef(Substitute.For<IGitModule>(), a.ObjectId, $"{GitRefName.RefsHeadsPrefix}A", remote: "")];
                graph.Add(a);
            }
        });
    }

    [Test]
    public async Task ReservedLaneNodeIsNotMovedByJoiningMultiLaneCrossings([Values] bool mergeGraphLanesHavingCommonParent)
    {
        AppSettings.MergeGraphLanesHavingCommonParent.Value = mergeGraphLanesHavingCommonParent;
        AppSettings.StraightenGraphDiagonals.Value = true;
        AppSettings.ReservedLanesBranchNames.Value = "A;B;C";

        // Joining the multi-lane crossings must not move the node c1 out of the reserved lane C.
        // (Moving it made the straightening loop endlessly, too.)
        await VerifyGraphLayoutAsync(" 0 1:0:C 2:1,0 3:0:A 4:3,0:B 8:4 ")
            .WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Test]
    public async Task PlaceholderAfterIncomingSegmentDoesNotMakeTheNextSegmentPrimary([Values] bool mergeGraphLanesHavingCommonParent)
    {
        AppSettings.MergeGraphLanesHavingCommonParent.Value = mergeGraphLanesHavingCommonParent;
        AppSettings.ReservedLanesBranchNames.Value = "A;B";

        // In the row of 0, the placeholder of B comes after the segment from 2 (reserved lane A).
        // Only the first visible segment ending at 0 may be ExclusiveOrPrimary, not also the one from 1.
        await VerifyGraphLayoutAsync(" 0::B 1:0 2:0:A ");
    }

    [Test]
    public async Task PlaceholderIsNotMergedIntoAnotherReservedLane()
    {
        AppSettings.MergeGraphLanesHavingCommonParent.Value = true;
        AppSettings.ReservedLanesBranchNames.Value = "A;C";

        // Above 0, the placeholder of C must stay in its reserved lane,
        // not be merged into the lane of the segment from 2 (reserved lane A) just because both end at 0.
        await VerifyGraphLayoutAsync(" 0::C 1 2:0 3:1,0 4:2:A ");
    }

    [Test]
    public async Task MovingNodeToItsReservedLaneDoesNotMoveOtherReservedLanes([Values] bool mergeGraphLanesHavingCommonParent)
    {
        AppSettings.MergeGraphLanesHavingCommonParent.Value = mergeGraphLanesHavingCommonParent;
        AppSettings.StraightenGraphDiagonals.Value = true;
        AppSettings.ReservedLanesBranchNames.Value = "A;B;C;D";

        // Node 4 is moved right to B's lane. This must not move C's lane (5->1) and D's placeholder.
        await VerifyGraphLayoutAsync(" 0::D 1 4::B 5:1:C 6::A ");
    }

    [Test]
    public async Task DiagonalStraighteningDoesNotMoveReservedLanes([Values] bool mergeGraphLanesHavingCommonParent)
    {
        AppSettings.MergeGraphLanesHavingCommonParent.Value = mergeGraphLanesHavingCommonParent;
        AppSettings.StraightenGraphDiagonals.Value = true;
        AppSettings.ReservedLanesBranchNames.Value = "A;B";

        // Diagonal straightening below 4 must not move A's lane (its placeholder and the merge 4->0 using it) and B's lane (5->2).
        // That made A's and B's lanes cross.
        await VerifyGraphLayoutAsync(" 0::A 1:0 2 3 4:1,0 5:2:B 6 7:5 8:4 9:6 10:7 ");
    }

    [Test]
    public async Task ArtificialCommitsCanUseReservedLaneBeforeFirstNode(
        [Values] bool mergeCommonParent,
        [Values] bool withLaterMerge,
        [Values("A;B;C", "A;C;B", "B;A;C", "B;C;A", "C;A;B", "C;B;A")] string reservedLanes)
    {
        AppSettings.MergeGraphLanesHavingCommonParent.Value = mergeCommonParent;
        AppSettings.ReservedLanesBranchNames.Value = reservedLanes;

        string commitSpecs = " 1 2:1 3:1:C 4:1:B  _i:4 _w:_i " + (withLaterMerge ? " 5:2,4:A" : "");

        await VerifyGraphLayoutAsync(commitSpecs);
    }

    [Test]
    public async Task MergeFromReservedLaneIsNotStraightened_1([Values] bool mergeGraphLanesHavingCommonParent, [Values] bool straightenGraphDiagonals)
    {
        AppSettings.MergeGraphLanesHavingCommonParent.Value = mergeGraphLanesHavingCommonParent;
        AppSettings.StraightenGraphDiagonals.Value = straightenGraphDiagonals;

        // Merge 2->7 is from reserved lane 2 above last commit in lane 2
        await VerifyGraphLayoutAsync("  0 1:0  2:0:dev  3:0   4:0   5:0    6:0 7:6,2  8:4   9:3,8  a:9,5   b:a,7 c:1,b:main ");
    }

    [Test]
    public async Task MergeFromReservedLaneIsNotStraightened_2([Values] bool mergeGraphLanesHavingCommonParent, [Values] bool straightenGraphDiagonals)
    {
        AppSettings.MergeGraphLanesHavingCommonParent.Value = mergeGraphLanesHavingCommonParent;
        AppSettings.StraightenGraphDiagonals.Value = straightenGraphDiagonals;

        // Merge 2->7 is from reserved lane 2 below last commit in lane 2
        await VerifyGraphLayoutAsync("  0 1:0  2:0  3:0   4:0   5:0    6:0 7:6,2  8:4   9:3,8  a:9,5   b:a,7  c:2:dev  d:1,b:main ");
    }

    private const string graphWithMultiLaneCrossings = "0:C,1,2,3,4,5,6,7,8,9,A,B 1:R 2:R 3:R 4:C 5:C 6:C 7:R 8:C 9:R A:C B:R C:D D:E E:F F:G G:H,K,R H:I,R I:J,R J:R K:R R";

    [Test]
    public async Task SegmentsAreNotStraightenedOverMultiLaneCrossings()
    {
        AppSettings.MergeGraphLanesHavingCommonParent.Value = true;

        // No need to straighten the segments 7:R, 9:R, B:R at rows C to G because shared.
        await VerifyGraphLayoutAsync(graphWithMultiLaneCrossings, createTopDown: true);
    }

    [Test]
    public async Task SegmentsAreNotStraightenedOverMultiLaneCrossings_NoMergeGraphLanesHavingCommonParent()
    {
        // Do not move the segments 7:R, 9:R, B:R at rows C to G.
        await VerifyGraphLayoutAsync(graphWithMultiLaneCrossings, createTopDown: true);
    }

    [Test]
    public async Task SegmentsAreNotStraightenedOverMultiLaneCrossings_NoMergeGraphLanesHavingCommonParent_StraightenGraphDiagonals()
    {
        AppSettings.StraightenGraphDiagonals.Value = true;

        // Do not straighten the segments 7:R, 9:R, B:R at rows C to G but create diagonals.
        await VerifyGraphLayoutAsync(graphWithMultiLaneCrossings, createTopDown: true);
    }

    [Test]
    [TestCase("R 5:R 4:R 3:R 2:R,5,4 1:2 0:1,3")]
    [TestCase("R 7:R 6:R 5:R 4:R 3:R,7,6,5 2:3 1:2 0:1,4")]
    [TestCase("R 8:R 7:R 6:R 5:R 4:R 3:R,8,7,6,5 2:3 1:2 0:1,4")]
    public async Task TurnMultiLaneCrossingsIntoDiagonals(string commitSpecs)
    {
        AppSettings.StraightenGraphDiagonals.Value = true;

        await VerifyGraphLayoutAsync(commitSpecs);
    }

    [Test]
    [TestCase(1, "0:1,4 1:2 2:R,3 3:R 4:R R")]
    [TestCase(2, "0:1,R 1:2,R 2:4,3 3:R 4:5,8 5:6 6:7,R 7:R,R 8:9 9:R R")]
    [TestCase(3, "0:D,1,2,3,4,5,6,B,8,9,7 1:D 2:D 3:E 4:E 5:C 6:C 7:G 8:9 9:A A:B B:C C:F D:R E:F F:R G:H H:R R")]
    [TestCase(4, "0:4 1:3,2 2:6 3:8,B 4:5 5:A,6 6:7 7:8 8:C,R 9:A A:B,R B:R C:R R")]
    public async Task UnfoldOneLaneShiftsToDiagonals(int testCaseIndex, string commitSpecs)
    {
        AppSettings.StraightenGraphDiagonals.Value = true;

        await VerifyGraphLayoutAsync(commitSpecs, testCaseIndex, createTopDown: true);
    }

    [Test]
    // Do not move the right lane of row 2.
    [TestCase(1, "0:1,5 1:2   2:R,3 3:R,4 4:R   5:R R")]
    // Do not move the right lanes of row 6.
    [TestCase(2, "0:1,R 1:2,R 2:4,3 3:R   4:5,R 5:6   6:7   7:8,R 8:9 9:R R")]
    // Do not move the right lanes of row 4.
    [TestCase(3, "0:1,R 1:2,R 2:4,3 3:R 4:5,8 5:6,R 6:7,R 7:R,R 8:9 9:R R")]
    // Do not move segment 4:8 at row 6 & 5.
    [TestCase(4, "0:5,1,2,3,4 1:5 2:5 3:6 4:8 5:R 6:7 7:8,B 8:9 9:R,A A:R   B:R     R")]
    // Do not move segment 7:B at row 9.
    [TestCase(5, "0:5,1,2,3,4 1:5 2:5 3:6 4:8 5:R 6:7 7:8,B 8:9 9:R,A A:R,C B:R C:R R")]
    public async Task DoNotUnfoldOneLaneShiftFollowedByDiagonal(int testCaseIndex, string commitSpecs)
    {
        AppSettings.StraightenGraphDiagonals.Value = true;

        await VerifyGraphLayoutAsync(commitSpecs, testCaseIndex, createTopDown: true);
    }

    [Test]
    [TestCase(1, "0:3,2 1:5 2:5 3:5 4:R 5:R R")]
    [TestCase(2, "0:3,2 1:5 2:5 3:5 4:6 5:6 6:7,8 7:R 8:R R")]
    [TestCase(3, "0:5,4 1:7 2:6 3:R 4:7 5:7 6:R 7:R R")]
    [TestCase(4, "0:R,3 1:2 2:8,7 3:4,5,6 4:R 5:R 6:R 7:8 8:R R")]
    public async Task JoinMultiLaneCrossings(int testCaseIndex, string commitSpecs)
    {
        AppSettings.StraightenGraphDiagonals.Value = true;

        await VerifyGraphLayoutAsync(commitSpecs, testCaseIndex, createTopDown: true);
    }

    [Test]
    [TestCase(1, "0:6 1:6 2:6 3:6 4:R 5:7 6:R 7:R R")]
    [TestCase(2, "0:1,4,R 1:2,R 2:3,R 3:R 4:R R")]
    public async Task DoNotJoinMultiLaneCrossings(int testCaseIndex, string commitSpecs)
    {
        AppSettings.StraightenGraphDiagonals.Value = true;

        await VerifyGraphLayoutAsync(commitSpecs, testCaseIndex, createTopDown: true);
    }

    [Test]
    public async Task MoveVisibleAndInvisibleLanesRight([Values] bool moveFirstLane)
    {
        List<GitRevision> laneCommits = [];
        Setup(mergeGraphLanesHavingCommonParent: false, finishLoading: true, GetRevisions().ToArray());

        for (int lane = 0; lane < laneCommits.Count; ++lane)
        {
            GitRevision moveLaneCommit = laneCommits[lane];
            _revisionGraph.TryGetRowIndex(moveLaneCommit.ObjectId, out int lastLaneCommitIndex).Should().BeTrue();
            RevisionGraphRevision? revisionGraphRevision = _revisionGraph.GetNodeForRow(lastLaneCommitIndex);
            IRevisionGraphRow? revisionGraphRow = _revisionGraph.GetSegmentsForRow(lastLaneCommitIndex);
            revisionGraphRow.Should().NotBeNull();
            int initialLaneCount = lane + 1;
            revisionGraphRow.GetLaneCount().Should().Be(initialLaneCount);
            revisionGraphRow.MoveLanesRight(moveFirstLane ? 0 : lane);
            revisionGraphRow.GetLaneCount().Should().Be(initialLaneCount + 1);
        }

        await VerifyGraphLayoutAsync(_revisionGraph);

        return;

        IEnumerable<GitRevision> GetRevisions()
        {
            GitRevision baseCommit = new(ObjectId.Random()) { Subject = "B", ParentIds = [] };

            for (int lane = 0; lane < RevisionGraph.MaxLanes + 10; ++lane)
            {
                GitRevision laneCommit = new(ObjectId.Random()) { Subject = $"{lane % 10}", ParentIds = [baseCommit.ObjectId] };
                laneCommits.Add(laneCommit);
                yield return laneCommit;

                baseCommit.ParentIds.Append(laneCommit.ObjectId);
            }

            yield return baseCommit;
        }
    }

    private const int LookAhead = 20 * 2;

    private static IEnumerable<GitRevision> Revisions
    {
        get
        {
            /* Visualization of commit graph:
             *     Commit1
             *        |
             *     Commit2
             *    /       \
             * Commit3     |
             *   |         |
             *   |       Commit4
             *    \       /
             *     Commit5
             *        |
             *     Commit6
             *        |
             *       ...
             *        |
             *     Commit(6 + LookAhead)
             */
            GitRevision commit1 = new(ObjectId.Random());

            GitRevision commit2 = new(ObjectId.Random());
            commit1.ParentIds = new ObjectId[] { commit2.ObjectId };

            GitRevision commit3 = new(ObjectId.Random());
            GitRevision commit4 = new(ObjectId.Random());
            commit2.ParentIds = new ObjectId[] { commit3.ObjectId, commit4.ObjectId };

            GitRevision commit5 = new(ObjectId.Random());
            commit3.ParentIds = new ObjectId[] { commit5.ObjectId };
            commit4.ParentIds = new ObjectId[] { commit5.ObjectId };

            yield return commit1;
            yield return commit2;
            yield return commit3;
            yield return commit4;

            GitRevision prevCommit = commit5;
            for (int i = 0; i < 1 + LookAhead; ++i)
            {
                GitRevision currCommit = new(ObjectId.Random());
                prevCommit.ParentIds = new ObjectId[] { currCommit.ObjectId };
                yield return prevCommit;
                prevCommit = currCommit;
            }

            prevCommit.ParentIds = [];
            yield return prevCommit;
        }
    }

    /// <summary>
    /// Creates a revision graph from a text description that lists commits, space separated, from oldest to newest.
    /// Each commit spec is {id}:{parent1 id},{parent2 id},...
    /// or just {id} if it has no parent.
    ///
    /// E.g.: " 1   2:1   3:1   4:2,3 "
    ///
    /// The special IDs "_w" and "_i" denote the working tree and index, respectively.
    ///
    /// Refs can be specified after an additional colon, e.g.: " 1   2:1:feat1  3:2:feat2  4:3:feat3,main ".
    /// Refs are given the ref/heads/ prefix unless they already have a ref/ prefix, in which case they are used as-is.
    /// </summary>
    /// <param name="onLoadingProgress">
    ///  Optional action called after each <see cref="RevisionGraph.Add"/> and after <see cref="RevisionGraph.LoadingCompleted"/>,
    ///  with the arguments (graph, commitCount, loadingCompleted). The final CacheTo is done afterwards.
    /// </param>
    private static RevisionGraph CreateGraph(string commitSpecs, LoadingProgressAction? onLoadingProgress = null)
    {
        IGitModule module = Substitute.For<IGitModule>();

        List<GitRevision> commits = [];
        Dictionary<string, GitRevision> commitsById = [];
        Random random = new(42);

        RevisionGraph graph = new();

        // Parse and create commits
        foreach (string spec in commitSpecs.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] parts = spec.Split(':');
            string id = parts[0];

            ObjectId objectId = id switch
            {
                "_w" => ObjectId.WorkTreeId,
                "_i" => ObjectId.IndexId,
                _ => ObjectId.Random(random)
            };
            GitRevision commit = new(objectId)
            {
                Subject = id
            };
            commits.Add(commit);
            commitsById.Add(id, commit);

            if (parts.Length > 1)
            {
                string[] parentIds = parts[1].Split(',', StringSplitOptions.RemoveEmptyEntries);
                commit.ParentIds = parentIds.Select(id => commitsById[id].ObjectId).ToList();
                if (objectId == ObjectId.IndexId)
                {
                    graph.HeadId = commit.ParentIds[0];
                }
            }

            if (parts.Length > 2)
            {
                string[] refNames = parts[2].Split(',').Select(name => name switch
                    {
                        _ when name.StartsWith("refs/") => name,
                        _ => $"{GitRefName.RefsHeadsPrefix}{name}"
                    })
                    .ToArray();
                commit.Refs = refNames.Select(name => new GitRef(module, objectId, name, GitRefName.GetRemoteName(name))).AsReadOnlyList();
            }
        }

        // Add commits to graph from newest to oldest
        commits.Reverse();

        foreach (GitRevision commit in commits)
        {
            graph.Add(commit);
            onLoadingProgress?.Invoke(graph, commits.Count, loadingCompleted: false);
        }

        graph.LoadingCompleted();
        onLoadingProgress?.Invoke(graph, commits.Count, loadingCompleted: true);

        int lastRowIndex = graph.Count - 1;
        graph.CacheTo(lastRowIndex, lastRowIndex);

        VerifyGraphConsistency(graph);

        return graph;
    }

    /// <summary>
    /// Creates an ascii art representation of the <paramref name="revisionGraph"/> with the same layout
    /// as the actual GE GUI.
    /// </summary>
    private static List<string> AsciiGraphFor(RevisionGraph revisionGraph)
    {
        List<string> graph = [];

        int rowIndex = 0;
        while (true)
        {
            // Create a line for commit

            IRevisionGraphRow row = revisionGraph.GetSegmentsForRow(rowIndex)!;
            int width = row.Segments.Where(s => !s.IsReservedLanePlaceholder)
                .Select(s => row.GetLaneForSegment(s).Index)
                .Append(row.GetCurrentRevisionLane())
                .Max() + 1;
            // width = Math.Max(width, row.GetCurrentRevisionLane() + 1);
            char[] line = [.. Enumerable.Repeat(' ', (width * 2) - 1)];

            // Show '|' in lanes passing through
            foreach (RevisionGraphSegment segment in row.Segments)
            {
                if (!segment.IsReservedLanePlaceholder)
                {
                    line[row.GetLaneForSegment(segment).Index * 2] = '|';
                }
            }

            // Show first char of commit ID, or '*', in lane of actual commit
            string? subject = row.Revision.GitRevision?.Subject;
            line[row.GetCurrentRevisionLane() * 2] = subject?.Length is 1 ? subject[0] : '*';

            // List refs applying to commit
            string refs = string.Join("", row.Revision.GitRevision?.Refs.Select(r => $" {r.Name}") ?? []);
            if (row.Revision.Objectid == ObjectId.WorkTreeId)
            {
                refs += " [Working directory]";
            }

            if (row.Revision.Objectid == ObjectId.IndexId)
            {
                refs += " [Commit index]";
            }

            graph.Add($"{new string(line)} {refs}".TrimEnd());

            IRevisionGraphRow? nextRow = revisionGraph.GetSegmentsForRow(rowIndex + 1);
            if (nextRow == null)
            {
                break;
            }

            // Create a line between commits

            line = [.. Enumerable.Repeat(' ', (Math.Max(row.GetLaneCount(), nextRow.GetLaneCount()) * 2) + 1)];

            // These drawing actions are done last, to appear on top
            List<Action> actions = [];

            foreach (RevisionGraphSegment segment in row.Segments)
            {
                if (segment.IsReservedLanePlaceholder)
                {
                    continue;
                }

                int fromPos = row.GetLaneForSegment(segment).Index * 2;
                int toPos = nextRow.GetLaneForSegment(segment).Index * 2;
                if (toPos == -2)
                {
                    // Segment does not continue to next commit
                    continue;
                }

                if (toPos == fromPos)
                {
                    // Segment stays in lane
                    actions.Add(() => line[fromPos] = '|');
                }
                else if (toPos == fromPos + 2)
                {
                    // Segment shifts one lane to the right
                    actions.Add(() =>
                    {
                        ref char c = ref line[fromPos + 1];
                        if (c == '/' || c == 'X')
                        {
                            // , crossing another shifting left
                            c = 'X';
                        }
                        else
                        {
                            c = '\\';
                        }
                    });
                }
                else if (toPos == fromPos - 2)
                {
                    // Segment shifts one lane to the left
                    actions.Add(() =>
                    {
                        ref char c = ref line[fromPos - 1];
                        if (c == '\\' || c == 'X')
                        {
                            // , crossing another shifting right
                            c = 'X';
                        }
                        else
                        {
                            c = '/';
                        }
                    });
                }
                else if (toPos > fromPos)
                {
                    // Segment shifts multiple lanes to the right
                    line[fromPos + 1] = '`';
                    line[toPos] = 'ˎ';
                    for (int pos = fromPos + 2; pos < toPos; ++pos)
                    {
                        line[pos] = '-';
                    }
                }
                else if (toPos < fromPos)
                {
                    // Segment shifts multiple lanes to the left
                    line[fromPos - 1] = '´';
                    line[toPos] = ',';
                    for (int pos = toPos + 1; pos < fromPos - 1; ++pos)
                    {
                        line[pos] = '-';
                    }
                }
            }

            foreach (Action action in actions)
            {
                action();
            }

            graph.Add(new string(line).TrimEnd());
            ++rowIndex;
        }

        return graph;
    }

    private static void VerifyGraphConsistency(RevisionGraph graph)
    {
        // Verify that the lane count for each row is correct
        for (int rowIndex = 0; rowIndex < graph.GetCachedCount(); ++rowIndex)
        {
            IRevisionGraphRow row = graph.GetSegmentsForRow(rowIndex)!;
            List<int> usedLanes = row.Segments.Select(s => row.GetLaneForSegment(s).Index).Append(row.GetCurrentRevisionLane()).Distinct().ToList();
            IReadOnlySet<int> gaps = ((RevisionGraphRow)row).GetTestAccessor().Gaps;
            row.GetLaneCount().Should().Be(usedLanes.Max() + 1);

            // Unused lanes must be gaps, so that MoveLanesRight() stops at them
            int[] unusedLanes = [.. Enumerable.Range(0, row.GetLaneCount()).Except(usedLanes)];
            foreach (int unusedLane in unusedLanes)
            {
                gaps.Should().Contain(unusedLane, $"row {rowIndex} ({row.Revision.GitRevision?.Subject}) has unused lane {unusedLane}");
            }

            gaps.Should().BeInAscendingOrder();
        }

        // Verify that nodes in a reserved lane stay in it (e.g. are not moved by straightening)
        for (int rowIndex = 0; rowIndex < graph.GetCachedCount(); ++rowIndex)
        {
            IRevisionGraphRow row = graph.GetSegmentsForRow(rowIndex)!;
            RevisionGraphSegment? firstParentSegment = row.Segments.FirstOrDefault(s => s.Child == row.Revision && s.Parent == row.Revision.Parents.FirstOrDefault());
            if (firstParentSegment?.ReservedLaneIndex < int.MaxValue)
            {
                row.GetCurrentRevisionLane().Should().Be(firstParentSegment.ReservedLaneIndex, $"row {rowIndex} ({row.Revision.GitRevision?.Subject}) is in a reserved lane");
            }

            // Segments passing the row in a reserved lane (including placeholders) stay in it, e.g. when the node is moved to its lane.
            // Exception: With MergeGraphLanesHavingCommonParent, segments may be merged into the lane of another segment with the same parent.
            foreach (RevisionGraphSegment segment in row.Segments)
            {
                if (segment.ReservedLaneIndex < int.MaxValue && segment.Child != row.Revision && segment.Parent != row.Revision
                    && !row.GetSegmentsForIndex(row.GetLaneForSegment(segment).Index).Any(other => other != segment && other.Parent == segment.Parent))
                {
                    row.GetLaneForSegment(segment).Index.Should().Be(segment.ReservedLaneIndex,
                        $"row {rowIndex} ({row.Revision.GitRevision?.Subject}) is crossed by {segment.Child?.GitRevision?.Subject ?? "placeholder"}->{segment.Parent.GitRevision?.Subject} in a reserved lane");
                }
            }
        }

        if (!new RevisionGraphConfig().ReduceGraphCrossings)
        {
            // Verify that first parent segment (if any) is the most vertical in merge commits
            // This does not always hold if ReduceGraphCrossings is true, due to re-sorting parents
            for (int rowIndex = 0; rowIndex < graph.GetCachedCount(); ++rowIndex)
            {
                IRevisionGraphRow row = graph.GetSegmentsForRow(rowIndex)!;

                RevisionGraphSegment? mostVerticalSegment = row.Segments.Where(s => s.Child == row.Revision)
                    .MinBy(s => Math.Abs(row.GetLaneForSegment(s).Index - row.GetCurrentRevisionLane()));

                mostVerticalSegment?.Parent.GitRevision!.Subject.Should().Be(row.Revision.Parents.First().GitRevision!.Subject);
            }
        }

        // Verify that lane sharing is set correctly
        for (int rowIndex = 0; rowIndex < graph.GetCachedCount(); ++rowIndex)
        {
            IRevisionGraphRow row = graph.GetSegmentsForRow(rowIndex)!;
            for (int laneIndex = 0; laneIndex < row.GetLaneCount(); ++laneIndex)
            {
                IEnumerable<RevisionGraphSegment> segments = row.GetSegmentsForIndex(laneIndex);

                // If there is a placeholder, it should be ExclusiveOrPrimary
                if (segments.FirstOrDefault()?.IsReservedLanePlaceholder == true)
                {
                    row.GetLaneForSegment(segments.First()).Sharing.Should().Be(LaneSharing.ExclusiveOrPrimary);
                    segments = segments.Skip(1);
                }

                // At a revision node, check independently above and below node
                VerifyLaneSharing(row, segments.Where(s => s.Parent == row.Revision));
                VerifyLaneSharing(row, segments.Where(s => s.Parent != row.Revision));

                static void VerifyLaneSharing(IRevisionGraphRow row, IEnumerable<RevisionGraphSegment> segments)
                {
                    // The first segment only in a lane should be ExclusiveOrPrimary
                    if (segments.Any())
                    {
                        row.GetLaneForSegment(segments.First()).Sharing.Should().Be(LaneSharing.ExclusiveOrPrimary);
                        segments.Skip(1).Any(s => row.GetLaneForSegment(s).Sharing == LaneSharing.ExclusiveOrPrimary).Should().BeFalse();
                    }
                }
            }
        }
    }

    private static async Task VerifyGraphLayoutAsync(RevisionGraph revisionGraph, string? title = null, [CallerMemberName] string callerMemberName = null!)
    {
        title ??= callerMemberName;
        await RenderGraph(revisionGraph, title);

        string actualGraph = AsciiGraphFor(revisionGraph).Join("\n");
        await Verify(actualGraph);
    }

    /// <param name="onLoadingProgress">
    ///  Optional action called after each <see cref="RevisionGraph.Add"/> and after <see cref="RevisionGraph.LoadingCompleted"/>,
    ///  after the CacheTo calls done to vary when the graph is cached.
    /// </param>
    private async Task VerifyGraphLayoutAsync(string commitSpecs, int? testCaseIndex = null, string? title = null,
        bool createTopDown = false, LoadingProgressAction? onLoadingProgress = null, [CallerMemberName] string callerMemberName = null!)
    {
        if (testCaseIndex is not null)
        {
            title ??= $"{callerMemberName}.{testCaseIndex}";
        }

        title ??= callerMemberName;

        if (createTopDown)
        {
            commitSpecs = commitSpecs.Split(' ').Reverse().Join(" ");
        }

        RevisionGraph revisionGraph = CreateGraph(commitSpecs, onLoadingProgress);
        await RenderGraph(revisionGraph, title);
        string actualGraph = AsciiGraphFor(revisionGraph).Join("\n");

        if (testCaseIndex is null)
        {
            await Verify(actualGraph);
        }
        else
        {
            await Verify(actualGraph).UseFileName($"{callerMemberName}.{testCaseIndex}");
        }

        // Verify that the graph is the same whether CacheTo is called only once after loading is complete (above),
        // or for each row, or for each row except the last
        string graph2 = AsciiGraphFor(CreateGraph(commitSpecs, WithCaching())).Join("\n");
        string graph3 = AsciiGraphFor(CreateGraph(commitSpecs, WithCaching(exceptLast: 1))).Join("\n");
        graph2.Should().Be(actualGraph);
        graph3.Should().Be(actualGraph);

        // Caches all but the last 'exceptLast' rows during loading, and all rows when loading is completed
        LoadingProgressAction WithCaching(int exceptLast = 0)
            => (graph, commitCount, loadingCompleted) =>
            {
                int lastToCacheRowIndex = graph.Count - 1 - exceptLast;
                graph.CacheTo(lastToCacheRowIndex, lastToCacheRowIndex);
                onLoadingProgress?.Invoke(graph, commitCount, loadingCompleted);
            };
    }

    /// <summary>
    ///  Called by <see cref="CreateGraph"/> after each <see cref="RevisionGraph.Add"/> and after <see cref="RevisionGraph.LoadingCompleted"/>.
    /// </summary>
    /// <param name="graph">The graph being created.</param>
    /// <param name="commitCount">The number of commits in the commit specs.</param>
    /// <param name="loadingCompleted"><see langword="true"/> if called after <see cref="RevisionGraph.LoadingCompleted"/>.</param>
    private delegate void LoadingProgressAction(RevisionGraph graph, int commitCount, bool loadingCompleted);

    private static ObjectId GetObjectId(RevisionGraph graph, string subject)
        => Enumerable.Range(0, graph.Count)
            .Select(graph.GetNodeForRow)
            .Single(node => node?.GitRevision?.Subject == subject)!
            .Objectid;

    /// <summary>
    /// Renders the <paramref name="revisionGraph"/> to verify that no exceptions occur during rendering.
    /// </summary>
    /// <param name="revisionGraph">The revision graph to render.</param>
    /// <param name="title">The title of the window to show, if <paramref name="showWindow"/> is true.</param>
    /// <param name="showWindow">If true, the graph is also shown in a window for visual verification.</param>
    private static async Task RenderGraph(RevisionGraph revisionGraph, string? title = null, bool showWindow = false)
    {
        // Disable rendering to avoid errors due to concurrent drawing on multiple threads.
        AppSettings.ShowRevisionGridGraphColumn.Value = false;

        RevisionDataGridView grid = new() { ColumnHeadersVisible = false };
        RevisionGraphColumnProvider graphColumn = new(revisionGraph, new GitRevisionSummaryBuilder());
        grid.AddColumn(graphColumn);
        SubjectAndRefsColumn subjectColumn = new();
        grid.AddColumn(subjectColumn);

        int dataLoadId = grid.MarkAsDataLoading();
        grid.AddRange(revisionGraph.GetTestAccessor().Revisions);
        grid.LoadingCompleted(dataLoadId);

        int rowCount = revisionGraph.Count;
        graphColumn.GetTestAccessor().RenderGraphToCache(new(0, rowCount), rowCount, grid.RowTemplate.Height);

        if (showWindow)
        {
            // Show grid in a window:
            Form window = new()
            {
                Text = title ?? "graph",
            };
            window.Controls.Add(grid);

            // Size window to fit graph
            int maxLaneCount = Enumerable.Range(0, revisionGraph.Count)
                .Max(rowIndex => revisionGraph.GetSegmentsForRow(rowIndex)?.GetLaneCount() ?? 0);
            window.ClientSize = new((GraphRenderer.LaneWidth * (maxLaneCount + 1)) + subjectColumn.Column.Width,
                grid.RowTemplate.Height * (rowCount + 1));

            AppSettings.ShowRevisionGridGraphColumn.Value = true;
            await window.ShowDialogAsync();
        }
    }

    private class SubjectAndRefsColumn : ColumnProvider
    {
        private TextFormatFlags _flags =
            TextFormatFlags.NoPrefix |
            TextFormatFlags.VerticalCenter |
            TextFormatFlags.SingleLine;

        public SubjectAndRefsColumn() : base("Subject and revs")
        {
            Size size = TextRenderer.MeasureText("1: dev, main ", AppSettings.Font);
            Column = new DataGridViewTextBoxColumn() { Width = size.Width, SortMode = DataGridViewColumnSortMode.NotSortable };
        }

        public override void OnCellPainting(DataGridViewCellPaintingEventArgs e, GitRevision revision, int rowHeight, in CellStyle style)
        {
            TextRenderer.DrawText(e.Graphics!, e.FormattedValue?.ToString()!, style.NormalFont, e.CellBounds, style.ForeColor, _flags);
        }

        public override void OnCellFormatting(DataGridViewCellFormattingEventArgs e, GitRevision revision)
        {
            e.Value = "" + revision.Subject;
            if (revision.Refs.Any())
            {
                e.Value += ": " + string.Join(", ", revision.Refs.Select(r => r.Name));
            }

            e.FormattingApplied = true;
        }
    }
}
