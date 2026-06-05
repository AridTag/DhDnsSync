using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DhDnsSync.Abstractions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DhDnsSync;

public class Worker : BackgroundService
{
    private readonly ILogger<Worker> _Logger;
    private readonly IOptions<DreamHostConfig> _Config;
    private readonly IPublicIpAddressService _PublicIpAddressService;
    private readonly IDreamHostApiClient _DreamHostApiClient;
    private readonly IDnsActionResolver _DnsActionResolver;

    public Worker(
        ILogger<Worker> logger,
        IOptions<DreamHostConfig> config,
        IPublicIpAddressService publicIpAddressService,
        IDreamHostApiClient dreamHostApiClient,
        IDnsActionResolver dnsActionResolver
    )
    {
        _Logger = logger;
        _Config = config;
        _PublicIpAddressService = publicIpAddressService;
        _DreamHostApiClient = dreamHostApiClient;
        _DnsActionResolver = dnsActionResolver;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!ValidateConfiguration(_Config.Value))
        {
            _Logger.LogError("Configuration is invalid. Aborting.");
            return;
        }
        
        while (!stoppingToken.IsCancellationRequested)
        {
            _Logger.LogInformation("Worker running at: {time}", DateTimeOffset.Now);
            await DoUpdate(_Config.Value).ConfigureAwait(false);
            await Task.Delay(TimeSpan.FromMinutes(_Config.Value.UpdateIntervalMinutes), stoppingToken).ConfigureAwait(false);
        }
    }

    private bool ValidateConfiguration(DreamHostConfig config)
    {
        if (string.IsNullOrWhiteSpace(config.ApiKey))
        {
            _Logger.LogError("DreamHost api key is missing");
            return false;
        }
        
        if (config.Zones.Count == 0)
        {
            _Logger.LogError("No zones configured");
            return false;
        }
        
        foreach (var zoneConfig in config.Zones)
        {
            if (string.IsNullOrWhiteSpace(zoneConfig.Name))
            {
                _Logger.LogError("Zone name is missing");
                return false;
            }

            foreach (var record in zoneConfig.DnsRecords)
            {
                if (string.IsNullOrWhiteSpace(record.Name))
                {
                    _Logger.LogError("Record in zone {ZoneName} has no name", zoneConfig.Name);
                    return false;
                }
                
                if (record.Type == DnsRecordType.None)
                {
                    _Logger.LogError("Record {RecordName} in zone {ZoneName} has no type", record.Name, zoneConfig.Name);
                    return false;
                }

                if (record.UpdateMode == RecordUpdateMode.None)
                {
                    _Logger.LogError("Record {RecordName} in zone {ZoneName} has no update mode", record.Name, zoneConfig.Name);
                    return false;
                }
                
                if (string.IsNullOrWhiteSpace(record.Value) && record.UpdateMode != RecordUpdateMode.PublicIp)
                {
                    _Logger.LogError("Record {RecordName} in zone {ZoneName} has no value", record.Name, zoneConfig.Name);
                    return false;
                }
            }
        }

        return true;
    }

    private async Task DoUpdate(DreamHostConfig config)
    {
        string? publicIp = null;
        if (config.Zones.Any(z => z.DnsRecords.Any(d => d.UpdateMode == RecordUpdateMode.PublicIp)))
        {
            publicIp = await _PublicIpAddressService.GetPublicIpV4AddressAsync().ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(publicIp))
            {
                _Logger.LogError("Failed to retrieve public ip address. Update aborted.");
                return;
            }
        }
        
        var existingDnsRecords = await _DreamHostApiClient.GetDnsListAsync(config.ApiKey).ConfigureAwait(false);
        if (existingDnsRecords is null)
        {
            _Logger.LogError("Failed to retrieve dns listing. Update aborted.");
            return;
        }

        foreach (var zoneConfig in config.Zones)
        {
            _Logger.LogInformation("Processing zone {Zone}", zoneConfig.Name);
            foreach (var configuredRecord in zoneConfig.DnsRecords)
            {
                var result = await ProcessRemovalAsync(config.ApiKey, zoneConfig, configuredRecord, existingDnsRecords, publicIp).ConfigureAwait(false);
                if (result == DnsActionResult.Error)
                {
                    continue;
                }

                result = await ProcessAddAsync(config.ApiKey, zoneConfig, configuredRecord, existingDnsRecords, publicIp).ConfigureAwait(false);
                if (result == DnsActionResult.Error)
                {
                    _Logger.LogError("Failed to add dns record {RecordName}", configuredRecord.Name);
                }
            }
        }
    }

    private static DreamHostDnsRecord? Match(DnsZone zoneConfig, DnsRecord configuredRecord, IReadOnlyList<DreamHostDnsRecord> dreamHostDnsRecords)
    {
        return dreamHostDnsRecords.FirstOrDefault(d => d.Name == zoneConfig.Qualify(configuredRecord.Name) && d.Type == configuredRecord.Type);
    }

    private async Task<DnsActionResult> ProcessAddAsync(string apiKey, DnsZone zoneConfig, DnsRecord configuredRecord, IReadOnlyList<DreamHostDnsRecord> existingRecords, string? publicIp)
    {
        if (Match(zoneConfig, configuredRecord, existingRecords) != null)
        {
            return DnsActionResult.Skipped;
        }
        
        string valueToAdd;
        switch (configuredRecord.UpdateMode)
        {
            case RecordUpdateMode.EnsureExists:
                {
                    valueToAdd = configuredRecord.Value;
                    break;
                }

            case RecordUpdateMode.PublicIp:
                {
                    if (string.IsNullOrWhiteSpace(publicIp))
                    {
                        _Logger.LogError("Public ip is missing");
                        return DnsActionResult.Error;
                    }
                    
                    valueToAdd = publicIp;
                    break;
                }

            default:
                {
                    Debug.Fail($"Unhandled {nameof(RecordUpdateMode)}");
                    return DnsActionResult.Skipped;
                }
        }

        if (!await _DreamHostApiClient.AddDnsRecordAsync(apiKey, zoneConfig.Qualify(configuredRecord.Name), configuredRecord.Type.ToString(), valueToAdd).ConfigureAwait(false))
        {
            return DnsActionResult.Error;
        }

        return DnsActionResult.Success;
    }

    private async Task<DnsActionResult> ProcessRemovalAsync(string apiKey, DnsZone zoneConfig, DnsRecord configuredRecord, List<DreamHostDnsRecord> existingRecords, string? publicIp)
    {
        var dreamHostRecord = Match(zoneConfig, configuredRecord, existingRecords);
        if (dreamHostRecord is null)
        {
            // Nothing to do.
            return DnsActionResult.Skipped;
        }
        
        switch (configuredRecord.UpdateMode)
        {
            case RecordUpdateMode.EnsureExists:
                {
                    // Nothing to do.
                    return DnsActionResult.Skipped;
                }

            case RecordUpdateMode.PublicIp:
                {
                    if (dreamHostRecord.Value == publicIp)
                    {
                        return DnsActionResult.Skipped;
                    }
                    
                    if (await _DreamHostApiClient.RemoveDnsRecordAsync(apiKey, dreamHostRecord))
                    {
                        existingRecords.Remove(dreamHostRecord);
                        return DnsActionResult.Success;
                    }
                    
                    _Logger.LogError("Failed to remove dns record {RecordName}", dreamHostRecord.Name);
                    return DnsActionResult.Error;
                }

            default:
                {
                    Debug.Fail($"Unhandled {nameof(RecordUpdateMode)}");
                    return DnsActionResult.Error;
                }
        }
    }
    
    private enum DnsActionResult
    {
        Success,
        Skipped,
        Error
    }
}