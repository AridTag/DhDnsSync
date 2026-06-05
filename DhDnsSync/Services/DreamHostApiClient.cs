using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using DhDnsSync.Abstractions;
using Microsoft.Extensions.Logging;

namespace DhDnsSync.Services;

internal sealed class DreamHostApiClient : IDreamHostApiClient
{
    private readonly JsonSerializerOptions _DreamHostDnsRecordJsonSerializerOptions = new()
    {
        Converters = { new JsonStringEnumConverter<DnsRecordType>() }
    };
    
    private readonly ILogger<DreamHostApiClient> _Logger;
    private readonly HttpClient _DreamHostHttpClient;
    
    public DreamHostApiClient(ILogger<DreamHostApiClient> logger, IHttpClientFactory httpClientFactory)
    {
        _Logger = logger;
        _DreamHostHttpClient = httpClientFactory.CreateClient();
        _DreamHostHttpClient.BaseAddress = new Uri("https://api.dreamhost.com");
    }
    
    public async Task<List<DreamHostDnsRecord>?> GetDnsListAsync(string apiKey)
    {
        try
        {
            var response = await _DreamHostHttpClient.GetStringAsync($"/?key={apiKey}&format=json&cmd=dns-list_records")
                .ConfigureAwait(false);
            
            var asDict = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(response);
            if (asDict?.TryGetValue("result", out var successObj) != true || successObj.GetString() is not "success")
            {
                return null;
            }

            if (!asDict.TryGetValue("data", out var data))
            {
                return null;
            }

            return data.Deserialize<List<DreamHostDnsRecord>>(_DreamHostDnsRecordJsonSerializerOptions);
        }
        catch (Exception ex)
        {
            _Logger.LogError(ex, "Failed to retrieve dns listing. Are you sure your API key is valid?");
        }

        return null;
    }
    
    public async Task<bool> AddDnsRecordAsync(string apiKey, string record, string type, string value)
    {
        string recordArgs = $"&record={record}&type={type}&value={value}";
        var response = await _DreamHostHttpClient.GetStringAsync($"/?key={apiKey}&format=json&cmd=dns-add_record{recordArgs}").ConfigureAwait(false);
        var asDict = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(response);
        if (asDict?.TryGetValue("result", out var successObj) != true || successObj.GetString() is not "success")
        {
            return false;
        }
        
        return true;
    }

    public async Task<bool> RemoveDnsRecordAsync(string apiKey, DreamHostDnsRecord record)
    {
        string recordArgs = $"&record={record.Name}&type={record.Type}&value={record.Value}";
        var response = await _DreamHostHttpClient.GetStringAsync($"/?key={apiKey}&format=json&cmd=dns-remove_record{recordArgs}").ConfigureAwait(false);
        var asDict = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(response);
        if (asDict?.TryGetValue("result", out var successObj) != true || successObj.GetString() is not "success")
        {
            return false;
        }
        
        return true;
    }
}