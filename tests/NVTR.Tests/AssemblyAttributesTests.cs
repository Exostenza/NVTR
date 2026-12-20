// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System.Reflection;
using System.Runtime.InteropServices;
using NvidiaTelemetryReducer;

namespace NVTR.Tests;

public sealed class AssemblyAttributesTests
{
    // Without it, a dwmapi.dll dropped next to the exe gets loaded into the elevated process.
    [Fact]
    public void Native_imports_only_search_system32()
    {
        var attr = typeof(TelemetryEngine).Assembly.GetCustomAttribute<DefaultDllImportSearchPathsAttribute>();

        Assert.NotNull(attr);
        Assert.Equal(DllImportSearchPath.System32, attr!.Paths);
    }
}
