// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace NvidiaTelemetryReducer
{
    // The services NVTR stopped and still has to start, one per line. It only outlives a run when NVTR got killed
    // (or the PC lost power) in the middle, or when a service didn't start again.
    internal sealed class StoppedServices
    {
        private readonly string _path;
        private readonly IReadOnlyCollection<string> _known;

        // The file sits in a folder anything can write to, so only the names in known count.
        public StoppedServices(string path, IReadOnlyCollection<string> known)
        {
            _path = path;
            _known = known;
        }

        public List<string> Load()
        {
            if (!File.Exists(_path)) return new List<string>();
            var lines = File.ReadAllLines(_path).Select(l => l.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return _known.Where(lines.Contains).ToList();
        }

        public void Add(IEnumerable<string> names) => Save(Load().Union(names, StringComparer.OrdinalIgnoreCase).ToList());

        public void Remove(string name)
        {
            if (!File.Exists(_path)) return;
            Save(Load().Where(n => !string.Equals(n, name, StringComparison.OrdinalIgnoreCase)).ToList());
        }

        public void Clear()
        {
            // File.Delete throws if the folder isn't there yet.
            if (File.Exists(_path)) File.Delete(_path);
        }

        private void Save(List<string> names)
        {
            Clear();
            if (names.Count == 0) return;
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            FileWrites.Create(_path, Encoding.UTF8.GetBytes(string.Join(Environment.NewLine, names)));
        }

        public static string Question(IEnumerable<string> names) =>
            "NVTR stopped these NVIDIA services and they never started again:\n\n" +
            string.Join("\n", names.Select(n => "• " + n)) +
            "\n\nStart them now?\n\n" +
            "If NVTR closed in the middle of a run, some changes may be missing. You can run your tasks again, or undo everything.";
    }
}
