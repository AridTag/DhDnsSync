using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace DhDnsSync.Abstractions;

/// <summary>
/// Client for the DNS endpoints of the DreamHost v1 API (https://api.dreamhost.com/v1).
/// </summary>
public interface IDreamHostApiClient
{
    /// <summary>
    /// Lists all DNS records for <paramref name="domain"/>. Returns null when the request fails.
    /// </summary>
    Task<List<DreamHostDnsRecord>?> GetDnsRecordsAsync(string domain, CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates a record and waits for the resulting task. Returns true only if the task succeeded.
    /// </summary>
    Task<bool> CreateDnsRecordAsync(string domain, DnsRecordInput record, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces the record identified by <paramref name="current"/> with <paramref name="updated"/> and waits for the
    /// resulting task. Returns true only if the task succeeded.
    /// </summary>
    Task<bool> UpdateDnsRecordAsync(string domain, DnsRecordCriteria current, DnsRecordInput updated, CancellationToken cancellationToken = default);
}

/// <summary>
/// A DNS record as returned by <c>GET /v1/dns/{domain}</c>.
/// </summary>
public sealed class DreamHostDnsRecord
{
    /// <summary>Record name relative to the zone; <c>@</c> is the zone apex.</summary>
    public string Name { get; set; } = "";

    /// <summary>Fully qualified domain name of the record.</summary>
    public string Domain { get; set; } = "";

    public string Type { get; set; } = "";

    /// <summary>Canonical value. Use it verbatim to identify the record for update or delete.</summary>
    public string Value { get; set; } = "";

    public JsonElement? Fields { get; set; }

    /// <summary>True when DreamHost manages the record and it cannot be modified.</summary>
    public bool IsProtected { get; set; }

    public string? ManagedBy { get; set; }
}

/// <summary>
/// A record to create, or the new state of a record being updated.
/// </summary>
public sealed class DnsRecordInput
{
    /// <summary>Relative record name. Null for SRV records, whose name is derived from their fields.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; set; }

    public string Type { get; set; } = "";

    public JsonObject Fields { get; set; } = new();
}

/// <summary>
/// Identifies an existing record by the exact name, type and value returned when listing records.
/// </summary>
public sealed class DnsRecordCriteria
{
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public string Value { get; set; } = "";

    public static DnsRecordCriteria From(DreamHostDnsRecord record) => new()
    {
        Name = record.Name,
        Type = record.Type,
        Value = record.Value
    };
}
