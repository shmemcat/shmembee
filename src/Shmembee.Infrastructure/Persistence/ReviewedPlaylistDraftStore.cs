using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Xml;

namespace Shmembee.Infrastructure.Persistence
{
    public enum PersistedDraftFreshness
    {
        Current,
        StaleChecksums
    }

    [DataContract]
    public sealed class PersistedPlaylistReviewDraft
    {
        public PersistedPlaylistReviewDraft()
        {
            RowId = string.Empty;
            MusicBeePlaylistId = string.Empty;
            PhonePlaylistId = string.Empty;
            MusicBeeChecksum = string.Empty;
            PhoneChecksum = string.Empty;
            Action = string.Empty;
            IncludedOccurrenceKeys = new List<string>();
            PhoneOccurrenceKeys = new List<string>();
            OrderSide = string.Empty;
        }

        [DataMember(Order = 1)]
        public string RowId { get; set; }

        [DataMember(Order = 2, EmitDefaultValue = false)]
        public string MusicBeePlaylistId { get; set; }

        [DataMember(Order = 3, EmitDefaultValue = false)]
        public string PhonePlaylistId { get; set; }

        [DataMember(Order = 4)]
        public string MusicBeeChecksum { get; set; }

        [DataMember(Order = 5)]
        public string PhoneChecksum { get; set; }

        [DataMember(Order = 6)]
        public string Action { get; set; }

        [DataMember(Order = 7)]
        public List<string> IncludedOccurrenceKeys { get; set; }

        [DataMember(Order = 8, EmitDefaultValue = false)]
        public List<string> PhoneOccurrenceKeys { get; set; }

        [DataMember(Order = 9)]
        public string OrderSide { get; set; }

        [DataMember(Order = 10)]
        public bool IsConfirmed { get; set; }

        [DataMember(Order = 11)]
        public bool IsDeletion { get; set; }

        public PersistedDraftFreshness GetFreshness(
            string musicBeeChecksum,
            string phoneChecksum) =>
            string.Equals(MusicBeeChecksum, musicBeeChecksum, StringComparison.Ordinal)
            && string.Equals(PhoneChecksum, phoneChecksum, StringComparison.Ordinal)
                ? PersistedDraftFreshness.Current
                : PersistedDraftFreshness.StaleChecksums;
    }

    [DataContract]
    internal sealed class PersistedPlaylistReviewDraftDocument
    {
        public PersistedPlaylistReviewDraftDocument()
        {
            Version = 1;
            Drafts = new List<PersistedPlaylistReviewDraft>();
        }

        [DataMember(Order = 1)]
        public int Version { get; set; }

        [DataMember(Order = 2)]
        public List<PersistedPlaylistReviewDraft> Drafts { get; set; }
    }

    public sealed class ReviewedPlaylistDraftStore
    {
        private readonly object gate = new object();
        private readonly string path;

        public ReviewedPlaylistDraftStore(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("A reviewed-drafts path is required.", nameof(path));
            }

            this.path = Path.GetFullPath(path);
        }

        public IReadOnlyList<PersistedPlaylistReviewDraft> Load()
        {
            lock (gate)
            {
                return LoadCore();
            }
        }

        public void Save(IEnumerable<PersistedPlaylistReviewDraft> drafts)
        {
            if (drafts == null)
            {
                throw new ArgumentNullException(nameof(drafts));
            }

            lock (gate)
            {
                SaveCore(drafts);
            }
        }

        public void Delete(string rowId)
        {
            if (string.IsNullOrWhiteSpace(rowId))
            {
                return;
            }

            lock (gate)
            {
                SaveCore(LoadCore().Where(item =>
                    !string.Equals(item.RowId, rowId, StringComparison.Ordinal)));
            }
        }

        private IReadOnlyList<PersistedPlaylistReviewDraft> LoadCore()
        {
            if (!File.Exists(path))
            {
                return Array.Empty<PersistedPlaylistReviewDraft>();
            }

            try
            {
                using (MemoryStream stream = AtomicFileWriter.OpenJsonReadStream(path))
                {
                    var serializer = new DataContractJsonSerializer(
                        typeof(PersistedPlaylistReviewDraftDocument));
                    var document = serializer.ReadObject(stream)
                        as PersistedPlaylistReviewDraftDocument;
                    if (document == null || document.Version != 1)
                    {
                        return Array.Empty<PersistedPlaylistReviewDraft>();
                    }

                    return Validate(document.Drafts);
                }
            }
            catch (Exception exception) when (
                exception is SerializationException
                || exception is XmlException
                || exception is InvalidDataContractException)
            {
                return Array.Empty<PersistedPlaylistReviewDraft>();
            }
        }

        private void SaveCore(IEnumerable<PersistedPlaylistReviewDraft> drafts)
        {
            var document = new PersistedPlaylistReviewDraftDocument
            {
                Drafts = Validate(drafts)
            };
            AtomicFileWriter.Write(
                path,
                stream =>
                {
                    var serializer = new DataContractJsonSerializer(
                        typeof(PersistedPlaylistReviewDraftDocument));
                    serializer.WriteObject(stream, document);
                });
        }

        private static List<PersistedPlaylistReviewDraft> Validate(
            IEnumerable<PersistedPlaylistReviewDraft>? drafts)
        {
            var result = new Dictionary<string, PersistedPlaylistReviewDraft>(
                StringComparer.Ordinal);
            foreach (PersistedPlaylistReviewDraft draft in
                drafts ?? Enumerable.Empty<PersistedPlaylistReviewDraft>())
            {
                if (draft == null
                    || string.IsNullOrWhiteSpace(draft.RowId)
                    || string.IsNullOrWhiteSpace(draft.MusicBeeChecksum)
                    || string.IsNullOrWhiteSpace(draft.PhoneChecksum))
                {
                    continue;
                }

                string trimmedRowId = draft.RowId.Trim();
                result[trimmedRowId] = new PersistedPlaylistReviewDraft
                {
                    RowId = trimmedRowId,
                    MusicBeePlaylistId = draft.MusicBeePlaylistId?.Trim() ?? string.Empty,
                    PhonePlaylistId = draft.PhonePlaylistId?.Trim() ?? string.Empty,
                    MusicBeeChecksum = draft.MusicBeeChecksum,
                    PhoneChecksum = draft.PhoneChecksum,
                    Action = draft.Action?.Trim() ?? string.Empty,
                    IncludedOccurrenceKeys = (draft.IncludedOccurrenceKeys
                            ?? new List<string>())
                        .Where(item => !string.IsNullOrWhiteSpace(item))
                        .Distinct(StringComparer.Ordinal)
                        .ToList(),
                    PhoneOccurrenceKeys = (draft.PhoneOccurrenceKeys
                            ?? new List<string>())
                        .Where(item => !string.IsNullOrWhiteSpace(item))
                        .Distinct(StringComparer.Ordinal)
                        .ToList(),
                    OrderSide = draft.OrderSide?.Trim() ?? string.Empty,
                    IsConfirmed = draft.IsConfirmed,
                    IsDeletion = draft.IsDeletion
                };
            }

            return result.Values.OrderBy(item => item.RowId, StringComparer.Ordinal).ToList();
        }
    }
}
