using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DhDnsSync.Abstractions;
using DhDnsSync.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DhDnsSync.Tests;

public class DreamHostApiClientTests
{
    private const string ApiKey = "test-api-key";

    private readonly StubHandler _Handler = new();
    private readonly ListLogger<DreamHostApiClient> _Logger = new();
    private readonly DreamHostApiClient _Client;

    public DreamHostApiClientTests()
    {
        _Client = new DreamHostApiClient(new HttpClient(_Handler), Options.Create(new DreamHostConfig { ApiKey = ApiKey }), _Logger)
        {
            TaskPollInitialDelay = TimeSpan.Zero,
            TaskPollMaxDelay = TimeSpan.Zero,
            TaskPollTimeout = TimeSpan.FromSeconds(5)
        };
    }

    private static DnsRecordInput ARecord(string ip) => new() { Name = "@", Type = "A", Fields = new JsonObject { ["ip"] = ip } };

    private static string Task(string status) =>
        $$"""{"status":"{{status}}","taskId":"928144","createdAt":"2026-09-28T10:15:24.000Z","completedAt":null}""";

    [Fact]
    public async Task GetDnsRecords_SendsBearerTokenAndParsesRecords()
    {
        _Handler.Enqueue(HttpStatusCode.OK, """
            {"data":[{"name":"www","domain":"www.example.com","type":"A","value":"192.0.2.10","fields":{"ip":"192.0.2.10"},"isProtected":false,"managedBy":null},
                     {"name":"@","domain":"example.com","type":"MX","value":"10 mail.example.com","fields":{"priority":10,"content":"mail.example.com"},"isProtected":true,"managedBy":"email"}]}
            """);

        var records = await _Client.GetDnsRecordsAsync("example.com");

        var request = Assert.Single(_Handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("https://api.dreamhost.com/v1/dns/example.com", request.Uri.ToString());
        Assert.Equal($"Bearer {ApiKey}", request.Authorization);

        Assert.NotNull(records);
        Assert.Equal(2, records.Count);
        Assert.Equal(("www", "www.example.com", "A", "192.0.2.10", false), (records[0].Name, records[0].Domain, records[0].Type, records[0].Value, records[0].IsProtected));
        Assert.Equal(("MX", true, "email"), (records[1].Type, records[1].IsProtected, records[1].ManagedBy));
    }

    [Fact]
    public async Task GetDnsRecords_ReturnsNullOnError()
    {
        _Handler.Enqueue(HttpStatusCode.Unauthorized, """{"code":"unauthorized","message":"Invalid API key.","correlationId":"550e8400-e29b-41d4-a716-446655440000"}""");

        Assert.Null(await _Client.GetDnsRecordsAsync("example.com"));
        Assert.Contains(_Logger.Messages, m => m.Contains("Legacy DreamHost API keys"));
    }

    [Fact]
    public async Task CreateDnsRecord_PostsRecordAndWaitsForTaskSuccess()
    {
        _Handler.Enqueue(HttpStatusCode.Accepted, Task("scheduled"));
        _Handler.Enqueue(HttpStatusCode.OK, Task("scheduled"));
        _Handler.Enqueue(HttpStatusCode.OK, Task("success"));

        Assert.True(await _Client.CreateDnsRecordAsync("example.com", ARecord("192.0.2.10")));

        Assert.Equal(3, _Handler.Requests.Count);
        var post = _Handler.Requests[0];
        Assert.Equal(HttpMethod.Post, post.Method);
        Assert.Equal("https://api.dreamhost.com/v1/dns/example.com", post.Uri.ToString());
        Assert.True(Guid.TryParse(post.IdempotencyKey, out _));
        AssertJson("""{"records":[{"name":"@","type":"A","fields":{"ip":"192.0.2.10"}}]}""", post.Body);

        Assert.All(_Handler.Requests.Skip(1), r => Assert.Equal("https://api.dreamhost.com/v1/tasks/928144", r.Uri.ToString()));
    }

    [Fact]
    public async Task CreateDnsRecord_ReturnsFalseWhenTaskFails()
    {
        _Handler.Enqueue(HttpStatusCode.Accepted, Task("scheduled"));
        _Handler.Enqueue(HttpStatusCode.OK, Task("failure"));

        Assert.False(await _Client.CreateDnsRecordAsync("example.com", ARecord("192.0.2.10")));
        Assert.Contains(_Logger.Messages, m => m.Contains("failure"));
    }

    [Fact]
    public async Task CreateDnsRecord_ReturnsFalseWhenTaskNeverFinishes()
    {
        _Client.TaskPollTimeout = TimeSpan.Zero;
        _Handler.Enqueue(HttpStatusCode.Accepted, Task("scheduled"));

        Assert.False(await _Client.CreateDnsRecordAsync("example.com", ARecord("192.0.2.10")));
        Assert.Single(_Handler.Requests);
    }

    [Fact]
    public async Task CreateDnsRecord_LogsMissingPermissions()
    {
        _Handler.Enqueue(HttpStatusCode.Forbidden, """
            {"code":"forbidden","message":"You do not have permission to perform this operation.","requiredPermissions":["dns:write"],"correlationId":"550e8400-e29b-41d4-a716-446655440000"}
            """);

        Assert.False(await _Client.CreateDnsRecordAsync("example.com", ARecord("192.0.2.10")));
        Assert.Contains(_Logger.Messages, m => m.Contains("dns:write") && m.Contains("550e8400-e29b-41d4-a716-446655440000"));
    }

    [Fact]
    public async Task UpdateDnsRecord_PutsCurrentAndNewRecord()
    {
        _Handler.Enqueue(HttpStatusCode.Accepted, Task("success"));

        var current = new DnsRecordCriteria { Name = "@", Type = "A", Value = "192.0.2.10" };
        Assert.True(await _Client.UpdateDnsRecordAsync("example.com", current, ARecord("192.0.2.20")));

        var put = Assert.Single(_Handler.Requests);
        Assert.Equal(HttpMethod.Put, put.Method);
        AssertJson(
            """{"currentRecord":{"name":"@","type":"A","value":"192.0.2.10"},"newRecord":{"name":"@","type":"A","fields":{"ip":"192.0.2.20"}}}""",
            put.Body);
    }

    private static void AssertJson(string expected, string? actual)
    {
        Assert.NotNull(actual);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(actual)), $"Expected {expected} but got {actual}");
    }

    private sealed record RecordedRequest(HttpMethod Method, Uri Uri, string? Authorization, string? IdempotencyKey, string? Body);

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Queue<(HttpStatusCode Status, string Body)> _Responses = new();

        public List<RecordedRequest> Requests { get; } = [];

        public void Enqueue(HttpStatusCode status, string body) => _Responses.Enqueue((status, body));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(new RecordedRequest(
                request.Method,
                request.RequestUri!,
                request.Headers.Authorization?.ToString(),
                request.Headers.TryGetValues("Idempotency-Key", out var keys) ? keys.Single() : null,
                request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken)));

            if (!_Responses.TryDequeue(out var response))
            {
                throw new InvalidOperationException($"Unexpected request {request.Method} {request.RequestUri}");
            }

            return new HttpResponseMessage(response.Status)
            {
                Content = new StringContent(response.Body, Encoding.UTF8, "application/json")
            };
        }
    }

    private sealed class ListLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }
}
