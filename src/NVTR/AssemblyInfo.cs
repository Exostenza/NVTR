// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System.Runtime.InteropServices;

// Every DllImport here is a System32 DLL; never probe the exe's folder (Downloads) for them.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
