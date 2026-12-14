using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace TiaMcp.Tia
{
    /// <summary>
    /// Hardware TypeIdentifier strings ('OrderNumber:&lt;MLFB&gt;/&lt;firmware&gt;'). Siemens-free: works without TIA.
    /// </summary>
    public static class TypeIdentifier
    {
        private static readonly Regex Mlfb =
            new Regex(@"^[0-9A-Z]{4} [0-9A-Z]{3}-[0-9A-Z]{5}-[0-9A-Z]{4}$");
        private static readonly Regex Firmware =
            new Regex(@"^V\d+(\.\d+){1,3}$");

        public const string Help =
            "TypeIdentifier format: 'OrderNumber:<MLFB>/<firmware>', e.g. 'OrderNumber:6ES7 512-1DK01-0AB0/V2.9' " +
            "(MLFB with a space after the 4th character, firmware as shown in the TIA catalog). " +
            "The firmware version must exist for that MLFB in the installed TIA Portal. " +
            "Openness has no catalog search; take MLFB and firmware from the TIA hardware catalog or the module label.";

        /// <summary>
        /// Builds 'OrderNumber:&lt;MLFB&gt;/&lt;FW&gt;'. Only the format is checked; TIA validates the
        /// identifier when CreateWithItem/PlugNew runs.
        /// </summary>
        public static string Build(string orderNumber, string? firmware)
        {
            var mlfb = NormalizeMlfb(orderNumber);
            if (string.IsNullOrWhiteSpace(firmware))
                return $"OrderNumber:{mlfb}";
            var fw = firmware!.Trim().ToUpperInvariant();
            if (!fw.StartsWith("V", StringComparison.Ordinal))
                fw = "V" + fw;
            if (!Firmware.IsMatch(fw))
                throw new ToolException($"Firmware '{firmware}' does not look like a TIA firmware version (expected e.g. 'V2.9' or 'V3.0').");
            return $"OrderNumber:{mlfb}/{fw}";
        }

        public static string NormalizeMlfb(string orderNumber)
        {
            if (string.IsNullOrWhiteSpace(orderNumber))
                throw new ToolException("order_number is empty.");
            var compact = new string(orderNumber.Trim().ToUpperInvariant().Where(c => !char.IsWhiteSpace(c)).ToArray());
            var mlfb = compact.Length > 4 ? compact.Substring(0, 4) + " " + compact.Substring(4) : compact;
            if (!Mlfb.IsMatch(mlfb))
                throw new ToolException($"'{orderNumber}' does not look like a Siemens order number (expected e.g. '6ES7 512-1DK01-0AB0').");
            return mlfb;
        }

    }
}
