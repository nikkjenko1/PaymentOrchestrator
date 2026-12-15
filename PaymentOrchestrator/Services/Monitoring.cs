using PaymentOrchestrator.Contracts;
using System.Text.Json;

namespace PaymentOrchestrator.Services;

public static class Monitoring
{
    public const string Client = "Prometheus";

    // Prometheus sends the zero time of Go for a target that it has not scraped yet.
    private static readonly DateTimeOffset NotScrapedYet = DateTimeOffset.MinValue;

    // With these options, a missing or null field throws a JsonException, and not a NullReferenceException later.
    // They do not check a null generic field or the items of a list. GetAsync checks the generic Data itself.
    private static readonly JsonSerializerOptions StrictJson = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    private sealed record Answer<T>(T Data);
    private sealed record TargetLabels(string Job, string Instance);
    private sealed record TargetsData(List<Target> ActiveTargets);
    private sealed record Target(TargetLabels Labels, string Health, string LastError, DateTimeOffset LastScrape);
    private sealed record AlertLabels(string Alertname, string? Severity = null);
    private sealed record AlertAnnotations(string? Summary = null);
    private sealed record AlertsData(List<Alert> Alerts);
    private sealed record Alert(AlertLabels Labels, AlertAnnotations Annotations, string State, DateTimeOffset ActiveAt);
    private sealed record QueryData(List<Sample> Result);
    private sealed record Sample(TargetLabels Metric, JsonElement[] Value);

    public static async Task<MonitoringResponse> ReadAsync(HttpClient client, CancellationToken cancellationToken)
    {
        if (client.BaseAddress is null)
        {
            return NotAvailable("Prometheus is not configured. It runs only on the VM.");
        }

        try
        {
            TargetsData targets = await GetAsync<TargetsData>(client, "api/v1/targets?state=active", cancellationToken);
            AlertsData alerts = await GetAsync<AlertsData>(client, "api/v1/alerts", cancellationToken);
            QueryData probes = await GetAsync<QueryData>(client, "api/v1/query?query=probe_success", cancellationToken);
            return new MonitoringResponse(true, null, Targets(targets, probes), Alerts(alerts), DateTimeOffset.UtcNow);
        }
        catch (Exception exception) when ((OutboundHttp.IsNetworkFailure(exception) || exception is JsonException)
                                          && !cancellationToken.IsCancellationRequested)
        {
            return NotAvailable(exception.Message);
        }
    }

    private static async Task<T> GetAsync<T>(HttpClient client, string path, CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await client.GetAsync(path, cancellationToken);
        response.EnsureSuccessStatusCode();
        Answer<T>? answer = await response.Content.ReadFromJsonAsync<Answer<T>>(StrictJson, cancellationToken);
        return answer is { Data: { } data } ? data : throw new JsonException($"Prometheus answered {path} without data.");
    }

    private static List<ScrapeTargetResponse> Targets(TargetsData targets, QueryData probes)
    {
        // A blackbox target is up when the exporter answers, also when its probe fails.
        Dictionary<TargetLabels, bool> probeSuccess = probes.Result.ToDictionary(
            sample => sample.Metric,
            sample => sample.Value[1].GetString() == "1");

        return [.. targets.ActiveTargets
            .Select(target => new ScrapeTargetResponse(
                target.Labels.Job,
                target.Labels.Instance,
                target.Health,
                probeSuccess.TryGetValue(target.Labels, out bool success) ? success : null,
                string.IsNullOrEmpty(target.LastError) ? null : target.LastError,
                target.LastScrape == NotScrapedYet ? null : target.LastScrape))
            .OrderBy(target => target.Job, StringComparer.Ordinal)
            .ThenBy(target => target.Instance, StringComparer.Ordinal)];
    }

    private static List<AlertResponse> Alerts(AlertsData alerts)
    {
        return [.. alerts.Alerts
            .OrderBy(alert => alert.State == "firing" ? 0 : 1)
            .Select(alert => new AlertResponse(
                alert.Labels.Alertname,
                alert.Labels.Severity,
                alert.State,
                alert.Annotations.Summary,
                alert.ActiveAt))];
    }

    private static MonitoringResponse NotAvailable(string error)
    {
        return new MonitoringResponse(false, error, [], [], DateTimeOffset.UtcNow);
    }
}
