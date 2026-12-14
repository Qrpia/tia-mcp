using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Siemens.Engineering;

namespace TiaMcp.Tia
{
    /// <summary>
    /// Version-tolerant access to Openness attributes. GetAttribute/SetAttribute are explicit
    /// interface implementations, so every object is cast to IEngineeringObject.
    /// </summary>
    public static class Attr
    {
        public static object? Get(object target, string name)
        {
            try
            {
                if (target is IEngineeringObject eo)
                    return eo.GetAttribute(name);
            }
            catch
            {
                // fall back to a CLR property
            }
            try { return target.GetType().GetProperty(name)?.GetValue(target, null); }
            catch { return null; }
        }

        public static string Text(object target, string name) => Format(Get(target, name));

        public static string Format(object? value)
        {
            switch (value)
            {
                case null: return "";
                case string s: return s;
                case byte[] bytes: return BitConverter.ToString(bytes);
                case IFormattable f: return f.ToString(null, CultureInfo.InvariantCulture);
                case System.Collections.IEnumerable list:
                    return "[" + string.Join(", ", list.Cast<object?>().Select(Format)) + "]";
                default: return value.ToString() ?? "";
            }
        }

        /// <summary>All attributes with their access mode and current value.</summary>
        public static List<(string Name, string Access, string Value)> All(object target)
        {
            var result = new List<(string, string, string)>();
            if (!(target is IEngineeringObject eo))
                return result;
            foreach (var info in eo.GetAttributeInfos().OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase))
            {
                string value;
                try { value = Format(eo.GetAttribute(info.Name)); }
                catch (Exception ex) { value = "<" + ErrorFormatter.Unwrap(ex).Message + ">"; }
                result.Add((info.Name, info.AccessMode.ToString(), value));
            }
            return result;
        }

        /// <summary>
        /// Sets an attribute from text. The text is converted to the type of the current value
        /// (bool, numbers, enums, string). Returns the value read back after writing.
        /// </summary>
        public static string Set(object target, string name, string value)
        {
            if (!(target is IEngineeringObject eo))
                throw new ToolException("This object has no attributes.");
            object? current;
            try { current = eo.GetAttribute(name); }
            catch (Exception ex)
            {
                throw new ToolException($"Attribute '{name}' cannot be read on this object: {ErrorFormatter.Unwrap(ex).Message}. " +
                                        "Use get_hw_attributes to see the valid names.");
            }

            var converted = Convert(current, name, value);
            eo.SetAttribute(name, converted);
            object? after;
            try { after = eo.GetAttribute(name); } catch { after = converted; }
            return $"{name}: {Format(current)} -> {Format(after)}";
        }

        private static object Convert(object? current, string name, string value)
        {
            if (current == null || current is string)
                return value;
            var type = current.GetType();
            try
            {
                if (type.IsEnum)
                    return Enum.Parse(type, value.Trim(), ignoreCase: true);
                if (type == typeof(bool))
                {
                    var v = value.Trim().ToLowerInvariant();
                    if (v == "1" || v == "yes" || v == "tak") return true;
                    if (v == "0" || v == "no" || v == "nie") return false;
                    return bool.Parse(v);
                }
                if (type == typeof(int)) return int.Parse(value.Trim(), CultureInfo.InvariantCulture);
                if (type == typeof(uint)) return uint.Parse(value.Trim(), CultureInfo.InvariantCulture);
                if (type == typeof(long)) return long.Parse(value.Trim(), CultureInfo.InvariantCulture);
                if (type == typeof(ulong)) return ulong.Parse(value.Trim(), CultureInfo.InvariantCulture);
                if (type == typeof(short)) return short.Parse(value.Trim(), CultureInfo.InvariantCulture);
                if (type == typeof(byte)) return byte.Parse(value.Trim(), CultureInfo.InvariantCulture);
                if (type == typeof(double)) return double.Parse(value.Trim(), CultureInfo.InvariantCulture);
                if (type == typeof(float)) return float.Parse(value.Trim(), CultureInfo.InvariantCulture);
                if (type == typeof(decimal)) return decimal.Parse(value.Trim(), CultureInfo.InvariantCulture);
            }
            catch (Exception ex) when (ex is FormatException || ex is ArgumentException || ex is OverflowException)
            {
                var hint = type.IsEnum ? " Allowed: " + string.Join(", ", Enum.GetNames(type)) : "";
                throw new ToolException($"'{value}' is not a valid {type.Name} for {name}.{hint}");
            }
            throw new ToolException($"Attribute {name} has type {type.Name}, which this tool cannot set from text.");
        }
    }
}
