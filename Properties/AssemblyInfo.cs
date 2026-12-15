using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

[assembly: AssemblyTitle("易听")]
[assembly: AssemblyDescription("清爽无障碍的网易云音乐播放器")]
[assembly: AssemblyConfiguration("")]
[assembly: AssemblyCompany("")]
[assembly: AssemblyProduct("YTPlayer")]
[assembly: AssemblyCopyright("Copyright © 2025")]
[assembly: AssemblyTrademark("")]
[assembly: AssemblyCulture("")]

[assembly: ComVisible(false)]

[assembly: Guid("b1234567-c890-1234-5678-901234567890")]

[assembly: SupportedOSPlatform("windows7.0")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Recognition.Tests")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Auth.Tests")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Playback.Tests")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Navigation.Tests")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Settings.Tests")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Lyrics.Tests")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("ListenTogether.Tests")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Layout.Tests")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Documents.Tests")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("MenuAccessibility.Tests")]

[assembly: AssemblyVersion(YTPlayer.VersionInfo.AssemblyVersion)]
[assembly: AssemblyFileVersion(YTPlayer.VersionInfo.AssemblyVersion)]
[assembly: AssemblyInformationalVersion(YTPlayer.VersionInfo.Version)]
