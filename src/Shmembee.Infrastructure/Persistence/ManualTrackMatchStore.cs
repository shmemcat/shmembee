using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Xml;
using Shmembee.Core.Paths;

namespace Shmembee.Infrastructure.Persistence
{
    public sealed class ManualTrackMatchStore
    {
        private readonly object gate = new object();
        private readonly string path;

        public ManualTrackMatchStore(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("A manual-track-matches path is required.", nameof(path));
            }

            this.path = Path.GetFullPath(path);
        }

        public IReadOnlyDictionary<string, string> Load()
        {
            lock (gate)
            {
                return LoadCore();
            }
        }

        public void Save(string phonePath, string musicBeeUrl)
        {
            if (string.IsNullOrWhiteSpace(musicBeeUrl))
            {
                throw new ArgumentException("Select a MusicBee track to match.", nameof(musicBeeUrl));
            }

            string normalizedPhonePath = TrackPathNormalizer.NormalizePhonePath(phonePath);
            lock (gate)
            {
                Dictionary<string, string> matches = LoadCore();
                matches[normalizedPhonePath] = musicBeeUrl;
                WriteCore(matches);
            }
        }

        public bool Remove(string phonePath)
        {
            string normalizedPhonePath = TrackPathNormalizer.NormalizePhonePath(phonePath);
            lock (gate)
            {
                Dictionary<string, string> matches = LoadCore();
                if (!matches.Remove(normalizedPhonePath))
                {
                    return false;
                }

                WriteCore(matches);
                return true;
            }
        }

        private Dictionary<string, string> LoadCore()
        {
            var matches = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!File.Exists(path))
            {
                return matches;
            }

            try
            {
                using (MemoryStream stream = AtomicFileWriter.OpenJsonReadStream(path))
                {
                    var serializer = new DataContractJsonSerializer(typeof(Dictionary<string, string>));
                    var saved = serializer.ReadObject(stream) as Dictionary<string, string>;
                    if (saved == null)
                    {
                        return matches;
                    }

                    foreach (KeyValuePair<string, string> match in saved)
                    {
                        if (!string.IsNullOrWhiteSpace(match.Key)
                            && !string.IsNullOrWhiteSpace(match.Value))
                        {
                            matches[TrackPathNormalizer.NormalizePhonePath(match.Key)] = match.Value;
                        }
                    }
                }
            }
            catch (Exception exception) when (
                exception is SerializationException
                || exception is XmlException
                || exception is InvalidDataContractException)
            {
                QuarantineCorruptFile();
            }

            return matches;
        }

        private void WriteCore(Dictionary<string, string> matches)
        {
            AtomicFileWriter.Write(
                path,
                stream => new DataContractJsonSerializer(typeof(Dictionary<string, string>))
                    .WriteObject(stream, matches));
        }

        private void QuarantineCorruptFile()
        {
            try
            {
                string backup = path + ".corrupt-" + DateTime.UtcNow.ToString(
                    "yyyyMMdd-HHmmss",
                    System.Globalization.CultureInfo.InvariantCulture);
                if (File.Exists(path) && !File.Exists(backup))
                {
                    File.Move(path, backup);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
