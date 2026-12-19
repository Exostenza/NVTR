using System;

namespace NvidiaTelemetryReducer
{
    internal enum UndoAction
    {
        Restore,
        AlreadyOriginal,
        SkipChangedExternally,
        FailMissingBackup
    }

    // Decides what undo does with one ledger entry, given what's on disk/in the registry right now.
    // The rule: only put things back if they're still exactly how NVTR left them.
    internal static class UndoPlanner
    {
        public static UndoAction ForFile(TrackedChange c, bool backupExists, string? currentSha256)
        {
            if (!backupExists) return UndoAction.FailMissingBackup;
            if (currentSha256 != null && SameHash(currentSha256, c.OriginalSha256)) return UndoAction.AlreadyOriginal;

            if (c.Kind == ChangeKind.FileDeleted)
            {
                return currentSha256 == null ? UndoAction.Restore : UndoAction.SkipChangedExternally;
            }

            // A file we modified that's gone now: the driver/app removed it, putting an old copy back isn't our call.
            if (currentSha256 == null) return UndoAction.SkipChangedExternally;

            return SameHash(currentSha256, c.AfterSha256) ? UndoAction.Restore : UndoAction.SkipChangedExternally;
        }

        // currentKind == null means the value (or its whole key) isn't there.
        public static UndoAction ForRegistry(TrackedChange c, string? currentKind, string? currentData)
        {
            bool matchesPrevious = c.ValueExistedBefore
                ? SameValue(currentKind, currentData, c.PreviousValueKind, c.PreviousValueData)
                : currentKind == null;
            if (matchesPrevious) return UndoAction.AlreadyOriginal;

            return SameValue(currentKind, currentData, c.NewValueKind, c.NewValueData)
                ? UndoAction.Restore
                : UndoAction.SkipChangedExternally;
        }

        private static bool SameHash(string a, string? b) =>
            b != null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        private static bool SameValue(string? kind, string? data, string? expectedKind, string? expectedData) =>
            kind != null &&
            string.Equals(kind, expectedKind, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(data, expectedData, StringComparison.Ordinal);
    }
}
