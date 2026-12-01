using System;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json.Nodes;
using DhDnsSync.Abstractions;

namespace DhDnsSync.Services;

/// <summary>
/// Maps configured records to DreamHost v1 API payloads and matches them against existing records.
/// </summary>
internal static class DnsRecordMapper
{
    /// <summary>
    /// True when the v1 API can create and update records of this type. MX is list-only for now.
    /// </summary>
    public static bool IsWritable(DnsRecordType type) => type is DnsRecordType.A or DnsRecordType.TXT or DnsRecordType.CNAME or DnsRecordType.SRV;

    /// <summary>
    /// Converts a configured record name to the API's relative form, where <c>@</c> is the zone apex.
    /// </summary>
    public static string RelativeName(string? name) => string.IsNullOrWhiteSpace(name) ? "@" : name.Trim();

    /// <summary>
    /// True when <paramref name="existing"/> is the record that <paramref name="configured"/> describes (same type and name).
    /// </summary>
    public static bool Matches(DnsZone zone, DnsRecord configured, DreamHostDnsRecord existing)
    {
        if (!string.Equals(existing.Type, configured.Type.ToString(), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(existing.Domain)
            && string.Equals(TrimDot(existing.Domain), TrimDot(zone.Qualify(configured.Name)), StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return string.Equals(RelativeName(existing.Name), RelativeName(configured.Name), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Builds the create/update payload for a configured record with the given value.
    /// </summary>
    /// <exception cref="NotSupportedException">The record type cannot be written through the v1 API.</exception>
    /// <exception cref="FormatException">The SRV name or value is malformed.</exception>
    public static DnsRecordInput BuildInput(DnsRecord configured, string value)
    {
        var name = RelativeName(configured.Name);
        switch (configured.Type)
        {
            case DnsRecordType.A:
                return new DnsRecordInput { Name = name, Type = "A", Fields = new JsonObject { ["ip"] = value.Trim() } };

            case DnsRecordType.TXT:
                return new DnsRecordInput { Name = name, Type = "TXT", Fields = new JsonObject { ["content"] = Unquote(value) } };

            case DnsRecordType.CNAME:
                return new DnsRecordInput { Name = name, Type = "CNAME", Fields = new JsonObject { ["content"] = value.Trim() } };

            case DnsRecordType.SRV:
                {
                    if (!TryParseSrv(configured.Name, value, out var srv, out var error))
                    {
                        throw new FormatException(error);
                    }

                    var fields = new JsonObject
                    {
                        ["priority"] = srv.Priority,
                        ["weight"] = srv.Weight,
                        ["port"] = srv.Port,
                        ["content"] = srv.Target,
                        ["symbolicName"] = srv.Service,
                        ["protocol"] = srv.Protocol
                    };

                    if (srv.Sub is not null)
                    {
                        fields["sub"] = srv.Sub;
                    }

                    // SRV inputs have no name: DreamHost derives it from symbolicName, protocol and sub.
                    return new DnsRecordInput { Name = null, Type = "SRV", Fields = fields };
                }

            default:
                throw new NotSupportedException($"{configured.Type} records cannot be written through the DreamHost v1 API.");
        }
    }

    /// <summary>
    /// Parses an SRV record configured as name <c>_service._protocol[.sub]</c> and value <c>priority weight port target</c>.
    /// </summary>
    public static bool TryParseSrv(string? name, string? value, [NotNullWhen(true)] out SrvRecord? srv, [NotNullWhen(false)] out string? error)
    {
        srv = null;

        var labels = (name ?? "").Trim().Split('.', 3);
        if (labels.Length < 2 || labels[0].Length < 2 || labels[1].Length < 2 || labels[0][0] != '_' || labels[1][0] != '_')
        {
            error = $"SRV record name '{name}' must look like _service._protocol or _service._protocol.sub";
            return false;
        }

        var parts = (value ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length != 4
            || !TryParsePort(parts[0], out var priority)
            || !TryParsePort(parts[1], out var weight)
            || !TryParsePort(parts[2], out var port))
        {
            error = $"SRV record value '{value}' must look like 'priority weight port target' with numbers from 0 to 65535";
            return false;
        }

        string? sub = labels.Length == 3 && !string.IsNullOrWhiteSpace(labels[2]) ? labels[2] : null;
        srv = new SrvRecord(
            labels[0][1..].ToLowerInvariant(),
            labels[1][1..].ToLowerInvariant(),
            sub,
            priority,
            weight,
            port,
            parts[3]);
        error = null;
        return true;
    }

    private static bool TryParsePort(string s, out int result) =>
        int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out result) && result <= ushort.MaxValue;

    private static string Unquote(string value)
    {
        var trimmed = value.Trim();
        return trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"' ? trimmed[1..^1] : trimmed;
    }

    private static string TrimDot(string s) => s.TrimEnd('.');
}

internal sealed record SrvRecord(string Service, string Protocol, string? Sub, int Priority, int Weight, int Port, string Target);
