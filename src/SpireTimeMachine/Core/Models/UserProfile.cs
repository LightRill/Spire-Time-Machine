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

        if (string.IsNullOrWhiteSpace(shareCode))
        {
            error = "Share code is empty.";
            return false;
        }

        string trimmed = shareCode.Trim();
        string[] parts = trimmed.Split(':');
        if (parts.Length != 3 || !string.Equals(parts[0], Prefix, StringComparison.Ordinal))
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

            byte[] compressed = Convert.FromBase64String(base64);
            using var input = new MemoryStream(compressed);
            using var gzip = new GZipStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            gzip.CopyTo(output);

            byte[] rawBytes = output.ToArray();
            string computedHash = ComputeCrc32(rawBytes).ToString("X8");
            if (!string.Equals(computedHash, parts[1], StringComparison.OrdinalIgnoreCase))
            {
                error = $"Checksum mismatch (expected {parts[1]}, got {computedHash}).";
                return false;
            }

            var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(rawBytes);
            if (parsed == null)
            {
                error = "Decoded payload is null.";
                return false;
            }

            foreach (KeyValuePair<string, string> kvp in parsed)
            {
                if (!string.IsNullOrWhiteSpace(kvp.Key) && !string.IsNullOrWhiteSpace(kvp.Value))
                {
                    selection[kvp.Key] = VersionComparer.Normalize(kvp.Value);
                }
            }

            return true;
        }
        catch (Exception ex)
        {
            error = $"Failed to decode share code: {ex.Message}";
            return false;
        }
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
            sorted[kvp.Key.ToUpperInvariant()] = normalizedVersion;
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
