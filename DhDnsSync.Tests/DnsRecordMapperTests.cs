using System.Text.Json;
using DhDnsSync.Abstractions;
using DhDnsSync.Services;

namespace DhDnsSync.Tests;

public class DnsRecordMapperTests
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private static readonly DnsZone Zone = new() { Name = "example.com" };

    private static DnsRecord Configured(DnsRecordType type, string name, string value = "") =>
        new() { Type = type, Name = name, Value = value, UpdateMode = RecordUpdateMode.EnsureExists };

    private static string Json(DnsRecordInput input) => JsonSerializer.Serialize(input, WebJson);

    [Fact]
    public void BuildInput_A_UsesIpField()
    {
        var input = DnsRecordMapper.BuildInput(Configured(DnsRecordType.A, "@"), "192.0.2.10");

        Assert.Equal("""{"name":"@","type":"A","fields":{"ip":"192.0.2.10"}}""", Json(input));
    }

    [Theory]
    [InlineData("v=spf1 include:example.com ~all")]
    [InlineData("\"v=spf1 include:example.com ~all\"")]
    public void BuildInput_Txt_SendsContentWithoutSurroundingQuotes(string value)
    {
        var input = DnsRecordMapper.BuildInput(Configured(DnsRecordType.TXT, "@", value), value);

        Assert.Equal("""{"name":"@","type":"TXT","fields":{"content":"v=spf1 include:example.com ~all"}}""", Json(input));
    }

    [Fact]
    public void BuildInput_Cname_UsesContentField()
    {
        var input = DnsRecordMapper.BuildInput(Configured(DnsRecordType.CNAME, "www", "target.example.com."), "target.example.com.");

        Assert.Equal("""{"name":"www","type":"CNAME","fields":{"content":"target.example.com."}}""", Json(input));
    }

    [Fact]
    public void BuildInput_Srv_OmitsNameAndSplitsFields()
    {
        var input = DnsRecordMapper.BuildInput(Configured(DnsRecordType.SRV, "_sip._tcp", "10 5 5060 sip.example.com"), "10 5 5060 sip.example.com");

        Assert.Equal(
            """{"type":"SRV","fields":{"priority":10,"weight":5,"port":5060,"content":"sip.example.com","symbolicName":"sip","protocol":"tcp"}}""",
            Json(input));
    }

    [Fact]
    public void BuildInput_SrvWithSub_IncludesSub()
    {
        var input = DnsRecordMapper.BuildInput(Configured(DnsRecordType.SRV, "_SIP._TCP.voice", "0 0 443 sip.example.com"), "0 0 443 sip.example.com");

        Assert.Equal(
            """{"type":"SRV","fields":{"priority":0,"weight":0,"port":443,"content":"sip.example.com","symbolicName":"sip","protocol":"tcp","sub":"voice"}}""",
            Json(input));
    }

    [Fact]
    public void BuildInput_Mx_IsNotSupported()
    {
        Assert.Throws<NotSupportedException>(() => DnsRecordMapper.BuildInput(Configured(DnsRecordType.MX, "@", "0 mail.example.com"), "0 mail.example.com"));
    }

    [Theory]
    [InlineData("sip._tcp", "10 5 5060 sip.example.com")]
    [InlineData("_sip", "10 5 5060 sip.example.com")]
    [InlineData("_._tcp", "10 5 5060 sip.example.com")]
    [InlineData("_sip._tcp", "10 5 sip.example.com")]
    [InlineData("_sip._tcp", "10 5 70000 sip.example.com")]
    [InlineData("_sip._tcp", "10 -5 5060 sip.example.com")]
    [InlineData("_sip._tcp", "")]
    public void TryParseSrv_RejectsMalformedInput(string name, string value)
    {
        Assert.False(DnsRecordMapper.TryParseSrv(name, value, out var srv, out var error));
        Assert.Null(srv);
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Fact]
    public void TryParseSrv_ParsesMultiLabelSub()
    {
        Assert.True(DnsRecordMapper.TryParseSrv("_xmpp._udp.a.b", " 1  2 3 host.example.com ", out var srv, out _));
        Assert.Equal(new SrvRecord("xmpp", "udp", "a.b", 1, 2, 3, "host.example.com"), srv);
    }

    [Theory]
    [InlineData("@", "@", "example.com")]
    [InlineData("www", "www", "www.example.com")]
    [InlineData("WWW", "www", "www.example.com")]
    [InlineData("_sip._tcp", "_sip._tcp", "_sip._tcp.example.com")]
    public void Matches_SameNameAndType(string configuredName, string apiName, string apiDomain)
    {
        var existing = new DreamHostDnsRecord { Name = apiName, Domain = apiDomain, Type = "A", Value = "192.0.2.10" };

        Assert.True(DnsRecordMapper.Matches(Zone, Configured(DnsRecordType.A, configuredName), existing));
    }

    [Fact]
    public void Matches_FallsBackToRelativeNameWhenDomainMissing()
    {
        var existing = new DreamHostDnsRecord { Name = "@", Domain = "", Type = "A", Value = "192.0.2.10" };

        Assert.True(DnsRecordMapper.Matches(Zone, Configured(DnsRecordType.A, "@"), existing));
    }

    [Fact]
    public void Matches_RejectsDifferentType()
    {
        var existing = new DreamHostDnsRecord { Name = "@", Domain = "example.com", Type = "AAAA", Value = "2001:db8::1" };

        Assert.False(DnsRecordMapper.Matches(Zone, Configured(DnsRecordType.A, "@"), existing));
    }

    [Fact]
    public void Matches_RejectsDifferentName()
    {
        var existing = new DreamHostDnsRecord { Name = "www", Domain = "www.example.com", Type = "A", Value = "192.0.2.10" };

        Assert.False(DnsRecordMapper.Matches(Zone, Configured(DnsRecordType.A, "@"), existing));
    }
}
