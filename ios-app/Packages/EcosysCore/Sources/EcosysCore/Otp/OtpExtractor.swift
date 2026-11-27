import Foundation

public struct OtpExtractionResult: Sendable, Equatable {
    public let code: String
    public let confidenceScore: Int
    public let matchedCue: String

    public init(code: String, confidenceScore: Int, matchedCue: String) {
        self.code = code
        self.confidenceScore = confidenceScore
        self.matchedCue = matchedCue
    }
}

private struct SendableRegex: @unchecked Sendable {
    let regex: NSRegularExpression

    init(_ pattern: String, caseInsensitive: Bool = false) {
        let options: NSRegularExpression.Options = caseInsensitive ? [.caseInsensitive] : []
        // All patterns are compile-time static literals validated across platforms.
        self.regex = try! NSRegularExpression(pattern: pattern, options: options)
    }

    func isMatch(in text: NSString, range: NSRange) -> Bool {
        regex.firstMatch(in: text as String, options: [], range: range) != nil
    }

    func matches(in text: NSString, range: NSRange) -> [NSTextCheckingResult] {
        regex.matches(in: text as String, options: [], range: range)
    }
}

public enum OtpExtractor {
    private static let minimumAcceptanceScore = 40

    private static let strongCues: [(regex: SendableRegex, weight: Int, cue: String)] = [
        (SendableRegex(#"\bverification\s+code\b"#, caseInsensitive: true), 50, "verification code"),
        (SendableRegex(#"\bsecurity\s+code\b"#, caseInsensitive: true), 50, "security code"),
        (SendableRegex(#"\bauthentication\s+code\b"#, caseInsensitive: true), 50, "authentication code"),
        (SendableRegex(#"\blogin\s+code\b"#, caseInsensitive: true), 50, "login code"),
        (SendableRegex(#"\bone[\s-]?time\s+(?:passcode|password|code|pin)\b"#, caseInsensitive: true), 50, "one-time passcode"),
        (SendableRegex(#"\bone[\s-]?time\b"#, caseInsensitive: true), 45, "one-time"),
        (SendableRegex(#"\bpasscode\b"#, caseInsensitive: true), 50, "passcode"),
        (SendableRegex(#"\b2fa\b"#, caseInsensitive: true), 50, "2fa"),
        (SendableRegex(#"\botp\b"#, caseInsensitive: true), 50, "otp"),
    ]

    private static let mediumCues: [(regex: SendableRegex, weight: Int, cue: String)] = [
        (SendableRegex(#"\bcode\b"#, caseInsensitive: true), 35, "code"),
        (SendableRegex(#"\bverify\b"#, caseInsensitive: true), 30, "verify"),
        (SendableRegex(#"\bconfirm\b"#, caseInsensitive: true), 25, "confirm"),
        (SendableRegex(#"\bsign[\s-]?in\b"#, caseInsensitive: true), 25, "sign in"),
        (SendableRegex(#"\blogin\b"#, caseInsensitive: true), 25, "login"),
        (SendableRegex(#"\bvalid\s+for\b"#, caseInsensitive: true), 20, "valid for"),
        (SendableRegex(#"\bexpires\s+in\b"#, caseInsensitive: true), 20, "expires in"),
        (SendableRegex(#"\bdo\s+not\s+share\b"#, caseInsensitive: true), 30, "do not share"),
        (SendableRegex(#"\bnever\s+share\b"#, caseInsensitive: true), 30, "never share"),
    ]

    private static let disqualifierSpans: [SendableRegex] = [
        SendableRegex(#"[$€£₹¥]\s*\d+(?:[.,]\d+)?"#),
        SendableRegex(#"\b(?:USD|EUR|GBP|INR|CAD|AUD|JPY)\s+\d+(?:[.,]\d+)?\b"#, caseInsensitive: true),
        SendableRegex(#"\b\d+\.\d+\b"#),
        SendableRegex(#"\b\d{1,3}(?:,\d{3})+\b"#),
        SendableRegex(#"\b\d{4}[-/.]\d{1,2}[-/.]\d{1,2}\b"#),
        SendableRegex(#"\b\d{1,2}[-/.]\d{1,2}[-/.]\d{2,4}\b"#),
        SendableRegex(#"\b\d{1,2}:\d{2}(?::\d{2})?\b"#),
        SendableRegex(#"(?:\+\d{1,3}[\s.-]?)?(?:\(\d{2,4}\)[\s.-]?|\b\d{3}[-.\s])\d{3}[-.\s]\d{4}\b"#),
        SendableRegex(#"\b(?:ext|extension)\.?\s*\d{2,6}\b"#, caseInsensitive: true),
        SendableRegex(#"https?://\S+"#, caseInsensitive: true),
    ]

    private static let prefixDisqualifierRegex = SendableRegex(
        #"\b(?:order|invoice|receipt|tracking|reference|ref|zip|postal|apt|suite|unit|flight|gate|port|card\s+ending\s+in|ending\s+in|account)\s*#?\s*$"#,
        caseInsensitive: true
    )

    private static let suffixDisqualifierRegex = SendableRegex(
        #"^\s*(?:bytes|kb|mb|gb|tb|kg|lbs|miles|km|px|ms)\b"#,
        caseInsensitive: true
    )

    private static let googlePrefixRegex = SendableRegex(#"\bG-(\d{6})\b"#)
    private static let hyphenatedSixDigitRegex = SendableRegex(#"(?<![\d-])(\d{3})-(\d{3})(?![\d-])"#)
    private static let contiguousDigitsRegex = SendableRegex(#"(?<![\d.,-])(\d{4,8})(?![\d.,-])"#)

    public static func extractCode(_ body: String?) -> String? {
        extract(sender: nil, title: nil, body: body)?.code
    }

    public static func extract(sender: String?, title: String?, body: String?) -> OtpExtractionResult? {
        guard let body, !body.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
            return nil
        }

        _ = sender
        _ = title

        let nsBody = body as NSString
        let fullRange = NSRange(location: 0, length: nsBody.length)

        var excludedSpans: [(start: Int, end: Int)] = []
        for regex in disqualifierSpans {
            for match in regex.matches(in: nsBody, range: fullRange) {
                excludedSpans.append((match.range.location, match.range.location + match.range.length))
            }
        }

        var contextScore = 0
        var bestCue = ""
        var hasStrongCue = false

        for item in strongCues {
            if item.regex.isMatch(in: nsBody, range: fullRange) {
                contextScore += item.weight
                hasStrongCue = true
                if bestCue.isEmpty {
                    bestCue = item.cue
                }
            }
        }

        for item in mediumCues {
            if item.regex.isMatch(in: nsBody, range: fullRange) {
                contextScore += item.weight
                if bestCue.isEmpty {
                    bestCue = item.cue
                }
            }
        }

        var candidates: [(code: String, start: Int, end: Int, bonus: Int, cue: String)] = []

        for match in googlePrefixRegex.matches(in: nsBody, range: fullRange) {
            let code = nsBody.substring(with: match.range(at: 1))
            candidates.append((code, match.range.location, match.range.location + match.range.length, 50, "G-prefix"))
        }

        if hasStrongCue {
            for match in hyphenatedSixDigitRegex.matches(in: nsBody, range: fullRange) {
                let part1 = nsBody.substring(with: match.range(at: 1))
                let part2 = nsBody.substring(with: match.range(at: 2))
                candidates.append((part1 + part2, match.range.location, match.range.location + match.range.length, 10, bestCue))
            }
        }

        for match in contiguousDigitsRegex.matches(in: nsBody, range: fullRange) {
            let code = nsBody.substring(with: match.range(at: 1))
            candidates.append((code, match.range.location, match.range.location + match.range.length, 0, bestCue))
        }

        var best: OtpExtractionResult?
        for candidate in candidates {
            if overlapsExcluded(start: candidate.start, end: candidate.end, excluded: excludedSpans) {
                continue
            }

            let prefixStart = max(0, candidate.start - 40)
            let before = nsBody.substring(with: NSRange(location: prefixStart, length: candidate.start - prefixStart))
            let afterLen = min(nsBody.length - candidate.end, 24)
            let after = nsBody.substring(with: NSRange(location: candidate.end, length: afterLen))

            let nsBefore = before as NSString
            let nsAfter = after as NSString
            if prefixDisqualifierRegex.isMatch(in: nsBefore, range: NSRange(location: 0, length: nsBefore.length)) ||
               suffixDisqualifierRegex.isMatch(in: nsAfter, range: NSRange(location: 0, length: nsAfter.length)) {
                continue
            }

            var score = contextScore + candidate.bonus
            if hasNearbyPositiveCue(before: before, after: after) {
                score += 15
            }
            if candidate.code.count == 6 {
                score += 5
            }

            guard score >= minimumAcceptanceScore else {
                continue
            }

            if best == nil || score > best!.confidenceScore {
                let resolvedCue = candidate.cue.isEmpty ? "otp" : candidate.cue
                best = OtpExtractionResult(code: candidate.code, confidenceScore: score, matchedCue: resolvedCue)
            }
        }

        return best
    }

    private static func overlapsExcluded(start: Int, end: Int, excluded: [(start: Int, end: Int)]) -> Bool {
        for span in excluded where start < span.end && end > span.start {
            return true
        }
        return false
    }

    private static func hasNearbyPositiveCue(before: String, after: String) -> Bool {
        let window = "\(before) \(after)" as NSString
        let range = NSRange(location: 0, length: window.length)
        for item in strongCues where item.regex.isMatch(in: window, range: range) {
            return true
        }
        for item in mediumCues where item.regex.isMatch(in: window, range: range) {
            return true
        }
        return false
    }
}
