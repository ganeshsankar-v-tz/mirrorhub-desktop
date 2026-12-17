using System.Runtime.CompilerServices;

// The key map and the view models are internal — they are the shell's own
// wiring, not public surface — but the key map in particular is a table that is
// easy to get subtly wrong (a letter off by one, a modifier dropped) and whose
// failure mode is input silently going somewhere unexpected on the device.
[assembly: InternalsVisibleTo("MirrorHub.UI.Avalonia.Tests")]
