using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Windows;

[assembly: AssemblyTitle("Calio")]
[assembly: AssemblyProduct("Calio")]
[assembly: AssemblyDescription("Calendar flyout for Windows 11")]
[assembly: AssemblyCompany("Abdelouahedb")]
[assembly: AssemblyCopyright("Copyright (c) 2026 Abdelouahedb. MIT License.")]
[assembly: AssemblyVersion("2.2.1.0")]
[assembly: AssemblyFileVersion("2.2.1.0")]
// Opts in to the 4.8 runtime behaviour (per-monitor DPI, system TLS) without needing a .config file.
[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]
[assembly: ThemeInfo(ResourceDictionaryLocation.None, ResourceDictionaryLocation.None)]
// Load Windows DLLs from System32 only, never from the folder the exe was downloaded to.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
[assembly: InternalsVisibleTo("CalioTests")]
