using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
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

/// <summary>
/// Encodes and decodes compact share codes ("STM1:&lt;hash8&gt;:&lt;payload&gt;") and computes
/// deterministic 8-hex-character fingerprints for co-op multiplayer configuration alignment.
/// </summary>
public static class ProfileShareCode
{
    private const string Prefix = "STM1";
    public const int MaxCodeLength = 64 * 1024;
    public const int MaxCompressedBytes = 48 * 1024;
    public const int MaxPayloadBytes = 128 * 1024;
    public const int MaxEntries = 2048;
    public const int MaxEntityIdLength = 160;
    public const int MaxVersionLength = 64;
    private static readonly uint[] Crc32Table = BuildCrc32Table();

    public static string ComputeFingerprint(IReadOnlyDictionary<string, string> selection)
    {
        string canonical = SerializeCanonicalSelection(selection);
        uint crc = ComputeCrc32(Encoding.UTF8.GetBytes(canonical));
        return crc.ToString("X8");
    }

    public static string Encode(IReadOnlyDictionary<string, string> selection)
    {
        string canonical = SerializeCanonicalSelection(selection);
        byte[] rawBytes = Encoding.UTF8.GetBytes(canonical);
        string hash = ComputeCrc32(rawBytes).ToString("X8");

        using var ms = new MemoryStream();
        using (var gzip = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
        {
            gzip.Write(rawBytes, 0, rawBytes.Length);
        }

        string base64Url = Convert.ToBase64String(ms.ToArray())
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

        return $"{Prefix}:{hash}:{base64Url}";
    }

    public static bool TryDecode(string? shareCode, out Dictionary<string, string> selection, out string? error)
    {
        selection = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        error = null;

        if (shareCode is { Length: > MaxCodeLength })
        {
            error = "Share code exceeds the input limit.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(shareCode))
        {
            error = "Share code is empty.";
            return false;
        }

        string trimmed = shareCode.Trim();
        string[] parts = trimmed.Split(':', 3);
        if (parts.Length != 3 || parts[0] != Prefix || parts[1].Length != 8 || !parts[1].All(Uri.IsHexDigit))
        {
            error = "Invalid share code format (expected STM1:<hash>:<payload>).";
            return false;
        }

        try
        {
            string base64 = parts[2].Replace('-', '+').Replace('_', '/');
            int mod = base64.Length % 4;
            if (mod != 0)
            {
                base64 = base64.PadRight(base64.Length + (4 - mod), '=');
            }

            if (base64.Length > (MaxCompressedBytes + 2) / 3 * 4)
                throw new InvalidDataException("Compressed share code exceeds the size limit.");
            byte[] compressed = Convert.FromBase64String(base64);
            if (compressed.Length > MaxCompressedBytes)
                throw new InvalidDataException("Compressed share code exceeds the size limit.");
            using var input = new MemoryStream(compressed);
            using var gzip = new GZipStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            byte[] buffer = new byte[4096];
            int count;
            while ((count = gzip.Read(buffer)) != 0)
            {
                if (output.Length + count > MaxPayloadBytes)
                    throw new InvalidDataException("Decompressed share code exceeds the size limit.");
                output.Write(buffer, 0, count);
            }

            byte[] rawBytes = output.ToArray();
            string computedHash = ComputeCrc32(rawBytes).ToString("X8");
            if (!string.Equals(computedHash, parts[1], StringComparison.OrdinalIgnoreCase))
            {
                error = $"Checksum mismatch (expected {parts[1]}, got {computedHash}).";
                return false;
            }

            using var doc = JsonDocument.Parse(rawBytes);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Expected an object of entity selections.");
            var parsed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (JsonProperty property in doc.RootElement.EnumerateObject())
            {
                if (parsed.Count >= MaxEntries)
                    throw new InvalidDataException("Too many share code entries.");
                if (!TryReadSelection(property, out string id, out string version) || !parsed.TryAdd(id, version))
                    throw new InvalidDataException("Invalid or duplicate entity selection.");
            }
            selection = parsed;

            return true;
        }
        catch (Exception ex)
        {
            error = $"Failed to decode share code: {ex.Message}";
            return false;
        }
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
