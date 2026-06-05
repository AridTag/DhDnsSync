using System.Collections.Generic;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace DhDnsSync.Abstractions;

public interface IDreamHostApiClient
{
    Task<List<DreamHostDnsRecord>?> GetDnsListAsync(string apiKey);
    Task<bool> AddDnsRecordAsync(string apiKey, string record, string type, string value);
    Task<bool> RemoveDnsRecordAsync(string apiKey, DreamHostDnsRecord record);
}

public sealed class DreamHostDnsRecord : IDnsRecord
{
    public string? comment { get; set; }
    public string? account_id { get; set; }
    
    [JsonPropertyName("value")]
    public string? Value { get; set; }
    public string? zone { get; set; }
    
    [JsonPropertyName("record")]
    public string? Name { get; set; }
    [JsonPropertyName("type")]
    public DnsRecordType? Type { get; set; }
    public string? editable { get; set; }
}

public interface IDnsRecord
{
    DnsRecordType? Type { get; set; }
    string? Name { get; set; }
    string? Value { get; set; }
}