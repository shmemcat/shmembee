using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Shmembee.Core.AudioSync
{
    public interface IArtworkImageResizer
    {
        /// <summary>
        /// Resizes an image to fit within <paramref name="maxDimensionPx"/> on its longest edge
        /// and encodes the result as JPEG bytes. Returns null if the image cannot be decoded.
        /// </summary>
        byte[]? ResizeToJpeg(byte[] sourceImageBytes, int maxDimensionPx);
    }

    public enum ArtworkStreamMode
    {
        PassThrough,
        ResizedEmbedded,
        EmbeddedExternal
    }

    public sealed class Mp3ArtworkStreamPlan
    {
        public Mp3ArtworkStreamPlan(
            ArtworkStreamMode mode,
            byte[]? patchedHeaderBytes,
            long sourceAudioOffset,
            long outputByteLength,
            bool usedCoverCache,
            int? originalWidth = null,
            int? originalHeight = null,
            bool canEmbedExternalArtwork = false)
        {
            Mode = mode;
            PatchedHeaderBytes = patchedHeaderBytes;
            SourceAudioOffset = sourceAudioOffset;
            OutputByteLength = outputByteLength;
            UsedCoverCache = usedCoverCache;
            OriginalWidth = originalWidth;
            OriginalHeight = originalHeight;
            CanEmbedExternalArtwork = canEmbedExternalArtwork;
        }

        public ArtworkStreamMode Mode { get; }

        public byte[]? PatchedHeaderBytes { get; }

        public long SourceAudioOffset { get; }

        public long OutputByteLength { get; }

        public bool UsedCoverCache { get; }

        public int? OriginalWidth { get; }

        public int? OriginalHeight { get; }

        public bool CanEmbedExternalArtwork { get; }
    }

    public sealed class Mp3BasicTags
    {
        public Mp3BasicTags(
            string? artist,
            string? albumArtist,
            string? album,
            string? title,
            string? rawTrackNumber,
            int? trackNumber,
            int? discNumber)
        {
            Artist = artist;
            AlbumArtist = albumArtist;
            Album = album;
            Title = title;
            RawTrackNumber = rawTrackNumber;
            TrackNumber = trackNumber;
            DiscNumber = discNumber;
        }

        public string? Artist { get; }

        public string? AlbumArtist { get; }

        public string? Album { get; }

        public string? Title { get; }

        public string? RawTrackNumber { get; }

        public int? TrackNumber { get; }

        public int? DiscNumber { get; }
    }

    /// <summary>
    /// Inspects ID3v2.3/2.4 headers and surgically rewrites only the <c>APIC</c> frame when
    /// embedded artwork exceeds <c>maxDimensionPx</c> (or when external artwork is supplied),
    /// preserving all other frames and audio bytes verbatim without modifying PC files.
    /// </summary>
    public static class Mp3ArtworkPatcher
    {
        private const int MaximumSupportedTagBytes = 64 * 1024 * 1024;
        private const byte FrontCoverPictureType = 3;
        private static readonly char[] NullSeparator = { '\0' };

        public static Mp3ArtworkStreamPlan PrepareStreamPlan(
            Stream sourceStream,
            long sourceFileLength,
            bool isMp3,
            int maxDimensionPx,
            IArtworkImageResizer? resizer,
            IDictionary<string, byte[]>? resizedCoverCache = null,
            object? cacheLock = null,
            byte[]? externalArtworkFallback = null)
        {
            if (sourceStream == null)
            {
                throw new ArgumentNullException(nameof(sourceStream));
            }

            if (sourceFileLength < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(sourceFileLength));
            }

            if (!isMp3 || maxDimensionPx <= 0 || resizer == null || sourceFileLength < 10)
            {
                return PassThrough(sourceFileLength);
            }

            sourceStream.Position = 0;
            byte[] header = new byte[10];
            if (!ReadExact(sourceStream, header, 0, 10))
            {
                return PassThrough(sourceFileLength);
            }

            bool hasId3v2 = header[0] == 'I' && header[1] == 'D' && header[2] == '3';
            if (!hasId3v2)
            {
                if (externalArtworkFallback == null || externalArtworkFallback.Length == 0)
                {
                    return PassThrough(sourceFileLength, canEmbedExternalArtwork: true);
                }

                return BuildNewTagWithExternalArtwork(
                    sourceFileLength,
                    maxDimensionPx,
                    resizer,
                    resizedCoverCache,
                    cacheLock,
                    externalArtworkFallback);
            }

            byte majorVersion = header[3];
            byte flags = header[5];
            // Only rewrite unflagged standard ID3v2.3 / ID3v2.4 headers without unsynchronisation (0x80),
            // extended headers (0x40), or ID3v2.4 footers (0x10) so exotic tags are never damaged.
            if ((majorVersion != 3 && majorVersion != 4)
                || (flags & 0xD0) != 0
                || !IsValidSyncSafeInt(header, 6))
            {
                return PassThrough(sourceFileLength);
            }

            int tagBodySize = ReadSyncSafeInt(header, 6);
            long totalTagBytes = 10L + tagBodySize;
            if (tagBodySize <= 0
                || tagBodySize > MaximumSupportedTagBytes
                || totalTagBytes > sourceFileLength)
            {
                return PassThrough(sourceFileLength);
            }

            byte[] tagBody = new byte[tagBodySize];
            if (!ReadExact(sourceStream, tagBody, 0, tagBodySize))
            {
                return PassThrough(sourceFileLength);
            }

            if (!TryParseFrames(tagBody, majorVersion, out List<RawFrame> frames))
            {
                return PassThrough(sourceFileLength);
            }

            List<int> apicIndices = FindAllApicFrameIndices(frames);
            if (apicIndices.Count == 0)
            {
                if (externalArtworkFallback == null || externalArtworkFallback.Length == 0)
                {
                    return PassThrough(sourceFileLength, canEmbedExternalArtwork: true);
                }

                byte[]? preparedExternal = PrepareArtworkBytes(
                    externalArtworkFallback,
                    maxDimensionPx,
                    resizer,
                    resizedCoverCache,
                    cacheLock,
                    out bool usedCache,
                    out int? extW,
                    out int? extH);
                if (preparedExternal == null || preparedExternal.Length == 0)
                {
                    return PassThrough(sourceFileLength);
                }

                frames.Add(BuildApicFrame(FrontCoverPictureType, string.Empty, preparedExternal));
                byte[]? rebuilt = SerializeId3v2Tag(majorVersion, frames);
                if (rebuilt == null)
                {
                    return PassThrough(sourceFileLength);
                }

                long newLength = rebuilt.Length + (sourceFileLength - totalTagBytes);
                return new Mp3ArtworkStreamPlan(
                    ArtworkStreamMode.EmbeddedExternal,
                    rebuilt,
                    totalTagBytes,
                    newLength,
                    usedCache,
                    extW,
                    extH);
            }

            bool anyResized = false;
            bool anyCacheHit = false;
            int? reportedWidth = null;
            int? reportedHeight = null;

            foreach (int apicIndex in apicIndices)
            {
                RawFrame targetFrame = frames[apicIndex];
                // Skip frames using compression, encryption, grouping, or frame-level unsync.
                if (targetFrame.Flags != 0)
                {
                    continue;
                }

                if (!TryParseApicPayload(
                    targetFrame.Payload,
                    out byte picType,
                    out string description,
                    out byte[] imageBytes))
                {
                    continue;
                }

                bool hasDimensions = TryGetImageDimensions(imageBytes, out int width, out int height);
                if (hasDimensions && (picType == FrontCoverPictureType || !reportedWidth.HasValue))
                {
                    reportedWidth = width;
                    reportedHeight = height;
                }

                if (hasDimensions && width <= maxDimensionPx && height <= maxDimensionPx)
                {
                    continue;
                }

                byte[]? resized = ResizeWithCache(
                    imageBytes,
                    maxDimensionPx,
                    resizer,
                    resizedCoverCache,
                    cacheLock,
                    out bool cacheHit);
                if (resized == null || resized.Length == 0)
                {
                    continue;
                }

                // If dimensions were unknown and resizing didn't shrink the payload, leave frame untouched.
                if (!hasDimensions && resized.Length >= imageBytes.Length)
                {
                    continue;
                }

                frames[apicIndex] = BuildApicFrame(picType, description, resized);
                anyResized = true;
                if (cacheHit)
                {
                    anyCacheHit = true;
                }
            }

            if (!anyResized)
            {
                return new Mp3ArtworkStreamPlan(
                    ArtworkStreamMode.PassThrough,
                    patchedHeaderBytes: null,
                    sourceAudioOffset: 0,
                    outputByteLength: sourceFileLength,
                    usedCoverCache: false,
                    originalWidth: reportedWidth,
                    originalHeight: reportedHeight,
                    canEmbedExternalArtwork: false);
            }

            byte[]? patchedTag = SerializeId3v2Tag(majorVersion, frames);
            if (patchedTag == null)
            {
                return PassThrough(sourceFileLength);
            }

            long patchedLength = patchedTag.Length + (sourceFileLength - totalTagBytes);
            return new Mp3ArtworkStreamPlan(
                ArtworkStreamMode.ResizedEmbedded,
                patchedTag,
                totalTagBytes,
                patchedLength,
                anyCacheHit,
                reportedWidth,
                reportedHeight);
        }

        public static bool TryReadBasicTags(Stream sourceStream, out Mp3BasicTags? tags)
        {
            tags = null;
            if (sourceStream == null)
            {
                return false;
            }

            sourceStream.Position = 0;
            byte[] header = new byte[10];
            if (!ReadExact(sourceStream, header, 0, 10)
                || header[0] != 'I'
                || header[1] != 'D'
                || header[2] != '3')
            {
                return false;
            }

            byte majorVersion = header[3];
            byte flags = header[5];
            if ((majorVersion != 2 && majorVersion != 3 && majorVersion != 4)
                || (flags & 0xC0) != 0
                || !IsValidSyncSafeInt(header, 6))
            {
                return false;
            }

            int tagBodySize = ReadSyncSafeInt(header, 6);
            if (tagBodySize <= 0 || tagBodySize > MaximumSupportedTagBytes)
            {
                return false;
            }

            byte[] tagBody = new byte[tagBodySize];
            if (!ReadExact(sourceStream, tagBody, 0, tagBodySize))
            {
                return false;
            }

            string? artist = null;
            string? displayArtist = null;
            string? albumArtist = null;
            string? album = null;
            string? title = null;
            string? rawTrack = null;
            string? rawDisc = null;

            int pos = 0;
            if (majorVersion == 2)
            {
                while (pos + 6 <= tagBody.Length)
                {
                    if (tagBody[pos] == 0)
                    {
                        break;
                    }

                    string id = Encoding.ASCII.GetString(tagBody, pos, 3);
                    int size = (tagBody[pos + 3] << 16) | (tagBody[pos + 4] << 8) | tagBody[pos + 5];
                    pos += 6;
                    if (size <= 0 || pos + size > tagBody.Length)
                    {
                        break;
                    }

                    if (id == "TP1")
                    {
                        artist = DecodeTextFrameValue(tagBody, pos, size, joinMultiWith: "; ");
                    }
                    else if (id == "TP2")
                    {
                        albumArtist = DecodeTextFrameValue(tagBody, pos, size, joinMultiWith: "; ");
                    }
                    else if (id == "TAL")
                    {
                        album = DecodeTextFrameValue(tagBody, pos, size, joinMultiWith: " ");
                    }
                    else if (id == "TT2")
                    {
                        title = DecodeTextFrameValue(tagBody, pos, size, joinMultiWith: " ");
                    }
                    else if (id == "TRK")
                    {
                        rawTrack = DecodeTextFrameValue(tagBody, pos, size, joinMultiWith: " ");
                    }
                    else if (id == "TPA")
                    {
                        rawDisc = DecodeTextFrameValue(tagBody, pos, size, joinMultiWith: " ");
                    }

                    pos += size;
                }
            }
            else if (TryParseFrames(tagBody, majorVersion, out List<RawFrame> frames))
            {
                foreach (RawFrame frame in frames)
                {
                    if (frame.Flags != 0 || frame.Payload.Length == 0)
                    {
                        continue;
                    }

                    if (frame.Id == "TPE1")
                    {
                        artist = DecodeTextFrameValue(frame.Payload, 0, frame.Payload.Length, joinMultiWith: "; ");
                    }
                    else if (frame.Id == "TPE2")
                    {
                        albumArtist = DecodeTextFrameValue(frame.Payload, 0, frame.Payload.Length, joinMultiWith: "; ");
                    }
                    else if (frame.Id == "TALB")
                    {
                        album = DecodeTextFrameValue(frame.Payload, 0, frame.Payload.Length, joinMultiWith: " ");
                    }
                    else if (frame.Id == "TIT2")
                    {
                        title = DecodeTextFrameValue(frame.Payload, 0, frame.Payload.Length, joinMultiWith: " ");
                    }
                    else if (frame.Id == "TRCK")
                    {
                        rawTrack = DecodeTextFrameValue(frame.Payload, 0, frame.Payload.Length, joinMultiWith: " ");
                    }
                    else if (frame.Id == "TPOS")
                    {
                        rawDisc = DecodeTextFrameValue(frame.Payload, 0, frame.Payload.Length, joinMultiWith: " ");
                    }
                    else if (frame.Id == "TXXX"
                        && TryDecodeTxxxFrame(frame.Payload, out string desc, out string value)
                        && string.Equals(desc, "DISPLAY ARTIST", StringComparison.OrdinalIgnoreCase)
                        && !string.IsNullOrWhiteSpace(value))
                    {
                        displayArtist = value;
                    }
                }
            }

            string? effectiveArtist = !string.IsNullOrWhiteSpace(displayArtist) ? displayArtist : artist;
            if (string.IsNullOrWhiteSpace(effectiveArtist)
                && string.IsNullOrWhiteSpace(album)
                && string.IsNullOrWhiteSpace(title))
            {
                return false;
            }

            tags = new Mp3BasicTags(
                effectiveArtist,
                albumArtist,
                album,
                title,
                rawTrack,
                ParseFirstInteger(rawTrack),
                ParseFirstInteger(rawDisc));
            return true;
        }

        private static string? DecodeTextFrameValue(byte[] data, int offset, int length, string joinMultiWith)
        {
            if (length <= 1)
            {
                return null;
            }

            byte encoding = data[offset];
            int textStart = offset + 1;
            int textLen = length - 1;
            string decoded;
            if (encoding == 1 || encoding == 2)
            {
                decoded = DecodeUtf16Description(data, textStart, textLen, encoding);
            }
            else if (encoding == 3)
            {
                decoded = Encoding.UTF8.GetString(data, textStart, textLen);
            }
            else if (encoding == 0)
            {
                decoded = Encoding.GetEncoding(28591).GetString(data, textStart, textLen);
            }
            else
            {
                return null;
            }

            string trimmed = decoded.TrimEnd('\0');
            if (trimmed.Length == 0)
            {
                return null;
            }

            if (trimmed.IndexOf('\0') >= 0)
            {
                string[] parts = trimmed.Split(NullSeparator, StringSplitOptions.RemoveEmptyEntries);
                return parts.Length > 0 ? string.Join(joinMultiWith, parts) : null;
            }

            return trimmed;
        }

        private static bool TryDecodeTxxxFrame(byte[] payload, out string description, out string value)
        {
            description = string.Empty;
            value = string.Empty;
            if (payload.Length <= 2)
            {
                return false;
            }

            byte encoding = payload[0];
            if (encoding > 3)
            {
                return false;
            }

            int pos = 1;
            if (encoding == 1 || encoding == 2)
            {
                while (pos + 1 < payload.Length && !(payload[pos] == 0 && payload[pos + 1] == 0))
                {
                    pos += 2;
                }

                if (pos + 2 >= payload.Length)
                {
                    return false;
                }

                description = DecodeUtf16Description(payload, 1, pos - 1, encoding).Trim();
                value = DecodeUtf16Description(payload, pos + 2, payload.Length - (pos + 2), encoding).TrimEnd('\0').Trim();
                return true;
            }

            while (pos < payload.Length && payload[pos] != 0)
            {
                pos++;
            }

            if (pos + 1 >= payload.Length)
            {
                return false;
            }

            Encoding enc = encoding == 3 ? Encoding.UTF8 : Encoding.GetEncoding(28591);
            description = enc.GetString(payload, 1, pos - 1).Trim();
            value = enc.GetString(payload, pos + 1, payload.Length - (pos + 1)).TrimEnd('\0').Trim();
            return true;
        }

        private static int? ParseFirstInteger(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return null;
            }

            string part = raw!.Split('/')[0].Trim();
            return int.TryParse(
                part,
                System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture,
                out int value)
                ? value
                : (int?)null;
        }

        public static bool TryGetImageDimensions(byte[] imageBytes, out int width, out int height)
        {
            width = 0;
            height = 0;
            if (imageBytes == null || imageBytes.Length < 10)
            {
                return false;
            }

            // PNG
            if (imageBytes.Length >= 24
                && imageBytes[0] == 0x89
                && imageBytes[1] == 0x50
                && imageBytes[2] == 0x4E
                && imageBytes[3] == 0x47)
            {
                width = ReadBigEndianInt32(imageBytes, 16);
                height = ReadBigEndianInt32(imageBytes, 20);
                return width > 0 && height > 0;
            }

            // JPEG
            if (imageBytes[0] == 0xFF && imageBytes[1] == 0xD8)
            {
                int i = 2;
                while (i + 9 < imageBytes.Length)
                {
                    if (imageBytes[i] != 0xFF)
                    {
                        i++;
                        continue;
                    }

                    while (i < imageBytes.Length && imageBytes[i] == 0xFF)
                    {
                        i++;
                    }

                    if (i >= imageBytes.Length)
                    {
                        break;
                    }

                    byte marker = imageBytes[i++];
                    if (marker == 0xDA)
                    {
                        break;
                    }

                    if (marker == 0xD8
                        || marker == 0xD9
                        || marker == 0x01
                        || (marker >= 0xD0 && marker <= 0xD7))
                    {
                        continue;
                    }

                    if (i + 2 > imageBytes.Length)
                    {
                        break;
                    }

                    int segmentLength = (imageBytes[i] << 8) | imageBytes[i + 1];
                    if (segmentLength < 2 || i + segmentLength > imageBytes.Length)
                    {
                        break;
                    }

                    if ((marker >= 0xC0 && marker <= 0xC3)
                        || (marker >= 0xC5 && marker <= 0xC7)
                        || (marker >= 0xC9 && marker <= 0xCB)
                        || (marker >= 0xCD && marker <= 0xCF))
                    {
                        if (i + 7 <= imageBytes.Length)
                        {
                            height = (imageBytes[i + 3] << 8) | imageBytes[i + 4];
                            width = (imageBytes[i + 5] << 8) | imageBytes[i + 6];
                            return width > 0 && height > 0;
                        }
                    }

                    i += segmentLength;
                }
            }

            // WebP
            if (imageBytes.Length >= 30
                && imageBytes[0] == 'R'
                && imageBytes[1] == 'I'
                && imageBytes[2] == 'F'
                && imageBytes[3] == 'F'
                && imageBytes[8] == 'W'
                && imageBytes[9] == 'E'
                && imageBytes[10] == 'B'
                && imageBytes[11] == 'P')
            {
                if (imageBytes[12] == 'V'
                    && imageBytes[13] == 'P'
                    && imageBytes[14] == '8'
                    && imageBytes[15] == ' ')
                {
                    width = (imageBytes[26] | (imageBytes[27] << 8)) & 0x3FFF;
                    height = (imageBytes[28] | (imageBytes[29] << 8)) & 0x3FFF;
                    return width > 0 && height > 0;
                }

                if (imageBytes[12] == 'V'
                    && imageBytes[13] == 'P'
                    && imageBytes[14] == '8'
                    && imageBytes[15] == 'X')
                {
                    width = 1 + (imageBytes[24] | (imageBytes[25] << 8) | (imageBytes[26] << 16));
                    height = 1 + (imageBytes[27] | (imageBytes[28] << 8) | (imageBytes[29] << 16));
                    return width > 0 && height > 0;
                }
            }

            // GIF
            if (imageBytes[0] == 'G'
                && imageBytes[1] == 'I'
                && imageBytes[2] == 'F'
                && imageBytes[3] == '8')
            {
                width = imageBytes[6] | (imageBytes[7] << 8);
                height = imageBytes[8] | (imageBytes[9] << 8);
                return width > 0 && height > 0;
            }

            // BMP
            if (imageBytes[0] == 'B' && imageBytes[1] == 'M' && imageBytes.Length >= 26)
            {
                width = Math.Abs(
                    imageBytes[18]
                    | (imageBytes[19] << 8)
                    | (imageBytes[20] << 16)
                    | (imageBytes[21] << 24));
                height = Math.Abs(
                    imageBytes[22]
                    | (imageBytes[23] << 8)
                    | (imageBytes[24] << 16)
                    | (imageBytes[25] << 24));
                return width > 0 && height > 0;
            }

            return false;
        }

        private static Mp3ArtworkStreamPlan BuildNewTagWithExternalArtwork(
            long sourceFileLength,
            int maxDimensionPx,
            IArtworkImageResizer resizer,
            IDictionary<string, byte[]>? cache,
            object? cacheLock,
            byte[] externalArtworkFallback)
        {
            byte[]? prepared = PrepareArtworkBytes(
                externalArtworkFallback,
                maxDimensionPx,
                resizer,
                cache,
                cacheLock,
                out bool usedCache,
                out int? w,
                out int? h);
            if (prepared == null || prepared.Length == 0)
            {
                return PassThrough(sourceFileLength);
            }

            var frames = new List<RawFrame>
            {
                BuildApicFrame(FrontCoverPictureType, string.Empty, prepared)
            };
            byte[]? tagBytes = SerializeId3v2Tag(3, frames);
            if (tagBytes == null)
            {
                return PassThrough(sourceFileLength);
            }

            return new Mp3ArtworkStreamPlan(
                ArtworkStreamMode.EmbeddedExternal,
                tagBytes,
                sourceAudioOffset: 0,
                outputByteLength: tagBytes.Length + sourceFileLength,
                usedCoverCache: usedCache,
                originalWidth: w,
                originalHeight: h);
        }

        private static byte[]? PrepareArtworkBytes(
            byte[] rawImage,
            int maxDimensionPx,
            IArtworkImageResizer resizer,
            IDictionary<string, byte[]>? cache,
            object? cacheLock,
            out bool usedCache,
            out int? width,
            out int? height)
        {
            usedCache = false;
            width = null;
            height = null;
            if (TryGetImageDimensions(rawImage, out int w, out int h))
            {
                width = w;
                height = h;
                if (w <= maxDimensionPx && h <= maxDimensionPx && IsJpeg(rawImage))
                {
                    return rawImage;
                }
            }

            return ResizeWithCache(rawImage, maxDimensionPx, resizer, cache, cacheLock, out usedCache);
        }

        private static bool IsJpeg(byte[] data) =>
            data.Length >= 2 && data[0] == 0xFF && data[1] == 0xD8;

        private static byte[]? ResizeWithCache(
            byte[] sourceImage,
            int maxDimensionPx,
            IArtworkImageResizer resizer,
            IDictionary<string, byte[]>? cache,
            object? cacheLock,
            out bool cacheHit)
        {
            cacheHit = false;
            string? key = null;
            if (cache != null)
            {
                key = ComputeSha256Hex(sourceImage) + ":" + maxDimensionPx.ToString(System.Globalization.CultureInfo.InvariantCulture);
                byte[]? cached;
                if (cacheLock != null)
                {
                    lock (cacheLock)
                    {
                        cache.TryGetValue(key, out cached);
                    }
                }
                else
                {
                    cache.TryGetValue(key, out cached);
                }

                if (cached != null)
                {
                    cacheHit = true;
                    return cached;
                }
            }

            byte[]? resized = resizer.ResizeToJpeg(sourceImage, maxDimensionPx);
            if (resized != null && resized.Length > 0 && cache != null && key != null)
            {
                if (cacheLock != null)
                {
                    lock (cacheLock)
                    {
                        cache[key] = resized;
                    }
                }
                else
                {
                    cache[key] = resized;
                }
            }

            return resized;
        }

        private static bool TryParseFrames(
            byte[] tagBody,
            byte majorVersion,
            out List<RawFrame> frames)
        {
            frames = new List<RawFrame>();
            int pos = 0;
            while (pos + 10 <= tagBody.Length)
            {
                if (tagBody[pos] == 0)
                {
                    break;
                }

                string id = Encoding.ASCII.GetString(tagBody, pos, 4);
                if (!IsValidFrameId(id))
                {
                    return false;
                }

                if (majorVersion == 4 && !IsValidSyncSafeInt(tagBody, pos + 4))
                {
                    return false;
                }

                int frameSize = majorVersion == 4
                    ? ReadSyncSafeInt(tagBody, pos + 4)
                    : ReadBigEndianInt32(tagBody, pos + 4);
                ushort flags = (ushort)((tagBody[pos + 8] << 8) | tagBody[pos + 9]);
                pos += 10;
                if (frameSize < 0 || pos + frameSize > tagBody.Length)
                {
                    return false;
                }

                byte[] payload = new byte[frameSize];
                Buffer.BlockCopy(tagBody, pos, payload, 0, frameSize);
                frames.Add(new RawFrame(id, flags, payload));
                pos += frameSize;
            }

            return true;
        }

        private static bool IsValidFrameId(string id)
        {
            if (id.Length != 4)
            {
                return false;
            }

            for (int i = 0; i < 4; i++)
            {
                char c = id[i];
                bool valid = (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9');
                if (!valid)
                {
                    return false;
                }
            }

            return true;
        }

        private static List<int> FindAllApicFrameIndices(List<RawFrame> frames)
        {
            var indices = new List<int>();
            for (int i = 0; i < frames.Count; i++)
            {
                if (string.Equals(frames[i].Id, "APIC", StringComparison.Ordinal))
                {
                    indices.Add(i);
                }
            }

            return indices;
        }

        private static bool TryParseApicPayload(
            byte[] payload,
            out byte pictureType,
            out string description,
            out byte[] imageBytes)
        {
            pictureType = FrontCoverPictureType;
            description = string.Empty;
            imageBytes = Array.Empty<byte>();
            if (payload.Length < 6)
            {
                return false;
            }

            int pos = 0;
            byte encoding = payload[pos++];
            if (encoding > 3)
            {
                return false;
            }
            while (pos < payload.Length && payload[pos] != 0)
            {
                pos++;
            }

            if (pos >= payload.Length)
            {
                return false;
            }

            pos++; // MIME terminator
            if (pos >= payload.Length)
            {
                return false;
            }

            pictureType = payload[pos++];
            int descStart = pos;
            if (encoding == 1 || encoding == 2)
            {
                while (pos + 1 < payload.Length
                    && !(payload[pos] == 0 && payload[pos + 1] == 0))
                {
                    pos += 2;
                }

                if (pos + 1 >= payload.Length)
                {
                    return false;
                }

                description = DecodeUtf16Description(payload, descStart, pos - descStart, encoding);
                pos += 2;
            }
            else
            {
                while (pos < payload.Length && payload[pos] != 0)
                {
                    pos++;
                }

                if (pos >= payload.Length)
                {
                    return false;
                }

                description = encoding == 3
                    ? Encoding.UTF8.GetString(payload, descStart, pos - descStart)
                    : Encoding.GetEncoding(28591).GetString(payload, descStart, pos - descStart);
                pos++;
            }

            if (pos >= payload.Length)
            {
                return false;
            }

            int imageLength = payload.Length - pos;
            imageBytes = new byte[imageLength];
            Buffer.BlockCopy(payload, pos, imageBytes, 0, imageLength);
            return true;
        }

        private static string DecodeUtf16Description(
            byte[] data,
            int start,
            int length,
            byte encoding)
        {
            if (length <= 0)
            {
                return string.Empty;
            }

            if (encoding == 2)
            {
                return Encoding.BigEndianUnicode.GetString(data, start, length);
            }

            if (length >= 2 && data[start] == 0xFE && data[start + 1] == 0xFF)
            {
                return Encoding.BigEndianUnicode.GetString(data, start + 2, length - 2);
            }

            if (length >= 2 && data[start] == 0xFF && data[start + 1] == 0xFE)
            {
                return Encoding.Unicode.GetString(data, start + 2, length - 2);
            }

            return Encoding.Unicode.GetString(data, start, length);
        }

        private static RawFrame BuildApicFrame(
            byte pictureType,
            string description,
            byte[] jpegBytes)
        {
            byte[] mime = Encoding.ASCII.GetBytes("image/jpeg");
            bool asciiDescription = IsAscii(description);
            byte encodingByte = asciiDescription ? (byte)0 : (byte)1;
            byte[] descBytes;
            byte[] descTerminator;
            if (asciiDescription)
            {
                descBytes = Encoding.ASCII.GetBytes(description);
                descTerminator = new byte[] { 0 };
            }
            else
            {
                byte[] utf16 = Encoding.Unicode.GetBytes(description);
                descBytes = new byte[2 + utf16.Length];
                descBytes[0] = 0xFF;
                descBytes[1] = 0xFE;
                Buffer.BlockCopy(utf16, 0, descBytes, 2, utf16.Length);
                descTerminator = new byte[] { 0, 0 };
            }

            int totalLength = 1 + mime.Length + 1 + 1 + descBytes.Length + descTerminator.Length + jpegBytes.Length;
            byte[] payload = new byte[totalLength];
            int offset = 0;
            payload[offset++] = encodingByte;
            Buffer.BlockCopy(mime, 0, payload, offset, mime.Length);
            offset += mime.Length;
            payload[offset++] = 0;
            payload[offset++] = pictureType;
            Buffer.BlockCopy(descBytes, 0, payload, offset, descBytes.Length);
            offset += descBytes.Length;
            Buffer.BlockCopy(descTerminator, 0, payload, offset, descTerminator.Length);
            offset += descTerminator.Length;
            Buffer.BlockCopy(jpegBytes, 0, payload, offset, jpegBytes.Length);
            return new RawFrame("APIC", 0, payload);
        }

        private static bool IsAscii(string value)
        {
            for (int i = 0; i < value.Length; i++)
            {
                if (value[i] > 0x7F)
                {
                    return false;
                }
            }

            return true;
        }

        private static byte[]? SerializeId3v2Tag(byte majorVersion, List<RawFrame> frames)
        {
            long bodySizeLong = 0;
            foreach (RawFrame frame in frames)
            {
                if (majorVersion == 4 && frame.Payload.Length > 0x0FFFFFFF)
                {
                    return null;
                }

                bodySizeLong += 10L + frame.Payload.Length;
                if (bodySizeLong > 0x0FFFFFFF)
                {
                    return null;
                }
            }

            int bodySize = (int)bodySizeLong;
            byte[] output = new byte[10 + bodySize];
            output[0] = (byte)'I';
            output[1] = (byte)'D';
            output[2] = (byte)'3';
            output[3] = majorVersion;
            output[4] = 0;
            output[5] = 0;
            WriteSyncSafeInt(output, 6, bodySize);

            int pos = 10;
            foreach (RawFrame frame in frames)
            {
                byte[] idBytes = Encoding.ASCII.GetBytes(frame.Id);
                Buffer.BlockCopy(idBytes, 0, output, pos, 4);
                if (majorVersion == 4)
                {
                    WriteSyncSafeInt(output, pos + 4, frame.Payload.Length);
                }
                else
                {
                    WriteBigEndianInt32(output, pos + 4, frame.Payload.Length);
                }

                output[pos + 8] = (byte)(frame.Flags >> 8);
                output[pos + 9] = (byte)(frame.Flags & 0xFF);
                pos += 10;
                Buffer.BlockCopy(frame.Payload, 0, output, pos, frame.Payload.Length);
                pos += frame.Payload.Length;
            }

            return output;
        }

        private static Mp3ArtworkStreamPlan PassThrough(
            long sourceFileLength,
            bool canEmbedExternalArtwork = false) =>
            new Mp3ArtworkStreamPlan(
                ArtworkStreamMode.PassThrough,
                patchedHeaderBytes: null,
                sourceAudioOffset: 0,
                outputByteLength: sourceFileLength,
                usedCoverCache: false,
                canEmbedExternalArtwork: canEmbedExternalArtwork);

        private static bool ReadExact(Stream stream, byte[] buffer, int offset, int count)
        {
            int total = 0;
            while (total < count)
            {
                int read = stream.Read(buffer, offset + total, count - total);
                if (read <= 0)
                {
                    return false;
                }

                total += read;
            }

            return true;
        }

        private static bool IsValidSyncSafeInt(byte[] data, int offset) =>
            (data[offset] & 0x80) == 0
            && (data[offset + 1] & 0x80) == 0
            && (data[offset + 2] & 0x80) == 0
            && (data[offset + 3] & 0x80) == 0;

        private static int ReadSyncSafeInt(byte[] data, int offset) =>
            ((data[offset] & 0x7F) << 21)
            | ((data[offset + 1] & 0x7F) << 14)
            | ((data[offset + 2] & 0x7F) << 7)
            | (data[offset + 3] & 0x7F);

        private static void WriteSyncSafeInt(byte[] data, int offset, int value)
        {
            data[offset] = (byte)((value >> 21) & 0x7F);
            data[offset + 1] = (byte)((value >> 14) & 0x7F);
            data[offset + 2] = (byte)((value >> 7) & 0x7F);
            data[offset + 3] = (byte)(value & 0x7F);
        }

        private static int ReadBigEndianInt32(byte[] data, int offset) =>
            (data[offset] << 24)
            | (data[offset + 1] << 16)
            | (data[offset + 2] << 8)
            | data[offset + 3];

        private static void WriteBigEndianInt32(byte[] data, int offset, int value)
        {
            data[offset] = (byte)((value >> 24) & 0xFF);
            data[offset + 1] = (byte)((value >> 16) & 0xFF);
            data[offset + 2] = (byte)((value >> 8) & 0xFF);
            data[offset + 3] = (byte)(value & 0xFF);
        }

        private static string ComputeSha256Hex(byte[] data)
        {
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(data);
                var sb = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash)
                {
                    sb.Append(b.ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
                }

                return sb.ToString();
            }
        }

        private sealed class RawFrame
        {
            public RawFrame(string id, ushort flags, byte[] payload)
            {
                Id = id;
                Flags = flags;
                Payload = payload;
            }

            public string Id { get; }

            public ushort Flags { get; }

            public byte[] Payload { get; }
        }
    }
}
