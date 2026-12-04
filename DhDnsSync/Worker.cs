using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DhDnsSync.Abstractions;
using DhDnsSync.Services;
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

    public Worker(
        ILogger<Worker> logger,
        IOptions<DreamHostConfig> config,
        IPublicIpAddressService publicIpAddressService,
        IDreamHostApiClient dreamHostApiClient
    )
    {
        _Logger = logger;
        _Config = config;
        _PublicIpAddressService = publicIpAddressService;
        _DreamHostApiClient = dreamHostApiClient;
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
            await DoUpdate(_Config.Value, stoppingToken).ConfigureAwait(false);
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

                if (record.UpdateMode == RecordUpdateMode.PublicIp && record.Type != DnsRecordType.A)
                {
                    _Logger.LogError("Record {RecordName} in zone {ZoneName} uses PublicIp, which is only supported for A records", record.Name, zoneConfig.Name);
                    return false;
                }

                if (string.IsNullOrWhiteSpace(record.Value) && record.UpdateMode != RecordUpdateMode.PublicIp)
                {
                    _Logger.LogError("Record {RecordName} in zone {ZoneName} has no value", record.Name, zoneConfig.Name);
                    return false;
                }

                if (record.Type == DnsRecordType.SRV && !DnsRecordMapper.TryParseSrv(record.Name, record.Value, out _, out var srvError))
                {
                    _Logger.LogError("Record {RecordName} in zone {ZoneName} is invalid: {Error}", record.Name, zoneConfig.Name, srvError);
                    return false;
                }

                if (!DnsRecordMapper.IsWritable(record.Type))
                {
                    _Logger.LogWarning(
                        "{RecordType} record {RecordName} in zone {ZoneName} will only be checked: the DreamHost API cannot create {RecordType} records yet",
                        record.Type, record.Name, zoneConfig.Name, record.Type);
                }
            }
        }

        return true;
    }

    private async Task DoUpdate(DreamHostConfig config, CancellationToken cancellationToken)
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

        foreach (var zoneConfig in config.Zones)
        {
            _Logger.LogInformation("Processing zone {Zone}", zoneConfig.Name);

            var existingRecords = await _DreamHostApiClient.GetDnsRecordsAsync(zoneConfig.Name, cancellationToken).ConfigureAwait(false);
            if (existingRecords is null)
            {
                _Logger.LogError("Failed to retrieve dns records for zone {Zone}. Skipping it.", zoneConfig.Name);
                continue;
            }

            foreach (var configuredRecord in zoneConfig.DnsRecords)
            {
                var result = await ProcessRecordAsync(zoneConfig, configuredRecord, existingRecords, publicIp, cancellationToken).ConfigureAwait(false);
                if (result == DnsActionResult.Error)
                {
                    _Logger.LogError("Failed to sync {RecordType} record {RecordName} in zone {Zone}", configuredRecord.Type, configuredRecord.Name, zoneConfig.Name);
                }
            }
        }
    }

    private async Task<DnsActionResult> ProcessRecordAsync(DnsZone zoneConfig, DnsRecord configuredRecord, IReadOnlyList<DreamHostDnsRecord> existingRecords, string? publicIp, CancellationToken cancellationToken)
    {
        var existing = existingRecords.FirstOrDefault(r => DnsRecordMapper.Matches(zoneConfig, configuredRecord, r));

        switch (configuredRecord.UpdateMode)
        {
            case RecordUpdateMode.EnsureExists:
                {
                    if (existing is not null)
                    {
                        return DnsActionResult.Skipped;
                    }

                    if (!DnsRecordMapper.IsWritable(configuredRecord.Type))
                    {
                        _Logger.LogWarning(
                            "{RecordType} record {RecordName} with value {Value} is missing from zone {Zone}. The DreamHost API cannot create {RecordType} records yet; add it in the DreamHost panel",
                            configuredRecord.Type, configuredRecord.Name, configuredRecord.Value, zoneConfig.Name, configuredRecord.Type);
                        return DnsActionResult.Skipped;
                    }

                    var input = DnsRecordMapper.BuildInput(configuredRecord, configuredRecord.Value);
                    return await CreateAsync(zoneConfig, input, cancellationToken).ConfigureAwait(false);
                }

            case RecordUpdateMode.PublicIp:
                {
                    if (string.IsNullOrWhiteSpace(publicIp))
                    {
                        _Logger.LogError("Public ip is missing");
                        return DnsActionResult.Error;
                    }

                    var input = DnsRecordMapper.BuildInput(configuredRecord, publicIp);
                    if (existing is null)
                    {
                        return await CreateAsync(zoneConfig, input, cancellationToken).ConfigureAwait(false);
                    }

                    if (existing.Value == publicIp)
                    {
                        return DnsActionResult.Skipped;
                    }

                    if (existing.IsProtected)
                    {
                        _Logger.LogWarning("Record {RecordName} in zone {Zone} is managed by DreamHost ({ManagedBy}) and cannot be updated", existing.Name, zoneConfig.Name, existing.ManagedBy);
                        return DnsActionResult.Skipped;
                    }

                    _Logger.LogInformation("Updating {RecordType} record {RecordName} in zone {Zone} from {OldValue} to {NewValue}", existing.Type, existing.Name, zoneConfig.Name, existing.Value, publicIp);
                    return await _DreamHostApiClient.UpdateDnsRecordAsync(zoneConfig.Name, DnsRecordCriteria.From(existing), input, cancellationToken).ConfigureAwait(false)
                        ? DnsActionResult.Success
                        : DnsActionResult.Error;
                }

            default:
                {
                    Debug.Fail($"Unhandled {nameof(RecordUpdateMode)}");
                    return DnsActionResult.Error;
                }
        }
    }

    private async Task<DnsActionResult> CreateAsync(DnsZone zoneConfig, DnsRecordInput input, CancellationToken cancellationToken)
    {
        _Logger.LogInformation("Creating {RecordType} record {RecordName} in zone {Zone}", input.Type, input.Name ?? "(srv)", zoneConfig.Name);
        return await _DreamHostApiClient.CreateDnsRecordAsync(zoneConfig.Name, input, cancellationToken).ConfigureAwait(false)
            ? DnsActionResult.Success
            : DnsActionResult.Error;
    }

    private enum DnsActionResult
    {
        Success,
        Skipped,
        Error
    }
}
