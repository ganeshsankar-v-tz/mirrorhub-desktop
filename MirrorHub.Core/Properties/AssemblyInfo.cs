using System.Runtime.CompilerServices;

// Two test projects, because Core is now plain net8.0 and has to be provable on
// macOS and Linux: MirrorHub.Core.Tests is the portable suite that CI runs on
// all three OSes, MirrorHub.Tests stays net8.0-windows because it loads real
// WPF XAML.
[assembly: InternalsVisibleTo("MirrorHub.Core.Tests")]
[assembly: InternalsVisibleTo("MirrorHub.Tests")]
