// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace NvidiaTelemetryReducer
{
    // Where undo is allowed to act. LiveRoots: NVIDIA's own folders plus the NVIDIA DriverStore packages.
    // ProtectedRoots: system folders a pre-install entry must never point into.
    // ProfilesRoot/CurrentProfile: C:\Users and this user's profile, or null to skip the other-profiles rule.
    internal sealed record UndoTargets(string BackupRoot, IReadOnlyList<string> LiveRoots, IReadOnlyList<string> ProtectedRoots,
        string? ProfilesRoot = null, string? CurrentProfile = null);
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
        public static UndoAction ForFile(TrackedChange c, bool backupExists, string? currentSha256, bool folderExists = true)
        {
            if (!backupExists) return UndoAction.FailMissingBackup;
            if (currentSha256 != null && SameHash(currentSha256, c.OriginalSha256)) return UndoAction.AlreadyOriginal;

            if (c.Kind == ChangeKind.FileDeleted)
            {
                // No folder means NVIDIA App or that driver was uninstalled: one lone file back in there helps nobody.
                return currentSha256 == null && folderExists ? UndoAction.Restore : UndoAction.SkipChangedExternally;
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

        // changes.json lives where any process of the user can edit it, and undo runs elevated (TrustedInstaller
        // for DriverStore). So no field of an entry is taken on trust, IsLiveSystem included: an entry has to look
        // like something NVTR itself could have written. Returns why it's refused, or null if it's fine.
        public static string? WhyRefused(TrackedChange c, UndoTargets t) => c.Kind switch
        {
            ChangeKind.FileModified or ChangeKind.FileDeleted => WhyFileRefused(c, t),
            ChangeKind.RegistryValueSet => WhyRegistryRefused(c),
            _ => "unknown change kind"
        };

        // Apply patches everything under the pre-install folder elevated, and undo refuses anything that really
        // lands in a system, installed or data folder. So apply has to refuse the same places, or it changes files
        // undo can't put back. Links, OneDrive and network shares are fine as long as they lead somewhere normal.
        // Returns why the folder is refused, or null if it's fine.
        public static string? WhyPreInstallRootRefused(string path, UndoTargets targets, string dataRoot, Func<string, string?>? finalPath = null)
        {
            finalPath ??= PathResolver.FinalPath;
            string full;
            try
            {
                full = Path.GetFullPath(path);
            }
            catch
            {
                return "not a valid path";
            }

            if (!IsPlainFullPath(full)) return "not a plain drive path or network share";

            string? final = finalPath(full);
            if (final == null) return CantResolve;
            if (!IsPlainFullPath(final)) return "it leads to something that isn't a plain drive path or network share";

            var protectedRoots = WithFinalPaths(targets.ProtectedRoots, finalPath);
            var liveRoots = WithFinalPaths(targets.LiveRoots, finalPath);
            var dataRoots = WithFinalPaths(new[] { dataRoot }, finalPath);

            // As written and where it really leads: both have to pass.
            foreach (string candidate in new[] { full, final })
            {
                string folder = candidate.TrimEnd('\\');
                if (IsDriveRoot(candidate)) return "it's a whole drive";
                if (protectedRoots.Any(r => IsSameOrUnder(folder, r))) return "it's a system folder";
                if (liveRoots.Any(r => IsSameOrUnder(folder, r))) return "it's inside an installed NVIDIA folder";
                if (liveRoots.Any(r => IsSameOrUnder(r, folder))) return "it contains an installed NVIDIA folder";
                if (dataRoots.Any(r => IsSameOrUnder(folder, r))) return "it's NVTR's own data folder";
                if (dataRoots.Any(r => IsSameOrUnder(r, folder))) return "it contains NVTR's own data folder";
            }

            return null;
        }

        internal const string CantResolve = "couldn't check where this path points";

        // Same rules as WhyRefused, on where the target really lands. changes.json and the folders on the way
        // are the user's to edit, so a junction or symlink can send a path that reads fine anywhere.
        public static string? WhyFinalTargetRefused(TrackedChange c, UndoTargets t, Func<string, string?> finalPath)
        {
            string target = c.TargetPath ?? "";
            string? final = finalPath(target);
            if (final == null) return CantResolve;
            if (!IsPlainFullPath(final)) return "target leads to something that isn't a plain full path";

            // A file symlink could aim a .json entry at a .dll.
            if (!string.Equals(Path.GetFileName(final), Path.GetFileName(target), StringComparison.OrdinalIgnoreCase))
            {
                return "target is a link to another file";
            }

            if (c.IsLiveSystem)
            {
                // Only where the roots really are counts here: a path through a junction never contains the junction.
                // A root that can't be resolved or really is a whole drive can't vouch for anything.
                if (IsDriveRoot(Path.GetDirectoryName(final) ?? final)) return "target really lands in a drive root";
                var resolved = t.LiveRoots
                    .Select(r => (Root: r, Final: finalPath(r)))
                    .Where(r => r.Final != null)
                    .Select(r => (r.Root, Final: r.Final!))
                    .ToList();
                var live = resolved.Where(r => !IsDriveRoot(r.Final)).ToList();
                if (!live.Any(r => IsUnder(final, r.Final)))
                {
                    return resolved.Any(r => IsUnder(final, r.Final))
                        ? "target really lands in a whole drive through a redirected NVIDIA folder"
                        : "target really lands outside the NVIDIA folders";
                }

                // Some live roots are the user's (%LocalAppData%\NVIDIA): swapped for a junction they'd lead anywhere,
                // including another live root. Landing in a system folder is only fine through a live root that is
                // itself in a system folder as written (Program Files, ProgramData, the DriverStore packages), which
                // only an admin can replace, and only if the target really stays inside that same root.
                // The root also has to be where it says: a missing C:\ProgramData\NVIDIA can be created by a standard
                // user, as a junction too. A redirected root leading somewhere normal still passes the check above.
                var protectedRaw = t.ProtectedRoots.Where(r => !string.IsNullOrWhiteSpace(r)).ToList();
                if (!WithFinalPaths(protectedRaw, finalPath).Any(r => IsUnder(final, r)))
                {
                    return InAnotherUsersProfile(final, t, finalPath) ? "target really lands in another user's profile" : null;
                }
                bool viaSystemRoot = live.Any(r =>
                    IsUnder(target, r.Root) && IsUnder(final, r.Final) && SamePath(r.Root, r.Final) &&
                    protectedRaw.Any(p => IsSameOrUnder(r.Root, p)));
                return viaSystemRoot ? null : "target really lands in a system folder through a folder the user can redirect";
            }

            string dataRoot = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(t.BackupRoot)) ?? t.BackupRoot;
            if (IsDriveRoot(Path.GetDirectoryName(final) ?? final)) return "pre-install target really lands in a drive root";
            if (WithFinalPaths(t.ProtectedRoots, finalPath).Any(r => IsUnder(final, r))) return "pre-install target really lands in a system folder";
            if (WithFinalPaths(t.LiveRoots, finalPath).Any(r => IsUnder(final, r))) return "pre-install target really lands in an installed NVIDIA folder";
            if (WithFinalPaths(new[] { dataRoot }, finalPath).Any(r => IsUnder(final, r))) return "pre-install target really lands in NVTR's own data folder";
            return null;
        }

        // Only for a redirected live root: no real setup points %LocalAppData%\NVIDIA into someone else's profile.
        // The pre-install folder can sit anywhere (over-the-shoulder elevation runs NVTR as the admin, while the
        // installer is in the standard user's Downloads).
        private static bool InAnotherUsersProfile(string final, UndoTargets t, Func<string, string?> finalPath)
        {
            if (string.IsNullOrWhiteSpace(t.ProfilesRoot)) return false;
            if (!WithFinalPaths(new[] { t.ProfilesRoot }, finalPath).Any(r => IsSameOrUnder(final, r))) return false;

            var allowed = new List<string> { Path.Combine(t.ProfilesRoot, "Public") };
            if (!string.IsNullOrWhiteSpace(t.CurrentProfile)) allowed.Add(t.CurrentProfile);
            return !WithFinalPaths(allowed, finalPath).Any(r => IsSameOrUnder(final, r));
        }

        private static bool SamePath(string a, string b)
        {
            try
            {
                return string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)),
                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        // Each root as given and where it really leads, so neither a junctioned root nor a short name dodges the check.
        private static List<string> WithFinalPaths(IEnumerable<string> roots, Func<string, string?> finalPath)
        {
            var all = new List<string>();
            foreach (string r in roots.Where(r => !string.IsNullOrWhiteSpace(r)))
            {
                all.Add(r);
                string? f = finalPath(r);
                if (f != null) all.Add(f);
            }
            return all;
        }

        private static bool IsDriveRoot(string path) =>
            path.Length is 2 or 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && (path.Length == 2 || path[2] == '\\');

        private static bool IsSameOrUnder(string path, string root)
        {
            string p = path.TrimEnd('\\');
            string r = root.TrimEnd('\\');
            return string.Equals(p, r, StringComparison.OrdinalIgnoreCase) || IsUnder(p, r);
        }

        private static readonly string[] LiveFileNames =
        {
            "arguments.txt", "McpServerPlugin.dll", "NvAppMcpServer.exe",
            "_NvGSTPlugin.dll", "_NvTopps.dll", "_DisplayDriverRAS.dll"
        };

        private static readonly string[] EditedExtensions = { ".conf", ".json", ".nvi" };

        private static string? WhyFileRefused(TrackedChange c, UndoTargets t)
        {
            if (!IsPlainFullPath(c.TargetPath)) return "target isn't a plain full path";
            if (!IsPlainFullPath(c.BackupPath)) return "backup isn't a plain full path";
            if (!IsUnder(c.BackupPath!, t.BackupRoot)) return "backup isn't in NVTR's backup folder";

            string target = c.TargetPath!;
            string name = Path.GetFileName(target);
            bool editedType = EditedExtensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase) ||
                              name.Equals("arguments.txt", StringComparison.OrdinalIgnoreCase);

            if (c.IsLiveSystem)
            {
                if (!t.LiveRoots.Any(r => IsUnder(target, r))) return "target isn't in an NVIDIA folder";
                if (!editedType && !LiveFileNames.Contains(name, StringComparer.OrdinalIgnoreCase)) return "NVTR never touches this file type";
                return null;
            }

            if (t.ProtectedRoots.Any(r => IsUnder(target, r))) return "pre-install target is in a system folder";
            if (!editedType && !name.EndsWith(".inf", StringComparison.OrdinalIgnoreCase)) return "NVTR never touches this file type";
            return null;
        }

        private const string ServiceKey = @"SYSTEM\CurrentControlSet\Services\NVDisplay.ContainerLocalSystem";

        private static string? WhyRegistryRefused(TrackedChange c)
        {
            string subKey = (c.RegistrySubKey ?? "").Trim('\\');
            if (!subKey.Equals(ServiceKey, StringComparison.OrdinalIgnoreCase) &&
                !subKey.StartsWith(ServiceKey + "\\", StringComparison.OrdinalIgnoreCase))
            {
                return "registry key isn't under the NVIDIA display container service";
            }

            switch (c.RegistryValueName)
            {
                case "DisableLoad" when c.NewValueData == "1":
                case "LogLevel" when c.NewValueData == "0":
                    return null;

                // The only edit NVTR makes to Parameters is the -l digit, so the old value has to turn into the
                // new one under that exact rule. Otherwise a forged entry could "restore" extra arguments.
                case "Parameters" when c.ValueExistedBefore && c.PreviousValueData != null &&
                    Regex.Replace(c.PreviousValueData, TextEdits.WatchdogLogLevelPattern, TextEdits.WatchdogLogLevelReplacement) == c.NewValueData:
                    return null;

                default:
                    return "registry value isn't one NVTR writes";
            }
        }

        // NVTR always records Path.GetFullPath output of an X:\ path or a \\server\share path, so anything relative,
        // with .., in \\.\ or \\?\ form, on an admin share (C$, ADMIN$) or on this machine's own shares (which can
        // map straight onto system folders and dodge every prefix check) didn't come from us.
        private static bool IsPlainFullPath(string? path)
        {
            if (string.IsNullOrWhiteSpace(path) || path.Length < 3) return false;
            bool drive = char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\';
            if (!drive && !IsPlainShare(path)) return false;
            try
            {
                return string.Equals(Path.GetFullPath(path), path, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static bool IsPlainShare(string path)
        {
            if (!path.StartsWith(@"\\", StringComparison.Ordinal)) return false;
            string[] parts = path[2..].Split('\\');
            if (parts.Length < 2) return false;
            string server = parts[0];
            string share = parts[1];
            if (server.Length == 0 || share.Length == 0) return false;
            // \\.\ and \\?\ land here as server "." and "?".
            if (server is "." or "?") return false;
            if (share.EndsWith('$')) return false;
            return !IsThisMachine(server);
        }

        private static bool IsThisMachine(string server) => IsThisMachine(server, OwnNames(), OwnAddresses());

        internal static bool IsThisMachine(string server, IReadOnlyCollection<string> names, IReadOnlyCollection<IPAddress> addresses)
        {
            string s = server.Trim('[', ']').TrimEnd('.');
            if (s.Length == 0) return true;
            if (s.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                s.StartsWith("localhost.", StringComparison.OrdinalIgnoreCase) ||
                s.StartsWith("127.", StringComparison.Ordinal) ||
                s is "::1" or "0:0:0:0:0:0:0:1" or "0.0.0.0" ||
                s.EndsWith(".ipv6-literal.net", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // Also catches 127.1, 0x7f000001 and 2130706433, which Windows reads as 127.0.0.1.
            if (IPAddress.TryParse(s, out var ip))
            {
                return IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) ||
                       addresses.Contains(ip);
            }

            return names.Any(me => s.Equals(me, StringComparison.OrdinalIgnoreCase) ||
                                   s.StartsWith(me + ".", StringComparison.OrdinalIgnoreCase));
        }

        private static string[] OwnNames()
        {
            var names = new List<string> { Environment.MachineName };
            try
            {
                names.Add(Dns.GetHostName());
            }
            catch (SocketException)
            {
            }
            return names.Where(n => !string.IsNullOrWhiteSpace(n)).ToArray();
        }

        // Local interface addresses only, no DNS lookups.
        private static IPAddress[] OwnAddresses()
        {
            try
            {
                return NetworkInterface.GetAllNetworkInterfaces()
                    .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                    .Select(a => a.Address)
                    .ToArray();
            }
            catch (NetworkInformationException)
            {
                return Array.Empty<IPAddress>();
            }
        }

        // The path as written and where it really lands both have to be under the root (as written / really).
        internal static bool IsReallyUnder(string path, string root, Func<string, string?> finalPath)
        {
            string? final = finalPath(path);
            if (final == null || !IsUnder(Path.GetFullPath(path), root)) return false;
            return IsUnder(final, finalPath(root) ?? root);
        }

        internal static bool IsUnder(string path, string root) =>
            path.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

        private static bool SameHash(string a, string? b) =>
            b != null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        private static bool SameValue(string? kind, string? data, string? expectedKind, string? expectedData) =>
            kind != null &&
            string.Equals(kind, expectedKind, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(data, expectedData, StringComparison.Ordinal);
    }
}
