using System.Diagnostics;
using GitExtensions.Extensibility;
using Microsoft;

namespace GitUI.UserControls.RevisionGrid.Graph;

public interface IRevisionGraphRow
{
    RevisionGraphRevision Revision { get; }
    IReadOnlyList<RevisionGraphSegment> Segments { get; }

    RevisionGraphSegment FirstParentOrSelf(RevisionGraphSegment segment);
    int GetCurrentRevisionLane();
    int GetLaneCount();
    Lane GetLaneForSegment(RevisionGraphSegment revisionGraphRevision);
    IEnumerable<RevisionGraphSegment> GetSegmentsForIndex(int index);
    void MoveLanesRight(int fromLane, int by = 1);
}

// The RevisionGraphRow contains an ordered list of Segments that crosses the row or connects to the revision in the row.
// The segments can be returned in the order how it is stored.
// Segments are not the same as lanes.A crossing segment is a lane, but multiple segments can connect to the revision.
// Therefore, a single lane can have multiple segments.
[DebuggerDisplay("{Revision}")]
public sealed class RevisionGraphRow : IRevisionGraphRow
{
    private static readonly Lane _noLane = new(Index: -1, LaneSharing.ExclusiveOrPrimary);

    /// <param name="minimumRevisionLane">The leftmost lane for the revision node, e.g. its reserved lane.
    ///  The lanes skipped to reach it are left as gaps, without moving the lanes to the right of the node.</param>
    public RevisionGraphRow(RevisionGraphRevision revision, IReadOnlyList<RevisionGraphSegment> segments, bool mergeGraphLanesHavingCommonParent,
        bool revisionLaneIsFixed = false, int minimumRevisionLane = 0)
    {
        Revision = revision;
        Segments = segments;
        _mergeGraphLanesHavingCommonParent = mergeGraphLanesHavingCommonParent;
        _revisionLaneIsFixed = revisionLaneIsFixed;
        _minimumRevisionLane = minimumRevisionLane;
    }

    public RevisionGraphRevision Revision { get; }

    public IReadOnlyList<RevisionGraphSegment> Segments { get; }

    private readonly bool _mergeGraphLanesHavingCommonParent;

    private readonly bool _revisionLaneIsFixed;

    private readonly int _minimumRevisionLane;

    /// <summary>
    /// This dictionary contains a cached list of all segments and the lane index the segment is in for this row.
    /// </summary>
    private Dictionary<RevisionGraphSegment, Lane>? _segmentLanes;

    /// <summary>
    /// Contains the gaps created by. <cref>MoveLanesRight</cref>
    /// </summary>
    private HashSet<int>? _gaps;

    /// <summary>
    /// The cached lanecount.
    /// </summary>
    private int _laneCount;

    /// <summary>
    /// The cached revisionlane.
    /// </summary>
    private int _revisionLane;

    // The row contains ordered segments. This method sorts the segments per lane.
    // Segments that cross this row (start above and end below) get there own private lane.
    // Segments that connect to the revision (node) for this row, share the same lane.
    // Building the segment lane cache is not very expensive, but since only a fraction of the rows will be rendered
    // we cache on demand.
    private void BuildSegmentLanes()
    {
        if (_segmentLanes is not null)
        {
            return;
        }

        // We do not want SegmentLanes to be built multiple times. Lock it.
        lock (Revision)
        {
            // Another thread could be waiting for the lock, while the _segmentLanes were being built. Check again if _segmentLanes is null.
            if (_segmentLanes is not null)
            {
                return;
            }

            _segmentLanes = new(capacity: Segments.Count);
            _laneCount = 0;
            _revisionLane = -1;
            bool hasStart = false;
            RevisionGraphSegment? latestEnd = null;

            foreach (RevisionGraphSegment segment in Segments)
            {
                _segmentLanes.Add(segment, CreateOrReuseLane(segment));
            }

            if (_revisionLane < 0)
            {
                _revisionLane = CreateRevisionLane();
            }

            return;

            Lane CreateOrReuseLane(RevisionGraphSegment segment)
            {
                // All segments that connect to the current revision are in the same lane.
                //              | | * |                               prev StartLane:   0                   1                   2               3
                //              | |/ /                                prev LaneSharing: ExclusiveOrPrimary, ExclusiveOrPrimary, DifferentStart, ExclusiveOrPrimary
                // start        * | |                                      StartLane:   0                   1                   1               2
                //              |/_/     <-- segment.Parent == Revision => LaneSharing: ExclusiveOrPrimary, DifferentStart,     Entire,         DifferentStart
                // center       *____    <-- this.Revision                 CenterLane:  _revisionLane                                           ^^^ impossible: would also be shared with lane 1
                //              |\ \ \   <-- segment.Child == Revision  => LaneSharing: ExclusiveOrPrimary, DifferentEnd, DifferentEnd, DifferentEnd (never entirely shared)
                // end          | | * |                                    EndLane:     0                   1             2             3

                if (segment.Child == Revision)
                {
                    // The current segment starts at the revision of this row. Store the revision lane.
                    if (_revisionLane < 0)
                    {
                        _revisionLane = CreateRevisionLane();
                    }

                    segment.IsSecondarySharedLaneAtLeastSinceScore = int.MaxValue;
                    LaneSharing laneSharing;
                    if (!hasStart)
                    {
                        hasStart = true;
                        laneSharing = LaneSharing.ExclusiveOrPrimary;
                    }
                    else
                    {
                        laneSharing = LaneSharing.DifferentEnd;
                    }

                    return new Lane(_revisionLane, laneSharing);
                }

                if (segment.Parent == Revision)
                {
                    // The current segment ends at the revision of this row. Store the revision lane.
                    if (_revisionLane < 0)
                    {
                        _revisionLane = CreateRevisionLane();
                    }

                    // prev start   | | *                                 prev StartLane:   0                   1                   2
                    //              | |/                                  prev LaneSharing: ExclusiveOrPrimary, ExclusiveOrPrimary, DifferentStart
                    // prev center  * |                                        StartLane:   0                   1                   1
                    //              |/       <-- segment.Parent == Revision => LaneSharing: ExclusiveOrPrimary, DifferentStart,     Entire
                    // prev end     *        <-- this.Revision                 CenterLane:  _revisionLane
                    LaneSharing laneSharing;
                    if (latestEnd is null)
                    {
                        segment.IsSecondarySharedLaneAtLeastSinceScore = int.MaxValue;
                        laneSharing = LaneSharing.ExclusiveOrPrimary;
                    }
                    else
                    {
                        laneSharing = SecondarySharing(segment, null, Revision.Score);
                    }

                    if (!segment.IsReservedLanePlaceholder)
                    {
                        latestEnd = segment;
                    }

                    return new Lane(_revisionLane, laneSharing);
                }

                // This is a crossing lane. We could not merge it in the lane with this row's revision.

                // Try to detect this:
                // | * | |
                // | | | |
                // * | | |
                // | | | |
                // | | | | <-- this is the row we are processing
                // |/_/_/
                // *       <-- same parent, not on current row
                //
                // And change it into this, by merging the segments in a singe lane:
                // | * |
                // | |/    <-- LaneSharing: ExclusiveOrPrimary, ExclusiveOrPrimary, DifferentStart, Entire
                // * |     <-- (previous row: merge into a singe lane to simplify graph - added here just for LaneSharing value)
                // |/      <-- LaneSharing: ExclusiveOrPrimary, DifferentStart,     Entire,         Entire
                // |       <-- processed row: merge into a singe lane to simplify graph
                // |
                // *
                if (_mergeGraphLanesHavingCommonParent)
                {
                    // Check for a placeholder segment matching this segment's parent.
                    int placeholderLane = -1;
                    bool usePlaceholderLane = false;
                    foreach ((RevisionGraphSegment? otherSegment, Lane lane) in _segmentLanes)
                    {
                        if (otherSegment.IsReservedLanePlaceholder && otherSegment.Parent == segment.Parent)
                        {
                            // If segment may use the reserved lane, it should, otherwise it may not
                            placeholderLane = lane.Index;
                            usePlaceholderLane = segment.MayUseReservedLane;
                            break;
                        }
                    }

                    for (int i = _segmentLanes.Count - 1; i >= 0; i--)
                    {
                        RevisionGraphSegment otherSegment = Segments[i];
                        Lane lane = _segmentLanes[otherSegment];

                        // If there is another segment with the same parent, and it is not this row's revision, merge into one lane.
                        if (lane.Index != _revisionLane && otherSegment.Parent == segment.Parent && !segment.IsReservedLanePlaceholder
                            && (lane.Index == placeholderLane) == usePlaceholderLane)
                        {
                            return new Lane(lane.Index, SecondarySharing(segment, otherSegment, Revision.Score));
                        }
                    }
                }
                else if (segment.ReservedLaneIndex < int.MaxValue)
                {
                    // Merge lane for segments with the same reserved lane index
                    foreach ((RevisionGraphSegment? otherSegment, Lane lane) in _segmentLanes)
                    {
                        if (lane.Index != _revisionLane && otherSegment.Parent == segment.Parent
                            && otherSegment.ReservedLaneIndex == segment.ReservedLaneIndex)
                        {
                            return new Lane(lane.Index, SecondarySharing(segment, otherSegment, Revision.Score));
                        }
                    }
                }

                // Segment has not been assigned a lane yet
                segment.IsSecondarySharedLaneAtLeastSinceScore = int.MaxValue;

                Lane result = new(CreateLane(), LaneSharing.ExclusiveOrPrimary);
                while (segment.ReservedLaneIndex < int.MaxValue && result.Index < segment.ReservedLaneIndex)
                {
                    // Push segment with reserved lane to the correct lane, leaving a gap
                    (_gaps ??= []).Add(result.Index);
                    result = new(CreateLane(), LaneSharing.ExclusiveOrPrimary);
                }

                return result;

                // Returns the LaneSharing value for 'segment'.
                // 'otherSegment' is the last segment that was assigned to the same lane as 'segment', or null if this is the first segment in the lane.
                static LaneSharing SecondarySharing(RevisionGraphSegment segment, RevisionGraphSegment? otherSegment, int revisionScore)
                {
                    if (otherSegment?.IsReservedLanePlaceholder == true)
                    {
                        // A placeholder cannot be the true primary, so this segment is
                        return LaneSharing.ExclusiveOrPrimary;
                    }

                    if (revisionScore > segment.IsSecondarySharedLaneAtLeastSinceScore)
                    {
                        return LaneSharing.Entire;
                    }

                    segment.IsSecondarySharedLaneAtLeastSinceScore = Math.Min(segment.IsSecondarySharedLaneAtLeastSinceScore, revisionScore);
                    return LaneSharing.DifferentStart;
                }
            }

            int CreateLane()
            {
                return _laneCount++;
            }

            int CreateRevisionLane()
            {
                int lane = CreateLane();
                while (lane < _minimumRevisionLane)
                {
                    // Leave a gap, as if the node had been moved right by MoveLanesRight()
                    (_gaps ??= []).Add(lane);
                    lane = CreateLane();
                }

                return lane;
            }
        }
    }

    public int GetCurrentRevisionLane()
    {
        BuildSegmentLanes();
        return Math.Max(0, _revisionLane);
    }

    public int GetLaneCount()
    {
        BuildSegmentLanes();
        return _laneCount;
    }

    public IEnumerable<RevisionGraphSegment> GetSegmentsForIndex(int index)
    {
        BuildSegmentLanes();
        foreach (KeyValuePair<RevisionGraphSegment, Lane> keyValue in _segmentLanes!)
        {
            if (keyValue.Value.Index == index)
            {
                yield return keyValue.Key;
            }
        }
    }

    public Lane GetLaneForSegment(RevisionGraphSegment revisionGraphRevision)
    {
        BuildSegmentLanes();
        if (_segmentLanes!.TryGetValue(revisionGraphRevision, out Lane lane))
        {
            return lane;
        }

        return _noLane;
    }

    /// <summary>
    ///  Returns true if the lane may be moved to the right by <paramref name="by"/> lanes using <see cref="MoveLanesRight(int, int)"/>.
    ///  Return false if moving the lane is not allowed because this would move the revision node,
    ///  which is fixed in a reserved lane, or a segment in its reserved lane (e.g. a placeholder).
    /// </summary>
    public bool LaneMayBeMoved(int lane, int by = 1)
    {
        BuildSegmentLanes();
        if (by <= 0)
        {
            return true;
        }

        // Each step of the move uses up the next gap to the right.
        // So the lanes from 'lane' up to the by-th gap to the right are moved.
        int[] gapsToTheRight = _gaps is null ? [] : [.. _gaps.Where(gap => gap > lane).Order()];
        int endOfMovedLanes = by <= gapsToTheRight.Length ? gapsToTheRight[by - 1] : int.MaxValue;

        if (_revisionLaneIsFixed && _revisionLane >= lane && _revisionLane < endOfMovedLanes)
        {
            return false;
        }

        foreach ((RevisionGraphSegment segment, Lane segmentLane) in _segmentLanes!)
        {
            if (segment.ReservedLaneIndex == segmentLane.Index && segmentLane.Index >= lane && segmentLane.Index < endOfMovedLanes)
            {
                return false;
            }
        }

        return true;
    }

    public void MoveLanesRight(int fromLane, int by)
    {
        for (; by > 0; --by, ++fromLane)
        {
            MoveLanesRight(fromLane);
        }
    }

    public void MoveLanesRight(int fromLane)
    {
        int nextGap = _gaps?.Min(lane => lane > fromLane ? lane : null) ?? int.MaxValue;

        if (_revisionLane >= fromLane && _revisionLane < nextGap)
        {
            ++_revisionLane;
        }

        Validates.NotNull(_segmentLanes);
        RevisionGraphSegment[] segmentsToBeMoved = [.. _segmentLanes.Where(keyValue => keyValue.Value.Index >= fromLane && keyValue.Value.Index < nextGap).Select(keyValue => keyValue.Key)];
        if (segmentsToBeMoved.Length == 0 && _revisionLane < fromLane)
        {
            return;
        }

        _gaps ??= [];
        _gaps.Add(fromLane);
        if (nextGap < int.MaxValue)
        {
            _gaps.Remove(nextGap);
        }
        else
        {
            ++_laneCount;
        }

        foreach (RevisionGraphSegment segment in segmentsToBeMoved)
        {
            Lane lane = _segmentLanes[segment];
            _segmentLanes[segment] = new Lane(lane.Index + 1, lane.Sharing);
        }
    }

    /// <summary>
    /// Determines the segment leading to the row's first parent.
    /// </summary>
    /// <returns>
    /// The segment leading to this row's first parent (if any) if this row is the parent row of <paramref name="segment"/>;
    /// otherwise, the supplied <paramref name="segment"/>.
    /// </returns>
    public RevisionGraphSegment FirstParentOrSelf(RevisionGraphSegment segment)
    {
        if (segment.Parent != Revision
            || GetLaneForSegment(segment).Sharing != LaneSharing.ExclusiveOrPrimary)
        {
            return segment;
        }

        return Segments.FirstOrDefault(s => s.Child == Revision, defaultValue: segment);
    }

    internal TestAccessor GetTestAccessor() => new(this);

    internal readonly struct TestAccessor(RevisionGraphRow row)
    {
        public IReadOnlySet<int> Gaps
        {
            get
            {
                row.BuildSegmentLanes();
                return row._gaps ?? [];
            }
        }
    }
}
