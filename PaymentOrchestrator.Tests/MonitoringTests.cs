using PaymentOrchestrator.Contracts;
using PaymentOrchestrator.Services;
using System.Net;
using System.Text;

namespace PaymentOrchestrator.Tests;

public sealed class MonitoringTests
{
    private static readonly Uri PrometheusUrl = new("http://127.0.0.1:9090/prometheus/");

    private const string TargetsJson = """
        {
          "status": "success",
          "data": {
            "activeTargets": [
              {
                "labels": { "instance": "127.0.0.1:9100", "job": "node" },
                "scrapePool": "node",
                "scrapeUrl": "http://127.0.0.1:9100/metrics",
                "lastError": "Get \"http://127.0.0.1:9100/metrics\": dial tcp 127.0.0.1:9100: connect: connection refused",
                "lastScrape": "2017-01-17T15:07:44.723715405+01:00",
                "lastScrapeDuration": 0.050688943,
                "health": "down",
                "scrapeInterval": "15s",
                "scrapeTimeout": "10s"
              },
              {
                "labels": { "instance": "https://127.0.0.1/login", "job": "blackbox", "module": "https_2xx" },
                "scrapePool": "blackbox",
                "scrapeUrl": "http://127.0.0.1:9115/probe?module=https_2xx&target=https%3A%2F%2F127.0.0.1%2Flogin",
                "lastError": "",
                "lastScrape": "2017-01-17T15:07:40Z",
                "lastScrapeDuration": 0.01,
                "health": "up",
                "scrapeInterval": "15s",
                "scrapeTimeout": "10s"
              },
              {
                "labels": { "instance": "127.0.0.1:9090", "job": "prometheus" },
                "scrapePool": "prometheus",
                "scrapeUrl": "http://127.0.0.1:9090/prometheus/metrics",
                "lastError": "",
                "lastScrape": "2017-01-17T15:07:41Z",
                "lastScrapeDuration": 0.01,
                "health": "up",
                "scrapeInterval": "15s",
                "scrapeTimeout": "10s"
              },
              {
                "labels": { "instance": "http://127.0.0.1:5000/ready", "job": "blackbox", "module": "http_2xx" },
                "scrapePool": "blackbox",
                "scrapeUrl": "http://127.0.0.1:9115/probe?module=http_2xx&target=http%3A%2F%2F127.0.0.1%3A5000%2Fready",
                "lastError": "",
                "lastScrape": "2017-01-17T15:07:42Z",
                "lastScrapeDuration": 0.01,
                "health": "up",
                "scrapeInterval": "15s",
                "scrapeTimeout": "10s"
              }
            ],
            "droppedTargets": []
          }
        }
        """;

    private const string ProbesJson = """
        {
          "status": "success",
          "data": {
            "resultType": "vector",
            "result": [
              {
                "metric": { "__name__": "probe_success", "instance": "http://127.0.0.1:5000/ready", "job": "blackbox", "module": "http_2xx" },
                "value": [ 1484662064.781, "0" ]
              },
              {
                "metric": { "__name__": "probe_success", "instance": "https://127.0.0.1/login", "job": "blackbox", "module": "https_2xx" },
                "value": [ 1484662064.781, "1" ]
              }
            ]
          }
        }
        """;

    private const string AlertsJson = """
        {
          "status": "success",
          "data": {
            "alerts": [
              {
                "labels": { "alertname": "AppNotReady", "instance": "http://127.0.0.1:5000/ready", "job": "blackbox", "severity": "critical" },
                "annotations": { "summary": "The probe of http://127.0.0.1:5000/ready fails.", "runbook": "README.md#alerts" },
                "state": "pending",
                "activeAt": "2018-07-04T20:27:12.60602144+02:00",
                "value": "0e+00"
              },
              {
                "labels": { "alertname": "TargetDown", "instance": "127.0.0.1:9100", "job": "node", "severity": "critical" },
                "annotations": { "summary": "Prometheus cannot scrape 127.0.0.1:9100 (job node).", "runbook": "README.md#alerts" },
                "state": "firing",
                "activeAt": "2018-07-04T20:20:00Z",
                "value": "0e+00"
              }
            ]
          }
        }
        """;

    private sealed class FakePrometheus(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<string> RequestedUrls { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestedUrls.Add($"{request.Method} {request.RequestUri!.AbsoluteUri}");
            return Task.FromResult(answer(request));
        }
    }

    private static HttpResponseMessage Json(string json)
    {
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }

    private static HttpResponseMessage HealthyAnswer(HttpRequestMessage request)
    {
        return request.RequestUri!.AbsolutePath switch
        {
            "/prometheus/api/v1/targets" => Json(TargetsJson),
            "/prometheus/api/v1/alerts" => Json(AlertsJson),
            "/prometheus/api/v1/query" => Json(ProbesJson),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound)
        };
    }

    private static FakePrometheus HealthyPrometheus()
    {
        return new FakePrometheus(HealthyAnswer);
    }

    private static Task<MonitoringResponse> ReadAsync(FakePrometheus prometheus, CancellationToken cancellationToken = default)
    {
        return Monitoring.ReadAsync(new HttpClient(prometheus) { BaseAddress = PrometheusUrl }, cancellationToken);
    }

    [Fact]
    public async Task Without_a_Prometheus_address_monitoring_is_not_available_and_no_request_is_sent()
    {
        FakePrometheus prometheus = HealthyPrometheus();

        MonitoringResponse result = await Monitoring.ReadAsync(new HttpClient(prometheus), CancellationToken.None);

        Assert.False(result.Available);
        Assert.NotNull(result.Error);
        Assert.Empty(result.Targets);
        Assert.Empty(result.Alerts);
        Assert.Empty(prometheus.RequestedUrls);
    }

    [Fact]
    public async Task The_read_asks_Prometheus_for_the_active_targets_the_alerts_and_the_probe_results_only()
    {
        FakePrometheus prometheus = HealthyPrometheus();

        await ReadAsync(prometheus);

        Assert.Equal(
            [
                "GET http://127.0.0.1:9090/prometheus/api/v1/alerts",
                "GET http://127.0.0.1:9090/prometheus/api/v1/query?query=probe_success",
                "GET http://127.0.0.1:9090/prometheus/api/v1/targets?state=active"
            ],
            prometheus.RequestedUrls.Order());
    }

    [Fact]
    public async Task Each_target_shows_its_job_instance_health_last_error_and_last_scrape_in_the_order_of_job_and_instance()
    {
        MonitoringResponse result = await ReadAsync(HealthyPrometheus());

        Assert.True(result.Available);
        Assert.Null(result.Error);
        Assert.Equal(
            [
                ("blackbox", "http://127.0.0.1:5000/ready"),
                ("blackbox", "https://127.0.0.1/login"),
                ("node", "127.0.0.1:9100"),
                ("prometheus", "127.0.0.1:9090")
            ],
            result.Targets.Select(t => (t.Job, t.Instance)));

        ScrapeTargetResponse node = result.Targets.Single(t => t.Job == "node");
        Assert.Equal("down", node.Health);
        Assert.Equal("Get \"http://127.0.0.1:9100/metrics\": dial tcp 127.0.0.1:9100: connect: connection refused", node.LastError);
        Assert.Equal(new DateTimeOffset(2017, 1, 17, 15, 7, 44, TimeSpan.FromHours(1)).AddTicks(7_237_154), node.LastScrape);

        ScrapeTargetResponse prometheusTarget = result.Targets.Single(t => t.Job == "prometheus");
        Assert.Equal("up", prometheusTarget.Health);
        Assert.Null(prometheusTarget.LastError);
    }

    [Fact]
    public async Task A_target_that_Prometheus_has_not_scraped_yet_shows_no_last_scrape()
    {
        const string notScrapedYet = """
            {
              "status": "success",
              "data": {
                "activeTargets": [
                  {
                    "labels": { "instance": "127.0.0.1:9100", "job": "node" },
                    "lastError": "",
                    "lastScrape": "0001-01-01T00:00:00Z",
                    "health": "unknown"
                  }
                ]
              }
            }
            """;

        MonitoringResponse result = await ReadAsync(new FakePrometheus(request => request.RequestUri!.AbsolutePath == "/prometheus/api/v1/targets"
            ? Json(notScrapedYet)
            : HealthyAnswer(request)));

        ScrapeTargetResponse node = Assert.Single(result.Targets);
        Assert.Equal("unknown", node.Health);
        Assert.Null(node.LastScrape);
    }

    [Fact]
    public async Task A_blackbox_target_shows_the_result_of_its_probe_and_another_target_shows_none()
    {
        MonitoringResponse result = await ReadAsync(HealthyPrometheus());

        Assert.False(result.Targets.Single(t => t.Instance == "http://127.0.0.1:5000/ready").ProbeSuccess);
        Assert.True(result.Targets.Single(t => t.Instance == "https://127.0.0.1/login").ProbeSuccess);
        Assert.Null(result.Targets.Single(t => t.Job == "node").ProbeSuccess);
        Assert.Null(result.Targets.Single(t => t.Job == "prometheus").ProbeSuccess);
    }

    [Fact]
    public async Task Firing_alerts_come_before_pending_alerts_with_the_name_severity_summary_and_start()
    {
        MonitoringResponse result = await ReadAsync(HealthyPrometheus());

        Assert.Equal(
            [("TargetDown", "firing"), ("AppNotReady", "pending")],
            result.Alerts.Select(a => (a.Name, a.State)));

        AlertResponse targetDown = result.Alerts[0];
        Assert.Equal("critical", targetDown.Severity);
        Assert.Equal("Prometheus cannot scrape 127.0.0.1:9100 (job node).", targetDown.Summary);
        Assert.Equal(new DateTimeOffset(2018, 7, 4, 20, 20, 0, TimeSpan.Zero), targetDown.ActiveAt);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task An_error_status_means_monitoring_is_not_available_and_names_the_status(HttpStatusCode status)
    {
        MonitoringResponse result = await ReadAsync(new FakePrometheus(_ => new HttpResponseMessage(status)));

        Assert.False(result.Available);
        Assert.Contains(((int)status).ToString(), result.Error);
        Assert.Empty(result.Targets);
        Assert.Empty(result.Alerts);
    }

    [Fact]
    public async Task A_network_failure_means_monitoring_is_not_available_and_gives_the_error()
    {
        MonitoringResponse result = await ReadAsync(new FakePrometheus(_ => throw new HttpRequestException("Connection refused (127.0.0.1:9090)")));

        Assert.False(result.Available);
        Assert.Equal("Connection refused (127.0.0.1:9090)", result.Error);
        Assert.Empty(result.Targets);
    }

    [Fact]
    public async Task A_timeout_means_monitoring_is_not_available_and_gives_an_error()
    {
        MonitoringResponse result = await ReadAsync(new FakePrometheus(_ => throw new TaskCanceledException("The request timed out.")));

        Assert.False(result.Available);
        Assert.NotNull(result.Error);
    }

    [Fact]
    public async Task An_answer_that_is_not_JSON_means_monitoring_is_not_available()
    {
        MonitoringResponse result = await ReadAsync(new FakePrometheus(_ =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>login</html>", Encoding.UTF8, "text/html") }));

        Assert.False(result.Available);
        Assert.NotNull(result.Error);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{ "status": "success", "data": {} }""")]
    [InlineData("""{ "status": "success", "data": { "activeTargets": [ { "labels": { "job": "node", "instance": "127.0.0.1:9100" } } ] } }""")]
    public async Task A_JSON_answer_of_another_shape_means_monitoring_is_not_available(string json)
    {
        MonitoringResponse result = await ReadAsync(new FakePrometheus(_ => Json(json)));

        Assert.False(result.Available);
        Assert.NotNull(result.Error);
        Assert.Empty(result.Targets);
        Assert.Empty(result.Alerts);
    }

    [Theory]
    [InlineData("/prometheus/api/v1/targets",
        """{ "status": "success", "data": { "activeTargets": [ { "labels": { "job": "node" }, "lastError": "", "lastScrape": "2017-01-17T15:07:41Z", "health": "up" } ] } }""")]
    [InlineData("/prometheus/api/v1/targets", """{ "status": "success", "data": null }""")]
    [InlineData("/prometheus/api/v1/alerts", """{ "status": "success", "data": {} }""")]
    [InlineData("/prometheus/api/v1/alerts", """{ "status": "success", "data": null }""")]
    [InlineData("/prometheus/api/v1/alerts",
        """{ "status": "success", "data": { "alerts": [ { "labels": { "severity": "critical" }, "annotations": {}, "state": "firing", "activeAt": "2018-07-04T20:20:00Z" } ] } }""")]
    [InlineData("/prometheus/api/v1/query", """{ "status": "success", "data": {} }""")]
    [InlineData("/prometheus/api/v1/query", """{ "status": "success", "data": null }""")]
    [InlineData("/prometheus/api/v1/query",
        """{ "status": "success", "data": { "resultType": "vector", "result": [ { "metric": { "__name__": "probe_success" }, "value": [ 1484662064.781, "1" ] } ] } }""")]
    public async Task A_JSON_answer_of_another_shape_from_one_request_means_monitoring_is_not_available(string path, string json)
    {
        MonitoringResponse result = await ReadAsync(new FakePrometheus(request => request.RequestUri!.AbsolutePath == path
            ? Json(json)
            : HealthyAnswer(request)));

        Assert.False(result.Available);
        Assert.NotNull(result.Error);
        Assert.Empty(result.Targets);
        Assert.Empty(result.Alerts);
    }

    [Fact]
    public async Task An_alert_without_a_severity_or_a_summary_still_shows()
    {
        const string alertWithOnlyItsName = """
            {
              "status": "success",
              "data": {
                "alerts": [
                  { "labels": { "alertname": "Watchdog" }, "annotations": {}, "state": "firing", "activeAt": "2018-07-04T20:20:00Z", "value": "1e+00" }
                ]
              }
            }
            """;

        MonitoringResponse result = await ReadAsync(new FakePrometheus(request => request.RequestUri!.AbsolutePath == "/prometheus/api/v1/alerts"
            ? Json(alertWithOnlyItsName)
            : HealthyAnswer(request)));

        AlertResponse alert = Assert.Single(result.Alerts);
        Assert.Equal("Watchdog", alert.Name);
        Assert.Null(alert.Severity);
        Assert.Null(alert.Summary);
    }

    [Theory]
    [InlineData("/prometheus/api/v1/targets")]
    [InlineData("/prometheus/api/v1/alerts")]
    [InlineData("/prometheus/api/v1/query")]
    public async Task A_failure_of_one_request_means_monitoring_is_not_available_and_shows_no_part_of_the_answer(string failingPath)
    {
        MonitoringResponse result = await ReadAsync(new FakePrometheus(request => request.RequestUri!.AbsolutePath == failingPath
            ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
            : HealthyAnswer(request)));

        Assert.False(result.Available);
        Assert.Contains("500", result.Error);
        Assert.Empty(result.Targets);
        Assert.Empty(result.Alerts);
    }

    [Fact]
    public async Task A_cancelled_request_stops_the_read_and_is_not_reported_as_not_available()
    {
        using var cancellation = new CancellationTokenSource();
        var prometheus = new FakePrometheus(_ =>
        {
            cancellation.Cancel();
            throw new TaskCanceledException("The caller cancelled.");
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ReadAsync(prometheus, cancellation.Token));
    }
}
