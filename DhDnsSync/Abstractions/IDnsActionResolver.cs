using System;
using System.Collections.Generic;
using System.Linq;

namespace DhDnsSync.Abstractions;

public interface IDnsActionResolver
{
    DnsAction DetermineAction(DnsRecordType recordType, string name, string desiredValue, IEnumerable<IDnsRecord> existingRecords);
}

internal sealed class DnsActionResolver : IDnsActionResolver
{
    public DnsAction DetermineAction(DnsRecordType recordType, string name, string desiredValue, IEnumerable<IDnsRecord> existingRecords)
    {
        var matchingRecord = existingRecords.FirstOrDefault(r => r.Type == recordType && string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase));
        if (matchingRecord is null)
        {
            return DnsAction.Add;
        }

        if (!string.Equals(matchingRecord.Value, desiredValue, StringComparison.OrdinalIgnoreCase))
        {
            return DnsAction.Update;
        }

        return DnsAction.None;
    }
}

public enum DnsAction
{
    None,
    Add,
    Update
}