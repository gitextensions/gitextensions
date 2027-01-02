using GitExtensions.Extensibility.Git;
using GitUI.UserControls.RevisionGrid.Graph;

namespace GitUITests.UserControls.RevisionGrid.Graph;
public class RevisionGraphRowTests
{
    private RevisionGraphSegment _segment = new(parent: new(ObjectId.IndexId, guessScore: 0), child: new(ObjectId.WorkTreeId, guessScore: 0));
    private RevisionGraphSegment _segment1 = new(parent: new(ObjectId.Random(), guessScore: 0), child: new(ObjectId.Random(), guessScore: 0));
    private RevisionGraphSegment _segment2 = new(parent: new(ObjectId.Random(), guessScore: 0), child: new(ObjectId.Random(), guessScore: 0));

    [Test]
    public void MoveLanesRight_should_do_nothing_if_after_node_and_segments()
    {
        List<RevisionGraphSegment> segments = [];
        IRevisionGraphRow revisionGraphRow = new RevisionGraphRow(_segment.Child, segments, mergeGraphLanesHavingCommonParent: true);
        revisionGraphRow.GetLaneCount().Should().Be(1);

        revisionGraphRow.MoveLanesRight(1);

        revisionGraphRow.GetLaneCount().Should().Be(1);
        revisionGraphRow.Segments.Should().BeEmpty();
    }

    [Test]
    public void MoveLanesRight_should_move_just_revision_node([Values(-1, 0)] int fromLane)
    {
        List<RevisionGraphSegment> segments = [];
        IRevisionGraphRow revisionGraphRow = new RevisionGraphRow(_segment.Child, segments, mergeGraphLanesHavingCommonParent: true);
        revisionGraphRow.GetLaneCount().Should().Be(1);
        revisionGraphRow.GetCurrentRevisionLane().Should().Be(0);

        revisionGraphRow.MoveLanesRight(fromLane);

        revisionGraphRow.GetLaneCount().Should().Be(2);
        revisionGraphRow.Segments.Should().BeEmpty();
        revisionGraphRow.GetCurrentRevisionLane().Should().Be(1);
    }

    [TestCase(-1, 1)]
    [TestCase(0, 1)]
    [TestCase(1, 0)]
    [TestCase(2, 0)]
    public void MoveLanesRight_should_move_single_segment(int fromLane, int expectedLane)
    {
        List<RevisionGraphSegment> segments = [_segment];
        IRevisionGraphRow revisionGraphRow = new RevisionGraphRow(_segment.Child, segments, mergeGraphLanesHavingCommonParent: true);
        revisionGraphRow.GetLaneCount().Should().Be(segments.Count);

        revisionGraphRow.MoveLanesRight(fromLane);

        revisionGraphRow.GetLaneCount().Should().Be(fromLane >= segments.Count ? segments.Count : segments.Count + 1);
        revisionGraphRow.GetLaneForSegment(_segment).Index.Should().Be(expectedLane);
    }

    [TestCase(-1, 1, 2, 3)]
    [TestCase(0, 1, 2, 3)]
    [TestCase(1, 0, 2, 3)]
    [TestCase(2, 0, 1, 3)]
    [TestCase(3, 0, 1, 2)]
    [TestCase(4, 0, 1, 2)]
    public void MoveLanesRight_should_move_segments(int fromLane, int expectedLane, int expectedLane1, int expectedLane2)
    {
        List<RevisionGraphSegment> segments = [_segment, _segment1, _segment2];
        IRevisionGraphRow revisionGraphRow = new RevisionGraphRow(_segment.Child, segments, mergeGraphLanesHavingCommonParent: true);
        revisionGraphRow.GetLaneCount().Should().Be(3);

        revisionGraphRow.MoveLanesRight(fromLane);

        revisionGraphRow.GetLaneCount().Should().Be(fromLane >= segments.Count ? segments.Count : segments.Count + 1);
        revisionGraphRow.GetLaneForSegment(_segment).Index.Should().Be(expectedLane);
        revisionGraphRow.GetLaneForSegment(_segment1).Index.Should().Be(expectedLane1);
        revisionGraphRow.GetLaneForSegment(_segment2).Index.Should().Be(expectedLane2);
    }

    [TestCase(-1, 4, 1, 2, 3)]
    [TestCase(0, 1, 2, 3, 4)]
    [TestCase(0, 2, 1, 3, 4)]
    [TestCase(0, 3, 1, 2, 4)]
    [TestCase(0, 4, 1, 2, 3)]
    [TestCase(1, 0, 1, 2, 3)]
    [TestCase(1, 1, 0, 3, 4)]
    [TestCase(1, 2, 0, 3, 4)]
    [TestCase(1, 3, 0, 2, 4)]
    [TestCase(1, 4, 0, 2, 3)]
    [TestCase(2, 0, 1, 2, 3)]
    [TestCase(2, 1, 0, 2, 3)]
    [TestCase(2, 2, 0, 1, 4)]
    [TestCase(2, 3, 0, 1, 4)]
    [TestCase(2, 4, 0, 1, 3)]
    [TestCase(3, 0, 1, 2, 3)]
    [TestCase(3, 1, 0, 2, 3)]
    [TestCase(3, 2, 0, 1, 3)]
    [TestCase(3, 3, 0, 1, 2)]
    [TestCase(4, 3, 0, 1, 2)]
    public void MoveLanesRight_should_move_segments_twice(int fromLane1, int fromLane2, int expectedLane, int expectedLane1, int expectedLane2)
    {
        List<RevisionGraphSegment> segments = [_segment, _segment1, _segment2];
        IRevisionGraphRow revisionGraphRow = new RevisionGraphRow(_segment.Child, segments, mergeGraphLanesHavingCommonParent: true);
        revisionGraphRow.GetLaneCount().Should().Be(3);

        revisionGraphRow.MoveLanesRight(fromLane1);
        revisionGraphRow.MoveLanesRight(fromLane2);

        revisionGraphRow.GetLaneCount().Should().Be(expectedLane2 + 1);
        revisionGraphRow.GetLaneForSegment(_segment).Index.Should().Be(expectedLane);
        revisionGraphRow.GetLaneForSegment(_segment1).Index.Should().Be(expectedLane1);
        revisionGraphRow.GetLaneForSegment(_segment2).Index.Should().Be(expectedLane2);
    }

    [TestCase(0, 1, true)] // the gap at lane 1 absorbs the move
    [TestCase(0, 2, false)] // the second step would move the revision node
    [TestCase(2, 1, false)] // the lane of the revision node itself
    [TestCase(3, 1, false)]
    [TestCase(4, 2, true)] // right of the revision node
    public void LaneMayBeMoved_should_return_whether_the_fixed_revision_node_stays(int lane, int by, bool expected)
    {
        // Lanes: 0: _segment1, 1: gap, 2: _segment2, 3: revision node (fixed)
        RevisionGraphRow revisionGraphRow = CreateRowWithFixedRevisionLaneAndGap();
        revisionGraphRow.GetCurrentRevisionLane().Should().Be(3);

        revisionGraphRow.LaneMayBeMoved(lane, by).Should().Be(expected);

        // Verify the prediction by actually moving the lanes in a new row
        RevisionGraphRow movedRow = CreateRowWithFixedRevisionLaneAndGap();
        movedRow.MoveLanesRight(lane, by);
        (movedRow.GetCurrentRevisionLane() == 3).Should().Be(expected);

        RevisionGraphRow CreateRowWithFixedRevisionLaneAndGap()
        {
            RevisionGraphRevision revision = new(ObjectId.Random(), guessScore: 0);
            RevisionGraphSegment revisionSegment = new(parent: new(ObjectId.Random(), guessScore: 0), child: revision);
            RevisionGraphRow row = new(revision, [_segment1, _segment2, revisionSegment], mergeGraphLanesHavingCommonParent: true, revisionLaneIsFixed: true);
            row.GetCurrentRevisionLane().Should().Be(2);
            row.MoveLanesRight(1);
            return row;
        }
    }

    [TestCase(0, 1, true)] // the gap at lane 1 absorbs the move
    [TestCase(0, 2, false)] // the second step would move the placeholder
    [TestCase(2, 1, false)] // the revision node (not fixed) would push the placeholder
    [TestCase(3, 1, false)] // the lane of the placeholder itself
    [TestCase(4, 1, true)] // right of the placeholder
    public void LaneMayBeMoved_should_return_whether_a_segment_in_its_reserved_lane_stays(int lane, int by, bool expected)
    {
        // Lanes: 0: _segment1, 1: gap, 2: revision node (not fixed), 3: placeholder in its reserved lane 3
        RevisionGraphRow revisionGraphRow = CreateRowWithPlaceholderAndGap(out RevisionGraphSegment placeholder);

        revisionGraphRow.LaneMayBeMoved(lane, by).Should().Be(expected);

        // Verify the prediction by actually moving the lanes in a new row
        RevisionGraphRow movedRow = CreateRowWithPlaceholderAndGap(out RevisionGraphSegment movedPlaceholder);
        movedRow.MoveLanesRight(lane, by);
        (movedRow.GetLaneForSegment(movedPlaceholder).Index == 3).Should().Be(expected);

        RevisionGraphRow CreateRowWithPlaceholderAndGap(out RevisionGraphSegment placeholder)
        {
            RevisionGraphRevision revision = new(ObjectId.Random(), guessScore: 0);
            RevisionGraphSegment revisionSegment = new(parent: new(ObjectId.Random(), guessScore: 0), child: revision);
            placeholder = new(parent: new(ObjectId.Random(), guessScore: 0), child: null!) { ReservedLaneIndex = 3 };
            RevisionGraphRow row = new(revision, [_segment1, revisionSegment, placeholder], mergeGraphLanesHavingCommonParent: false, minimumRevisionLane: 2);
            row.GetLaneForSegment(_segment1).Index.Should().Be(0);
            row.GetCurrentRevisionLane().Should().Be(2);
            row.GetLaneForSegment(placeholder).Index.Should().Be(3);
            return row;
        }
    }

    [Test]
    public void Revision_node_should_be_placed_at_minimumRevisionLane_without_moving_the_lanes_to_its_right()
    {
        RevisionGraphRevision revision = new(ObjectId.Random(), guessScore: 0);
        RevisionGraphSegment revisionSegment = new(parent: new(ObjectId.Random(), guessScore: 0), child: revision);
        RevisionGraphSegment placeholder = new(parent: new(ObjectId.Random(), guessScore: 0), child: null!) { ReservedLaneIndex = 2 };

        RevisionGraphRow row = new(revision, [revisionSegment, placeholder], mergeGraphLanesHavingCommonParent: false, revisionLaneIsFixed: true, minimumRevisionLane: 1);

        row.GetCurrentRevisionLane().Should().Be(1);
        row.GetLaneForSegment(placeholder).Index.Should().Be(2);
        row.GetLaneCount().Should().Be(3);
    }
}
