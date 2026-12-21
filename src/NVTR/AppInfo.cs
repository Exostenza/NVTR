// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System.Reflection;

namespace NvidiaTelemetryReducer
{
    internal static class AppInfo
    {
        public const string AppName = "NVTR Exostenza Edition™";
        // Comes from <Version> in the csproj. The build adds "+commit" at the end, nobody needs to see that.
        public static string AppVersion { get; } = "v" + typeof(AppInfo).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];
        public const string GitHubUrl = "https://github.com/NVTR-Dev/NVTR";
        public const string Developers = "Exostenza and Brian (indep-arg)";
        public const string InfoCredit = "m_w_h";
        public const string Guru3DUrl = "https://forums.guru3d.com/threads/nvidia-telemetry-logging-reducer.462827/";
        public const string SourceCreditUrl = "https://www.reddit.com/r/nvidia/comments/1ya4riv/game_ready_studio_driver_62147_faqdiscussion/19u49wxxko6w2/";
    }
}
