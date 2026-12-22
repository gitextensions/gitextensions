using GitExtensions.Extensibility.Git;
using GitUI.UserControls.RevisionGrid.Graph;
using NSubstitute;

namespace GitUITests.UserControls.RevisionGrid.Graph;
public class LaneNodeLocatorTests
{
    private IRevisionGraphRowProvider _revisionGraphRowProvider = null!;
    private LaneNodeLocator _laneNodeLocator = null!;

    [SetUp]
    public void Setup()
    {
        _revisionGraphRowProvider = Substitute.For<IRevisionGraphRowProvider>();
        _laneNodeLocator = new LaneNodeLocator(_revisionGraphRowProvider);
    }

    private RevisionGraphRevision SetupLaneRow(int row, int lane, int laneCount, int nodeLane = -1, RevisionGraphSegment firstSegment = null!, RevisionGraphRevision child = null!)
    {
        RevisionGraphRevision node = new(ObjectId.WorkTreeId, 0);
        IRevisionGraphRow revisionGraphRow = Substitute.For<IRevisionGraphRow>();

        List<RevisionGraphSegment> segments = [];
        if (firstSegment is not null)
        {
            segments.Add(firstSegment);
        }

        if (lane < laneCount)
        {
            revisionGraphRow.GetSegmentsForIndex(lane).Returns(segments);
        }

        revisionGraphRow.GetCurrentRevisionLane().Returns(nodeLane);
        if (lane == nodeLane)
        {
            revisionGraphRow.Revision.Returns(node);
        }
        else
        {
            segments.Add(new RevisionGraphSegment(node, child));
        }

        _revisionGraphRowProvider.GetSegmentsForRow(row).Returns(x => revisionGraphRow);
        return node;
    }

    [Test]
    public void FindPrevNode_should_return_null_if_lane_negative()
    {
        _laneNodeLocator.FindPrevNode(0, -1).Should().Be((null, false, null));
    }

    [Test]
    public void FindPrevNode_should_return_null_if_rowIndex_negative()
    {
        _laneNodeLocator.FindPrevNode(-1, 0).Should().Be((null, false, null));
    }

    [Test]
    public void FindPrevNode_should_return_null_if_model_does_not_have_row()
    {
        const int row = 100;
        _revisionGraphRowProvider.GetSegmentsForRow(row).Returns(x => null);
        _laneNodeLocator.FindPrevNode(row, 0).Should().Be((null, false, null));
    }

    [Test]
    public void FindPrevNode_should_return_null_if_rowIndex_exceeds_model_row_count()
    {
        // It is not up to FindPrevNode() to check this, because:
        // The model does not provide a property "Count". Tough it returns null in this case.
        FindPrevNode_should_return_null_if_model_does_not_have_row();
    }

    [Test]
    public void FindPrevNode_should_return_the_node_if_it_is_at_the_node_lane_although_lane_count_is_0()
    {
        const int row = 100;
        const int lane = 0;
        RevisionGraphRevision node = SetupLaneRow(row, lane, laneCount: 0, nodeLane: lane);

        // row.GetCurrentRevisionLane() == lane
        _laneNodeLocator.FindPrevNode(row, lane).Should().Be((node, true, null));
    }

    [Test]
    public void FindPrevNode_should_return_null_if_lane_exceeds_lane_count_and_lane_is_not_the_node_lane()
    {
        const int row = 100;
        const int lane = 10;
        SetupLaneRow(row, lane, laneCount: lane);

        // lane >= _revisionGraphRowProvider.GetSegmentsForRow(rowIndex).Count
        _laneNodeLocator.FindPrevNode(row, lane).Should().Be((null, false, null));
    }

    [Test]
    public void FindPrevNode_should_return_null_if_there_is_no_lane_info()
    {
        const int row = 100;
        const int lane = 3;
        SetupLaneRow(row, lane, laneCount: lane + 1);
        _revisionGraphRowProvider!.GetSegmentsForRow(row)!.GetSegmentsForIndex(lane).Returns(x => new List<RevisionGraphSegment>());

        // segmentsForLane.Count() <= 0
        _laneNodeLocator.FindPrevNode(row, lane).Should().Be((null, false, null));
    }

    [Test]
    public void FindPrevNode_should_return_the_parent_node_of_the_single_segment()
    {
        const int row = 100;
        const int lane = 3;
        RevisionGraphRevision childNode = new(ObjectId.WorkTreeId, 0);
        RevisionGraphRevision laneNode = SetupLaneRow(row, lane, laneCount: lane + 1, child: childNode);

        // innermost "return"
        _laneNodeLocator.FindPrevNode(row, lane).Should().Be((laneNode, false, childNode));
    }

    [Test]
    public void FindPrevNode_should_return_null_if_the_lane_contains_only_a_reserved_lane_placeholder()
    {
        const int row = 100;
        const int lane = 3;

        // The segment without child is an invisible placeholder for an empty reserved lane
        SetupLaneRow(row, lane, laneCount: lane + 1, child: null!);

        _laneNodeLocator.FindPrevNode(row, lane).Should().Be((null, false, null));
    }

    [Test]
    public void FindPrevNode_should_ignore_a_reserved_lane_placeholder_sharing_the_lane_with_a_merge()
    {
        const int row = 100;
        const int lane = 3;
        RevisionGraphRevision childNode = new(ObjectId.WorkTreeId, 0);
        RevisionGraphRevision laneNode = SetupLaneRow(row, lane, laneCount: lane + 1, child: childNode);

        // A placeholder listed first for the lane, with the same parent as the merge
        RevisionGraphSegment placeholder = new(laneNode, null!);
        List<RevisionGraphSegment> segments = [placeholder, .. _revisionGraphRowProvider.GetSegmentsForRow(row)!.GetSegmentsForIndex(lane)];
        _revisionGraphRowProvider.GetSegmentsForRow(row)!.GetSegmentsForIndex(lane).Returns(segments);

        _laneNodeLocator.FindPrevNode(row, lane).Should().Be((laneNode, false, childNode));
    }

    [Test]
    public void FindPrevNode_should_return_the_parent_and_child_nodes_of_the_single_segment()
    {
        const int row = 100;
        const int lane = 3;
        RevisionGraphRevision childNode = new(ObjectId.WorkTreeId, 0);
        RevisionGraphRevision laneNode = SetupLaneRow(row, lane, laneCount: lane + 1, child: childNode);

        // innermost "return"
        _laneNodeLocator.FindPrevNode(row, lane).Should().Be((laneNode, false, childNode));
    }

    [Test]
    public void FindPrevNode_should_return_the_parent_node_of_the_first_segment_and_throw_in_debug_build()
    {
        const int row = 100;
        const int lane = 3;
        RevisionGraphRevision parentNode = new(ObjectId.IndexId, 0);
        RevisionGraphRevision childNode = new(ObjectId.WorkTreeId, 0);
        RevisionGraphSegment segment = new(parentNode, childNode);
        RevisionGraphRevision laneNode = SetupLaneRow(row, lane, laneCount: lane + 1, firstSegment: segment, child: childNode);

#if !DEBUG
        // innermost "return" in RELEASE build
        _laneNodeLocator.FindPrevNode(row, lane).Should().Be((parentNode, false, segment.Child));
#else
        try
        {
            // Exception before innermost "return" in DEBUG build
            _laneNodeLocator.FindPrevNode(row, lane).Should().Be((parentNode, false, null));
            throw new AssertionException("The debug build should throw an exception!");
        }
        catch (Exception x)
        {
            x.Message.Should().Be(string.Format("All segments for a lane should have the same parent.\n"
                                                + "Not fulfilled for rowIndex {0} lane {1} with {2} segments.",
                                                row, lane, 2));
        }
#endif
    }
}
