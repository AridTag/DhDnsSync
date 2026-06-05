using DhDnsSync;
using DhDnsSync.Abstractions;
using DhDnsSync.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var host = Host.CreateDefaultBuilder(args)
    .ConfigureAppConfiguration(builder => builder.AddEnvironmentVariables())
    .ConfigureServices((hostContext, services) =>
    {
        var config = hostContext.Configuration;
        services.Configure<DreamHostConfig>(config.GetSection(nameof(DreamHostConfig)));
        services.AddHttpClient();
        
        services.AddSingleton<IPublicIpAddressService, PublicIpAddressService>();
        services.AddSingleton<IDreamHostApiClient, DreamHostApiClient>();
        services.AddSingleton<IDnsActionResolver, DnsActionResolver>();
        
        services.AddHostedService<Worker>();
    })
    .Build();

await host.RunAsync();