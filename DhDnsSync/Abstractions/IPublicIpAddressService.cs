using System.Threading.Tasks;

namespace DhDnsSync.Abstractions;

public interface IPublicIpAddressService
{
    Task<string?> GetPublicIpV4AddressAsync();
}