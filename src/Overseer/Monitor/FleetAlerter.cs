using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Overseer.Services;

namespace Overseer.Monitor;

public sealed class FleetAlerter
{
    private readonly FleetStore _store;
    private readonly FleetLog _log;
    private readonly IPasswordProtector _protector;
    private readonly HttpClient _http;

    public FleetAlerter(FleetStore store, FleetLog log, IPasswordProtector protector, HttpClient? http = null)
    {
        _store = store;
        _log = log;
        _protector = protector;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
    }

    public async Task RunAsync(IReadOnlyList<HostRow> rows, FleetSettings settings, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!settings.Alert.Enabled)
        {
            return;
        }

        var prev = _store.AlertStates();
        var nowStr = now.UtcDateTime.ToString("O");
        var events = new List<AlertEvent>();
        foreach (var row in rows)
        {
            prev.TryGetValue(row.Address, out var state);
            var was = state?.Level ?? "";
            var lastSent = state?.SentAt ?? "";
            var firstBad = state?.FirstBadAt ?? "";
            var send = false;
            var kind = "";
            if (row.Verdict == "OK")
            {
                if (was.Length > 0 && was != "OK")
                {
                    send = true;
                    kind = "RECOVERED";
                }
            }
            else
            {
                if (was.Length == 0)
                {
                    send = true;
                    kind = "NEW";
                }
                else if (was == "OK")
                {
                    send = true;
                    kind = "OPENED";
                }
                else if (LevelRank(row.Verdict) > LevelRank(was))
                {
                    send = true;
                    kind = "ESCALATED";
                }
                else if (LevelRank(row.Verdict) < LevelRank(was))
                {
                    send = true;
                    kind = "IMPROVED";
                }
                else
                {
                    var due = true;
                    if (lastSent.Length > 0 && DateTimeOffset.TryParse(lastSent, out var sentAt))
                    {
                        due = (now - sentAt).TotalHours >= settings.Alert.RepeatHours;
                    }

                    if (due)
                    {
                        send = true;
                        kind = "REMINDER";
                    }
                }
            }

            if (send)
            {
                if (firstBad.Length == 0)
                {
                    firstBad = nowStr;
                }

                events.Add(new AlertEvent
                {
                    Address = row.Address,
                    Label = row.Label,
                    Level = row.Verdict,
                    Kind = kind,
                    Was = was,
                    Pct = row.Ok ? row.Pct : -1,
                    CommitMb = row.CommitMb,
                    LimitMb = row.LimitMb,
                    PoolMb = row.PoolPagedMb,
                    AutoPf = row.PagefileAuto == true,
                    Error = row.Error,
                    Since = firstBad,
                    At = row.At
                });
            }

            var sentAtValue = send ? nowStr : lastSent;
            var badAt = row.Verdict == "OK" ? "" : firstBad;
            _store.SaveAlertState(row.Address, row.Verdict, row.Ok ? row.Pct : null, sentAtValue, badAt);
        }

        if (events.Count == 0)
        {
            return;
        }

        foreach (var e in events)
        {
            _log.Info("alert", $"alert event kind={e.Kind} host={e.Label} addr={e.Address} level={e.Level} was={e.Was} commit_pct={e.Pct:0.0}");
        }

        var text = BuildDigest(events, settings, now);
        var token = settings.UnprotectTelegramToken(_protector);
        if (!string.IsNullOrEmpty(token) && !string.IsNullOrWhiteSpace(settings.Alert.TelegramChat))
        {
            try
            {
                await SendTelegramAsync(token, settings.Alert.TelegramChat, text, cancellationToken).ConfigureAwait(false);
                _log.Info("alert", $"telegram sent bytes={text.Length}");
            }
            catch (Exception ex)
            {
                _log.Warn("alert", $"telegram send failed: {ex.Message}");
            }
        }

        if (!string.IsNullOrWhiteSpace(settings.Alert.WebhookUrl))
        {
            try
            {
                await SendWebhookAsync(settings.Alert.WebhookUrl, text, events, cancellationToken).ConfigureAwait(false);
                _log.Info("alert", $"webhook sent events={events.Count}");
            }
            catch (Exception ex)
            {
                _log.Warn("alert", $"webhook send failed: {ex.Message}");
            }
        }
    }

    public async Task SendTestAsync(FleetSettings settings, CancellationToken cancellationToken)
    {
        var text = "Overseer fleet monitor: test alert";
        var token = settings.UnprotectTelegramToken(_protector);
        if (!string.IsNullOrEmpty(token) && !string.IsNullOrWhiteSpace(settings.Alert.TelegramChat))
        {
            await SendTelegramAsync(token, settings.Alert.TelegramChat, text, cancellationToken).ConfigureAwait(false);
        }

        if (!string.IsNullOrWhiteSpace(settings.Alert.WebhookUrl))
        {
            await SendWebhookAsync(settings.Alert.WebhookUrl, text, [], cancellationToken).ConfigureAwait(false);
        }
    }

    internal static string BuildDigest(List<AlertEvent> events, FleetSettings settings, DateTimeOffset now)
    {
        var order = new Dictionary<string, int> { ["CRITICAL"] = 0, ["UNREACHABLE"] = 1, ["WATCH"] = 2, ["OK"] = 3 };
        var sorted = events
            .OrderBy(e => order.GetValueOrDefault(e.Level, 9))
            .ThenByDescending(e => e.Pct)
            .ToList();
        var head = "Overseer fleet: recovering";
        foreach (var e in sorted)
        {
            if (e.Level != "OK")
            {
                head = "Overseer fleet: " + e.Level;
                break;
            }
        }

        var b = new StringBuilder();
        b.Append(head).Append("\n\n");
        foreach (var e in sorted)
        {
            var icon = e.Level switch
            {
                "CRITICAL" => "!!",
                "WATCH" => "!",
                "UNREACHABLE" => "?",
                "OK" => "ok",
                _ => "?"
            };
            string pct, detail;
            if (e.Pct >= 0)
            {
                pct = $"{e.Pct:0.0}%";
                detail = $"{e.CommitMb / 1024.0:0.0}G / {e.LimitMb / 1024.0:0.0}G, pool {e.PoolMb / 1024.0:0.00}G";
            }
            else
            {
                pct = "no data";
                detail = e.Error;
            }

            var arrow = e.Was.Length > 0 && e.Was != e.Level ? $" ({e.Was} -> {e.Level})" : "";
            var dur = "";
            if (e.Since.Length > 0 && DateTimeOffset.TryParse(e.Since, out var since))
            {
                var span = now - since;
                dur = span.TotalHours >= 1
                    ? $"  [bad for {(int)span.TotalHours / 24}d {(int)span.TotalHours % 24}h]"
                    : span.TotalMinutes >= 1
                        ? $"  [bad for {(int)span.TotalMinutes}m]"
                        : $"  [bad for {(int)span.TotalSeconds}s]";
            }

            b.Append('[').Append(icon).Append("] ").Append(e.Label).Append(' ').Append(pct).Append("  ").Append(detail).Append(arrow).Append(dur).Append('\n');
            if (e.AutoPf && e.Pct >= settings.WarnPct)
            {
                b.Append("      pagefile is system-managed - commit limit can shrink\n");
            }
        }

        b.Append('\n').Append(now.ToLocalTime().ToString("yyyy-MM-dd HH:mm"));
        var text = b.ToString();
        return text.Length > 3800 ? text[..3800] + "\n...(truncated)" : text;
    }

    private async Task SendTelegramAsync(string token, string chat, string text, CancellationToken cancellationToken)
    {
        var url = $"https://api.telegram.org/bot{token}/sendMessage";
        var body = JsonSerializer.Serialize(new TelegramSendRequest
        {
            ChatId = chat,
            Text = text,
            DisableWebPagePreview = true
        }, FleetAlertJsonContext.Default.TelegramSendRequest);
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"telegram returned {(int)response.StatusCode}");
        }
    }

    private async Task SendWebhookAsync(string url, string text, List<AlertEvent> events, CancellationToken cancellationToken)
    {
        var payload = new WebhookPayload
        {
            Text = text,
            Hosts = events.Select(e => new WebhookHost
            {
                Address = e.Address,
                Label = e.Label,
                Level = e.Level,
                Kind = e.Kind,
                Was = e.Was,
                CommitPct = e.Pct,
                CommitMb = e.CommitMb,
                LimitMb = e.LimitMb,
                PoolPagedMb = e.PoolMb,
                PagefileAuto = e.AutoPf,
                Error = e.Error,
                Since = e.Since,
                SampledAt = e.At
            }).ToList()
        };
        var body = JsonSerializer.Serialize(payload, FleetAlertJsonContext.Default.WebhookPayload);
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"webhook returned {(int)response.StatusCode}");
        }
    }

    private static int LevelRank(string level) => level switch
    {
        "OK" => 0,
        "UNREACHABLE" => 1,
        "WATCH" => 2,
        "CRITICAL" => 3,
        _ => 1
    };
}

internal sealed class TelegramSendRequest
{
    [JsonPropertyName("chat_id")]
    public string ChatId { get; set; } = "";

    [JsonPropertyName("text")]
    public string Text { get; set; } = "";

    [JsonPropertyName("disable_web_page_preview")]
    public bool DisableWebPagePreview { get; set; }
}

internal sealed class WebhookPayload
{
    [JsonPropertyName("text")]
    public string Text { get; set; } = "";

    [JsonPropertyName("hosts")]
    public List<WebhookHost> Hosts { get; set; } = [];
}

internal sealed class WebhookHost
{
    [JsonPropertyName("address")] public string Address { get; set; } = "";
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("level")] public string Level { get; set; } = "";
    [JsonPropertyName("kind")] public string Kind { get; set; } = "";
    [JsonPropertyName("was")] public string Was { get; set; } = "";
    [JsonPropertyName("commit_pct")] public double CommitPct { get; set; }
    [JsonPropertyName("commit_mb")] public long CommitMb { get; set; }
    [JsonPropertyName("limit_mb")] public long LimitMb { get; set; }
    [JsonPropertyName("pool_paged_mb")] public long PoolPagedMb { get; set; }
    [JsonPropertyName("pagefile_auto")] public bool PagefileAuto { get; set; }
    [JsonPropertyName("error")] public string Error { get; set; } = "";
    [JsonPropertyName("since")] public string Since { get; set; } = "";
    [JsonPropertyName("sampled_at")] public string SampledAt { get; set; } = "";
}

[JsonSerializable(typeof(TelegramSendRequest))]
[JsonSerializable(typeof(WebhookPayload))]
internal sealed partial class FleetAlertJsonContext : JsonSerializerContext;
