namespace GitUI.UserControls.RevisionGrid.Graph;

internal interface ILaneNodeLocator
{
    (RevisionGraphRevision? revision, bool isAtNode, RevisionGraphRevision? singleChild) FindPrevNode(int rowIndex, int lane);
}

internal sealed class LaneNodeLocator : ILaneNodeLocator
{
    private readonly IRevisionGraphRowProvider _revisionGraphRowProvider;

    public static readonly (RevisionGraphRevision?, bool, RevisionGraphRevision?) NotFoundResult = (null, false, null);

    public LaneNodeLocator(IRevisionGraphRowProvider revisionGraphRowProvider)
    {
        _revisionGraphRowProvider = revisionGraphRowProvider;
    }

    public (RevisionGraphRevision? revision, bool isAtNode, RevisionGraphRevision? singleChild) FindPrevNode(int rowIndex, int lane)
    {
        if (rowIndex < 0 || lane < 0)
        {
            // as unlikely as it may be...
            // don't throw, just pretend we couldn't find it
            return NotFoundResult;
        }

        IRevisionGraphRow? row = _revisionGraphRowProvider.GetSegmentsForRow(rowIndex);
        if (row is null)
        {
            return NotFoundResult;
        }

        if (row.GetCurrentRevisionLane() == lane)
        {
            return (row.Revision, isAtNode: true, singleChild: null);
        }

        // Reserved lane placeholders are invisible, so they must not be found either
        List<RevisionGraphSegment> segmentsForLane = row.GetSegmentsForIndex(lane).Where(segment => !segment.IsReservedLanePlaceholder).ToList();
        if (segmentsForLane.Count > 0)
        {
            RevisionGraphSegment firstSegment = segmentsForLane[0];
            RevisionGraphRevision firstParent = firstSegment.Parent;
#if DEBUG
            if (segmentsForLane.Any(segment => segment.Parent != firstParent))
            {
                throw new Exception(string.Format("All segments for a lane should have the same parent.\n"
                                                  + "Not fulfilled for rowIndex {0} lane {1} with {2} segments.",
                                                  rowIndex, lane, segmentsForLane.Count));
            }
#endif
            return (firstParent, isAtNode: false, firstSegment.Child);
        }

        return NotFoundResult;
    }
}
