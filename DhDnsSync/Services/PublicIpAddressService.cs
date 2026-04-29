using System;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using DhDnsSync.Abstractions;

namespace DhDnsSync.Services;

internal sealed class PublicIpAddressService : IPublicIpAddressService
{
    private static readonly string[] RetrievalHosts = ["https://icanhazip.com/", "https://ipinfo.io/ip"];
    
    private readonly HttpClient _HttpClient;

    public PublicIpAddressService(IHttpClientFactory httpClientFactory)
    {
        _HttpClient = httpClientFactory.CreateClient();
    }
    
    public async Task<string?> GetPublicIpV4AddressAsync()
    {
        foreach (var host in RetrievalHosts)
        {
            var ip = await TryGetPublicIpV4AddressAsync(host).ConfigureAwait(false);
            if (ip is not null)
            {
                return ip;
            }
        }

        return null;
    }

    private async Task<string?> TryGetPublicIpV4AddressAsync(string uri)
    {
        try
        {
            var response = await _HttpClient.GetStringAsync(new Uri(uri, UriKind.Absolute)).ConfigureAwait(false);
            return !IPAddress.TryParse(response, out _) ? null : response.Trim();
        }
        catch
        {
            // Ignored
        }

        return null;
    }
}