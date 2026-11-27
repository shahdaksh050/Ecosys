using System.Text.RegularExpressions;

namespace Ecosys.Core.Otp;

public sealed record OtpExtractionResult(string Code, int ConfidenceScore, string MatchedCue);

public static partial class OtpExtractor
{
    private const int MinimumAcceptanceScore = 40;

    private static readonly (Regex Pattern, int Weight, string Cue)[] StrongCues =
    [
        (new Regex(@"\bverification\s+code\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), 50, "verification code"),
        (new Regex(@"\bsecurity\s+code\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), 50, "security code"),
        (new Regex(@"\bauthentication\s+code\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), 50, "authentication code"),
        (new Regex(@"\blogin\s+code\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), 50, "login code"),
        (new Regex(@"\bone[\s-]?time\s+(?:passcode|password|code|pin)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), 50, "one-time passcode"),
        (new Regex(@"\bone[\s-]?time\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), 45, "one-time"),
        (new Regex(@"\bpasscode\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), 50, "passcode"),
        (new Regex(@"\b2fa\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), 50, "2fa"),
        (new Regex(@"\botp\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), 50, "otp"),
    ];

    private static readonly (Regex Pattern, int Weight, string Cue)[] MediumCues =
    [
        (new Regex(@"\bcode\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), 35, "code"),
        (new Regex(@"\bverify\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), 30, "verify"),
        (new Regex(@"\bconfirm\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), 25, "confirm"),
        (new Regex(@"\bsign[\s-]?in\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), 25, "sign in"),
        (new Regex(@"\blogin\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), 25, "login"),
        (new Regex(@"\bvalid\s+for\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), 20, "valid for"),
        (new Regex(@"\bexpires\s+in\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), 20, "expires in"),
        (new Regex(@"\bdo\s+not\s+share\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), 30, "do not share"),
        (new Regex(@"\bnever\s+share\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), 30, "never share"),
    ];

    private static readonly Regex[] DisqualifierSpans =
    [
        new(@"[$€£₹¥]\s*\d+(?:[.,]\d+)?", RegexOptions.Compiled),
        new(@"\b(?:USD|EUR|GBP|INR|CAD|AUD|JPY)\s+\d+(?:[.,]\d+)?\b", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"\b\d+\.\d+\b", RegexOptions.Compiled),
        new(@"\b\d{1,3}(?:,\d{3})+\b", RegexOptions.Compiled),
        new(@"\b\d{4}[-/.]\d{1,2}[-/.]\d{1,2}\b", RegexOptions.Compiled),
        new(@"\b\d{1,2}[-/.]\d{1,2}[-/.]\d{2,4}\b", RegexOptions.Compiled),
        new(@"\b\d{1,2}:\d{2}(?::\d{2})?\b", RegexOptions.Compiled),
        new(@"(?:\+\d{1,3}[\s.-]?)?(?:\(\d{2,4}\)[\s.-]?|\b\d{3}[-.\s])\d{3}[-.\s]\d{4}\b", RegexOptions.Compiled),
        new(@"\b(?:ext|extension)\.?\s*\d{2,6}\b", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"https?://\S+", RegexOptions.IgnoreCase | RegexOptions.Compiled),
    ];

    [GeneratedRegex(@"\b(?:order|invoice|receipt|tracking|reference|ref|zip|postal|apt|suite|unit|flight|gate|port|card\s+ending\s+in|ending\s+in|account)\s*#?\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PrefixDisqualifierRegex();

    [GeneratedRegex(@"^\s*(?:bytes|kb|mb|gb|tb|kg|lbs|miles|km|px|ms)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SuffixDisqualifierRegex();

    [GeneratedRegex(@"\bG-(\d{6})\b", RegexOptions.CultureInvariant)]
    private static partial Regex GooglePrefixRegex();

    [GeneratedRegex(@"(?<![\d-])(\d{3})-(\d{3})(?![\d-])", RegexOptions.CultureInvariant)]
    private static partial Regex HyphenatedSixDigitRegex();

    [GeneratedRegex(@"(?<![\d,-])(?<!\d\.)(\d{4,8})(?![\d,-])(?!\.\d)", RegexOptions.CultureInvariant)]
    private static partial Regex ContiguousDigitsRegex();

    public static string? ExtractCode(string? body)
        => Extract(sender: null, title: null, body: body)?.Code;

    public static OtpExtractionResult? Extract(string? sender, string? title, string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        _ = sender;
        _ = title;

        List<(int Start, int End)> excludedSpans = CollectExcludedSpans(body);

        int contextScore = 0;
        string bestCue = string.Empty;
        bool hasStrongCue = false;

        foreach ((Regex pattern, int weight, string cue) in StrongCues)
        {
            if (pattern.IsMatch(body))
            {
                contextScore += weight;
                hasStrongCue = true;
                if (bestCue.Length == 0)
                {
                    bestCue = cue;
                }
            }
        }

        foreach ((Regex pattern, int weight, string cue) in MediumCues)
        {
            if (pattern.IsMatch(body))
            {
                contextScore += weight;
                if (bestCue.Length == 0)
                {
                    bestCue = cue;
                }
            }
        }

        var candidates = new List<(string Code, int Start, int End, int Bonus, string Cue)>();

        foreach (Match m in GooglePrefixRegex().Matches(body))
        {
            candidates.Add((m.Groups[1].Value, m.Index, m.Index + m.Length, 50, "G-prefix"));
        }

        if (hasStrongCue)
        {
            foreach (Match m in HyphenatedSixDigitRegex().Matches(body))
            {
                string combined = m.Groups[1].Value + m.Groups[2].Value;
                candidates.Add((combined, m.Index, m.Index + m.Length, 10, bestCue));
            }
        }

        foreach (Match m in ContiguousDigitsRegex().Matches(body))
        {
            candidates.Add((m.Groups[1].Value, m.Index, m.Index + m.Length, 0, bestCue));
        }

        OtpExtractionResult? best = null;
        foreach ((string code, int start, int end, int bonus, string cue) in candidates)
        {
            if (OverlapsExcluded(start, end, excludedSpans))
            {
                continue;
            }

            int prefixStart = Math.Max(0, start - 40);
            string before = body[prefixStart..start];
            string after = body[end..Math.Min(body.Length, end + 24)];

            if (PrefixDisqualifierRegex().IsMatch(before) || SuffixDisqualifierRegex().IsMatch(after))
            {
                continue;
            }

            int score = contextScore + bonus;
            if (HasNearbyPositiveCue(before, after))
            {
                score += 15;
            }

            if (code.Length == 6)
            {
                score += 5;
            }

            if (score < MinimumAcceptanceScore)
            {
                continue;
            }

            if (best is null || score > best.ConfidenceScore)
            {
                string resolvedCue = string.IsNullOrEmpty(cue) ? "otp" : cue;
                best = new OtpExtractionResult(code, score, resolvedCue);
            }
        }

        return best;
    }

    private static List<(int Start, int End)> CollectExcludedSpans(string text)
    {
        var spans = new List<(int Start, int End)>();
        foreach (Regex rx in DisqualifierSpans)
        {
            foreach (Match m in rx.Matches(text))
            {
                spans.Add((m.Index, m.Index + m.Length));
            }
        }

        return spans;
    }

    private static bool OverlapsExcluded(int start, int end, List<(int Start, int End)> excluded)
    {
        foreach ((int exStart, int exEnd) in excluded)
        {
            if (start < exEnd && end > exStart)
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasNearbyPositiveCue(string before, string after)
    {
        string window = string.Concat(before, " ", after);
        foreach ((Regex pattern, _, _) in StrongCues)
        {
            if (pattern.IsMatch(window))
            {
                return true;
            }
        }

        foreach ((Regex pattern, _, _) in MediumCues)
        {
            if (pattern.IsMatch(window))
            {
                return true;
            }
        }

        return false;
    }
}
