using System.Diagnostics.CodeAnalysis;
using System.Net;

namespace MirrorHub.Core.Adb;

/// <summary>
/// A Wi-Fi device address — <c>host:port</c> — with validation that can say
/// what is wrong rather than just that something is.
///
/// The Connect dialog previously accepted any non-empty string and handed it
/// straight to <c>adb connect</c>, so a typo came back as a generic connection
/// failure several seconds later. Parsing here means the error names the fix,
/// and it does so before anything touches the network.
/// </summary>
public sealed record DeviceAddress(string Host, int Port)
{
    /// <summary>What adb's wireless debugging listens on unless told otherwise.</summary>
    public const int DefaultPort = 5555;

    public override string ToString() => IsIPv6(Host) ? $"[{Host}]:{Port}" : $"{Host}:{Port}";

    private static bool IsIPv6(string host) =>
        IPAddress.TryParse(host, out var ip) &&
        ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6;

    /// <summary>
    /// Parses an address, explaining any failure in terms of what to do about
    /// it. A missing port is not a failure: 5555 is adb's default and is
    /// applied silently, with the caller free to say so.
    /// </summary>
    public static bool TryParse(
        string? raw,
        [NotNullWhen(true)] out DeviceAddress? address,
        [NotNullWhen(false)] out string? error)
    {
        address = null;
        error = null;

        var text = (raw ?? string.Empty).Trim();

        if (text.Length == 0)
        {
            error = "Enter the device address.";
            return false;
        }

        // People paste the whole command, or a URL, out of a terminal or a wiki.
        text = StripCommandPrefix(text);
        text = StripScheme(text);

        if (text.Length == 0)
        {
            error = "Enter the device address.";
            return false;
        }

        if (text.Any(char.IsWhiteSpace))
        {
            error = "An address cannot contain spaces. Expected something like 192.168.1.42:5555.";
            return false;
        }

        if (!SplitHostPort(text, out var host, out var portText))
        {
            error = "That doesn't look like an address. Expected something like 192.168.1.42:5555.";
            return false;
        }

        if (host.Length == 0)
        {
            error = "Enter the device's IP address before the port.";
            return false;
        }

        if (!IsPlausibleHost(host))
        {
            error = $"'{host}' isn't a valid IP address or hostname.";
            return false;
        }

        var port = DefaultPort;
        if (portText is not null)
        {
            if (!int.TryParse(portText, out port))
            {
                error = $"'{portText}' isn't a port number. Expected something like 192.168.1.42:5555.";
                return false;
            }

            if (port is < 1 or > 65535)
            {
                error = "Port must be between 1 and 65535.";
                return false;
            }
        }

        address = new DeviceAddress(host, port);
        return true;
    }

    /// <summary>True when the text parses, ignoring the reason if it does not.</summary>
    public static bool IsValid(string? raw) => TryParse(raw, out _, out _);

    /// <summary>
    /// Pulls the first address out of arbitrary pasted text, so pasting a line
    /// from the phone's wireless debugging screen works without hand-editing.
    /// Returns null when there is nothing address-shaped in it.
    /// </summary>
    public static DeviceAddress? Extract(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;

        foreach (var token in raw.Split(
                     new[] { ' ', '\t', '\r', '\n', ',', ';', '"', '\'', '(', ')', '<', '>' },
                     StringSplitOptions.RemoveEmptyEntries))
        {
            if (!TryParse(token, out var address, out _)) continue;

            // TryParse accepts a single-label hostname, because "pixel8" is a
            // legitimate thing to type into the field. Scanning prose is a
            // different job: every ordinary word is also a legal hostname, so
            // "IP address & Port" would otherwise yield "IP". Here an address
            // has to prove itself by carrying a port or being a literal IP.
            if (token.Contains(':') || IPAddress.TryParse(address.Host, out _))
                return address;
        }

        return null;
    }

    /* ------------------------------------------------------------- parts -- */

    private static string StripCommandPrefix(string text)
    {
        foreach (var prefix in new[] { "adb connect ", "adb pair ", "adb -s " })
        {
            if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return text[prefix.Length..].Trim();
        }
        return text;
    }

    private static string StripScheme(string text)
    {
        var i = text.IndexOf("://", StringComparison.Ordinal);
        return i >= 0 ? text[(i + 3)..].TrimEnd('/') : text;
    }

    /// <summary>
    /// Splits host from port, keeping bracketed IPv6 intact. A bare IPv6
    /// address is full of colons, so splitting on the last one would otherwise
    /// mangle it.
    /// </summary>
    private static bool SplitHostPort(string text, out string host, out string? port)
    {
        host = text;
        port = null;

        if (text.StartsWith('['))
        {
            var close = text.IndexOf(']');
            if (close < 0) return false;

            host = text[1..close];
            var rest = text[(close + 1)..];
            if (rest.Length == 0) return true;
            if (rest[0] != ':') return false;

            port = rest[1..];
            return port.Length > 0;
        }

        var colons = text.Count(c => c == ':');
        if (colons == 0) return true;

        if (colons > 1)
        {
            // Bare IPv6 with no port, e.g. fe80::1. Valid, and unbracketed
            // means there is nothing to split off.
            return IPAddress.TryParse(text, out _);
        }

        var idx = text.LastIndexOf(':');
        host = text[..idx];
        port = text[(idx + 1)..];
        return port.Length > 0;
    }

    private static bool IsPlausibleHost(string host) =>
        IPAddress.TryParse(host, out _) ||
        Uri.CheckHostName(host) is UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6;
}
