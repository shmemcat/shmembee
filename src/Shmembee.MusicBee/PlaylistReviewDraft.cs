using System;
using System.Collections.Generic;
using System.Linq;
using Shmembee.Core.Reconciliation;
using Shmembee.Infrastructure.Persistence;

namespace MusicBeePlugin
{
    internal enum PlaylistLandingAction
    {
        None,
        TakeMusicBee,
        TakePhone,
        Custom
    }

    internal sealed class PlaylistReviewDraft
    {
        private PlaylistReviewDraft(HarnessPlaylistRow row)
        {
            RowId = row.RowId;
            MusicBeeChecksum = row.MusicBeeChecksum;
            PhoneChecksum = row.PhoneChecksum;
            MusicBeeOccurrenceKeys = new HashSet<string>(StringComparer.Ordinal);
            PhoneOccurrenceKeys = new HashSet<string>(StringComparer.Ordinal);
            HydrateOccurrenceChoices(row);
        }

        private PlaylistReviewDraft(PersistedPlaylistReviewDraft persisted)
        {
            RowId = persisted.RowId;
            MusicBeeChecksum = persisted.MusicBeeChecksum;
            PhoneChecksum = persisted.PhoneChecksum;
            MusicBeeOccurrenceKeys = new HashSet<string>(
                persisted.IncludedOccurrenceKeys ?? Enumerable.Empty<string>(),
                StringComparer.Ordinal);
            PhoneOccurrenceKeys = new HashSet<string>(
                persisted.PhoneOccurrenceKeys ?? Enumerable.Empty<string>(),
                StringComparer.Ordinal);
            Action = Enum.TryParse(
                persisted.Action,
                ignoreCase: false,
                out PlaylistLandingAction action)
                ? action
                : PlaylistLandingAction.None;
            IsConfirmed = persisted.IsConfirmed;
            OrderSide = Enum.TryParse(
                persisted.OrderSide,
                ignoreCase: false,
                out PlaylistSide orderSide)
                ? orderSide
                : (PlaylistSide?)null;
            IsDeletion = persisted.IsDeletion;
            HasHydratedOccurrenceChoices = Action == PlaylistLandingAction.Custom
                || MusicBeeOccurrenceKeys.Count > 0
                || PhoneOccurrenceKeys.Count > 0;
        }

        public bool HasHydratedOccurrenceChoices { get; private set; }

        public string RowId { get; }

        public string MusicBeeChecksum { get; }

        public string PhoneChecksum { get; }

        public PlaylistLandingAction Action { get; set; }

        public HashSet<string> MusicBeeOccurrenceKeys { get; }

        public HashSet<string> PhoneOccurrenceKeys { get; }

        public void HydrateOccurrenceChoicesIfNeeded(HarnessPlaylistRow row)
        {
            if (HasHydratedOccurrenceChoices || row?.Diff == null)
            {
                return;
            }

            HydrateOccurrenceChoices(row);
        }

        private void HydrateOccurrenceChoices(HarnessPlaylistRow row)
        {
            MusicBeeOccurrenceKeys.Clear();
            PhoneOccurrenceKeys.Clear();
            if (row.Diff != null)
            {
                foreach (PlaylistOccurrence item in row.Diff.Occurrences)
                {
                    if (item.DefaultChoice == OccurrenceChoice.MusicBee)
                    {
                        MusicBeeOccurrenceKeys.Add(item.Key);
                    }
                    else if (item.DefaultChoice == OccurrenceChoice.Phone)
                    {
                        PhoneOccurrenceKeys.Add(item.Key);
                    }
                }
            }

            HasHydratedOccurrenceChoices = true;
        }

        public OccurrenceChoice ChoiceFor(PlaylistOccurrence occurrence)
        {
            if (!HasHydratedOccurrenceChoices)
            {
                return occurrence.DefaultChoice;
            }

            if (MusicBeeOccurrenceKeys.Contains(occurrence.Key))
            {
                return OccurrenceChoice.MusicBee;
            }

            if (PhoneOccurrenceKeys.Contains(occurrence.Key))
            {
                return OccurrenceChoice.Phone;
            }

            return OccurrenceChoice.Exclude;
        }

        public void SetChoice(string occurrenceKey, OccurrenceChoice choice)
        {
            HasHydratedOccurrenceChoices = true;
            MusicBeeOccurrenceKeys.Remove(occurrenceKey);
            PhoneOccurrenceKeys.Remove(occurrenceKey);
            if (choice == OccurrenceChoice.MusicBee)
            {
                MusicBeeOccurrenceKeys.Add(occurrenceKey);
            }
            else if (choice == OccurrenceChoice.Phone)
            {
                PhoneOccurrenceKeys.Add(occurrenceKey);
            }
        }

        public IEnumerable<PlaylistOccurrenceDecision> DecisionsFor(
            IEnumerable<PlaylistOccurrence> occurrences) =>
            occurrences.Select(item => new PlaylistOccurrenceDecision(
                item.Key,
                ChoiceFor(item)));

        public PlaylistSide? OrderSide { get; set; }

        public bool IsConfirmed { get; set; }

        public bool IsStale { get; set; }

        public bool IsDeletion { get; set; }

        public static PlaylistReviewDraft Create(HarnessPlaylistRow row) =>
            new PlaylistReviewDraft(row);

        public static PlaylistReviewDraft? FromPersisted(
            PersistedPlaylistReviewDraft persisted)
        {
            if (persisted == null
                || string.IsNullOrWhiteSpace(persisted.RowId)
                || string.IsNullOrWhiteSpace(persisted.MusicBeeChecksum)
                || string.IsNullOrWhiteSpace(persisted.PhoneChecksum))
            {
                return null;
            }

            return new PlaylistReviewDraft(persisted);
        }

        public PersistedPlaylistReviewDraft ToPersisted() =>
            new PersistedPlaylistReviewDraft
            {
                RowId = RowId,
                MusicBeePlaylistId = RowId,
                PhonePlaylistId = RowId,
                MusicBeeChecksum = MusicBeeChecksum,
                PhoneChecksum = PhoneChecksum,
                Action = Action.ToString(),
                IncludedOccurrenceKeys = Action == PlaylistLandingAction.Custom
                    ? MusicBeeOccurrenceKeys.ToList()
                    : new List<string>(),
                PhoneOccurrenceKeys = Action == PlaylistLandingAction.Custom
                    ? PhoneOccurrenceKeys.ToList()
                    : new List<string>(),
                OrderSide = OrderSide?.ToString() ?? string.Empty,
                IsConfirmed = IsConfirmed,
                IsDeletion = IsDeletion
            };
    }
}
