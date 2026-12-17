using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using GitCommands;
using GitExtensions.Extensibility.Git;
using GitUI.UserControls.RevisionGrid;
using GitUI.UserControls.RevisionGrid.Columns;
using GitUI.UserControls.RevisionGrid.Graph;
using GitUI.UserControls.RevisionGrid.Graph.Rendering;
using GitUIPluginInterfaces;
using NSubstitute;

namespace GitUITests.UserControls.RevisionGrid.Graph;
public class RevisionGraphColumnTests
{
    private const int _rowHeight = 42;

    [Test]
    public void RenderGraphToCache_should_start_cache_with_single_line()
    {
        const int rowCount = 2;
        Setup(rowCount, out RevisionGraphColumnProvider.TestAccessor testAccessor);

        const int rowIndex = 1;
        testAccessor.RenderRowToCache(rowIndex, _rowHeight);
        testAccessor.GraphCache.Head.Should().Be(0); // not really mandatory, but Head is reset in Clear()
        testAccessor.GraphCache.HeadRow.Should().Be(rowIndex);
        testAccessor.GraphCache.Count.Should().Be(1);
        testAccessor.GraphCache.Capacity.Should().Be(3 * rowCount);
    }

    [Test]
    public void RenderGraphToCache_should_draw_from_cache()
    {
        Setup(rowCount: 2, out RevisionGraphColumnProvider.TestAccessor testAccessor);

        const int rowIndex = 1;
        testAccessor.RenderRowToCache(rowIndex, _rowHeight);
        testAccessor.GraphCache.Head.Should().Be(0); // not really mandatory, but Head is reset in Clear()
        testAccessor.GraphCache.HeadRow.Should().Be(rowIndex);
        testAccessor.GraphCache.Count.Should().Be(1);

        testAccessor.RenderRowToCache(rowIndex, _rowHeight);
        testAccessor.GraphCache.Head.Should().Be(0); // not really mandatory, but Head is reset in Clear()
        testAccessor.GraphCache.HeadRow.Should().Be(rowIndex);
        testAccessor.GraphCache.Count.Should().Be(1);
    }

    [Test]
    public void RenderGraphToCache_should_fill_forward_then_restart()
    {
        Setup(rowCount: 20, visibleRowCount: 2, out RevisionGraphColumnProvider.TestAccessor testAccessor);

        int rowIndex = 0;
        testAccessor.RenderRowToCache(rowIndex, _rowHeight);
        testAccessor.GraphCache.Head.Should().Be(0); // not really mandatory, but Head is reset in Clear()
        testAccessor.GraphCache.HeadRow.Should().Be(0);
        testAccessor.GraphCache.Count.Should().Be(1);

        ++rowIndex;
        testAccessor.RenderRowToCache(rowIndex, _rowHeight);
        testAccessor.GraphCache.Head.Should().Be(0);
        testAccessor.GraphCache.HeadRow.Should().Be(0);
        testAccessor.GraphCache.Count.Should().Be(2);

        rowIndex = testAccessor.GraphCache.HeadRow + (2 * (testAccessor.GraphCache.Capacity - 1)) + 1;
        testAccessor.RenderRowToCache(rowIndex, _rowHeight);
        testAccessor.GraphCache.Head.Should().Be(0);
        testAccessor.GraphCache.HeadRow.Should().Be(rowIndex);
        testAccessor.GraphCache.Count.Should().Be(1);
    }

    [Test]
    public void RenderGraphToCache_should_scroll_forward()
    {
        Setup(rowCount: 20, visibleRowCount: 2, out RevisionGraphColumnProvider.TestAccessor testAccessor);

        int rowIndex = 0;
        testAccessor.RenderRowToCache(rowIndex, _rowHeight);
        testAccessor.GraphCache.Head.Should().Be(0); // not really mandatory, but Head is reset in Clear()
        testAccessor.GraphCache.HeadRow.Should().Be(0);
        testAccessor.GraphCache.Count.Should().Be(1);

        ++rowIndex;
        testAccessor.RenderRowToCache(rowIndex, _rowHeight);
        testAccessor.GraphCache.Head.Should().Be(0);
        testAccessor.GraphCache.HeadRow.Should().Be(0);
        testAccessor.GraphCache.Count.Should().Be(2);

        ++rowIndex;
        testAccessor.RenderRowToCache(rowIndex, _rowHeight);
        testAccessor.GraphCache.Head.Should().Be(0);
        testAccessor.GraphCache.HeadRow.Should().Be(0);
        testAccessor.GraphCache.Count.Should().Be(3);

        ++rowIndex;
        testAccessor.RenderRowToCache(rowIndex, _rowHeight);
        testAccessor.GraphCache.Head.Should().Be(0);
        testAccessor.GraphCache.HeadRow.Should().Be(0);
        testAccessor.GraphCache.Count.Should().Be(4);

        ++rowIndex;
        testAccessor.RenderRowToCache(rowIndex, _rowHeight);
        testAccessor.GraphCache.Head.Should().Be(0);
        testAccessor.GraphCache.HeadRow.Should().Be(0);
        testAccessor.GraphCache.Count.Should().Be(5);

        ++rowIndex;
        testAccessor.RenderRowToCache(rowIndex, _rowHeight);
        testAccessor.GraphCache.Head.Should().Be(0);
        testAccessor.GraphCache.HeadRow.Should().Be(0);
        testAccessor.GraphCache.Count.Should().Be(6);

        ++rowIndex;
        testAccessor.RenderRowToCache(rowIndex, _rowHeight);
        testAccessor.GraphCache.Head.Should().Be(1);
        testAccessor.GraphCache.HeadRow.Should().Be(1);
        testAccessor.GraphCache.Count.Should().Be(6);

        rowIndex = testAccessor.GraphCache.HeadRow + (2 * (testAccessor.GraphCache.Capacity - 1));
        testAccessor.RenderRowToCache(rowIndex, _rowHeight);
        testAccessor.GraphCache.Head.Should().Be(1 - 1);
        testAccessor.GraphCache.HeadRow.Should().Be(rowIndex - (testAccessor.GraphCache.Capacity - 1));
        testAccessor.GraphCache.Count.Should().Be(6);
    }

    [Test]
    public void RenderGraphToCache_should_scroll_backward_then_restart()
    {
        const int rowCount = 10;
        Setup(rowCount, visibleRowCount: 2, out RevisionGraphColumnProvider.TestAccessor testAccessor);

        int rowIndex = rowCount - 1;
        testAccessor.RenderRowToCache(rowIndex, _rowHeight);
        testAccessor.GraphCache.Head.Should().Be(0); // not really mandatory, but Head is reset in Clear()
        testAccessor.GraphCache.HeadRow.Should().Be(rowIndex);
        testAccessor.GraphCache.Count.Should().Be(1);

        --rowIndex;
        testAccessor.RenderRowToCache(rowIndex, _rowHeight);
        testAccessor.GraphCache.Head.Should().Be(testAccessor.GraphCache.Capacity - 1);
        testAccessor.GraphCache.HeadRow.Should().Be(rowIndex);
        testAccessor.GraphCache.Count.Should().Be(2);

        rowIndex = testAccessor.GraphCache.HeadRow - testAccessor.GraphCache.Capacity;
        testAccessor.RenderRowToCache(rowIndex, _rowHeight);
        testAccessor.GraphCache.Head.Should().Be(testAccessor.GraphCache.Capacity - 1); // unchanged, does not really matter
        testAccessor.GraphCache.HeadRow.Should().Be(rowIndex);
        testAccessor.GraphCache.Count.Should().Be(1);
    }

    [Test]
    public void RenderGraphToCache_should_render_rows_which_were_not_cached_at_previous_render([Values] bool renderGraphWithDiagonals)
    {
        WithFinalRowsSettings(renderGraphWithDiagonals, () =>
        {
            GitRevision[] revisions = CreateRevisionsWithMerges(_sweepRowCount);
            RevisionGraphColumnProvider.TestAccessor reference = RenderReference(revisions);

            // Let the row cache end at different rows, so that every row is the last cached row or close before it once
            List<string> mismatches = [];
            for (int currentRowIndex = 0; currentRowIndex < 30; ++currentRowIndex)
            {
                RevisionGraph revisionGraph = CreateGraph(revisions);
                RevisionGraphColumnProvider.TestAccessor testAccessor = CreateColumnProvider(revisionGraph);

                // Only the upper part of the graph is in the row cache yet.
                // The visible range is in it, so that the graph width is the same as later.
                revisionGraph.CacheTo(currentRowIndex, currentRowIndex);
                int cachedRowCount = GetCachedRowCount(revisionGraph);
                cachedRowCount.Should().BeInRange(_sweepVisibleRowCount, _sweepRowCount - 3);

                testAccessor.RenderGraphToCache(_sweepRange, toRowIndex: _sweepRowCount - 1, _rowHeight);
                int columnWidth = testAccessor.ColumnWidth;

                // All rows are in the row cache now
                revisionGraph.LoadingCompleted();
                CompareWithReference(revisionGraph, testAccessor, columnWidth, reference, mismatches, $"with {cachedRowCount} rows cached at first render");
            }

            mismatches.Should().BeEmpty();
        });
    }

    [Test]
    public void RenderGraphToCache_should_render_rows_at_the_end_of_the_loaded_revisions_after_more_revisions_are_loaded([Values] bool renderGraphWithDiagonals)
    {
        WithFinalRowsSettings(renderGraphWithDiagonals, () =>
        {
            GitRevision[] revisions = CreateRevisionsWithMerges(_sweepRowCount);
            RevisionGraphColumnProvider.TestAccessor reference = RenderReference(revisions);

            // Let the loading pause at different revisions, so that every row is the last loaded row or close before it once
            List<string> mismatches = [];
            for (int loadedCount = _sweepVisibleRowCount + 1; loadedCount < _sweepVisibleRowCount + 30; ++loadedCount)
            {
                RevisionGraph revisionGraph = CreateGraph(revisions[..loadedCount]);
                RevisionGraphColumnProvider.TestAccessor testAccessor = CreateColumnProvider(revisionGraph);

                // All loaded rows are in the row cache, but the graph does not know yet that more rows follow
                revisionGraph.CacheTo(currentRowIndex: loadedCount - 1, lastToCacheRowIndex: loadedCount - 1);
                GetCachedRowCount(revisionGraph).Should().Be(loadedCount);

                testAccessor.RenderGraphToCache(_sweepRange, toRowIndex: _sweepRowCount - 1, _rowHeight);
                int columnWidth = testAccessor.ColumnWidth;

                // The remaining revisions are loaded
                foreach (GitRevision revision in revisions[loadedCount..])
                {
                    revisionGraph.Add(revision);
                }

                revisionGraph.LoadingCompleted();
                CompareWithReference(revisionGraph, testAccessor, columnWidth, reference, mismatches, $"with {loadedCount} rows loaded at first render");
            }

            mismatches.Should().BeEmpty();
        });
    }

    private const int _sweepRowCount = 100;
    private const int _sweepVisibleRowCount = 34; // The render cache capacity 3 * 34 holds all rows, so that no rows are evicted
    private static readonly VisibleRowRange _sweepRange = new(fromIndex: 0, _sweepVisibleRowCount);

    /// <summary>
    ///  Runs <paramref name="test"/> with settings which make cached rows final, i.e. they do not change when more rows are cached.
    /// </summary>
    private static void WithFinalRowsSettings(bool renderGraphWithDiagonals, Action test)
    {
        bool savedRenderGraphWithDiagonals = AppSettings.RenderGraphWithDiagonals.Value;
        bool savedMergeGraphLanesHavingCommonParent = AppSettings.MergeGraphLanesHavingCommonParent.Value;
        bool savedStraightenGraphDiagonals = AppSettings.StraightenGraphDiagonals.Value;
        int savedStraightenGraphSegmentsLimit = AppSettings.StraightenGraphSegmentsLimit.Value;
        try
        {
            AppSettings.RenderGraphWithDiagonals.Value = renderGraphWithDiagonals;

            // No reordering look-ahead, so that rows can be cached up to the last added revision
            AppSettings.MergeGraphLanesHavingCommonParent.Value = true;

            // No straightening, so that cached rows do not change when more rows are cached.
            // (Without that guarantee, rows near the end of the row cache could not be rendered in a final state at all.)
            AppSettings.StraightenGraphDiagonals.Value = false;
            AppSettings.StraightenGraphSegmentsLimit.Value = 0;

            test();
        }
        finally
        {
            AppSettings.RenderGraphWithDiagonals.Value = savedRenderGraphWithDiagonals;
            AppSettings.MergeGraphLanesHavingCommonParent.Value = savedMergeGraphLanesHavingCommonParent;
            AppSettings.StraightenGraphDiagonals.Value = savedStraightenGraphDiagonals;
            AppSettings.StraightenGraphSegmentsLimit.Value = savedStraightenGraphSegmentsLimit;
        }
    }

    private static RevisionGraph CreateGraph(IEnumerable<GitRevision> revisions)
    {
        RevisionGraph revisionGraph = new();
        foreach (GitRevision revision in revisions)
        {
            revisionGraph.Add(revision);
        }

        return revisionGraph;
    }

    private static int GetCachedRowCount(RevisionGraph revisionGraph)
        => Enumerable.Range(0, revisionGraph.Count).TakeWhile(rowIndex => revisionGraph.GetSegmentsForRow(rowIndex) is not null).Count();

    /// <summary>
    ///  Renders all rows of the completely loaded and cached graph.
    /// </summary>
    private static RevisionGraphColumnProvider.TestAccessor RenderReference(GitRevision[] revisions)
    {
        RevisionGraph referenceGraph = CreateGraph(revisions);
        referenceGraph.LoadingCompleted();
        referenceGraph.CacheTo(currentRowIndex: revisions.Length - 1, lastToCacheRowIndex: revisions.Length - 1);
        RevisionGraphColumnProvider.TestAccessor reference = CreateColumnProvider(referenceGraph);
        reference.RenderGraphToCache(_sweepRange, toRowIndex: revisions.Length - 1, _rowHeight);
        reference.GraphCache.HeadRow.Should().Be(0);
        reference.GraphCache.Count.Should().Be(revisions.Length);
        return reference;
    }

    /// <summary>
    ///  Caches and renders all rows of the completely loaded graph, then adds the rows which differ from the reference to <paramref name="mismatches"/>.
    /// </summary>
    private static void CompareWithReference(RevisionGraph revisionGraph, RevisionGraphColumnProvider.TestAccessor testAccessor, int columnWidthAtFirstRender,
        RevisionGraphColumnProvider.TestAccessor reference, List<string> mismatches, string context)
    {
        int rowCount = revisionGraph.Count;
        revisionGraph.CacheTo(currentRowIndex: rowCount - 1, lastToCacheRowIndex: rowCount - 1);
        testAccessor.RenderGraphToCache(_sweepRange, toRowIndex: rowCount - 1, _rowHeight);

        // A changed width would reset the render cache and hide outdated rows
        testAccessor.ColumnWidth.Should().Be(columnWidthAtFirstRender);
        testAccessor.ColumnWidth.Should().Be(reference.ColumnWidth);
        testAccessor.GraphCache.HeadRow.Should().Be(0);
        testAccessor.GraphCache.Count.Should().Be(rowCount);

        for (int rowIndex = 0; rowIndex < rowCount; ++rowIndex)
        {
            if (!GetRowPixels(testAccessor, rowIndex).SequenceEqual(GetRowPixels(reference, rowIndex)))
            {
                mismatches.Add($"row {rowIndex} {context}");
            }
        }
    }

    [Test]
    public void RenderGraphToCache_should_render_rows_rendered_while_the_row_cache_was_invalidated()
    {
        const int rowCount = 20;
        const int rowsRenderedBeforeInsert = 8;
        RevisionGraph revisionGraph = CreateLinearGraph(rowCount);
        RevisionGraphColumnProvider.TestAccessor testAccessor = CreateColumnProvider(revisionGraph);
        VisibleRowRange range = new(fromIndex: 0, rowCount);

        revisionGraph.CacheTo(currentRowIndex: rowCount - 1, lastToCacheRowIndex: rowCount - 1);
        revisionGraph.GetSegmentsForRow(rowCount - 1).Should().NotBeNull();

        // The background thread renders the upper rows ...
        testAccessor.RenderGraphToCache(range, toRowIndex: rowsRenderedBeforeInsert - 1, _rowHeight);

        // ... while the loading thread inserts worktree and index (HEAD not in the filtered graph), which invalidates the row cache.
        // RevisionDataGridView.Insert() then sets RedrawWithClear, so the UI thread clears the render cache.
        ObjectId headId = ObjectId.Random();
        revisionGraph.HeadId = headId;
        revisionGraph.Insert(
            new GitRevision(ObjectId.WorkTreeId) { ParentIds = [ObjectId.IndexId] },
            new GitRevision(ObjectId.IndexId) { ParentIds = [headId] },
            parents: []).Should().BeTrue();
        revisionGraph.GetSegmentsForRow(0).Should().BeNull();
        testAccessor.RevisionGraphColumnProvider.Clear();

        // The background thread continues with the lower rows, like RenderGraphToCache does
        for (int rowIndex = rowsRenderedBeforeInsert; rowIndex < rowCount + 2; ++rowIndex)
        {
            testAccessor.RenderRowToCache(rowIndex, _rowHeight);
        }

        // The rows without segments are not added (the rows rendered before are reset in the next pass)
        GetDrawnRows(testAccessor.GraphCache, rowCount + 2).Should().Equal(Enumerable.Range(0, rowsRenderedBeforeInsert));
        testAccessor.GraphCache.Count.Should().Be(rowsRenderedBeforeInsert);

        // The next background update (scheduled by RedrawWithClear) rebuilds the row cache and renders again
        revisionGraph.LoadingCompleted();
        revisionGraph.CacheTo(currentRowIndex: rowCount + 1, lastToCacheRowIndex: rowCount + 1);
        revisionGraph.GetSegmentsForRow(rowCount + 1).Should().NotBeNull();

        testAccessor.RenderGraphToCache(range, toRowIndex: rowCount + 1, _rowHeight);
        GetDrawnRows(testAccessor.GraphCache, rowCount + 2).Should().Equal(Enumerable.Range(0, rowCount + 2));
    }

    /// <summary>
    ///  Creates a graph with a single branch: the first commit is the newest, each commit's parent is the next one.
    /// </summary>
    private static RevisionGraph CreateLinearGraph(int rowCount)
    {
        ObjectId[] objectIds = Enumerable.Range(0, rowCount).Select(_ => ObjectId.Random()).ToArray();
        RevisionGraph revisionGraph = new();
        for (int rowIndex = 0; rowIndex < rowCount; ++rowIndex)
        {
            revisionGraph.Add(new GitRevision(objectIds[rowIndex])
            {
                ParentIds = rowIndex + 1 < rowCount ? [objectIds[rowIndex + 1]] : []
            });
        }

        return revisionGraph;
    }

    /// <summary>
    ///  Creates revisions, newest first, along a first-parent chain. Every third revision merges a revision 2 to 5 rows below,
    ///  so that lanes start, end and shift often (which requires diagonals).
    /// </summary>
    private static GitRevision[] CreateRevisionsWithMerges(int count)
    {
        Random random = new(42);
        ObjectId[] objectIds = Enumerable.Range(0, count).Select(_ => ObjectId.Random(random)).ToArray();
        return Enumerable.Range(0, count)
            .Select(index =>
            {
                List<ObjectId> parentIds = [];
                if (index + 1 < count)
                {
                    parentIds.Add(objectIds[index + 1]);
                }

                int mergedIndex = index + 2 + ((index / 3) % 4);
                if (index % 3 == 0 && mergedIndex < count)
                {
                    parentIds.Add(objectIds[mergedIndex]);
                }

                return new GitRevision(objectIds[index]) { ParentIds = parentIds };
            })
            .ToArray();
    }

    /// <summary>
    ///  Returns the pixels of the row in the render cache.
    /// </summary>
    private static byte[] GetRowPixels(RevisionGraphColumnProvider.TestAccessor testAccessor, int rowIndex)
    {
        GraphCache graphCache = testAccessor.GraphCache;
        Bitmap bitmap = graphCache.GraphBitmap!;
        Rectangle rowRect = new(0, graphCache.GetCacheRow(rowIndex) * _rowHeight, testAccessor.ColumnWidth, _rowHeight);
        const int bytesPerPixel = 4;
        int lineLength = rowRect.Width * bytesPerPixel;
        byte[] pixels = new byte[lineLength * rowRect.Height];
        BitmapData bitmapData = bitmap.LockBits(rowRect, ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        try
        {
            for (int y = 0; y < rowRect.Height; ++y)
            {
                Marshal.Copy(bitmapData.Scan0 + (y * bitmapData.Stride), pixels, y * lineLength, lineLength);
            }
        }
        finally
        {
            bitmap.UnlockBits(bitmapData);
        }

        return pixels;
    }

    private static RevisionGraphColumnProvider.TestAccessor CreateColumnProvider(RevisionGraph revisionGraph)
        => new RevisionGraphColumnProvider(revisionGraph, Substitute.For<IGitRevisionSummaryBuilder>()).GetTestAccessor();

    /// <summary>
    ///  Returns the indexes of the rows in the render cache which contain any drawn pixel.
    /// </summary>
    private static List<int> GetDrawnRows(GraphCache graphCache, int rowCount)
    {
        List<int> drawnRows = [];
        Bitmap bitmap = graphCache.GraphBitmap!;
        for (int rowIndex = 0; rowIndex < rowCount; ++rowIndex)
        {
            int offsetToHead = rowIndex - graphCache.HeadRow;
            if (offsetToHead < 0 || offsetToHead >= graphCache.Count)
            {
                // Not in the cache
                continue;
            }

            int top = graphCache.GetCacheRow(rowIndex) * _rowHeight;
            if (Enumerable.Range(top, _rowHeight).Any(y => Enumerable.Range(0, bitmap.Width).Any(x => bitmap.GetPixel(x, y).A != 0)))
            {
                drawnRows.Add(rowIndex);
            }
        }

        return drawnRows;
    }

    private static void Setup(int rowCount, out RevisionGraphColumnProvider.TestAccessor testAccessor)
        => Setup(rowCount, rowCount, out testAccessor);

    private static void Setup(int rowCount, int visibleRowCount, out RevisionGraphColumnProvider.TestAccessor testAccessor)
    {
        RevisionGraph revisionGraph = new();
        for (int rowIndex = 0; rowIndex < rowCount; ++rowIndex)
        {
            revisionGraph.Add(new GitRevision(ObjectId.Random()));
        }

        revisionGraph.LoadingCompleted();
        revisionGraph.CacheTo(currentRowIndex: visibleRowCount, lastToCacheRowIndex: visibleRowCount);

        IGitRevisionSummaryBuilder gitRevisionSummaryBuilder = Substitute.For<IGitRevisionSummaryBuilder>();

        RevisionGraphColumnProvider revisionGraphColumnProvider = new(revisionGraph, gitRevisionSummaryBuilder);
        testAccessor = revisionGraphColumnProvider.GetTestAccessor();

        testAccessor.GraphCache.Capacity.Should().Be(0);

        VisibleRowRange range = new(fromIndex: 0, visibleRowCount);
        testAccessor.RenderGraphToCache(range, rowCount - 1, _rowHeight);
        int expectedCapacity = 3 * visibleRowCount;
        testAccessor.GraphCache.Capacity.Should().Be(expectedCapacity);
        testAccessor.GraphCache.Count.Should().Be(Math.Min(rowCount, expectedCapacity));

        testAccessor.GraphCache.Reset();
        testAccessor.GraphCache.Capacity.Should().Be(expectedCapacity);
        testAccessor.GraphCache.Count.Should().Be(0);
    }
}
