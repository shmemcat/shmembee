using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace Shmembee.Core.Reconciliation
{
    public sealed class PlaylistOccurrenceDecision
    {
        public PlaylistOccurrenceDecision(string occurrenceKey, OccurrenceChoice choice)
        {
            OccurrenceKey = !string.IsNullOrWhiteSpace(occurrenceKey)
                ? occurrenceKey
                : throw new ArgumentException("An occurrence key is required.", nameof(occurrenceKey));
            Choice = choice;
        }

        public string OccurrenceKey { get; }

        public OccurrenceChoice Choice { get; }
    }

    public sealed class PlaylistBuildResult
    {
        internal PlaylistBuildResult(
            IEnumerable<PlaylistSideEntry> entries,
            IEnumerable<string> blockedReasons)
        {
            Entries = new ReadOnlyCollection<PlaylistSideEntry>(entries.ToList());
            BlockedReasons = new ReadOnlyCollection<string>(blockedReasons.ToList());
        }

        public IReadOnlyList<PlaylistSideEntry> Entries { get; }

        public IReadOnlyList<string> BlockedReasons { get; }

        public bool IsBlocked => BlockedReasons.Count != 0;
    }

    public sealed class PlaylistResultBuilder
    {
        public static PlaylistBuildResult TakeCompleteSide(
            PlaylistDiff diff,
            PlaylistSide membershipSide,
            PlaylistSide orderSide) =>
            Build(diff, membershipSide, orderSide, null);

        public static PlaylistBuildResult BuildCustom(
            PlaylistDiff diff,
            IEnumerable<PlaylistOccurrenceDecision> decisions,
            PlaylistSide? orderSide)
        {
            if (decisions == null)
            {
                throw new ArgumentNullException(nameof(decisions));
            }

            var choices = decisions.ToDictionary(
                decision => decision.OccurrenceKey,
                decision => decision.Choice,
                StringComparer.Ordinal);
            return Build(diff, null, orderSide, choices);
        }

        private static PlaylistBuildResult Build(
            PlaylistDiff diff,
            PlaylistSide? completeSide,
            PlaylistSide? orderSide,
            Dictionary<string, OccurrenceChoice>? choices)
        {
            if (diff == null)
            {
                throw new ArgumentNullException(nameof(diff));
            }

            var selected = new Dictionary<string, PlaylistSideEntry>(StringComparer.Ordinal);
            var reasons = new List<string>();
            foreach (PlaylistOccurrence occurrence in diff.Occurrences)
            {
                OccurrenceChoice choice = completeSide.HasValue
                    ? completeSide == PlaylistSide.MusicBee
                        ? (occurrence.Membership == OccurrenceMembership.Both
                            && occurrence.IsChoiceBlocked(OccurrenceChoice.MusicBee, out _)
                            && !occurrence.IsChoiceBlocked(OccurrenceChoice.Phone, out _)
                            ? OccurrenceChoice.Phone
                            : OccurrenceChoice.MusicBee)
                        : OccurrenceChoice.Phone
                    : choices != null && choices.TryGetValue(occurrence.Key, out OccurrenceChoice configured)
                        ? configured
                        : OccurrenceChoice.Exclude;

                if (occurrence.IsChoiceBlocked(choice, out string? reason))
                {
                    reasons.Add(occurrence.Key + ": " + reason);
                    continue;
                }

                PlaylistSideEntry? entry = ChooseEntry(occurrence, choice);
                if (entry != null)
                {
                    selected.Add(occurrence.Key, entry);
                }
            }

            if (reasons.Count != 0)
            {
                return new PlaylistBuildResult(Array.Empty<PlaylistSideEntry>(), reasons);
            }

            if (!orderSide.HasValue)
            {
                List<string> combinedOrder = diff.MusicBeeOrder
                    .Concat(diff.PhoneOrder)
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
                var matchingKeys = new HashSet<string>(
                    diff.Occurrences
                        .Where(item => item.Membership == OccurrenceMembership.Both)
                        .Select(item => item.Key),
                    StringComparer.Ordinal);
                List<string> appendedResultKeys = combinedOrder
                    .Where(key => selected.ContainsKey(key) && matchingKeys.Contains(key))
                    .Concat(combinedOrder.Where(key =>
                        selected.ContainsKey(key) && !matchingKeys.Contains(key)))
                    .ToList();
                return new PlaylistBuildResult(
                    appendedResultKeys.Select(key => selected[key]),
                    reasons);
            }

            IReadOnlyList<string> sourceOrder = orderSide == PlaylistSide.MusicBee
                ? diff.MusicBeeOrder
                : diff.PhoneOrder;
            IReadOnlyList<string> alternateOrder = orderSide == PlaylistSide.MusicBee
                ? diff.PhoneOrder
                : diff.MusicBeeOrder;
            var resultList = new LinkedList<string>();
            var nodeByKey = new Dictionary<string, LinkedListNode<string>>(StringComparer.Ordinal);
            foreach (string key in sourceOrder)
            {
                if (selected.ContainsKey(key) && !nodeByKey.ContainsKey(key))
                {
                    nodeByKey[key] = resultList.AddLast(key);
                }
            }

            for (int sourceIndex = 0; sourceIndex < alternateOrder.Count; sourceIndex++)
            {
                string key = alternateOrder[sourceIndex];
                if (!selected.ContainsKey(key) || nodeByKey.ContainsKey(key))
                {
                    continue;
                }

                InsertByNearestAnchor(resultList, nodeByKey, alternateOrder, sourceIndex, key);
            }

            return new PlaylistBuildResult(resultList.Select(key => selected[key]), reasons);
        }

        private static PlaylistSideEntry? ChooseEntry(
            PlaylistOccurrence occurrence,
            OccurrenceChoice choice)
        {
            switch (choice)
            {
                case OccurrenceChoice.MusicBee:
                    return occurrence.MusicBeeEntry;
                case OccurrenceChoice.Phone:
                    return occurrence.PhoneEntry;
                case OccurrenceChoice.Include:
                    if (occurrence.MusicBeeEntry != null
                        && !PlaylistOccurrence.IsEntryBlocked(occurrence.MusicBeeEntry, out _))
                    {
                        return occurrence.MusicBeeEntry;
                    }

                    if (occurrence.PhoneEntry != null
                        && !PlaylistOccurrence.IsEntryBlocked(occurrence.PhoneEntry, out _))
                    {
                        return occurrence.PhoneEntry;
                    }

                    return occurrence.MusicBeeEntry ?? occurrence.PhoneEntry;
                case OccurrenceChoice.Exclude:
                    return null;
                default:
                    throw new ArgumentOutOfRangeException(nameof(choice));
            }
        }

        private static void InsertByNearestAnchor(
            LinkedList<string> result,
            Dictionary<string, LinkedListNode<string>> nodeByKey,
            IReadOnlyList<string> sourceOrder,
            int sourceIndex,
            string key)
        {
            if (result.Count == 0)
            {
                nodeByKey[key] = result.AddLast(key);
                return;
            }

            int maxDistance = Math.Max(sourceIndex, sourceOrder.Count - 1 - sourceIndex);
            for (int distance = 1; distance <= maxDistance; distance++)
            {
                int previousIndex = sourceIndex - distance;
                if (previousIndex >= 0
                    && nodeByKey.TryGetValue(sourceOrder[previousIndex], out LinkedListNode<string>? previousNode))
                {
                    nodeByKey[key] = result.AddAfter(previousNode, key);
                    return;
                }

                int nextIndex = sourceIndex + distance;
                if (nextIndex < sourceOrder.Count
                    && nodeByKey.TryGetValue(sourceOrder[nextIndex], out LinkedListNode<string>? nextNode))
                {
                    nodeByKey[key] = result.AddBefore(nextNode, key);
                    return;
                }
            }

            nodeByKey[key] = result.AddLast(key);
        }
    }
}
