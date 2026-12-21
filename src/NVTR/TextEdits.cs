// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System;
using System.IO;
using System.Text.RegularExpressions;

namespace NvidiaTelemetryReducer
{
    internal static class TextEdits
    {
        // The -r -l N -p edit in Watchdog\Session Parameters (and the same line in the .INF). Undo checks forged
        // ledger entries against this exact rule, so both have to use the same one.
        internal const string WatchdogLogLevelPattern = @"(-r\s+-l\s+)[1-6](\s+-p)";
        internal const string WatchdogLogLevelReplacement = "${1}0${2}";

        // Task 1
        public static string Conf(string txt) =>
            Regex.Replace(txt, @"(""LogLevel""\s*:\s*)[1-6]\b", "${1}0");

        // Task 2
        private static readonly Regex LogSizeLimitLine = new(
            @"^(?<indent>[ \t]*)""logSizeLimit""\s*:\s*(?<val>\d+)(?<comma>[ \t]*,)?(?<tailComment>[ \t]*)(?<nl>\r?\n)",
            RegexOptions.Multiline);

        public static string Json(string txt, string path)
        {
            string outTxt = txt;
            if (outTxt.Contains("\"logSizeLimit\"", StringComparison.Ordinal))
            {
                outTxt = LogSizeLimitLine.Replace(outTxt, m =>
                {
                    string indent = m.Groups["indent"].Value;
                    string val = m.Groups["val"].Value;
                    bool hadComma = m.Groups["comma"].Success;
                    string nl = m.Groups["nl"].Value;

                    int objStart = outTxt.LastIndexOf('{', m.Index);
                    int objEnd = outTxt.IndexOf('}', m.Index + m.Length);
                    if (objStart >= 0 && objEnd > objStart)
                    {
                        string objBody = outTxt.Substring(objStart, objEnd - objStart + 1);
                        if (Regex.IsMatch(objBody, @"""logLevel""\s*:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                        {
                            return m.Value;
                        }
                    }

                    string newLogLevelComma = hadComma ? "," : "";
                    return $"{indent}\"logSizeLimit\": {val},{nl}{indent}\"logLevel\": 0{newLogLevelComma}{nl}";
                });
            }

            outTxt = Regex.Replace(outTxt, @"(""(?i:logLevel)""\s*:\s*)[1-6]\b", "${1}0", RegexOptions.CultureInvariant);

            // From the guide (found by u/TRTSC): NVIDIA App's product-config.json uses "level" instead of LogLevel.
            // Only that file though, "level" means other things in other .json files.
            if (Path.GetFileName(path).Equals("product-config.json", StringComparison.OrdinalIgnoreCase))
            {
                outTxt = Regex.Replace(outTxt, @"(""level""\s*:\s*)""debug""", "${1}\"error\"");
            }
            return outTxt;
        }

        // Task 3
        public static string Nvi(string txt) =>
            Regex.Replace(txt, @"(""LogLevel""\s+value\s*=\s*"")[1-6]("")", "${1}0${2}");

        // Task 4
        private static readonly Regex ArgumentsLogLevel = new(@"^([ \t]*-l[ \t]*\r?\n[ \t]*)[1-6]([ \t]*\r?)$", RegexOptions.Multiline);

        public static string Arguments(string txt) => ArgumentsLogLevel.Replace(txt, "${1}0${2}");

        // Task 7
        private static readonly Regex InfLogFileLine = new(
            @"^(?<indent>[ \t]*)HKR\s*,\s*""(?<sub>[^""]+)""\s*,\s*LogFile\s*,[^\r\n]+(?<nl>\r?\n)",
            RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static string Inf(string txt)
        {
            string outTxt = Regex.Replace(
                txt,
                @"(LogLevel\s*,\s*%REG_DWORD%\s*,\s*0x0000000)[1-6]\b",
                "${1}0",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

            outTxt = WatchdogParameters(outTxt);

            outTxt = InfLogFileLine.Replace(outTxt, m =>
            {
                string indent = m.Groups["indent"].Value;
                string line = m.Value.TrimEnd('\r', '\n');
                string subk = m.Groups["sub"].Value;
                string nl = m.Groups["nl"].Value;

                int windowStart = Math.Max(0, m.Index - 400);
                int windowEnd = Math.Min(outTxt.Length, m.Index + m.Length + 400);
                string localBlock = outTxt.Substring(windowStart, windowEnd - windowStart);
                string subPattern = $@"^\s*HKR\s*,\s*""{Regex.Escape(subk)}""\s*,\s*LogLevel\b";

                if (Regex.IsMatch(localBlock, subPattern, RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                {
                    return m.Value;
                }

                return $"{line}{nl}{indent}HKR,\"{subk}\",LogLevel,%REG_DWORD%,0x00000000{nl}";
            });

            return outTxt;
        }

        // Task 9, and the same line in the .INF
        public static string WatchdogParameters(string txt) =>
            Regex.Replace(txt, WatchdogLogLevelPattern, WatchdogLogLevelReplacement);

        // Task 10
        public static string TelemetryEndpoint(string txt) =>
            Regex.Replace(txt, @"prod\.otel\.kaizen\.nvidia\.com", "0.0.0.0", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
}
