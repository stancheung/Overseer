using System.Text.Json;
using System.Text.Json.Serialization;
using Overseer.Data;
using Overseer.Services;

namespace Overseer.Monitor;

public sealed class FleetAlertSettings
{
    public bool Enabled { get; set; }
    public int RepeatHours { get; set; } = 6;
    public string TelegramChat { get; set; } = "";
    public string WebhookUrl { get; set; } = "";

    /// <summary>DPAPI-protected Telegram bot token. Never returned to the UI.</summary>
    public string TelegramBotBlob { get; set; } = "";
}

public sealed class FleetSettings
{
    public const int MinPollSeconds = 5;
    public const int MaxPollSeconds = 86400;

    public double WarnPct { get; set; } = 80;
    public double CritPct { get; set; } = 90;
    public double RisePctPerHour { get; set; } = 2.0;
    public int TimeoutSec { get; set; } = 20;
    public int Throttle { get; set; } = 12;
    public int KeepDays { get; set; } = 30;
    public bool LocalMode { get; set; }
    public int ScheduleSeconds { get; set; } = 900;
    public int StoreSeconds { get; set; } = 300;
    public FleetAlertSettings Alert { get; set; } = new();

    public static string GetPath() => Path.Combine(DatabasePaths.GetDatabaseDirectory(), "monitor-settings.json");

    public static FleetSettings Load() => Load(GetPath());

    public void Save() => Save(GetPath());

    internal static FleetSettings Load(string path)
    {
        try
        {
            var json = File.ReadAllText(path);
            var loaded = JsonSerializer.Deserialize(json, FleetSettingsJsonContext.Default.FleetSettings) ?? Defaults();
            loaded.SanitizeOrDefault();
            return loaded;
        }
        catch
        {
            return Defaults();
        }
    }

    internal void Save(string path)
    {
        SanitizeOrThrow();
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, FleetSettingsJsonContext.Default.FleetSettings));
        File.Move(tmp, path, overwrite: true);
    }

    public static FleetSettings Defaults() => new();

    public FleetSettings Clone() => new()
    {
        WarnPct = WarnPct,
        CritPct = CritPct,
        RisePctPerHour = RisePctPerHour,
        TimeoutSec = TimeoutSec,
        Throttle = Throttle,
        KeepDays = KeepDays,
        LocalMode = LocalMode,
        ScheduleSeconds = ScheduleSeconds,
        StoreSeconds = StoreSeconds,
        Alert = new FleetAlertSettings
        {
            Enabled = Alert.Enabled,
            RepeatHours = Alert.RepeatHours,
            TelegramChat = Alert.TelegramChat,
            WebhookUrl = Alert.WebhookUrl,
            TelegramBotBlob = Alert.TelegramBotBlob
        }
    };

    public void SanitizeOrDefault()
    {
        try
        {
            SanitizeOrThrow();
        }
        catch
        {
            var d = Defaults();
            WarnPct = d.WarnPct;
            CritPct = d.CritPct;
            RisePctPerHour = d.RisePctPerHour;
            TimeoutSec = d.TimeoutSec;
            Throttle = d.Throttle;
            KeepDays = d.KeepDays;
            ScheduleSeconds = ClampInterval(ScheduleSeconds, d.ScheduleSeconds);
            StoreSeconds = ClampInterval(StoreSeconds == 0 ? d.StoreSeconds : StoreSeconds, d.StoreSeconds);
            Alert ??= new FleetAlertSettings();
            if (Alert.RepeatHours < 1 || Alert.RepeatHours > 720)
            {
                Alert.RepeatHours = 6;
            }
        }
    }

    public void SanitizeOrThrow()
    {
        var d = Defaults();
        if (WarnPct <= 0 || WarnPct > 100)
        {
            WarnPct = d.WarnPct;
        }

        if (CritPct <= 0 || CritPct > 100)
        {
            CritPct = d.CritPct;
        }

        if (WarnPct >= CritPct)
        {
            throw new InvalidOperationException($"Warn threshold ({WarnPct:0}%) must be below critical ({CritPct:0}%).");
        }

        if (RisePctPerHour < 0)
        {
            RisePctPerHour = d.RisePctPerHour;
        }

        if (TimeoutSec < 2 || TimeoutSec > 300)
        {
            TimeoutSec = d.TimeoutSec;
        }

        if (Throttle < 1 || Throttle > 64)
        {
            Throttle = d.Throttle;
        }

        if (KeepDays < 1 || KeepDays > 3650)
        {
            KeepDays = d.KeepDays;
        }

        ScheduleSeconds = ClampInterval(ScheduleSeconds, d.ScheduleSeconds);
        StoreSeconds = StoreSeconds == 0 ? d.StoreSeconds : ClampInterval(StoreSeconds, d.StoreSeconds);
        Alert ??= new FleetAlertSettings();
        if (Alert.RepeatHours < 1 || Alert.RepeatHours > 720)
        {
            Alert.RepeatHours = d.Alert.RepeatHours;
        }
    }

    public void ValidateAlerts(bool hasTelegramToken)
    {
        if (!Alert.Enabled)
        {
            return;
        }

        if (hasTelegramToken && string.IsNullOrWhiteSpace(Alert.TelegramChat))
        {
            throw new InvalidOperationException("Telegram bot token set but chat id is empty.");
        }

        if (!hasTelegramToken && string.IsNullOrWhiteSpace(Alert.WebhookUrl))
        {
            throw new InvalidOperationException("Alerting is enabled but no Telegram or webhook target is set.");
        }
    }

    public bool HasTelegramToken => !string.IsNullOrWhiteSpace(Alert.TelegramBotBlob);

    public string? UnprotectTelegramToken(IPasswordProtector protector)
    {
        if (!HasTelegramToken)
        {
            return null;
        }

        try
        {
            return protector.Unprotect(Convert.FromBase64String(Alert.TelegramBotBlob));
        }
        catch
        {
            return null;
        }
    }

    public void SetTelegramToken(IPasswordProtector protector, string? token)
    {
        if (string.IsNullOrEmpty(token))
        {
            return;
        }

        Alert.TelegramBotBlob = Convert.ToBase64String(protector.Protect(token));
    }

    public void ClearTelegramToken() => Alert.TelegramBotBlob = "";

    private static int ClampInterval(int value, int fallback)
    {
        if (value <= 0)
        {
            return fallback;
        }

        if (value < MinPollSeconds)
        {
            return MinPollSeconds;
        }

        return value > MaxPollSeconds ? MaxPollSeconds : value;
    }
}

[JsonSerializable(typeof(FleetSettings))]
[JsonSerializable(typeof(FleetAlertSettings))]
internal sealed partial class FleetSettingsJsonContext : JsonSerializerContext;
