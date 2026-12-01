DhDnsSync is a .NET worker service that ensures the DNS for your dreamhost domain is configured exactly how you want it.

Modify the appsettings.json with the details for your domain. See example.appsettings.json as a template

## DreamHost API key

DhDnsSync uses the [DreamHost v1 API](https://developers.dreamhost.com/). Keys from the legacy DreamHost API do not work with it.
Create a new key in the [DreamHost Panel](https://panel.dreamhost.com/?tree=api.dashboard) with these permissions:

- `dns:read`
- `dns:write`

## Records

Each record has a `Type` (`A`, `CNAME`, `TXT`, `SRV` or `MX`), a `Name` relative to the zone (`@` for the zone itself), a `Value` and an `UpdateMode`:

- `EnsureExists` creates the record with `Value` if no record with that name and type exists.
- `PublicIp` (A records only) creates the record, or updates it to the machine's current public IPv4 address.

SRV records use a name of `_service._protocol` (optionally followed by `.subdomain`) and a value of `priority weight port target`, for example `Name: _sip._tcp`, `Value: 10 5 5060 sip.example.com`.

TXT values are sent as-is; surrounding quotes are optional.

**MX records are check-only for now.** The DreamHost v1 API can list MX records but cannot create or change them yet.
DhDnsSync logs a warning when a configured MX record is missing; add it in the DreamHost Panel.

A docker image can be obtained from [DockerHub](https://hub.docker.com/r/aridtag/dhdnssync)

If using Docker then you can pass configuration via environment variables, or map appsettings.json as a volume to /app/appsettings.json

Example docker environment variables
```
DreamHostConfig__UpdateIntervalMinutes=60
DreamHostConfig__ApiKey=<ApiKey>

DreamHostConfig__Zones__0__Name=example1.com
DreamHostConfig__Zones__0__DnsRecords__0__UpdateMode=PublicIp
DreamHostConfig__Zones__0__DnsRecords__0__Type=A
DreamHostConfig__Zones__0__DnsRecords__0__Name=@

DreamHostConfig__Zones__0__DnsRecords__1__UpdateMode=EnsureExists
DreamHostConfig__Zones__0__DnsRecords__1__Type=MX
DreamHostConfig__Zones__0__DnsRecords__1__Name=@
DreamHostConfig__Zones__0__DnsRecords__1__Value=0 example1-com.mail.protection.outlook.com

DreamHostConfig__Zones__1__Name=example2.com
DreamHostConfig__Zones__1__DnsRecords__0__UpdateMode=PublicIp
DreamHostConfig__Zones__1__DnsRecords__0__Type=A
DreamHostConfig__Zones__1__DnsRecords__0__Name=@

DreamHostConfig__Zones__1__DnsRecords__1__UpdateMode=EnsureExists
DreamHostConfig__Zones__1__DnsRecords__1__Type=MX
DreamHostConfig__Zones__1__DnsRecords__1__Name=@
DreamHostConfig__Zones__1__DnsRecords__1__Value=0 example2-com.mail.protection.outlook.com
```