using System.Globalization;
using System.Reflection;
using System.Text;

namespace UdonMQTT_Bridge.Services
{
    /// <summary>Reflection metadata for a single overridable config property.</summary>
    public sealed class ConfigProp
    {
        public PropertyInfo Property { get; }
        public string Name => Property.Name;
        /// <summary>The underlying (non-nullable) value type.</summary>
        public Type ValueType { get; }
        public bool IsBool => ValueType == typeof(bool);

        public ConfigProp(PropertyInfo property, Type valueType)
        {
            Property  = property;
            ValueType = valueType;
        }
    }

    /// <summary>
    /// Lets every scalar <see cref="UdonMQTT.Config"/> property be overridden from the command
    /// line. Overrides take precedence over the on-disk config but are never written back —
    /// see <see cref="ConfigService.SaveConfig"/>, which restores the on-disk values before saving.
    /// </summary>
    public static class ConfigOverrides
    {
        /// <summary>All scalar (string/int/long/bool/float/double) config properties.</summary>
        public static IReadOnlyList<ConfigProp> Schema { get; } = BuildSchema();

        private static IReadOnlyList<ConfigProp> BuildSchema()
        {
            var props = new List<ConfigProp>();
            foreach (var p in typeof(UdonMQTT.Config).GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!p.CanRead || !p.CanWrite) continue;
                var t = Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType;
                if (IsSupported(t))
                    props.Add(new ConfigProp(p, t));
            }
            return props;
        }

        private static bool IsSupported(Type t) =>
            t == typeof(string) || t == typeof(int)   || t == typeof(long) ||
            t == typeof(bool)   || t == typeof(float) || t == typeof(double);

        /// <summary>Resolves a CLI key ("broker-address", "BrokerAddress", "brokeraddress") to a property.</summary>
        public static ConfigProp? Resolve(string cliKey)
        {
            string norm = Normalize(cliKey);
            // Pre-rename alias: existing scripts may still pass --min-newline-interval-ms.
            if (norm == "minnewlineintervalms") norm = "minlineintervalms";
            foreach (var p in Schema)
                if (Normalize(p.Name) == norm) return p;
            return null;
        }

        /// <summary>Converts a raw string to the property's value type. Throws <see cref="FormatException"/> on bad input.</summary>
        public static object ConvertValue(ConfigProp prop, string raw)
        {
            var t = prop.ValueType;
            if (t == typeof(string)) return raw;
            if (t == typeof(bool))   return ParseBool(raw);
            if (t == typeof(int))    return int.Parse(raw, CultureInfo.InvariantCulture);
            if (t == typeof(long))   return long.Parse(raw, CultureInfo.InvariantCulture);
            if (t == typeof(float))  return float.Parse(raw, CultureInfo.InvariantCulture);
            if (t == typeof(double)) return double.Parse(raw, CultureInfo.InvariantCulture);
            throw new FormatException($"unsupported type {t.Name}");
        }

        private static bool ParseBool(string raw) => raw.Trim().ToLowerInvariant() switch
        {
            "true"  or "1" or "yes" or "on"  => true,
            "false" or "0" or "no"  or "off" => false,
            _ => throw new FormatException($"'{raw}' is not a boolean (use true/false)")
        };

        /// <summary>Applies parsed overrides (property name → converted value) onto a config instance.</summary>
        public static void Apply(UdonMQTT.Config config, IReadOnlyDictionary<string, object?> overrides)
        {
            foreach (var kvp in overrides)
                Find(kvp.Key)?.Property.SetValue(config, kvp.Value);
        }

        /// <summary>Copies the named properties from <paramref name="baseline"/> into <paramref name="target"/>.</summary>
        public static void Restore(UdonMQTT.Config target, UdonMQTT.Config baseline, IEnumerable<string> propertyNames)
        {
            foreach (var name in propertyNames)
            {
                var prop = Find(name);
                if (prop != null)
                    prop.Property.SetValue(target, prop.Property.GetValue(baseline));
            }
        }

        /// <summary>Human-readable, secret-masked summary lines for the active overrides.</summary>
        public static IReadOnlyList<string> Describe(IReadOnlyDictionary<string, object?> overrides)
        {
            var lines = new List<string>();
            foreach (var kvp in overrides.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                bool secret = kvp.Key.Contains("Password", StringComparison.OrdinalIgnoreCase);
                string val = secret ? "********" : (kvp.Value?.ToString() ?? "null");
                lines.Add($"{kvp.Key} = {val}");
            }
            return lines;
        }

        /// <summary>
        /// PascalCase → kebab-case for help text. Runs of capitals are kept together so acronyms
        /// stay intact (BrokerAddress → broker-address, UseTLS → use-tls, LogparserIntervalMS → logparser-interval-ms,
        /// SipUseTls → sip-use-tls).
        /// </summary>
        public static string ToKebab(string name)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                if (char.IsUpper(c) && i > 0)
                {
                    char prev = name[i - 1];
                    bool nextIsLower = i + 1 < name.Length && char.IsLower(name[i + 1]);
                    // Break before a capital when leaving a lowercase/digit run, or when an
                    // acronym is followed by a new word (e.g. the 'P' in "...TLSPort").
                    if (char.IsLower(prev) || char.IsDigit(prev) || (char.IsUpper(prev) && nextIsLower))
                        sb.Append('-');
                }
                sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        private static ConfigProp? Find(string propertyName)
        {
            foreach (var p in Schema)
                if (p.Name == propertyName) return p;
            return null;
        }

        private static string Normalize(string s)
        {
            var chars = s.Where(char.IsLetterOrDigit).ToArray();
            return new string(chars).ToLowerInvariant();
        }
    }
}
