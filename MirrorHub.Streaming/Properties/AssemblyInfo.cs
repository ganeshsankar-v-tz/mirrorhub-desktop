using System.Runtime.CompilerServices;

// The fixed-point encoders and the text chunker are internal: they are wire
// details of the control protocol, not something a caller should reach for.
// They are still worth testing directly, because their failure mode is a
// desynchronised control socket rather than an exception, and a round-trip
// test against a real device is not something CI can run.
[assembly: InternalsVisibleTo("MirrorHub.Streaming.Tests")]
