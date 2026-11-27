using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Ecosys.E2E.Tests.Fixtures;

public sealed record SchemaValidationResult(
    bool IsValid,
    IReadOnlyList<string> Errors);

public sealed record OtpVectorCase(
    string Id,
    string Sender,
    string Title,
    string Body,
    string? ExpectedCode);

public sealed record CsprojInspectionResult(
    IReadOnlyList<string> TargetFrameworks,
    string? PlatformTarget,
    bool UseWinUI,
    string? WindowsPackageType,
    IReadOnlyList<string> ProjectReferences,
    IReadOnlyList<(string Include, string? Version)> PackageReferences,
    bool HasInternalsVisibleTo);

public sealed record EntitlementsInspectionResult(
    IReadOnlyList<string> ApplicationGroups,
    IReadOnlyList<string> KeychainAccessGroups,
    bool HasRestrictedNetworkExtension,
    IReadOnlySet<string> AllKeys);

public sealed record XamlInspectionResult(
    bool HasRequestedThemeDefault,
    string? ExplicitRequestedTheme,
    bool UsesMicaOrAcrylic,
    int AutomationNameCount,
    int TotalElementCount);

public sealed record AppxManifestInspectionResult(
    string? PackageName,
    string? Publisher,
    string? Version,
    IReadOnlyList<string> Capabilities,
    bool HasExplorerExtension);

public sealed record YamlValidationResult(
    bool IsValid,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> TopLevelKeys,
    int NonEmptyLineCount);

public sealed record CApiHeaderValidationResult(
    bool IsValid,
    bool HasExternCGuard,
    IReadOnlyList<string> FoundSymbols,
    IReadOnlyList<string> MissingSymbols,
    IReadOnlyList<string> Errors);

public sealed record SwiftHigScanResult(
    int FileCount,
    bool UsesNetworkFramework,
    bool UsesForbiddenNetworkExtension,
    bool ReferencesAppGroup,
    bool UsesAppIntents,
    bool UsesSetFocusStateIntent,
    bool UsesVisionKit,
    bool UsesPencilKit,
    bool UsesTipKit,
    int AccessibilityLabelCount,
    int ReduceMotionReferenceCount,
    int AdaptiveMaterialOrColorSchemeCount,
    IReadOnlyList<string> Violations);

public static partial class StaticContractValidators
{
    public static readonly IReadOnlyList<string> RequiredAirPlayCSymbols =
    [
        "ecosys_airplay_create",
        "ecosys_airplay_start",
        "ecosys_airplay_stop",
        "ecosys_airplay_resize",
        "ecosys_airplay_destroy"
    ];

    public static SchemaValidationResult ValidateJsonAgainstSchema(
        string json,
        string schemaJson,
        string? definitionName = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        ArgumentException.ThrowIfNullOrWhiteSpace(schemaJson);

        var errors = new List<string>();
        using JsonDocument instanceDoc = JsonDocument.Parse(json);
        using JsonDocument schemaDoc = JsonDocument.Parse(schemaJson);

        JsonElement rootSchema = schemaDoc.RootElement;
        JsonElement targetSchema = rootSchema;

        if (!string.IsNullOrWhiteSpace(definitionName))
        {
            if (!rootSchema.TryGetProperty("$defs", out JsonElement defs) ||
                !defs.TryGetProperty(definitionName, out targetSchema))
            {
                return new SchemaValidationResult(false, [$"Schema definition '{definitionName}' not found in $defs."]);
            }
        }

        ValidateElement(instanceDoc.RootElement, targetSchema, rootSchema, "$", errors);
        return new SchemaValidationResult(errors.Count == 0, errors);
    }

    private static void ValidateElement(
        JsonElement value,
        JsonElement schema,
        JsonElement rootSchema,
        string path,
        List<string> errors)
    {
        if (schema.TryGetProperty("$ref", out JsonElement refProp) && refProp.ValueKind == JsonValueKind.String)
        {
            string refTarget = refProp.GetString()!;
            if (ResolveJsonPointer(rootSchema, refTarget, out JsonElement resolved))
            {
                ValidateElement(value, resolved, rootSchema, path, errors);
                return;
            }

            errors.Add($"{path}: Unresolved schema $ref '{refTarget}'.");
            return;
        }

        if (schema.TryGetProperty("type", out JsonElement typeProp) &&
            !MatchesJsonType(value, typeProp, out string? expectedDesc))
        {
            errors.Add($"{path}: Expected type {expectedDesc}, got {value.ValueKind}.");
            return;
        }

        if (value.ValueKind == JsonValueKind.Null)
        {
            return;
        }

        if (schema.TryGetProperty("const", out JsonElement constProp) &&
            !JsonElementsEqual(value, constProp))
        {
            errors.Add($"{path}: Expected const {constProp.GetRawText()}, got {value.GetRawText()}.");
        }

        if (schema.TryGetProperty("enum", out JsonElement enumProp) && enumProp.ValueKind == JsonValueKind.Array)
        {
            bool matched = enumProp.EnumerateArray().Any(item => JsonElementsEqual(value, item));
            if (!matched)
            {
                errors.Add($"{path}: Value {value.GetRawText()} is not in allowed enum.");
            }
        }

        switch (value.ValueKind)
        {
            case JsonValueKind.String:
            {
                string str = value.GetString() ?? string.Empty;
                if (schema.TryGetProperty("minLength", out JsonElement minLen) && str.Length < minLen.GetInt32())
                {
                    errors.Add($"{path}: String length {str.Length} < minLength {minLen.GetInt32()}.");
                }

                if (schema.TryGetProperty("maxLength", out JsonElement maxLen) && str.Length > maxLen.GetInt32())
                {
                    errors.Add($"{path}: String length {str.Length} > maxLength {maxLen.GetInt32()}.");
                }

                if (schema.TryGetProperty("pattern", out JsonElement patProp) && patProp.ValueKind == JsonValueKind.String)
                {
                    string pattern = patProp.GetString()!;
                    if (!Regex.IsMatch(str, pattern, RegexOptions.CultureInvariant))
                    {
                        errors.Add($"{path}: String '{str}' does not match pattern '{pattern}'.");
                    }
                }

                break;
            }

            case JsonValueKind.Number:
            {
                double num = value.GetDouble();
                if (schema.TryGetProperty("minimum", out JsonElement minProp) && num < minProp.GetDouble())
                {
                    errors.Add($"{path}: Number {num} < minimum {minProp.GetDouble()}.");
                }

                if (schema.TryGetProperty("maximum", out JsonElement maxProp) && num > maxProp.GetDouble())
                {
                    errors.Add($"{path}: Number {num} > maximum {maxProp.GetDouble()}.");
                }

                break;
            }

            case JsonValueKind.Array:
            {
                int count = value.GetArrayLength();
                if (schema.TryGetProperty("minItems", out JsonElement minItems) && count < minItems.GetInt32())
                {
                    errors.Add($"{path}: Array length {count} < minItems {minItems.GetInt32()}.");
                }

                if (schema.TryGetProperty("items", out JsonElement itemSchema))
                {
                    int idx = 0;
                    foreach (JsonElement item in value.EnumerateArray())
                    {
                        ValidateElement(item, itemSchema, rootSchema, $"{path}[{idx}]", errors);
                        idx++;
                    }
                }

                break;
            }

            case JsonValueKind.Object:
            {
                if (schema.TryGetProperty("required", out JsonElement reqProp) && reqProp.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement req in reqProp.EnumerateArray())
                    {
                        string key = req.GetString()!;
                        if (!value.TryGetProperty(key, out _))
                        {
                            errors.Add($"{path}: Missing required property '{key}'.");
                        }
                    }
                }

                bool hasProps = schema.TryGetProperty("properties", out JsonElement propsSchema) &&
                                propsSchema.ValueKind == JsonValueKind.Object;

                bool hasAdditionalPropBool = schema.TryGetProperty("additionalProperties", out JsonElement addProps);

                foreach (JsonProperty prop in value.EnumerateObject())
                {
                    if (hasProps && propsSchema.TryGetProperty(prop.Name, out JsonElement propSchema))
                    {
                        ValidateElement(prop.Value, propSchema, rootSchema, $"{path}.{prop.Name}", errors);
                    }
                    else if (hasAdditionalPropBool)
                    {
                        if (addProps.ValueKind == JsonValueKind.False)
                        {
                            errors.Add($"{path}: Unexpected additional property '{prop.Name}'.");
                        }
                        else if (addProps.ValueKind == JsonValueKind.Object)
                        {
                            ValidateElement(prop.Value, addProps, rootSchema, $"{path}.{prop.Name}", errors);
                        }
                    }
                }

                break;
            }
        }
    }

    private static bool ResolveJsonPointer(JsonElement root, string pointer, out JsonElement resolved)
    {
        resolved = default;
        if (!pointer.StartsWith("#/", StringComparison.Ordinal))
        {
            return false;
        }

        JsonElement current = root;
        foreach (string rawSegment in pointer[2..].Split('/'))
        {
            string segment = rawSegment.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
            if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(segment, out JsonElement next))
            {
                return false;
            }

            current = next;
        }

        resolved = current;
        return true;
    }

    private static bool MatchesJsonType(JsonElement value, JsonElement typeProp, out string expectedDesc)
    {
        if (typeProp.ValueKind == JsonValueKind.String)
        {
            string expected = typeProp.GetString()!;
            expectedDesc = expected;
            return MatchesSingleType(value, expected);
        }

        if (typeProp.ValueKind == JsonValueKind.Array)
        {
            var allowed = typeProp.EnumerateArray()
                .Where(e => e.ValueKind == JsonValueKind.String)
                .Select(e => e.GetString()!)
                .ToArray();
            expectedDesc = string.Join("|", allowed);
            return allowed.Any(t => MatchesSingleType(value, t));
        }

        expectedDesc = "unknown";
        return true;
    }

    private static bool MatchesSingleType(JsonElement value, string schemaType) => schemaType switch
    {
        "object" => value.ValueKind == JsonValueKind.Object,
        "array" => value.ValueKind == JsonValueKind.Array,
        "string" => value.ValueKind == JsonValueKind.String,
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "null" => value.ValueKind == JsonValueKind.Null,
        "number" => value.ValueKind == JsonValueKind.Number,
        "integer" => value.ValueKind == JsonValueKind.Number && IsWholeInteger(value),
        _ => true
    };

    private static bool IsWholeInteger(JsonElement value)
    {
        if (value.TryGetInt64(out _))
        {
            return true;
        }

        double d = value.GetDouble();
        return !double.IsNaN(d) && !double.IsInfinity(d) && Math.Floor(d) == d;
    }

    private static bool JsonElementsEqual(JsonElement a, JsonElement b)
    {
        if (a.ValueKind != b.ValueKind)
        {
            return false;
        }

        return a.ValueKind switch
        {
            JsonValueKind.String => string.Equals(a.GetString(), b.GetString(), StringComparison.Ordinal),
            JsonValueKind.Number => a.TryGetInt64(out long la) && b.TryGetInt64(out long lb)
                ? la == lb
                : Math.Abs(a.GetDouble() - b.GetDouble()) < 1e-12,
            JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null => true,
            _ => string.Equals(a.GetRawText(), b.GetRawText(), StringComparison.Ordinal)
        };
    }

    public static IReadOnlyList<OtpVectorCase> ParseOtpVectors(string otpVectorsJson)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(otpVectorsJson);
        using JsonDocument doc = JsonDocument.Parse(otpVectorsJson);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new JsonException("otp_vectors.json root must be a JSON array.");
        }

        var list = new List<OtpVectorCase>();
        foreach (JsonElement item in doc.RootElement.EnumerateArray())
        {
            string id = item.GetProperty("id").GetString()!;
            string sender = item.GetProperty("sender").GetString()!;
            string title = item.GetProperty("title").GetString()!;
            string body = item.GetProperty("body").GetString()!;
            JsonElement codeProp = item.GetProperty("expectedCode");
            string? expectedCode = codeProp.ValueKind == JsonValueKind.Null ? null : codeProp.GetString();
            list.Add(new OtpVectorCase(id, sender, title, body, expectedCode));
        }

        return list;
    }

    public static XDocument ParseXml(string xmlContent)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(xmlContent);
        return XDocument.Parse(xmlContent, LoadOptions.SetLineInfo);
    }

    public static CsprojInspectionResult InspectCsproj(string csprojXml)
    {
        XDocument doc = ParseXml(csprojXml);
        var tfms = new List<string>();

        foreach (XElement el in doc.Descendants())
        {
            if (el.Name.LocalName == "TargetFramework" && !string.IsNullOrWhiteSpace(el.Value))
            {
                tfms.Add(el.Value.Trim());
            }
            else if (el.Name.LocalName == "TargetFrameworks" && !string.IsNullOrWhiteSpace(el.Value))
            {
                tfms.AddRange(el.Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            }
        }

        string? platformTarget = doc.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "PlatformTarget")?.Value.Trim();

        bool useWinUI = string.Equals(
            doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "UseWinUI")?.Value.Trim(),
            "true",
            StringComparison.OrdinalIgnoreCase);

        string? windowsPackageType = doc.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "WindowsPackageType")?.Value.Trim();

        string[] projectRefs = doc.Descendants()
            .Where(e => e.Name.LocalName == "ProjectReference")
            .Select(e => e.Attribute("Include")?.Value ?? string.Empty)
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .ToArray();

        (string, string?)[] packageRefs = doc.Descendants()
            .Where(e => e.Name.LocalName == "PackageReference")
            .Select(e => (e.Attribute("Include")?.Value ?? string.Empty, e.Attribute("Version")?.Value))
            .Where(t => !string.IsNullOrWhiteSpace(t.Item1))
            .ToArray();

        bool hasInternalsVisibleTo = doc.Descendants()
            .Any(e => e.Name.LocalName == "InternalsVisibleTo" ||
                      (e.Name.LocalName == "AssemblyAttribute" &&
                       (e.Attribute("Include")?.Value.Contains("InternalsVisibleTo", StringComparison.OrdinalIgnoreCase) ?? false)));

        return new CsprojInspectionResult(
            tfms.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            platformTarget,
            useWinUI,
            windowsPackageType,
            projectRefs,
            packageRefs,
            hasInternalsVisibleTo);
    }

    public static IReadOnlyDictionary<string, object?> ParsePlist(string plistXml)
    {
        XDocument doc = ParseXml(plistXml);
        XElement rootDict = doc.Root?.Element("dict")
            ?? throw new XmlException("Plist XML must contain root <plist><dict>.");

        return ParsePlistDict(rootDict);
    }

    private static IReadOnlyDictionary<string, object?> ParsePlistDict(XElement dictElement)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        XElement[] children = dictElement.Elements().ToArray();

        for (int i = 0; i + 1 < children.Length; i += 2)
        {
            if (children[i].Name.LocalName != "key")
            {
                throw new XmlException($"Expected <key> element in plist <dict>, found <{children[i].Name.LocalName}>.");
            }

            string key = children[i].Value;
            result[key] = ParsePlistValue(children[i + 1]);
        }

        return result;
    }

    private static object? ParsePlistValue(XElement valueEl) => valueEl.Name.LocalName switch
    {
        "string" or "date" or "data" => valueEl.Value,
        "integer" => long.TryParse(valueEl.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long l)
            ? l
            : valueEl.Value,
        "real" => double.TryParse(valueEl.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double d)
            ? d
            : valueEl.Value,
        "true" => true,
        "false" => false,
        "array" => valueEl.Elements().Select(ParsePlistValue).ToArray(),
        "dict" => ParsePlistDict(valueEl),
        _ => valueEl.Value
    };

    public static EntitlementsInspectionResult InspectEntitlements(string entitlementsXml)
    {
        IReadOnlyDictionary<string, object?> dict = ParsePlist(entitlementsXml);
        var appGroups = ExtractStringArray(dict, "com.apple.security.application-groups");
        var keychainGroups = ExtractStringArray(dict, "keychain-access-groups");

        bool hasRestrictedNetworkExt = dict.Keys.Any(k =>
            k.Contains("networkextension", StringComparison.OrdinalIgnoreCase) ||
            k.Contains("hotspot", StringComparison.OrdinalIgnoreCase) ||
            k.Contains("multipath", StringComparison.OrdinalIgnoreCase));

        return new EntitlementsInspectionResult(
            appGroups,
            keychainGroups,
            hasRestrictedNetworkExt,
            new HashSet<string>(dict.Keys, StringComparer.Ordinal));
    }

    private static IReadOnlyList<string> ExtractStringArray(IReadOnlyDictionary<string, object?> dict, string key)
    {
        if (!dict.TryGetValue(key, out object? raw) || raw is not object?[] items)
        {
            return [];
        }

        return items.OfType<string>().ToArray();
    }

    public static XamlInspectionResult InspectXamlThemeAndA11y(string xamlXml)
    {
        XDocument doc = ParseXml(xamlXml);
        XElement[] elements = doc.Descendants().ToArray();

        string? explicitTheme = elements
            .Select(e => e.Attribute("RequestedTheme")?.Value)
            .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

        bool hasDefaultTheme = string.Equals(explicitTheme, "Default", StringComparison.OrdinalIgnoreCase);

        bool usesMicaOrAcrylic = elements.Any(e =>
            e.Name.LocalName.Contains("MicaBackdrop", StringComparison.OrdinalIgnoreCase) ||
            e.Name.LocalName.Contains("DesktopAcrylicBackdrop", StringComparison.OrdinalIgnoreCase)) ||
            xamlXml.Contains("MicaBackdrop", StringComparison.OrdinalIgnoreCase) ||
            xamlXml.Contains("DesktopAcrylicBackdrop", StringComparison.OrdinalIgnoreCase);

        int automationNameCount = elements.Count(e =>
            e.Attributes().Any(a =>
                a.Name.LocalName == "AutomationProperties.Name" ||
                (a.Name.LocalName == "Name" && a.Name.NamespaceName.Contains("AutomationProperties", StringComparison.OrdinalIgnoreCase))));

        return new XamlInspectionResult(
            hasDefaultTheme,
            explicitTheme,
            usesMicaOrAcrylic,
            automationNameCount,
            elements.Length);
    }

    public static AppxManifestInspectionResult InspectAppxManifest(string manifestXml)
    {
        XDocument doc = ParseXml(manifestXml);
        XElement? identity = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Identity");
        string? name = identity?.Attribute("Name")?.Value;
        string? publisher = identity?.Attribute("Publisher")?.Value;
        string? version = identity?.Attribute("Version")?.Value;

        string[] capabilities = doc.Descendants()
            .Where(e => e.Name.LocalName is "Capability" or "DeviceCapability")
            .Select(e => e.Attribute("Name")?.Value ?? string.Empty)
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .ToArray();

        bool hasExplorerExtension = doc.Descendants().Any(e =>
            e.Name.LocalName.Contains("ExplorerCommand", StringComparison.OrdinalIgnoreCase) ||
            e.Name.LocalName.Contains("FileExplorerContextMenus", StringComparison.OrdinalIgnoreCase) ||
            (e.Attribute("Category")?.Value.Contains("windows.fileExplorerContextMenus", StringComparison.OrdinalIgnoreCase) ?? false));

        return new AppxManifestInspectionResult(name, publisher, version, capabilities, hasExplorerExtension);
    }

    public static YamlValidationResult ValidateYamlStructure(string yamlContent)
    {
        if (string.IsNullOrWhiteSpace(yamlContent))
        {
            return new YamlValidationResult(false, ["YAML content is empty."], [], 0);
        }

        var errors = new List<string>();
        var topLevelKeys = new List<string>();
        int nonEmptyCount = 0;
        string[] lines = yamlContent.Replace("\r\n", "\n").Split('\n');

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#'))
            {
                continue;
            }

            nonEmptyCount++;
            int lineNum = i + 1;

            int indent = 0;
            while (indent < line.Length && line[indent] == ' ')
            {
                indent++;
            }

            if (indent < line.Length && line[indent] == '\t')
            {
                errors.Add($"Line {lineNum}: YAML forbids tab characters for indentation.");
                continue;
            }

            string trimmed = line.Trim();
            if (trimmed is "---" or "...")
            {
                continue;
            }

            if (HasUnbalancedQuotes(trimmed))
            {
                errors.Add($"Line {lineNum}: Unbalanced single or double quotes.");
            }

            if (indent == 0 && !trimmed.StartsWith('-') && !trimmed.StartsWith('#'))
            {
                int colonIdx = trimmed.IndexOf(':');
                if (colonIdx <= 0)
                {
                    errors.Add($"Line {lineNum}: Top-level YAML entry must be 'key: value' or list item.");
                }
                else
                {
                    topLevelKeys.Add(trimmed[..colonIdx].Trim().Trim('"', '\''));
                }
            }
        }

        return new YamlValidationResult(errors.Count == 0, errors, topLevelKeys, nonEmptyCount);
    }

    private static bool HasUnbalancedQuotes(string text)
    {
        bool inSingle = false;
        bool inDouble = false;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\\' && inDouble && i + 1 < text.Length)
            {
                i++;
                continue;
            }

            if (c == '\'' && !inDouble)
            {
                inSingle = !inSingle;
            }
            else if (c == '"' && !inSingle)
            {
                inDouble = !inDouble;
            }
            else if (c == '#' && !inSingle && !inDouble && (i == 0 || char.IsWhiteSpace(text[i - 1])))
            {
                break; // Start of YAML inline comment
            }
        }

        return inSingle || inDouble;
    }

    public static CApiHeaderValidationResult ValidateAirPlayCApiHeader(string headerContent)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(headerContent);

        bool hasExternC = headerContent.Contains("extern \"C\"", StringComparison.Ordinal);
        var found = new List<string>();
        var missing = new List<string>();
        var errors = new List<string>();

        if (!hasExternC)
        {
            errors.Add("Missing extern \"C\" linkage guard in header.");
        }

        foreach (string symbol in RequiredAirPlayCSymbols)
        {
            if (Regex.IsMatch(headerContent, $@"\b{Regex.Escape(symbol)}\s*\(", RegexOptions.CultureInvariant))
            {
                found.Add(symbol);
            }
            else
            {
                missing.Add(symbol);
                errors.Add($"Missing required Contract 6 C ABI function declaration '{symbol}(...)'.");
            }
        }

        return new CApiHeaderValidationResult(errors.Count == 0, hasExternC, found, missing, errors);
    }

    public static SwiftHigScanResult ScanSwiftHigCompliance(IEnumerable<(string FilePath, string Content)> swiftFiles)
    {
        ArgumentNullException.ThrowIfNull(swiftFiles);

        int fileCount = 0;
        bool usesNetworkFramework = false;
        bool usesForbiddenNetworkExt = false;
        bool referencesAppGroup = false;
        bool usesAppIntents = false;
        bool usesSetFocusStateIntent = false;
        bool usesVisionKit = false;
        bool usesPencilKit = false;
        bool usesTipKit = false;
        int a11yLabelCount = 0;
        int reduceMotionCount = 0;
        int adaptiveCount = 0;
        var violations = new List<string>();

        foreach ((string filePath, string content) in swiftFiles)
        {
            fileCount++;
            if (string.IsNullOrEmpty(content))
            {
                continue;
            }

            if (content.Contains("import Network", StringComparison.Ordinal) ||
                content.Contains("NWBrowser", StringComparison.Ordinal) ||
                content.Contains("NWListener", StringComparison.Ordinal) ||
                content.Contains("NWConnection", StringComparison.Ordinal))
            {
                usesNetworkFramework = true;
            }

            if (content.Contains("import NetworkExtension", StringComparison.Ordinal) ||
                content.Contains("NEHotspotConfigurationManager", StringComparison.Ordinal) ||
                content.Contains("NEVPNManager", StringComparison.Ordinal))
            {
                usesForbiddenNetworkExt = true;
                violations.Add($"{filePath}: Forbidden NetworkExtension API usage breaks AltStore/Sideloadly free provisioning.");
            }

            if (content.Contains("group.com.ecosys.app", StringComparison.Ordinal))
            {
                referencesAppGroup = true;
            }

            if (content.Contains("import AppIntents", StringComparison.Ordinal) ||
                content.Contains(": AppIntent", StringComparison.Ordinal))
            {
                usesAppIntents = true;
            }

            if (content.Contains("SetFocusStateIntent", StringComparison.Ordinal))
            {
                usesSetFocusStateIntent = true;
            }

            if (content.Contains("VNDocumentCameraViewController", StringComparison.Ordinal) ||
                content.Contains("import VisionKit", StringComparison.Ordinal))
            {
                usesVisionKit = true;
            }

            if (content.Contains("PKCanvasView", StringComparison.Ordinal) ||
                content.Contains("import PencilKit", StringComparison.Ordinal))
            {
                usesPencilKit = true;
            }

            if (content.Contains("import TipKit", StringComparison.Ordinal))
            {
                usesTipKit = true;
            }

            a11yLabelCount += AccessibilityLabelRegex().Matches(content).Count;
            reduceMotionCount += ReduceMotionRegex().Matches(content).Count;
            adaptiveCount += AdaptiveSurfaceRegex().Matches(content).Count;
        }

        return new SwiftHigScanResult(
            fileCount,
            usesNetworkFramework,
            usesForbiddenNetworkExt,
            referencesAppGroup,
            usesAppIntents,
            usesSetFocusStateIntent,
            usesVisionKit,
            usesPencilKit,
            usesTipKit,
            a11yLabelCount,
            reduceMotionCount,
            adaptiveCount,
            violations);
    }

    [GeneratedRegex(@"\.accessibilityLabel\s*\(", RegexOptions.CultureInvariant)]
    private static partial Regex AccessibilityLabelRegex();

    [GeneratedRegex(@"accessibilityReduceMotion", RegexOptions.CultureInvariant)]
    private static partial Regex ReduceMotionRegex();

    [GeneratedRegex(@"(\.ultraThinMaterial|\.regularMaterial|\.thinMaterial|colorScheme|Color\.primary|Color\.secondary)", RegexOptions.CultureInvariant)]
    private static partial Regex AdaptiveSurfaceRegex();
}
