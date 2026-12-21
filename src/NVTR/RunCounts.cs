// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
namespace NvidiaTelemetryReducer
{
    internal enum EditResult
    {
        Changed,
        AlreadySet,
        NotThere, // the file doesn't have that setting, true for most .json files
        Failed
    }

    // What really happened in a run. Every file and registry value lands in one of these.
    internal sealed class RunCounts
    {
        public int Changed { get; set; }
        public int AlreadySet { get; set; }
        public int Failed { get; set; }

        // Somewhere NVTR knows there should be a setting, and it isn't there. Usually NVIDIA moved or renamed it.
        public int Unexpected { get; set; }

        public bool HasProblems => Failed + Unexpected > 0;

        public override string ToString()
        {
            string text = $"{Changed} changed, {AlreadySet} already set, {Failed} failed";
            return Unexpected > 0 ? $"{text}, {Unexpected} not where expected" : text;
        }

        // null when everything went fine.
        public string? ProblemText()
        {
            if (!HasProblems) return null;
            string text = "NVTR finished, but not everything went through:\n";
            if (Failed > 0) text += $"\n• {Failed} couldn't be changed";
            if (Unexpected > 0) text += $"\n• {Unexpected} not where NVTR expected, NVIDIA may have moved or renamed something";
            return text + $"\n\n{Changed} changed and {AlreadySet} already set. The Activity Log says which ones had problems.";
        }
    }
}
