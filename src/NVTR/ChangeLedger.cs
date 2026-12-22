// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using Microsoft.Win32;

namespace NvidiaTelemetryReducer
{
    // ChangeKind, TrackedChange and ChangeLedger are copied as-is from the first version
    // so changes.json files it wrote still load. Don't rename or reorder anything in them.
    internal enum ChangeKind
    {
        FileModified,
        FileDeleted,
        RegistryValueSet
    }

    internal sealed class TrackedChange
    {
        public long Sequence { get; set; }
        public string SessionId { get; set; } = "";
        public string TimestampLocal { get; set; } = "";
        public string TaskId { get; set; } = "";
        public ChangeKind Kind { get; set; }
        public bool IsLiveSystem { get; set; }

        // File tracking
        public string? TargetPath { get; set; }
        public string? BackupPath { get; set; }
        public string? OriginalSha256 { get; set; }
        public string? AfterSha256 { get; set; }
        public FileAttributes? OriginalAttributes { get; set; }

        // Registry tracking
        public string? RegistrySubKey { get; set; }
        public string? RegistryValueName { get; set; }
        public bool KeyCreated { get; set; }
        public bool ValueExistedBefore { get; set; }
        public string? PreviousValueKind { get; set; }
        public string? PreviousValueData { get; set; }
        public string? NewValueKind { get; set; }
        public string? NewValueData { get; set; }

        // Reversion tracking
        public bool Reverted { get; set; }
        public string? RevertedAtLocal { get; set; }
        public string? Note { get; set; }
    }

    internal sealed class ChangeLedger
    {
        public int SchemaVersion { get; set; } = 1;
        public long NextSequence { get; set; } = 1;
        public List<TrackedChange> Changes { get; set; } = new();
    }

    // Not stored in the ledger, so adding to it is fine.
    internal sealed class UndoSummary
    {
        public int Restored { get; set; }
        public int AlreadyOriginal { get; set; }
        public int SkippedExternal { get; set; }
        public int Failed { get; set; }
        public bool LiveSystemModified { get; set; }
        public bool ServicesRestarted { get; set; }
    }

    // Not a damaged ledger: a newer NVTR saved it. Parking or rewriting it would lose that version's undo history.
    internal sealed class NewerLedgerException : Exception
    {
        public NewerLedgerException(string message) : base(message) { }
    }

    internal sealed class LedgerStore
    {
        // Same options as the first version: enums as numbers, PascalCase names. Changing this breaks old ledgers.
        private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

        // Bump it when an older NVTR would misread or drop what we save. SchemaVersion has to stay a number at the
        // top of the file, whatever else changes: it's all an older version looks at.
        internal const int SupportedSchemaVersion = 1;

        private readonly object _lock = new();

        public string Path { get; }

        // Where the last damaged ledger was parked, null if nothing was. Stays set until the app restarts.
        public string? LastSetAside { get; private set; }

        internal Action WaitBeforeRetry { get; init; } = () => Thread.Sleep(50);

        public LedgerStore(string path) => Path = path;

        public ChangeLedger Load()
        {
            lock (_lock)
            {
                return LoadUnlocked();
            }
        }

        public void Append(TrackedChange change)
        {
            lock (_lock)
            {
                var ledger = LoadUnlocked();
                change.Sequence = ledger.NextSequence++;
                ledger.Changes.Add(change);
                SaveUnlocked(ledger);
            }
        }

        public void MarkReverted(long sequence, string note)
        {
            lock (_lock)
            {
                var ledger = LoadUnlocked();
                var target = ledger.Changes.FirstOrDefault(c => c.Sequence == sequence);
                if (target == null) return;

                target.Reverted = true;
                target.RevertedAtLocal = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
                target.Note = note;
                SaveUnlocked(ledger);
            }
        }

        // For an entry whose change didn't happen after all.
        public void Discard(long sequence)
        {
            lock (_lock)
            {
                var ledger = LoadUnlocked();
                if (ledger.Changes.RemoveAll(c => c.Sequence == sequence) > 0) SaveUnlocked(ledger);
            }
        }

        public (int Pending, int Reverted, int Sessions) Counts()
        {
            var ledger = Load();
            int reverted = ledger.Changes.Count(c => c.Reverted);
            int sessions = ledger.Changes
                .Where(c => !c.Reverted)
                .Select(c => c.SessionId)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();
            return (ledger.Changes.Count - reverted, reverted, sessions);
        }

        private ChangeLedger LoadUnlocked()
        {
            if (!File.Exists(Path)) return new ChangeLedger();

            string json = File.ReadAllText(Path, Encoding.UTF8);

            // A blank file that exists is what a power cut leaves behind, so it counts as damaged too.
            if (!string.IsNullOrWhiteSpace(json))
            {
                try
                {
                    // Before parsing the rest: a newer format may not parse here at all, and that isn't damage.
                    ThrowIfNewer(json);
                    var ledger = JsonSerializer.Deserialize<ChangeLedger>(json, JsonOpts);
                    if (ledger?.Changes != null && !ledger.Changes.Contains(null!)) return ledger;
                }
                catch (JsonException)
                {
                    // Falls through to the park-aside below.
                }
            }

            // The first version just started over here, and the next save wiped the whole history.
            // Park the broken file next to it so the old entries can still be dug out by hand.
            string aside = $"{Path}.corrupt-{DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture)}";
            File.Move(Path, aside);
            LastSetAside = aside;
            return new ChangeLedger();
        }

        private static void ThrowIfNewer(string json)
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty(nameof(ChangeLedger.SchemaVersion), out var version) &&
                version.ValueKind == JsonValueKind.Number &&
                version.TryGetInt32(out int number) && number > SupportedSchemaVersion)
            {
                throw new NewerLedgerException(
                    $"changes.json was saved by a newer NVTR (format {number}, this version knows up to {SupportedSchemaVersion}). " +
                    "Use the newer version to apply or undo changes. Nothing was changed.");
            }
        }

        private void SaveUnlocked(ChangeLedger ledger)
        {
            string? dir = System.IO.Path.GetDirectoryName(Path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            // Write to a temp file and swap it in, so getting killed mid-write never leaves half a ledger.
            // The flush matters: without it a power cut can leave the renamed file empty.
            string tmp = Path + ".tmp";
            using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                byte[] bytes = new UTF8Encoding(false).GetBytes(JsonSerializer.Serialize(ledger, JsonOpts));
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(flushToDisk: true);
            }

            // An antivirus or a backup tool can hold it for a moment right after the last save.
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    File.Move(tmp, Path, overwrite: true);
                    return;
                }
                catch (Exception ex) when (attempt < 5 && ex is (IOException or UnauthorizedAccessException))
                {
                    WaitBeforeRetry();
                }
            }
        }
    }

    internal static class Hashing
    {
        public static string Sha256File(string path)
        {
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream));
        }

        public static string Sha256Bytes(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
    }

    internal static class RegistryValues
    {
        public static string Serialize(object value, RegistryValueKind kind) => kind switch
        {
            RegistryValueKind.DWord => Convert.ToInt32(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
            RegistryValueKind.QWord => Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
            RegistryValueKind.MultiString => JsonSerializer.Serialize(value as string[] ?? Array.Empty<string>()),
            RegistryValueKind.Binary => Convert.ToBase64String(value as byte[] ?? Array.Empty<byte>()),
            _ => value.ToString() ?? ""
        };

        public static object Deserialize(string serialized, RegistryValueKind kind) => kind switch
        {
            RegistryValueKind.DWord => int.Parse(serialized, CultureInfo.InvariantCulture),
            RegistryValueKind.QWord => long.Parse(serialized, CultureInfo.InvariantCulture),
            RegistryValueKind.MultiString => JsonSerializer.Deserialize<string[]>(serialized) ?? Array.Empty<string>(),
            RegistryValueKind.Binary => Convert.FromBase64String(serialized),
            _ => serialized
        };
    }
}
