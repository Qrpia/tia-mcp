using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using TiaMcp.Infrastructure;

namespace TiaMcp.Tia
{
    /// <summary>An expected, user-facing failure. Its message goes to the client as is.</summary>
    public sealed class ToolException : Exception
    {
        public ToolException(string message) : base(message) { }
    }

    /// <summary>
    /// Turns any exception (Openness included) into a readable tool error.
    /// Siemens exception types are matched by name so this class loads without Siemens.Engineering.
    /// </summary>
    public static class ErrorFormatter
    {
        public static string Format(Exception ex, out bool sessionLost)
        {
            sessionLost = false;
            ex = Unwrap(ex);
            var typeName = ex.GetType().Name;

            if (ex is ToolException)
                return ex.Message;

            if ((ex is FileNotFoundException || ex is FileLoadException || ex is TypeLoadException)
                && (ex.Message.IndexOf("Siemens.Engineering", StringComparison.OrdinalIgnoreCase) >= 0
                    || ((ex as FileNotFoundException)?.FileName ?? "").IndexOf("Siemens.Engineering", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                return "Cannot load TIA Portal Openness (Siemens.Engineering). " + ex.Message
                       + Environment.NewLine + OpennessResolver.Diagnostics();
            }

            if (typeName == "EngineeringSecurityException" || ex is UnauthorizedAccessException && ex.Message.IndexOf("Openness", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "TIA Portal Openness refused access: " + ex.Message + Environment.NewLine
                       + "Check that your Windows user is a member of the local group 'Siemens TIA Openness' "
                       + "(log off and on again after adding it) and confirm the access prompt in TIA Portal.";
            }

            if (typeName == "EngineeringObjectDisposedException" || typeName == "NonRecoverableException")
            {
                sessionLost = true;
                return "The connection to TIA Portal was lost (TIA Portal was closed or the project was closed). "
                       + "Call tia_attach or tia_open_project again. Details: " + ex.Message;
            }

            var details = DetailMessages(ex);
            var text = typeName.StartsWith("Engineering", StringComparison.Ordinal)
                ? $"TIA Portal error: {ex.Message}"
                : $"{typeName}: {ex.Message}";
            if (details.Count > 0)
                text += Environment.NewLine + string.Join(Environment.NewLine, details.Select(d => "  - " + d));
            if (ex.Message.IndexOf("online mode", StringComparison.OrdinalIgnoreCase) >= 0)
                text += Environment.NewLine + "TIA Portal is online (Go online / monitoring is active). Ask the user to go offline in TIA Portal " +
                        "(Go offline), then call the tool again.";
            return text;
        }

        public static Exception Unwrap(Exception ex)
        {
            while (true)
            {
                if (ex is AggregateException agg && agg.InnerExceptions.Count == 1)
                    ex = agg.InnerExceptions[0];
                else if (ex is TargetInvocationException tie && tie.InnerException != null)
                    ex = tie.InnerException;
                else if (ex is TypeInitializationException tinit && tinit.InnerException != null)
                    ex = tinit.InnerException;
                else
                    return ex;
            }
        }

        /// <summary>
        /// EngineeringException carries extra lines in DetailMessageData (each with a Text property).
        /// Read by reflection: the property is not present in every Openness version.
        /// </summary>
        public static List<string> DetailMessages(Exception ex)
        {
            var result = new List<string>();
            try
            {
                var prop = ex.GetType().GetProperty("DetailMessageData");
                if (prop?.GetValue(ex, null) is IEnumerable items)
                {
                    foreach (var item in items)
                    {
                        var text = item?.GetType().GetProperty("Text")?.GetValue(item, null) as string ?? item?.ToString();
                        if (!string.IsNullOrWhiteSpace(text) && !result.Contains(text!) && text != ex.Message)
                            result.Add(text!.Trim());
                    }
                }
            }
            catch
            {
                // details are a bonus
            }

            var inner = ex.InnerException;
            var depth = 0;
            while (inner != null && depth++ < 5)
            {
                if (!string.IsNullOrWhiteSpace(inner.Message) && !result.Contains(inner.Message) && inner.Message != ex.Message)
                    result.Add(inner.Message.Trim());
                inner = inner.InnerException;
            }
            return result;
        }
    }
}
