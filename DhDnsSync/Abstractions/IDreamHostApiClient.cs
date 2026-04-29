using System.Collections.Generic;
using System.Threading.Tasks;

namespace DhDnsSync.Abstractions;

public interface IDreamHostApiClient
{
    Task<List<DreamHostDnsRecord>?> GetDnsListAsync(string apiKey);
    Task<bool> AddDnsRecordAsync(string apiKey, string record, string type, string value);
    Task<bool> RemoveDnsRecordAsync(string apiKey, DreamHostDnsRecord record);
}

public sealed class DreamHostDnsRecord
{
    public string? comment { get; set; }
    public string? account_id { get; set; }
    public string? value { get; set; }
    public string? zone { get; set; }
    public string? record { get; set; }
    public string? type { get; set; }
    public string? editable { get; set; }
}