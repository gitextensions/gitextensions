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
    public void RenderGraphToCache_should_render_rows_which_were_not_cached_at_previous_render()
    {
        const int rowCount = 200;
        RevisionGraph revisionGraph = CreateLinearGraph(rowCount);
        RevisionGraphColumnProvider.TestAccessor testAccessor = CreateColumnProvider(revisionGraph);
        VisibleRowRange range = new(fromIndex: 0, rowCount);

        // Only the upper part of the graph is in the row cache yet
        revisionGraph.CacheTo(currentRowIndex: 0, lastToCacheRowIndex: 0);
        int cachedRowCount = Enumerable.Range(0, rowCount).TakeWhile(rowIndex => revisionGraph.GetSegmentsForRow(rowIndex) is not null).Count();
        cachedRowCount.Should().BeInRange(1, rowCount - 1);

        // The last cached row cannot be rendered completely without the next row
        testAccessor.RenderGraphToCache(range, toRowIndex: rowCount - 1, _rowHeight);
        GetDrawnRows(testAccessor.GraphCache, rowCount).Should().Equal(Enumerable.Range(0, cachedRowCount - 1));

        // All rows are in the row cache now, so all rows must be rendered
        revisionGraph.LoadingCompleted();
        revisionGraph.CacheTo(currentRowIndex: rowCount - 1, lastToCacheRowIndex: rowCount - 1);
        revisionGraph.GetSegmentsForRow(rowCount - 1).Should().NotBeNull();

        testAccessor.RenderGraphToCache(range, toRowIndex: rowCount - 1, _rowHeight);
        GetDrawnRows(testAccessor.GraphCache, rowCount).Should().Equal(Enumerable.Range(0, rowCount));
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
