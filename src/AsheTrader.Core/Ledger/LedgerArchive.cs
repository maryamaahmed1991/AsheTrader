using System.Text.Json;

namespace AsheTrader.Core.Ledger;

/// <summary>Append-only observation files; disk work belongs off the game thread.</summary>
public sealed class LedgerArchive(string root)
{
    public static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    public string PathFor(Guid source, long sequence) => Path.Combine(root, source.ToString("N"), $"{sequence:D12}.json");
    public Dictionary<Guid, LedgerBook> Load()
    {
        var books = new Dictionary<Guid, LedgerBook>();
        if (!Directory.Exists(root)) return books;
        foreach (var directory in Directory.EnumerateDirectories(root))
        {
            if (!Guid.TryParse(Path.GetFileName(directory), out var id)) continue;
            var book = new LedgerBook(id);
            foreach (var path in Directory.EnumerateFiles(directory, "*.json").Order(StringComparer.Ordinal))
                book.Apply(JsonSerializer.Deserialize<LedgerBatch>(File.ReadAllText(path), Json)
                    ?? throw new InvalidDataException("Empty ledger record."));
            books.Add(id, book);
        }
        return books;
    }
    public void Append(LedgerBatch batch)
    {
        var path = PathFor(batch.Source, batch.Sequence);
        var file = new SettingsFileStore(path);
        if (file.Load() != null) throw new InvalidDataException("Ledger sequence already exists; reload before recording more observations.");
        if (!file.TrySave(JsonSerializer.Serialize(batch, Json), out var error)) throw new IOException(error);
    }
}
