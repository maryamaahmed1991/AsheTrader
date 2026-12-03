using AsheTrader.Core;
using Newtonsoft.Json;

namespace AsheTrader.Workflow;

/// <summary>Durable per-operation records. The legacy snapshot is a read-only baseline.</summary>
internal sealed class WorkerJournalStore(string legacyPath)
{
    private readonly Dictionary<Guid, SettingsFileStore> files = [];
    private readonly string directory = Path.Combine(Path.GetDirectoryName(legacyPath)!, "worker-records");
    private bool loaded;

    public Dictionary<Guid, WorkerRecord> Load()
    {
        loaded = false;
        files.Clear();
        var legacy = new SettingsFileStore(legacyPath).Load();
        var records = legacy == null ? [] : JsonConvert.DeserializeObject<Dictionary<Guid, WorkerRecord>>(legacy)
            ?? throw new InvalidDataException("The worker journal is empty.");
        foreach (var (id, record) in records) Validate(id, record);
        if (Directory.Exists(directory))
            foreach (var path in Directory.EnumerateFiles(directory, "*.json"))
            {
                if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var id))
                    throw new InvalidDataException("Unrecognized worker record filename.");
                var file = new SettingsFileStore(path);
                var record = JsonConvert.DeserializeObject<WorkerRecord>(file.Load() ?? "null")
                    ?? throw new InvalidDataException("A worker record is empty.");
                Validate(id, record);
                if (records.TryGetValue(id, out var previous) && previous.Fingerprint != record.Fingerprint)
                    throw new InvalidDataException("Worker record identity differs from its legacy journal.");
                records[id] = record;
                files.Add(id, file);
            }
        loaded = true;
        return records;
    }

    public void Save(WorkerRecord record)
    {
        if (!loaded) throw new InvalidOperationException("Load the worker journal before saving.");
        var id = record.Command.Id;
        Validate(id, record);
        if (!files.TryGetValue(id, out var file))
        {
            file = new SettingsFileStore(Path.Combine(directory, $"{id:N}.json"));
            // A record created since Load is a conflicting writer, never a new baseline.
            if (file.Load() != null) throw new IOException("Another client created this worker record. Reload before continuing.");
            files.Add(id, file);
        }
        if (!file.TrySave(JsonConvert.SerializeObject(record), out var error)) throw new IOException(error);
    }

    private static void Validate(Guid id, WorkerRecord record)
    {
        if (id == Guid.Empty || record?.Command == null || record.Command.Id != id
            || string.IsNullOrEmpty(record.Fingerprint) || record.Response != null && record.Response.CommandId != id)
            throw new InvalidDataException("A worker record has inconsistent operation identity; recovery was stopped.");
    }
}
