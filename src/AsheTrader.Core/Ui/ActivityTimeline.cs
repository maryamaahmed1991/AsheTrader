using System.Text.Json;

namespace AsheTrader.Core.Ui;

public enum ActivityState { Working, Waiting, Recovering, Paused, Attention, Completed, Shortfall, Cancelled, Invoice, PaymentReady }
public sealed record ActivityEntry(string Key, string Source, string Title, string Detail, ActivityState State,
    DateTimeOffset At, int Page, string Target = "", string StoreUrl = "");
public sealed class ActivityPreferences
{
    public bool NotifyCompletion { get; set; }
    public bool NotifyAttention { get; set; }
    public bool NotifyInvoices { get; set; }
    public string Search { get; set; } = "";
    public string Source { get; set; } = "All";
    public bool ImportantOnly { get; set; }
    public bool ShouldNotify(ActivityState state) => state switch
    {
        ActivityState.Completed => NotifyCompletion,
        ActivityState.Shortfall or ActivityState.Attention => NotifyAttention,
        ActivityState.Invoice or ActivityState.PaymentReady => NotifyInvoices,
        _ => false,
    };
}

/// <summary>Local observed milestones, independent of gameplay journals. Never authorizes an action.</summary>
public sealed class ActivityTimeline
{
    public const int Capacity = 1000;
    private readonly SettingsFileStore file;
    private readonly List<ActivityEntry> entries = [];
    private readonly Dictionary<string, ActivityEntry> latest = [];
    private bool dirty;
    public IReadOnlyList<ActivityEntry> Entries => entries;
    public ActivityEntry? Latest(string key) => latest.GetValueOrDefault(key);
    public int Revision { get; private set; }
    public string Error { get; private set; } = "";
    public bool Healthy { get; private set; } = true;

    public ActivityTimeline(string path)
    {
        file = new(path);
        try
        {
            var json = file.Load();
            var saved = json == null ? [] : JsonSerializer.Deserialize<ActivityEntry[]>(json)
                ?? throw new InvalidDataException("Activity history is empty.");
            entries.AddRange(saved.OrderByDescending(e => e.At).Take(Capacity));
            foreach (var entry in entries) latest.TryAdd(entry.Key, entry);
        }
        catch (Exception e) { Healthy = false; Error = "Activity history could not be read: " + e.Message; }
    }

    public bool Observe(ActivityEntry entry)
    {
        if (!Healthy) return false;
        // Progress details (stack counts, travel stages) update live status, not the history every frame.
        if (latest.TryGetValue(entry.Key, out var previous) && previous.State == entry.State) return false;
        if (previous == null && entries.Count >= Capacity && entry.At <= entries.Min(e => e.At)) return false;
        latest[entry.Key] = entry;
        entries.Insert(0, entry);
        if (entries.Count > Capacity)
        {
            entries.RemoveRange(Capacity, entries.Count - Capacity);
            latest.Clear();
            foreach (var item in entries) latest.TryAdd(item.Key, item);
        }
        Revision++; dirty = true;
        return true;
    }

    public void Flush()
    {
        if (!Healthy || !dirty) return;
        if (file.TrySave(JsonSerializer.Serialize(entries), out var error)) { dirty = false; Error = ""; }
        else { Error = error; Healthy = false; }
    }

    public static string Label(ActivityState state) => state switch
    {
        ActivityState.Working => "Working", ActivityState.Waiting => "Waiting",
        ActivityState.Recovering => "Recovering automatically", ActivityState.Paused => "Paused",
        ActivityState.Attention => "Needs attention", ActivityState.Completed => "Completed",
        ActivityState.Shortfall => "Completed with shortfall / skips", ActivityState.Cancelled => "Ended",
        ActivityState.Invoice => "Invoice issued", ActivityState.PaymentReady => "Payment ready", _ => "Unknown",
    };
    public static bool Important(ActivityState state) => state is ActivityState.Attention or ActivityState.Shortfall or ActivityState.Invoice or ActivityState.PaymentReady;
}
