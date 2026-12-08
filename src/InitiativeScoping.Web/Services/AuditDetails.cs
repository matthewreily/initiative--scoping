using System.Text.Json;
using System.Text.RegularExpressions;

namespace InitiativeScoping.Web.Services;

public record AuditFieldChange(string Field, string? Before, string After);

public record AuditDetails(IReadOnlyList<AuditFieldChange> Fields, string? Message)
{
    public static AuditDetails Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new([], "No details recorded.");
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var fields = new List<AuditFieldChange>();
            if (root.ValueKind == JsonValueKind.Object && Find(root, "Before") is { } before && Find(root, "After") is { } after)
            {
                var oldValues = Flatten(before);
                var newValues = Flatten(after);
                foreach (var key in oldValues.Keys.Union(newValues.Keys).Order(StringComparer.Ordinal))
                {
                    var oldValue = oldValues.GetValueOrDefault(key, "Not recorded");
                    var newValue = newValues.GetValueOrDefault(key, "Not recorded");
                    if (oldValue != newValue) fields.Add(new(Label(key), oldValue, newValue));
                }
                foreach (var property in root.EnumerateObject().Where(p => !p.Name.Equals("Before", StringComparison.OrdinalIgnoreCase) && !p.Name.Equals("After", StringComparison.OrdinalIgnoreCase)))
                    fields.Add(new(Label(property.Name), null, Value(property.Value)));
            }
            else
            {
                fields.AddRange(Flatten(root).Select(p => new AuditFieldChange(Label(p.Key), null, p.Value)));
            }
            return new(fields, fields.Count == 0 ? "No field changes recorded." : null);
        }
        catch (JsonException)
        {
            return new([], "Details could not be read. Expand Raw to inspect the original entry.");
        }
    }

    private static JsonElement? Find(JsonElement element, string name) =>
        element.EnumerateObject().Where(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Select(p => (JsonElement?)p.Value).FirstOrDefault();

    private static Dictionary<string, string> Flatten(JsonElement element)
    {
        var fields = new Dictionary<string, string>();
        void Visit(JsonElement value, string path)
        {
            if (value.ValueKind == JsonValueKind.Object && value.EnumerateObject().Any())
                foreach (var property in value.EnumerateObject()) Visit(property.Value, path.Length == 0 ? property.Name : path + "." + property.Name);
            else fields[path.Length == 0 ? "Value" : path] = Value(value);
        }
        Visit(element, "");
        return fields;
    }

    private static string Label(string name) => Regex.Replace(name.Replace('.', ' '), "([a-z0-9])([A-Z])", "$1 $2");

    private static string Value(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null => "Not set",
        JsonValueKind.True => "Yes",
        JsonValueKind.False => "No",
        JsonValueKind.String => value.GetString() is { Length: > 0 } text ? text : "Empty",
        JsonValueKind.Array => value.GetArrayLength() == 0 ? "None" : string.Join(", ", value.EnumerateArray().Select(Value)),
        JsonValueKind.Object => string.Join("; ", value.EnumerateObject().Select(p => $"{Label(p.Name)}: {Value(p.Value)}")),
        _ => value.ToString()
    };
}
