using System;
using System.Collections.Generic;

namespace SpireTimeMachine.Core;

/// <summary>
/// Compares semantic version strings such as "0.107.1", "v0.111.1", "0.114.0".
/// </summary>
public sealed class VersionComparer : IComparer<string>
{
    public static readonly VersionComparer Instance = new();

    public static string Normalize(string version)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return string.Empty;
        }
        string trimmed = version.Trim();
        return trimmed.StartsWith('v') || trimmed.StartsWith('V') ? trimmed[1..] : trimmed;
    }

    public int Compare(string? x, string? y)
    {
        string a = Normalize(x ?? string.Empty);
        string b = Normalize(y ?? string.Empty);

        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        if (TryParseTuple(a, out (int Major, int Minor, int Patch) va) &&
            TryParseTuple(b, out (int Major, int Minor, int Patch) vb))
        {
            int cmp = va.Major.CompareTo(vb.Major);
            if (cmp != 0) return cmp;
            cmp = va.Minor.CompareTo(vb.Minor);
            if (cmp != 0) return cmp;
            return va.Patch.CompareTo(vb.Patch);
        }

        return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
    }

    public static bool TryParseTuple(string version, out (int Major, int Minor, int Patch) parsed)
    {
        parsed = default;
        string normalized = Normalize(version);
        if (string.IsNullOrEmpty(normalized))
        {
            return false;
        }

        // Strip any pre-release suffix if present (e.g. "0.114.0-beta")
        int dashIdx = normalized.IndexOf('-');
        if (dashIdx >= 0)
        {
            normalized = normalized[..dashIdx];
        }

        string[] parts = normalized.Split('.');
        if (parts.Length < 2 || parts.Length > 3)
        {
            return false;
        }

        if (!int.TryParse(parts[0], out int major) || !int.TryParse(parts[1], out int minor))
        {
            return false;
        }

        int patch = 0;
        if (parts.Length == 3 && !int.TryParse(parts[2], out patch))
        {
            return false;
        }

        parsed = (major, minor, patch);
        return true;
    }
}
