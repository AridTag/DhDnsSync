using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DhDnsSync.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DhDnsSync.Services;

/// <summary>
/// DreamHost v1 API client. See https://developers.dreamhost.com/spec/external.
/// </summary>
internal sealed class DreamHostApiClient : IDreamHostApiClient
{
    public static readonly Uri DefaultBaseAddress = new("https://api.dreamhost.com/");

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _HttpClient;
    private readonly IOptions<DreamHostConfig> _Config;
    private readonly ILogger<DreamHostApiClient> _Logger;

    public DreamHostApiClient(HttpClient httpClient, IOptions<DreamHostConfig> config, ILogger<DreamHostApiClient> logger)
    {
        _HttpClient = httpClient;
        _HttpClient.BaseAddress ??= DefaultBaseAddress;
        _Config = config;
        _Logger = logger;
    }

    /// <summary>Delay before the first task status check. Doubles after each check, up to <see cref="TaskPollMaxDelay"/>.</summary>
    internal TimeSpan TaskPollInitialDelay { get; set; } = TimeSpan.FromSeconds(2);

    internal TimeSpan TaskPollMaxDelay { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>How long to wait for a write task to finish before giving up.</summary>
    internal TimeSpan TaskPollTimeout { get; set; } = TimeSpan.FromSeconds(60);

    public async Task<List<DreamHostDnsRecord>?> GetDnsRecordsAsync(string domain, CancellationToken cancellationToken = default)
    {
        try
        {
            using var request = CreateRequest(HttpMethod.Get, DnsPath(domain));
            using var response = await _HttpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                await LogErrorResponseAsync(response, $"list DNS records for {domain}", cancellationToken).ConfigureAwait(false);
                return null;
            }

            var list = await response.Content.ReadFromJsonAsync<DnsRecordList>(JsonOptions, cancellationToken).ConfigureAwait(false);
            return list?.Data ?? [];
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _Logger.LogError(ex, "Failed to list DNS records for {Domain}", domain);
            return null;
        }
    }

    public Task<bool> CreateDnsRecordAsync(string domain, DnsRecordInput record, CancellationToken cancellationToken = default)
    {
        var body = new { records = new[] { record } };
        return SendWriteAsync(HttpMethod.Post, domain, body, $"create {record.Type} record {record.Name ?? "(srv)"} in {domain}", cancellationToken);
    }

    public Task<bool> UpdateDnsRecordAsync(string domain, DnsRecordCriteria current, DnsRecordInput updated, CancellationToken cancellationToken = default)
    {
        var body = new { currentRecord = current, newRecord = updated };
        return SendWriteAsync(HttpMethod.Put, domain, body, $"update {current.Type} record {current.Name} in {domain}", cancellationToken);
    }

    private async Task<bool> SendWriteAsync(HttpMethod method, string domain, object body, string description, CancellationToken cancellationToken)
    {
        try
        {
            using var request = CreateRequest(method, DnsPath(domain));
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
            request.Content = JsonContent.Create(body, options: JsonOptions);

            using var response = await _HttpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                await LogErrorResponseAsync(response, description, cancellationToken).ConfigureAwait(false);
                return false;
            }

            var task = await response.Content.ReadFromJsonAsync<ApiTask>(JsonOptions, cancellationToken).ConfigureAwait(false);
            if (task is null || string.IsNullOrEmpty(task.TaskId))
            {
                _Logger.LogError("Failed to {Action}: the response did not include a task", description);
                return false;
            }

            return await WaitForTaskAsync(task, description, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _Logger.LogError(ex, "Failed to {Action}", description);
            return false;
        }
    }

    private async Task<bool> WaitForTaskAsync(ApiTask task, string description, CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow + TaskPollTimeout;
        var delay = TaskPollInitialDelay;

        while (!IsTerminal(task.Status))
        {
            if (DateTimeOffset.UtcNow >= deadline)
            {
                _Logger.LogWarning("Gave up waiting to {Action}: task {TaskId} is still {Status}", description, task.TaskId, task.Status);
                return false;
            }

            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, TaskPollMaxDelay.Ticks));

            using var request = CreateRequest(HttpMethod.Get, $"v1/tasks/{Uri.EscapeDataString(task.TaskId!)}");
            using var response = await _HttpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                await LogErrorResponseAsync(response, $"check task {task.TaskId}", cancellationToken).ConfigureAwait(false);
                return false;
            }

            task = await response.Content.ReadFromJsonAsync<ApiTask>(JsonOptions, cancellationToken).ConfigureAwait(false) ?? task;
        }

        if (task.Status == "success")
        {
            _Logger.LogInformation("Done: {Action} (task {TaskId})", description, task.TaskId);
            return true;
        }

        _Logger.LogError("Failed to {Action}: task {TaskId} finished with status {Status}", description, task.TaskId, task.Status);
        return false;
    }

    private static bool IsTerminal(string? status) => status is "success" or "failure" or "died" or "killed" or "canceled";

    private HttpRequestMessage CreateRequest(HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _Config.Value.ApiKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return request;
    }

    private static string DnsPath(string domain) => $"v1/dns/{Uri.EscapeDataString(domain)}";

    private async Task LogErrorResponseAsync(HttpResponseMessage response, string description, CancellationToken cancellationToken)
    {
        ApiError? error = null;
        try
        {
            error = await response.Content.ReadFromJsonAsync<ApiError>(JsonOptions, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            // Not a JSON error body; log the status code alone.
        }

        var status = (int)response.StatusCode;
        var code = error?.Code ?? response.ReasonPhrase;
        var message = error?.Message ?? "";
        var correlationId = error?.CorrelationId
            ?? (response.Headers.TryGetValues("Correlation-ID", out var values) ? string.Join(",", values) : "none");

        var hint = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => "Check the API key. Legacy DreamHost API keys do not work with the v1 API.",
            HttpStatusCode.Forbidden when error?.RequiredPermissions is { Count: > 0 } permissions =>
                $"The API key needs these permissions: {string.Join(", ", permissions)}.",
            HttpStatusCode.TooManyRequests =>
                $"Rate limit exceeded; retry after {response.Headers.RetryAfter?.Delta?.ToString() ?? "an unknown delay"}.",
            _ => FormatDetails(error?.Details)
        };

        _Logger.LogError("Failed to {Action}: {Status} {Code} {Message} {Hint} (correlation id {CorrelationId})",
            description, status, code, message, hint, correlationId);
    }

    private static string FormatDetails(List<ApiErrorDetail>? details) =>
        details is null or { Count: 0 } ? "" : string.Join("; ", details.ConvertAll(d => $"{d.Field}: {d.Code} {d.Message}".Trim()));

    private sealed class DnsRecordList
    {
        public List<DreamHostDnsRecord>? Data { get; set; }
    }

    private sealed class ApiTask
    {
        public string? TaskId { get; set; }
        public string? Status { get; set; }
    }

    private sealed class ApiError
    {
        public string? Code { get; set; }
        public string? Message { get; set; }
        public string? CorrelationId { get; set; }
        public List<ApiErrorDetail>? Details { get; set; }
        public List<string>? RequiredPermissions { get; set; }
    }

    private sealed class ApiErrorDetail
    {
        public string? Field { get; set; }
        public string? Code { get; set; }
        public string? Message { get; set; }
    }
}
