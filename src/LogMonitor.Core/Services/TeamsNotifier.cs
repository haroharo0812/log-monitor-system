using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LogMonitor.Core.Models;

namespace LogMonitor.Core.Services;

/// <summary>Teams 通知の設定。</summary>
public sealed class TeamsSettings
{
    /// <summary>Incoming Webhook または Workflows(Power Automate) の URL。</summary>
    public string WebhookUrl { get; set; } = string.Empty;

    /// <summary>adaptive（Workflows 向け）または messagecard（従来の Incoming Webhook 向け）。</summary>
    public string CardFormat { get; set; } = "adaptive";

    public int TimeoutMs { get; set; } = 10000;
}

/// <summary>
/// Teams へ Webhook で通知する。
/// Workflows 経由では Adaptive Card を attachments に包む形が必要なため、
/// 2 つの書式を切り替えられるようにしている。
/// </summary>
public sealed class TeamsNotifier
{
    private static readonly HttpClient Http = new();

    /// <summary>日本語がそのまま読める形の JSON にする（Teams 側でも本文を確認しやすくするため）。</summary>
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>送信する。成功なら応答本文、失敗なら例外。</summary>
    public async Task<string> SendAsync(TeamsSettings settings, Alert alert, string? sourceLabel, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(settings.WebhookUrl))
        {
            throw new InvalidOperationException("Teams の Webhook URL が設定されていません。");
        }

        var payload = BuildPayload(settings.CardFormat, alert, sourceLabel);
        using var content = new StringContent(payload, Encoding.UTF8, "application/json");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(settings.TimeoutMs);

        using var response = await Http.PostAsync(settings.WebhookUrl, content, cts.Token).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"Teams への通知に失敗しました（HTTP {(int)response.StatusCode} {response.ReasonPhrase}）: {body}");
        }

        return body;
    }

    /// <summary>送信する JSON を組み立てる（単体試験対象）。</summary>
    internal static string BuildPayload(string cardFormat, Alert alert, string? sourceLabel)
    {
        return string.Equals(cardFormat, "messagecard", StringComparison.OrdinalIgnoreCase)
            ? BuildMessageCard(alert, sourceLabel)
            : BuildAdaptiveCard(alert, sourceLabel);
    }

    private static string BuildAdaptiveCard(Alert alert, string? sourceLabel)
    {
        var facts = new JsonArray
        {
            Fact("発生日時", alert.RaisedAt.ToString("yyyy-MM-dd HH:mm:ss")),
            Fact("重大度", $"{Severity.NameOf(alert.SeverityCode)} ({alert.SeverityCode})"),
            Fact("ルール", alert.RuleName),
            Fact("対象", alert.ServerName ?? "（全サーバー）"),
            Fact("該当件数", $"{alert.MatchedCount} 件 / {alert.WindowSeconds} 秒"),
        };

        if (!string.IsNullOrWhiteSpace(sourceLabel))
        {
            facts.Add(Fact("ログソース", sourceLabel!));
        }

        var body = new JsonArray
        {
            new JsonObject
            {
                ["type"] = "TextBlock",
                ["size"] = "Large",
                ["weight"] = "Bolder",
                ["color"] = AdaptiveColor(alert.SeverityCode),
                ["wrap"] = true,
                ["text"] = $"[{alert.SeverityCode}] {alert.Title}",
            },
            new JsonObject
            {
                ["type"] = "FactSet",
                ["facts"] = facts,
            },
        };

        if (!string.IsNullOrWhiteSpace(alert.SampleMessage))
        {
            body.Add(new JsonObject
            {
                ["type"] = "TextBlock",
                ["wrap"] = true,
                ["fontType"] = "Monospace",
                ["text"] = Truncate(alert.SampleMessage!, 800),
            });
        }

        if (!string.IsNullOrWhiteSpace(alert.Detail))
        {
            body.Add(new JsonObject
            {
                ["type"] = "TextBlock",
                ["wrap"] = true,
                ["isSubtle"] = true,
                ["text"] = Truncate(alert.Detail!, 800),
            });
        }

        var card = new JsonObject
        {
            ["type"] = "AdaptiveCard",
            ["$schema"] = "http://adaptivecards.io/schemas/adaptive-card.json",
            ["version"] = "1.4",
            ["body"] = body,
        };

        var root = new JsonObject
        {
            ["type"] = "message",
            ["attachments"] = new JsonArray
            {
                new JsonObject
                {
                    ["contentType"] = "application/vnd.microsoft.card.adaptive",
                    ["contentUrl"] = null,
                    ["content"] = card,
                },
            },
        };

        return root.ToJsonString(JsonOptions);
    }

    private static string BuildMessageCard(Alert alert, string? sourceLabel)
    {
        var facts = new JsonArray
        {
            new JsonObject { ["name"] = "発生日時", ["value"] = alert.RaisedAt.ToString("yyyy-MM-dd HH:mm:ss") },
            new JsonObject { ["name"] = "重大度", ["value"] = $"{Severity.NameOf(alert.SeverityCode)} ({alert.SeverityCode})" },
            new JsonObject { ["name"] = "ルール", ["value"] = alert.RuleName },
            new JsonObject { ["name"] = "対象", ["value"] = alert.ServerName ?? "（全サーバー）" },
            new JsonObject { ["name"] = "該当件数", ["value"] = $"{alert.MatchedCount} 件 / {alert.WindowSeconds} 秒" },
        };

        if (!string.IsNullOrWhiteSpace(sourceLabel))
        {
            facts.Add(new JsonObject { ["name"] = "ログソース", ["value"] = sourceLabel! });
        }

        var root = new JsonObject
        {
            ["@type"] = "MessageCard",
            ["@context"] = "https://schema.org/extensions",
            ["themeColor"] = Severity.ColorOf(alert.SeverityCode).TrimStart('#'),
            ["summary"] = Truncate(alert.Title, 120),
            ["title"] = $"[{alert.SeverityCode}] {alert.Title}",
            ["sections"] = new JsonArray
            {
                new JsonObject
                {
                    ["facts"] = facts,
                    ["text"] = Truncate(alert.SampleMessage ?? alert.Detail ?? string.Empty, 1000),
                    ["markdown"] = false,
                },
            },
        };

        return root.ToJsonString(JsonOptions);
    }

    private static JsonObject Fact(string title, string value)
        => new() { ["title"] = title, ["value"] = value };

    private static string AdaptiveColor(string severityCode) => severityCode switch
    {
        Severity.Fatal or Severity.Critical => "Attention",
        Severity.Error => "Attention",
        Severity.Warn => "Warning",
        _ => "Default",
    };

    private static string Truncate(string text, int max)
        => text.Length <= max ? text : text[..max] + "…";
}
