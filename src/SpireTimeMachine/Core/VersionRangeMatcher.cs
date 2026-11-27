using System;
using MegaCrit.Sts2.Core.Debug;

namespace SpireTimeMachine.Core;

/// <summary>
/// Semantic version range evaluator and runtime game-version compatibility helper
/// used for future-version resilience checks and manifest range validation.
/// Supports <c>*</c>, exact versions (<c>0.114.0</c>), and space/comma-separated
/// comparator clauses (<c>&gt;=0.114.0 &lt;0.116.0</c>, <c>&lt;=0.114.0</c>, <c>&gt;0.113.0</c>, <c>==0.114.0</c>).
/// </summary>
public static class VersionRangeMatcher
{
    public const string TestedBaselineGameVersion = "0.114.0";

    public static bool IsSatisfied(string? actualVersion, string? rangeExpression)
    {
        if (string.IsNullOrWhiteSpace(rangeExpression) ||
            string.Equals(rangeExpression.Trim(), "*", StringComparison.Ordinal))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(actualVersion))
        {
            return true;
        }

        string normalizedActual = VersionComparer.Normalize(actualVersion);
        string[] clauses = rangeExpression.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (clauses.Length == 0)
        {
            return true;
        }

        foreach (string clause in clauses)
        {
            if (clause == "*")
            {
                continue;
            }

            if (clause.StartsWith(">=", StringComparison.Ordinal))
            {
                if (VersionComparer.Instance.Compare(normalizedActual, clause[2..]) < 0)
                    return false;
            }
            else if (clause.StartsWith("<=", StringComparison.Ordinal))
            {
                if (VersionComparer.Instance.Compare(normalizedActual, clause[2..]) > 0)
                    return false;
            }
            else if (clause.StartsWith("==", StringComparison.Ordinal))
            {
                if (VersionComparer.Instance.Compare(normalizedActual, clause[2..]) != 0)
                    return false;
            }
            else if (clause.StartsWith(">", StringComparison.Ordinal))
            {
                if (VersionComparer.Instance.Compare(normalizedActual, clause[1..]) <= 0)
                    return false;
            }
            else if (clause.StartsWith("<", StringComparison.Ordinal))
            {
                if (VersionComparer.Instance.Compare(normalizedActual, clause[1..]) >= 0)
                    return false;
            }
            else if (clause.StartsWith("=", StringComparison.Ordinal))
            {
                if (VersionComparer.Instance.Compare(normalizedActual, clause[1..]) != 0)
                    return false;
            }
            else
            {
                if (VersionComparer.Instance.Compare(normalizedActual, clause) != 0)
                    return false;
            }
        }

        return true;
    }
}

public sealed class GameVersionReport
{
    public string? DetectedVersion { get; init; }
    public string TestedBaselineVersion { get; init; } = VersionRangeMatcher.TestedBaselineGameVersion;

    public string DisplayVersion => string.IsNullOrWhiteSpace(DetectedVersion)
        ? TestedBaselineVersion
        : DetectedVersion;

    public bool IsAheadOfTestedBaseline =>
        !string.IsNullOrWhiteSpace(DetectedVersion) &&
        VersionComparer.Instance.Compare(DetectedVersion, TestedBaselineVersion) > 0;

    public bool IsOlderThanTestedBaseline =>
        !string.IsNullOrWhiteSpace(DetectedVersion) &&
        VersionComparer.Instance.Compare(DetectedVersion, TestedBaselineVersion) < 0;
}

public static class GameVersionDetector
{
    public static GameVersionReport DetectLiveReport()
    {
        string? detected = TryReadReleaseInfoVersion();
        return new GameVersionReport
        {
            DetectedVersion = detected,
            TestedBaselineVersion = VersionRangeMatcher.TestedBaselineGameVersion
        };
    }

    private static string? TryReadReleaseInfoVersion()
    {
        if (!ModEntry.IsLiveGodotRuntime)
        {
            return null;
        }

        try
        {
            string? raw = ReleaseInfoManager.Instance?.ReleaseInfo?.Version;
            if (!string.IsNullOrWhiteSpace(raw))
            {
                return VersionComparer.Normalize(raw);
            }
        }
        catch
        {
            // Fall back cleanly to TestedBaselineGameVersion.
        }

        return null;
    }
}
