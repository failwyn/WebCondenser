using System;
using System.Collections.Generic;
using System.Globalization;

namespace WebCondenser;

// The "minify" object of a bundle, keys kept as written.
public sealed class MinifySettings
{
    private readonly Dictionary<string, object?> _values;

    public MinifySettings(IDictionary<string, object?>? values = null)
    {
        _values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        if (values != null)
        {
            foreach (KeyValuePair<string, object?> pair in values)
            {
                _values[pair.Key] = pair.Value;
            }
        }
    }

    public IReadOnlyDictionary<string, object?> Values => _values;

    public bool Enabled => GetBool("enabled", true);

    public bool Gzip => GetBool("gzip", false);

    public bool AdjustRelativePaths => GetBool("adjustRelativePaths", true);

    public bool Has(string key) => _values.ContainsKey(key);

    public bool GetBool(string key, bool defaultValue)
    {
        if (!_values.TryGetValue(key, out object? value) || value == null)
        {
            return defaultValue;
        }

        if (value is bool b)
        {
            return b;
        }

        return bool.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out bool parsed) ? parsed : defaultValue;
    }

    public string? GetString(string key) =>
        _values.TryGetValue(key, out object? value) && value != null
            ? Convert.ToString(value, CultureInfo.InvariantCulture)
            : null;
}
