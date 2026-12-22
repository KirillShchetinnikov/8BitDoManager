using BitDo.Devices;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;

namespace BitDo.Manager;

internal sealed record PowerSample(DateTimeOffset Time, string Link, byte Level, ChargeState Charge, byte? Flag = null);

internal sealed class BatteryLog
{
    internal const int Limit = 720;
    internal readonly List<PowerSample> Rows = [];
    internal bool Failed { get; private set; }
    private readonly string path;
    private bool warned;

    internal BatteryLog(string path)
    {
        this.path = path;
        try
        {
            if (!File.Exists(path)) return;
            if (new FileInfo(path).Length > 256000) throw new InvalidDataException();
            var data = JsonSerializer.Deserialize<PowerSample[]>(File.ReadAllText(path));
            if (data == null || data.Any(p => p == null || p.Level > 100 ||
                p.Link is not ("USB" or "Bluetooth" or "2.4 GHz") || !Enum.IsDefined(p.Charge)))
                throw new InvalidDataException();
            Rows.AddRange(data.TakeLast(Limit));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            Failed = true;
        }
    }

    // Compare adjacent transports only. A long gap can include real discharge.
    internal static int? Difference(PowerSample previous, PowerSample current)
    {
        var gap = current.Time - previous.Time;
        if (gap < TimeSpan.Zero || gap > TimeSpan.FromMinutes(5) ||
            (previous.Link == "Bluetooth") == (current.Link == "Bluetooth")) return null;
        return current.Link == "Bluetooth" ? previous.Level - current.Level : current.Level - previous.Level;
    }

    internal bool Add(PowerSample sample)
    {
        if (sample.Level > 100) throw new ArgumentOutOfRangeException(nameof(sample));
        var last = Rows.LastOrDefault();
        if (last == null || last.Link != sample.Link || last.Level != sample.Level ||
            last.Charge != sample.Charge || last.Flag != sample.Flag || sample.Time - last.Time >= TimeSpan.FromHours(1))
        {
            Rows.Add(sample);
            if (Rows.Count > Limit) Rows.RemoveAt(0);
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(temp, JsonSerializer.Serialize(Rows));
                File.Move(temp, path, true);
                Failed = false;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Failed = true;
                try { File.Delete(temp); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
        if (sample.Level >= 25) warned = false;
        if (warned || sample.Level > 20 || sample.Charge == ChargeState.Charging) return false;
        return warned = true;
    }
}

public partial class MainWindow
{
    private readonly DispatcherTimer batteryTimer = new() { Interval = TimeSpan.FromMinutes(5) };
    private BatteryLog? batteryLog;
    private TaskCompletionSource? polling;
    private byte? level;
    private ChargeState charge;
    private string Link => device?.IsBluetooth == true ? "Bluetooth" : device?.IsReceiver == true ? "2.4 GHz" : "USB";
    private string LevelText => level == null ? "—" : (device?.IsBluetooth == true ? "" : "≈ ") + level + "%";
    private string TrayText => "8BitDo Manager · " + Battery.Text;

    private void SetupBattery()
    {
        batteryLog = new(Path.Combine(ManagerPaths.Data, "Battery.json"));
        batteryTimer.Tick += async (_, _) => await PollBatteryAsync();
        Loaded += (_, _) => { RefreshSwitcher(); batteryTimer.Start(); };
        Closed += (_, _) => batteryTimer.Stop();
    }

    private async Task PollBatteryAsync()
    {
        if (suspended || resumePending || loading || busy || editingActions || writing || device is not { } target || MultipleKeyboards ||
            lifetime.IsCancellationRequested || !IsEnabled) return;
        if (state == null && bluetooth == null)
        {
            if (problem != null) await LoadAsync(false);
            return;
        }
        var token = lifetime.Token;
        polling = new();
        loading = true;
        RenderUsb();
        try
        {
            if (target.IsBluetooth)
            {
                var reading = await Task.Run(() => readBluetooth(target, token), token);
                if (!token.IsCancellationRequested) RecordPower(reading.BatteryLevel, reading.Charge);
            }
            else
            {
                var reading = await Task.Run(() => WindowsHid.ReadBatteryAsync(target, token), token);
                if (!token.IsCancellationRequested) RecordPower(reading.Level, ChargeState.Unknown, reading.Flag);
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or TimeoutException or OperationCanceledException
            or System.ComponentModel.Win32Exception or UnauthorizedAccessException or ArgumentException)
        {
            if (!token.IsCancellationRequested)
            {
                Log("Battery read failed", e);
                RecordPower(null, ChargeState.Unknown);
                resumePending = true;
                debounce.Start();
            }
        }
        finally
        {
            loading = false;
            var completed = polling;
            polling = null;
            if (!token.IsCancellationRequested) RenderUsb();
            completed.SetResult();
        }
    }

    // Only observed combinations. The receiver reports its own revision, not keyboard firmware.
    internal static ChargeState HidCharge(HidDevice? source, string? firmware, byte? percent, byte? flag)
    {
        if (source is not { CanRead: true } || percent is not <= 100) return ChargeState.Unknown;
        if (source.IsReceiver)
            return source.Revision == 0x108 && flag == 0 ? ChargeState.Discharging : ChargeState.Unknown;
        if (source.Revision != 0x114 || firmware != "1.1.5r") return ChargeState.Unknown;
        return flag switch
        {
            1 => ChargeState.Charging,
            2 when percent == 100 => ChargeState.Full,
            _ => ChargeState.Unknown
        };
    }

    private DateTimeOffset? measured;
    private void RecordPower(byte? value, ChargeState status, byte? flag = null)
    {
        level = value;
        if (value != null) measured = DateTimeOffset.Now;
        if (flag != null && !MultipleKeyboards) status = HidCharge(device, state?.Firmware, value, flag);
        charge = status;
        bool low = !MultipleKeyboards && value is <= 100 &&
            batteryLog?.Add(new(DateTimeOffset.UtcNow, Link, value.Value, status, flag)) == true;
        RenderPower();
        if (low) tray?.ShowBalloonTip(7000, "Retro 108", T("Низкий заряд · ", "Low battery · ") + LevelText,
            System.Windows.Forms.ToolTipIcon.Warning);
    }

    private void RenderPower()
    {
        Battery.Text = T("Заряд   ", "Battery   ") + LevelText;
        if (tray != null && tray.Text != TrayText) tray.Text = TrayText;
        if (tray != null && displayedIconLevel != IconLevel)
        {
            var old = tray.Icon;
            tray.Icon = BatteryIcon();
            displayedIconLevel = IconLevel;
            old?.Dispose();
        }
        string Status(ChargeState state) => state switch
        {
            ChargeState.Charging => T("Заряжается", "Charging"),
            ChargeState.Discharging => T("Разряжается", "Discharging"),
            ChargeState.Full => T("Зарядка завершена", "Fully charged"),
            ChargeState.Inactive => T("Разряд приостановлен", "Discharge inactive"),
            _ => T("Состояние зарядки неизвестно", "Charging state unknown")
        };
        var rows = batteryLog?.Rows;
        string trend = "";
        if (level != null && !MultipleKeyboards && rows is { Count: >= 2 } && rows[^2].Link == Link &&
            DateTimeOffset.UtcNow - rows[^2].Time <= TimeSpan.FromHours(2))
        {
            int delta = level.Value - rows[^2].Level;
            if (delta != 0) trend = $"   {delta:+0;-0} " + T("п. п.", "pp");
        }
        PowerTitle.Text = T("Аккумулятор", "Battery") + $"{trend}   ·   " + Status(charge);
        PowerBar.Value = level ?? 0;
        PowerHint.Text = batteryLog?.Failed == true ? T("Ошибка файла истории", "History file error") :
            MultipleKeyboards ? T("Несколько клавиатур. История приостановлена.", "Multiple keyboards. History paused.") :
            T("Опрос каждые 5 минут. Предупреждение при 20%. ≈ означает оценку по USB или приёмнику.",
              "Checked every 5 minutes. Warning at 20%. ≈ indicates a USB or receiver estimate.");
        if (bluetooth?.Firmware == "1.1.5r" && charge == ChargeState.Unknown && !MultipleKeyboards && batteryLog?.Failed != true)
            PowerHint.Text = T("В заводской прошивке 1.15 по Bluetooth доступен процент заряда без статуса зарядки (2BED). Опрос каждые 5 минут.",
                "Stock 1.15 reports battery level over Bluetooth without charging status (2BED). Checked every 5 minutes.");
        if (level != null && measured != null)
            PowerHint.Text = $"{measured:g} · " + PowerHint.Text;
        else if (level == null && rows is { Count: > 0 })
        {
            var last = rows[^1];
            PowerTitle.Text = T("Последний замер", "Last reading");
            Battery.Text = $"{last.Level}%";
            PowerBar.Value = last.Level;
            PowerHint.Text = $"{last.Time.LocalDateTime:g} · {last.Link}\n" + PowerHint.Text;
        }
        PowerHistory.Header = T("История заряда", "Battery history") + $"  ·  {rows?.Count ?? 0}";
        PowerRows.Text = rows == null ? "" : string.Join(Environment.NewLine, rows.AsEnumerable().Reverse().Select((r, index) =>
        {
            int before = rows.Count - index - 2;
            string comparison = before >= 0 && BatteryLog.Difference(rows[before], r) is int difference
                ? $"   Δ HID − BT {difference:+0;-0;0} " + T("п. п.", "pp") : "";
            return $"{r.Time.LocalDateTime:dd.MM.yyyy HH:mm}    {r.Link,-10}   {r.Level,3}%   " +
                (r.Flag is byte flag ? $"06[12] = {flag:X2}  " : "") +
                (r.Charge == ChargeState.Unknown ? "—" : Status(r.Charge)) + comparison;
        }));
    }
}
