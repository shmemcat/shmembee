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
                        ? OccurrenceChoice.MusicBee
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
            List<string> resultKeys = sourceOrder.Where(selected.ContainsKey).ToList();
            var resultSet = new HashSet<string>(resultKeys, StringComparer.Ordinal);
            for (int sourceIndex = 0; sourceIndex < alternateOrder.Count; sourceIndex++)
            {
                string key = alternateOrder[sourceIndex];
                if (!selected.ContainsKey(key) || !resultSet.Add(key))
                {
                    continue;
                }

                InsertByNearestAnchor(resultKeys, resultSet, alternateOrder, sourceIndex, key);
            }

            return new PlaylistBuildResult(resultKeys.Select(key => selected[key]), reasons);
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
            List<string> result,
            HashSet<string> resultSet,
            IReadOnlyList<string> sourceOrder,
            int sourceIndex,
            string key)
        {
            if (result.Count == 0)
            {
                result.Add(key);
                return;
            }

            int maxDistance = Math.Max(sourceIndex, sourceOrder.Count - 1 - sourceIndex);
            for (int distance = 1; distance <= maxDistance; distance++)
            {
                int previousIndex = sourceIndex - distance;
                if (previousIndex >= 0 && resultSet.Contains(sourceOrder[previousIndex]))
                {
                    int previousResult = result.IndexOf(sourceOrder[previousIndex]);
                    if (previousResult >= 0)
                    {
                        result.Insert(previousResult + 1, key);
                        return;
                    }
                }

                int nextIndex = sourceIndex + distance;
                if (nextIndex < sourceOrder.Count && resultSet.Contains(sourceOrder[nextIndex]))
                {
                    int nextResult = result.IndexOf(sourceOrder[nextIndex]);
                    if (nextResult >= 0)
                    {
                        result.Insert(nextResult, key);
                        return;
                    }
                }
            }

            result.Add(key);
        }
    }
}
