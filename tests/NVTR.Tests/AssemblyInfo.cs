// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System.Runtime.InteropServices;

// Same rule as the app: test P/Invokes are System32 DLLs too.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
