using System;

namespace Shmembee.Core.Playlists
{
    public sealed class TrackIdentity : IEquatable<TrackIdentity>
    {
        public TrackIdentity(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new ArgumentException(
                    "A track identity value is required.",
                    nameof(value));
            }

            Value = value;
        }

        public string Value { get; }

        public bool Equals(TrackIdentity? other) =>
            other != null
            && string.Equals(Value, other.Value, StringComparison.Ordinal);

        public override bool Equals(object? obj) => Equals(obj as TrackIdentity);

        public override int GetHashCode() =>
            StringComparer.Ordinal.GetHashCode(Value);

        public override string ToString() => Value;
    }
}
