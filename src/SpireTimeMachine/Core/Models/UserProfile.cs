using System;
using System.Buffers.Binary;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SpireTimeMachine.Core.Models;

public sealed class UserProfile
{
    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; set; } = 1;

    /// <summary>
    /// Maps EntityId (e.g. "CARD.CHO_READY") to the target version string (e.g. "0.113.0").
    /// Absence from this map means the entity uses the current official game version ("latest").
    /// </summary>
    [JsonPropertyName("selectedVersionByEntity")]
    public Dictionary<string, string> SelectedVersionByEntity { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonPropertyName("savedPresets")]
    public Dictionary<string, Dictionary<string, string>> SavedPresets { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

internal readonly record struct ShareCodeEntry(string EntityId, ImmutableArray<string> TargetVersions);

public enum ShareCodeErrorKind
{
    None, Empty, TooLong, InvalidFormat, ManifestMismatch, ChecksumMismatch, BudgetExceeded, MalformedPayload, LockedInRun
}

internal sealed class ShareCodeBudgetException(string message) : IOException(message) { }

internal sealed class ShareCodeCodecTable
{
    internal uint TableHash { get; }
    internal ImmutableArray<ShareCodeEntry> Entries { get; }
    internal ImmutableArray<ImmutableArray<int>> BasePresets { get; }
    internal FrozenDictionary<string, int> EntityIndices { get; }

    internal ShareCodeCodecTable(uint tableHash, EntityTimeline[] timelines, List<int[]> presets)
    {
        TableHash = tableHash;
        Entries = timelines.Select(t => new ShareCodeEntry(t.EntityId,
            t.Snapshots.Select(s => s.TargetVersion).ToImmutableArray())).ToImmutableArray();
        BasePresets = presets.Select(p => p.ToImmutableArray()).ToImmutableArray();
        EntityIndices = Entries.Select((entry, index) => (entry.EntityId, index))
            .ToFrozenDictionary(pair => pair.EntityId, pair => pair.index, StringComparer.OrdinalIgnoreCase);
    }
}

/// <summary>
/// Encodes and decodes share codes (ultra-compact registry-indexed "STM2:&lt;payload&gt;" and
/// backward-compatible self-describing "STM1:&lt;hash8&gt;:&lt;payload&gt;") and computes
/// deterministic 8-hex-character fingerprints for co-op multiplayer configuration alignment.
/// </summary>
public static class ProfileShareCode
{
    private const string PrefixV1 = "STM1";
    private const string PrefixV2 = "STM2";
    private const int V2HeaderBytes = 9; // 4B tableHash + 4B canonicalCrc32 + 1B mode
    private const byte FlagDeflated = 0x80;
    private const byte FlagDense = 0x40;
    private const byte BasePresetMask = 0x3F;

    public const int MaxCodeLength = 64 * 1024;
    public const int MaxCompressedBytes = 48 * 1024;
    public const int MaxPayloadBytes = 128 * 1024;
    public const int MaxEntries = 2048;
    public const int MaxEntityIdLength = 160;
    public const int MaxVersionLength = 64;
    private static readonly uint[] Crc32Table = BuildCrc32Table();
    private const int MaxKnownTables = 16;
    private static readonly LinkedList<ShareCodeCodecTable> KnownTables = new();
    private static readonly ConditionalWeakTable<RollbackRegistry, ShareCodeCodecTable> LiveTables = new();

    internal static void RegisterTable(RollbackRegistry registry, ShareCodeCodecTable table)
    {
        lock (KnownTables)
        {
            // Track the current snapshot only for the lifetime of its owning registry.
            LiveTables.AddOrUpdate(registry, table);
            if (table.Entries.IsEmpty) return;
            var previous = KnownTables.FirstOrDefault(t => t.TableHash == table.TableHash);
            if (previous != null) KnownTables.Remove(previous);
            KnownTables.AddFirst(table);
            if (KnownTables.Count > MaxKnownTables) KnownTables.RemoveLast();
        }
    }

    private static ShareCodeCodecTable? LookupTable(uint tableHash)
    {
        lock (KnownTables)
        {
            return KnownTables.FirstOrDefault(t => t.TableHash == tableHash)
                ?? LiveTables.Select(pair => pair.Value).FirstOrDefault(t => t.TableHash == tableHash);
        }
    }

    public static string ComputeFingerprint(IReadOnlyDictionary<string, string> selection)
    {
        string canonical = SerializeCanonicalSelection(selection);
        uint crc = ComputeCrc32(Encoding.UTF8.GetBytes(canonical));
        return crc.ToString("X8");
    }

    /// <summary>
    /// Legacy self-describing STM1 encoder (no registry required).
    /// </summary>
    public static string Encode(IReadOnlyDictionary<string, string> selection)
    {
        return EncodeV1(selection);
    }

    /// <summary>
    /// High-density STM2 encoder when every selected entity/version belongs to <paramref name="registry"/>;
    /// falls back cleanly to self-describing STM1 if <paramref name="registry"/> is null/empty or unknown entries exist.
    /// </summary>
    public static string Encode(IReadOnlyDictionary<string, string> selection, RollbackRegistry? registry)
    {
        ShareCodeCodecTable? table = registry?.CodecTable;
        if (table == null || table.Entries.IsEmpty)
        {
            return EncodeV1(selection);
        }

        var timelines = table.Entries;
        var targetStates = new int[timelines.Length];

        foreach (KeyValuePair<string, string> kvp in selection)
        {
            if (string.IsNullOrWhiteSpace(kvp.Key) || string.IsNullOrWhiteSpace(kvp.Value))
            {
                continue;
            }
            string normalizedVer = VersionComparer.Normalize(kvp.Value);
            if (string.Equals(normalizedVer, RollbackRegistry.LatestVersionToken, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string normalizedId = kvp.Key.Trim().ToUpperInvariant();
            if (!table.EntityIndices.TryGetValue(normalizedId, out int idx))
            {
                // Preserve unknown/future entities losslessly via STM1.
                return EncodeV1(selection);
            }

            var versions = timelines[idx].TargetVersions;
            int stateIdx = 0;
            for (int s = 0; s < versions.Length; s++)
            {
                if (string.Equals(versions[s], normalizedVer, StringComparison.OrdinalIgnoreCase))
                {
                    stateIdx = s + 1;
                    break;
                }
            }

            if (stateIdx == 0)
            {
                // Preserve unknown snapshot versions losslessly via STM1.
                return EncodeV1(selection);
            }

            targetStates[idx] = stateIdx;
        }

        string canonical = SerializeCanonicalSelection(selection);
        uint crc = ComputeCrc32(Encoding.UTF8.GetBytes(canonical));

        // Evaluate all compact candidates (sparse delta from each built-in preset + dense bit-packed vector, raw & deflated)
        // and pick the strictly shortest representation.
        byte bestMode = 0;
        byte[]? bestBody = null;

        void ConsiderCandidate(byte mode, byte[] rawBody)
        {
            if (bestBody == null || rawBody.Length < bestBody.Length)
            {
                bestMode = mode;
                bestBody = rawBody;
            }

            if (rawBody.Length >= 8)
            {
                byte[] deflated = DeflateRaw(rawBody);
                if (deflated.Length < bestBody.Length)
                {
                    bestMode = (byte)(mode | FlagDeflated);
                    bestBody = deflated;
                }
            }
        }

        var presets = table.BasePresets;
        int presetLimit = Math.Min(presets.Length, 64);
        for (int p = 0; p < presetLimit; p++)
        {
            byte[] sparse = EncodeSparseDelta(presets[p], targetStates);
            ConsiderCandidate((byte)(p & BasePresetMask), sparse);
            if (bestBody is { Length: 0 })
            {
                // Exact preset match (0 body bytes) is globally optimal.
                break;
            }
        }

        if (bestBody == null || bestBody.Length > 0)
        {
            byte[] dense = EncodeDenseBitPacked(timelines, targetStates);
            ConsiderCandidate(FlagDense, dense);
        }

        byte[] body = bestBody ?? Array.Empty<byte>();
        byte[] packet = new byte[V2HeaderBytes + body.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(0, 4), table.TableHash);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4, 4), crc);
        packet[8] = bestMode;
        if (body.Length > 0)
        {
            Buffer.BlockCopy(body, 0, packet, V2HeaderBytes, body.Length);
        }

        return $"{PrefixV2}:{ToBase64Url(packet)}";
    }

    private static string EncodeV1(IReadOnlyDictionary<string, string> selection)
    {
        string canonical = SerializeCanonicalSelection(selection);
        byte[] rawBytes = Encoding.UTF8.GetBytes(canonical);
        string hash = ComputeCrc32(rawBytes).ToString("X8");

        using var ms = new MemoryStream();
        using (var gzip = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
        {
            gzip.Write(rawBytes, 0, rawBytes.Length);
        }

        return $"{PrefixV1}:{hash}:{ToBase64Url(ms.ToArray())}";
    }

    public static bool TryDecode(string? shareCode, out Dictionary<string, string> selection, out string? error)
    {
        return TryDecode(shareCode, null, out selection, out error);
    }

    public static bool TryDecode(string? shareCode, out Dictionary<string, string> selection, out string? error,
        out ShareCodeErrorKind kind) => TryDecode(shareCode, null, out selection, out error, out kind);

    public static bool TryDecode(
        string? shareCode,
        RollbackRegistry? registry,
        out Dictionary<string, string> selection,
        out string? error)
        => TryDecode(shareCode, registry, out selection, out error, out _);

    public static bool TryDecode(
        string? shareCode,
        RollbackRegistry? registry,
        out Dictionary<string, string> selection,
        out string? error,
        out ShareCodeErrorKind kind)
    {
        selection = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        error = null;

        if (shareCode is { Length: > MaxCodeLength })
        {
            error = "Share code exceeds the input limit.";
            kind = ShareCodeErrorKind.TooLong;
            return false;
        }
        if (string.IsNullOrWhiteSpace(shareCode))
        {
            error = "Share code is empty.";
            kind = ShareCodeErrorKind.Empty;
            return false;
        }

        string trimmed = shareCode.Trim();
        if (trimmed.StartsWith(PrefixV2 + ":", StringComparison.Ordinal))
        {
            return TryDecodeV2(trimmed, registry, out selection, out error, out kind);
        }
        if (trimmed.StartsWith(PrefixV1 + ":", StringComparison.Ordinal))
        {
            return TryDecodeV1(trimmed, out selection, out error, out kind);
        }

        error = "Invalid share code format (expected STM2:<payload> or STM1:<hash>:<payload>).";
        kind = ShareCodeErrorKind.InvalidFormat;
        return false;
    }

    private static ShareCodeErrorKind DecodeErrorKind(Exception ex) => ex switch
    {
        ShareCodeBudgetException => ShareCodeErrorKind.BudgetExceeded,
        FormatException => ShareCodeErrorKind.InvalidFormat,
        _ => ShareCodeErrorKind.MalformedPayload
    };

    private static bool TryDecodeV2(
        string trimmed,
        RollbackRegistry? explicitRegistry,
        out Dictionary<string, string> selection,
        out string? error,
        out ShareCodeErrorKind kind)
    {
        selection = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        error = null;
        kind = ShareCodeErrorKind.MalformedPayload;

        try
        {
            string b64Payload = trimmed[(PrefixV2.Length + 1)..];
            if (b64Payload.Length == 0)
            {
                error = "Invalid STM2 share code: empty payload.";
                return false;
            }

            byte[] packet = FromBase64Url(b64Payload);
            if (packet.Length < V2HeaderBytes)
            {
                error = "Invalid STM2 share code: truncated header.";
                return false;
            }

            uint tableHash = BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(0, 4));
            uint expectedCrc = BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(4, 4));
            byte modeByte = packet[8];

            var table = explicitRegistry == null ? LookupTable(tableHash) : explicitRegistry.CodecTable;
            if (table == null || table.TableHash != tableHash || table.Entries.IsEmpty)
            {
                error = "Share code belongs to a different Spire Time Machine version or patch manifest.";
                kind = ShareCodeErrorKind.ManifestMismatch;
                return false;
            }

            byte[] rawBody;
            if ((modeByte & FlagDeflated) != 0)
            {
                rawBody = InflateRaw(packet, V2HeaderBytes, packet.Length - V2HeaderBytes);
            }
            else
            {
                int bodyLen = packet.Length - V2HeaderBytes;
                if (bodyLen > MaxPayloadBytes)
                    throw new ShareCodeBudgetException("Share code payload exceeds the size limit.");
                rawBody = new byte[bodyLen];
                if (bodyLen > 0) Buffer.BlockCopy(packet, V2HeaderBytes, rawBody, 0, bodyLen);
            }

            var timelines = table.Entries;
            int[] states;
            if ((modeByte & FlagDense) != 0)
            {
                if ((modeByte & BasePresetMask) != 0)
                    throw new InvalidDataException("Invalid STM2 dense mode flags.");
                states = DecodeDenseBitPacked(timelines, rawBody);
            }
            else
            {
                int presetId = modeByte & BasePresetMask;
                if (presetId >= table.BasePresets.Length)
                    throw new InvalidDataException($"Unknown STM2 base preset index {presetId}.");
                states = DecodeSparseDelta(timelines, table.BasePresets[presetId], rawBody);
            }

            var parsed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < states.Length; i++)
            {
                int st = states[i];
                if (st == 0) continue;
                if (parsed.Count >= MaxEntries)
                    throw new ShareCodeBudgetException("Too many share code entries.");
                ShareCodeEntry tl = timelines[i];
                if (st < 0 || st > tl.TargetVersions.Length)
                    throw new InvalidDataException($"Snapshot index out of range for {tl.EntityId}.");
                parsed[tl.EntityId] = tl.TargetVersions[st - 1];
            }

            uint computedCrc = ComputeCrc32(Encoding.UTF8.GetBytes(SerializeCanonicalSelection(parsed)));
            if (computedCrc != expectedCrc)
            {
                error = $"Checksum mismatch (expected {expectedCrc:X8}, got {computedCrc:X8}).";
                kind = ShareCodeErrorKind.ChecksumMismatch;
                return false;
            }

            selection = parsed;
            kind = ShareCodeErrorKind.None;
            return true;
        }
        catch (Exception ex)
        {
            error = $"Failed to decode share code: {ex.Message}";
            kind = DecodeErrorKind(ex);
            return false;
        }
    }

    private static bool TryDecodeV1(string trimmed, out Dictionary<string, string> selection, out string? error,
        out ShareCodeErrorKind kind)
    {
        selection = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        error = null;

        string[] parts = trimmed.Split(':', 3);
        if (parts.Length != 3 || parts[0] != PrefixV1 || parts[1].Length != 8 || !parts[1].All(Uri.IsHexDigit))
        {
            error = "Invalid share code format (expected STM1:<hash>:<payload>).";
            kind = ShareCodeErrorKind.InvalidFormat;
            return false;
        }

        try
        {
            byte[] compressed = FromBase64Url(parts[2]);
            using var input = new MemoryStream(compressed);
            using var gzip = new GZipStream(input, CompressionMode.Decompress);
            byte[] rawBytes = ReadBoundedPayload(gzip, MaxPayloadBytes);
            string computedHash = ComputeCrc32(rawBytes).ToString("X8");
            if (!string.Equals(computedHash, parts[1], StringComparison.OrdinalIgnoreCase))
            {
                error = $"Checksum mismatch (expected {parts[1]}, got {computedHash}).";
                kind = ShareCodeErrorKind.ChecksumMismatch;
                return false;
            }

            using var doc = JsonDocument.Parse(rawBytes);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Expected an object of entity selections.");
            var parsed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (JsonProperty property in doc.RootElement.EnumerateObject())
            {
                if (parsed.Count >= MaxEntries)
                    throw new ShareCodeBudgetException("Too many share code entries.");
                if (property.Name.Length > MaxEntityIdLength ||
                    (property.Value.ValueKind == JsonValueKind.String && property.Value.GetString()!.Length > MaxVersionLength))
                    throw new ShareCodeBudgetException("An entity ID or version exceeds the size limit.");
                if (!TryReadSelection(property, out string id, out string version) || !parsed.TryAdd(id, version))
                    throw new InvalidDataException("Invalid or duplicate entity selection.");
            }
            selection = parsed;
            kind = ShareCodeErrorKind.None;
            return true;
        }
        catch (Exception ex)
        {
            error = $"Failed to decode share code: {ex.Message}";
            kind = DecodeErrorKind(ex);
            return false;
        }
    }

    private static byte[] EncodeSparseDelta(ImmutableArray<int> baseStates, int[] targetStates)
    {
        using var ms = new MemoryStream();
        int prevIndex = -1;
        for (int i = 0; i < targetStates.Length; i++)
        {
            int target = targetStates[i];
            if (target == baseStates[i]) continue;

            int delta = i - prevIndex - 1;
            prevIndex = i;

            int lowState = target < 7 ? target : 7;
            WriteVarUInt(ms, (uint)((delta << 3) | lowState));
            if (target >= 7)
            {
                WriteVarUInt(ms, (uint)target);
            }
        }
        return ms.ToArray();
    }

    private static int[] DecodeSparseDelta(ImmutableArray<ShareCodeEntry> timelines, ImmutableArray<int> baseStates, byte[] body)
    {
        int[] states = baseStates.ToArray();

        int offset = 0;
        int prevIndex = -1;
        while (offset < body.Length)
        {
            uint token = ReadVarUInt(body, ref offset);
            int delta = (int)(token >> 3);
            int state = (int)(token & 7u);
            if (state == 7)
            {
                state = ValidateExtendedState(ReadVarUInt(body, ref offset));
            }

            int idx = prevIndex + 1 + delta;
            if (idx < 0 || idx >= timelines.Length)
                throw new InvalidDataException("Entity index out of bounds in STM2 delta payload.");
            if (state > timelines[idx].TargetVersions.Length)
                throw new InvalidDataException("State index out of bounds in STM2 delta payload.");

            states[idx] = state;
            prevIndex = idx;
        }

        return states;
    }

    internal static int ValidateExtendedState(uint state)
    {
        if (state < 7 || state > int.MaxValue)
            throw new InvalidDataException("Invalid extended state in STM2 delta payload.");
        return (int)state;
    }

    private static int BitWidthForStates(int stateCount)
    {
        int bits = 1;
        int maxVal = 2;
        while (maxVal < stateCount)
        {
            bits++;
            maxVal <<= 1;
        }
        return bits;
    }

    private static byte[] EncodeDenseBitPacked(ImmutableArray<ShareCodeEntry> timelines, int[] targetStates)
    {
        int totalBits = 0;
        for (int i = 0; i < timelines.Length; i++)
        {
            totalBits += BitWidthForStates(timelines[i].TargetVersions.Length + 1);
        }

        var buffer = new byte[(totalBits + 7) / 8];
        int bitPos = 0;
        for (int i = 0; i < timelines.Length; i++)
        {
            int width = BitWidthForStates(timelines[i].TargetVersions.Length + 1);
            int val = targetStates[i];
            for (int b = 0; b < width; b++)
            {
                if (((val >> b) & 1) != 0)
                {
                    buffer[bitPos >> 3] |= (byte)(1 << (bitPos & 7));
                }
                bitPos++;
            }
        }
        return buffer;
    }

    private static int[] DecodeDenseBitPacked(ImmutableArray<ShareCodeEntry> timelines, byte[] body)
    {
        int totalBits = 0;
        for (int i = 0; i < timelines.Length; i++)
        {
            totalBits += BitWidthForStates(timelines[i].TargetVersions.Length + 1);
        }

        int expectedBytes = (totalBits + 7) / 8;
        if (body.Length != expectedBytes)
            throw new InvalidDataException($"Invalid STM2 dense length (expected {expectedBytes} bytes, got {body.Length}).");

        var states = new int[timelines.Length];
        int bitPos = 0;
        for (int i = 0; i < timelines.Length; i++)
        {
            int width = BitWidthForStates(timelines[i].TargetVersions.Length + 1);
            int val = 0;
            for (int b = 0; b < width; b++)
            {
                if ((body[bitPos >> 3] & (1 << (bitPos & 7))) != 0)
                {
                    val |= 1 << b;
                }
                bitPos++;
            }
            if (val > timelines[i].TargetVersions.Length)
                throw new InvalidDataException($"Invalid snapshot value {val} for {timelines[i].EntityId}.");
            states[i] = val;
        }

        // Verify unused trailing padding bits are zero.
        int totalAvailableBits = expectedBytes * 8;
        for (int pad = bitPos; pad < totalAvailableBits; pad++)
        {
            if ((body[pad >> 3] & (1 << (pad & 7))) != 0)
                throw new InvalidDataException("Non-zero padding bits in STM2 payload.");
        }

        return states;
    }

    private static void WriteVarUInt(Stream stream, uint value)
    {
        while (value >= 0x80u)
        {
            stream.WriteByte((byte)((value & 0x7Fu) | 0x80u));
            value >>= 7;
        }
        stream.WriteByte((byte)value);
    }

    private static uint ReadVarUInt(byte[] buffer, ref int offset)
    {
        uint result = 0;
        int shift = 0;
        while (offset < buffer.Length)
        {
            byte b = buffer[offset++];
            ValidateVarUIntGroup(shift, b);
            result |= (uint)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return result;
            shift += 7;
        }
        throw new InvalidDataException("Truncated varint in STM2 payload.");
    }

    internal static void ValidateVarUIntGroup(int shift, byte group)
    {
        if (shift == 28 && (group & 0xF0) != 0)
            throw new InvalidDataException("Varint overflow in STM2 payload.");
        if (shift > 0 && group == 0)
            throw new InvalidDataException("Non-minimal varint in STM2 payload.");
    }

    private static byte[] DeflateRaw(byte[] raw)
    {
        using var ms = new MemoryStream();
        using (var deflate = new DeflateStream(ms, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            deflate.Write(raw, 0, raw.Length);
        }
        return ms.ToArray();
    }

    private static byte[] InflateRaw(byte[] packet, int offset, int length)
    {
        using var input = new MemoryStream(packet, offset, length, writable: false);
        using var deflate = new DeflateStream(input, CompressionMode.Decompress);
        return ReadBoundedPayload(deflate, MaxPayloadBytes);
    }

    internal static byte[] ReadBoundedPayload(Stream decompressed, int byteLimit)
    {
        using var output = new MemoryStream();
        byte[] buffer = new byte[4096];
        int count;
        while ((count = decompressed.Read(buffer)) != 0)
        {
            if (output.Length + count > byteLimit)
                throw new ShareCodeBudgetException("Decompressed share code exceeds the size limit.");
            output.Write(buffer, 0, count);
        }
        return output.ToArray();
    }

    private static string ToBase64Url(byte[] bytes)
    {
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    private static byte[] FromBase64Url(string base64Url)
    {
        string base64 = base64Url.Replace('-', '+').Replace('_', '/');
        int mod = base64.Length % 4;
        if (mod == 1)
            throw new FormatException("Invalid Base64Url length.");
        if (mod != 0)
        {
            base64 = base64.PadRight(base64.Length + (4 - mod), '=');
        }
        if (base64.Length > (MaxCompressedBytes + 2) / 3 * 4)
            throw new ShareCodeBudgetException("Compressed share code exceeds the size limit.");
        byte[] bytes = Convert.FromBase64String(base64);
        if (bytes.Length > MaxCompressedBytes)
            throw new ShareCodeBudgetException("Compressed share code exceeds the size limit.");
        return bytes;
    }

    internal static bool TryReadSelection(JsonProperty property, out string id, out string version)
    {
        id = property.Name.Trim().ToUpperInvariant();
        version = string.Empty;
        if (id.Length == 0 || property.Name.Length > MaxEntityIdLength || property.Value.ValueKind != JsonValueKind.String)
            return false;
        string? value = property.Value.GetString();
        if (value is null || value.Length > MaxVersionLength)
            return false;
        version = VersionComparer.Normalize(value);
        return version.Length != 0;
    }

    private static string SerializeCanonicalSelection(IReadOnlyDictionary<string, string> selection)
    {
        var sorted = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, string> kvp in selection)
        {
            if (string.IsNullOrWhiteSpace(kvp.Key) || string.IsNullOrWhiteSpace(kvp.Value))
            {
                continue;
            }
            string normalizedVersion = VersionComparer.Normalize(kvp.Value);
            if (string.Equals(normalizedVersion, RollbackRegistry.LatestVersionToken, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            sorted[kvp.Key.Trim().ToUpperInvariant()] = normalizedVersion;
        }

        return JsonSerializer.Serialize(sorted);
    }

    private static uint[] BuildCrc32Table()
    {
        const uint poly = 0xEDB88320u;
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int bit = 0; bit < 8; bit++)
            {
                c = (c & 1u) != 0 ? (poly ^ (c >> 1)) : (c >> 1);
            }
            table[i] = c;
        }
        return table;
    }

    private static uint ComputeCrc32(byte[] data)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (byte b in data)
        {
            crc = Crc32Table[(crc ^ b) & 0xFFu] ^ (crc >> 8);
        }
        return crc ^ 0xFFFFFFFFu;
    }
}
