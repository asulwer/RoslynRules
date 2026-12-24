using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RoslynRules.Json;

/// <summary>
/// Lightweight JSON schema validator for RoslynRules workflow and rule files.
/// Performs structural validation before deserialization to catch malformed files early.
/// Uses System.Text.Json.Nodes for AOT-safe parsing without reflection.
/// </summary>
public static class JsonSchemaValidator
{
    /// <summary>
    /// Validates a workflow JSON string and returns a list of validation errors.
    /// Empty list means the JSON is structurally valid.
    /// </summary>
    public static IReadOnlyList<string> ValidateWorkflow(string json)
    {
        var errors = new List<string>();

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json);
        }
        catch (JsonException ex)
        {
            errors.Add($"Invalid JSON: {ex.Message}");
            return errors;
        }

        if (root is not JsonObject obj)
        {
            errors.Add("Root element must be a JSON object.");
            return errors;
        }

        // Required fields
        if (!obj.ContainsKey("id"))
            errors.Add("Missing required field: 'id'.");
        else if (!IsValidGuid(obj["id"]))
            errors.Add("Field 'id' must be a valid GUID string.");

        if (!obj.ContainsKey("description"))
            errors.Add("Missing required field: 'description'.");
        else if (obj["description"]?.GetValueKind() != JsonValueKind.String)
            errors.Add("Field 'description' must be a string.");

        if (obj.ContainsKey("version") && !IsValidVersion(obj["version"]))
            errors.Add("Field 'version' must be a valid SemVer string (e.g. '1.0.0').");

        if (!obj.ContainsKey("rules"))
            errors.Add("Missing required field: 'rules'.");
        else
            ValidateRulesArray(obj["rules"], errors, "rules", canBeEmpty: false);

        // Optional field type checks
        if (obj.ContainsKey("isActive") && !IsBoolean(obj["isActive"]))
            errors.Add("Field 'isActive' must be a boolean.");

        if (obj.ContainsKey("modifiedBy") && !IsStringOrNull(obj["modifiedBy"]))
            errors.Add("Field 'modifiedBy' must be a string.");

        if (obj.ContainsKey("createdAt") && !IsValidDateTime(obj["createdAt"]))
            errors.Add("Field 'createdAt' must be a valid ISO 8601 date string.");

        if (obj.ContainsKey("modifiedAt") && !IsValidDateTime(obj["modifiedAt"]))
            errors.Add("Field 'modifiedAt' must be a valid ISO 8601 date string.");

        return errors;
    }

    /// <summary>
    /// Validates a rule JSON string and returns a list of validation errors.
    /// Empty list means the JSON is structurally valid.
    /// </summary>
    public static IReadOnlyList<string> ValidateRule(string json)
    {
        var errors = new List<string>();

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json);
        }
        catch (JsonException ex)
        {
            errors.Add($"Invalid JSON: {ex.Message}");
            return errors;
        }

        if (root is not JsonObject obj)
        {
            errors.Add("Root element must be a JSON object.");
            return errors;
        }

        ValidateRuleObject(obj, errors, "");
        return errors;
    }

    /// <summary>
    /// Validates that a JSON node is a non-empty array of rule objects.
    /// </summary>
    /// <param name="node">The list of rules.</param>
    /// <param name="errors">Receives what is wrong.</param>
    /// <param name="fieldName">Path of the list in the file.</param>
    /// <param name="canBeEmpty">A workflow needs rules, but a rule does not need child rules.</param>
    private static void ValidateRulesArray(JsonNode? node, List<string> errors, string fieldName, bool canBeEmpty)
    {
        if (node is not JsonArray array)
        {
            errors.Add($"Field '{fieldName}' must be an array.");
            return;
        }

        if (array.Count == 0 && !canBeEmpty)
        {
            errors.Add($"Field '{fieldName}' must contain at least one rule.");
            return;
        }

        for (int i = 0; i < array.Count; i++)
        {
            if (array[i] is JsonObject rule)
                ValidateRuleObject(rule, errors, $"{fieldName}[{i}].");
            else
                errors.Add($"Field '{fieldName}[{i}]' must be a rule object.");
        }
    }

    private static void ValidateRuleObject(JsonObject rule, List<string> errors, string path)
    {
        void Require(string name, Func<JsonNode?, bool> isValid, string expected)
        {
            if (!rule.ContainsKey(name))
                errors.Add(path.Length == 0 ? $"Missing required field: '{name}'." : $"Field '{path}{name}' is required.");
            else
                Check(name, isValid, expected);
        }

        void Check(string name, Func<JsonNode?, bool> isValid, string expected)
        {
            if (rule.TryGetPropertyValue(name, out var value) && !isValid(value))
                errors.Add($"Field '{path}{name}' must be {expected}.");
        }

        Require("id", IsValidGuid, "a valid GUID string");
        Require("description", IsString, "a string");

        // A rule can also consist of an action, or only group child rules.
        var hasOtherContent = rule["action"] is not null || rule["childRules"] is JsonArray { Count: > 0 };
        if (hasOtherContent)
            Check("expression", IsStringOrNull, "a string");
        else
            Require("expression", IsString, "a string");

        Check("version", IsValidVersion, "a valid SemVer string (e.g. '1.0.0')");
        Check("isActive", IsBoolean, "a boolean");
        Check("priority", IsInteger, "an integer");
        Check("action", IsStringOrNull, "a string");
        Check("cacheDuration", IsValidTimeSpan, "a number (seconds) or null");
        Check("timeout", IsValidTimeSpan, "a number (seconds) or null");
        Check("dependsOnRuleId", IsValidGuidOrNull, "a valid GUID string or null");
        Check("parentRuleId", IsValidGuidOrNull, "a valid GUID string or null");
        Check("workflowId", IsValidGuidOrNull, "a valid GUID string or null");
        Check("descriptionKey", IsStringOrNull, "a string");
        Check("modifiedBy", IsStringOrNull, "a string");
        Check("createdAt", IsValidDateTime, "a valid ISO 8601 date string");
        Check("modifiedAt", IsValidDateTime, "a valid ISO 8601 date string");

        if (rule.TryGetPropertyValue("childRules", out var children))
            ValidateRulesArray(children, errors, path + "childRules", canBeEmpty: true);
    }

    // ==================== Type Helpers ====================

    private static bool IsString(JsonNode? node) => node?.GetValueKind() == JsonValueKind.String;

    private static bool IsStringOrNull(JsonNode? node) => node is null || IsString(node);

    private static bool IsValidGuid(JsonNode? node)
    {
        if (node?.GetValueKind() != JsonValueKind.String)
            return false;

        var value = node.GetValue<string>();
        return Guid.TryParse(value, out _);
    }

    private static bool IsValidGuidOrNull(JsonNode? node)
    {
        if (node is null || node.GetValueKind() == JsonValueKind.Null)
            return true;
        return IsValidGuid(node);
    }

    private static bool IsValidVersion(JsonNode? node)
    {
        if (node?.GetValueKind() != JsonValueKind.String)
            return false;

        var value = node.GetValue<string>();
        if (string.IsNullOrWhiteSpace(value))
            return false;

        // Basic SemVer validation: major.minor.patch[-prerelease][+build]
        var parts = value.Split('+');
        var versionPart = parts[0];
        var semverParts = versionPart.Split('-');
        var numberPart = semverParts[0];

        var numbers = numberPart.Split('.');
        if (numbers.Length != 3)
            return false;

        foreach (var n in numbers)
        {
            if (!int.TryParse(n, out var num) || num < 0)
                return false;
        }

        return true;
    }

    private static bool IsBoolean(JsonNode? node)
    {
        if (node is null)
            return false;
        var kind = node.GetValueKind();
        return kind == JsonValueKind.True || kind == JsonValueKind.False;
    }

    private static bool IsInteger(JsonNode? node)
    {
        if (node is null)
            return false;
        var kind = node.GetValueKind();
        return kind == JsonValueKind.Number && node.AsValue().TryGetValue<int>(out _);
    }

    private static bool IsValidDateTime(JsonNode? node)
    {
        if (node?.GetValueKind() != JsonValueKind.String)
            return false;

        var value = node.GetValue<string>();
        return DateTime.TryParse(value, out _);
    }

    private static bool IsValidTimeSpan(JsonNode? node)
    {
        if (node is null || node.GetValueKind() == JsonValueKind.Null)
            return true;

        if (node.GetValueKind() == JsonValueKind.Number)
        {
            return node.GetValue<double>() >= 0;
        }

        return false;
    }
}
