using System.Text.Json;
using AsheTrader.Core.Store;

namespace AsheTrader.Core.Ui;

public sealed record OrderDeliveryAmount(uint ItemId, bool HighQuality, string Name,
    ulong Requested, ulong? Confirmed)
{
    // Unverified cargo is included here, never counted as a confirmed delivery.
    public ulong? Remaining => Confirmed.HasValue ? Requested - Confirmed.Value : null;
}

/// <summary>Read-only order amounts. Final receipts take precedence over provisional checkpoints.</summary>
public sealed record OrderDeliveryQuantities(OrderDeliveryAmount[] Items, bool FinalReceipt,
    bool InvalidEvidence, bool HasUncertain)
{
    public bool HasConfirmed => Items.Any(item => item.Confirmed > 0);
    public bool CanInvoice => FinalReceipt && !InvalidEvidence && HasConfirmed;
    public bool HasShortfall => Items.Any(item => item.Remaining > 0);

    public static OrderDeliveryQuantities Create(IReadOnlyList<StoreStockItem> requested,
        string? finalReceipt, string? checkpointReceipt, bool hasUncertain)
    {
        var receipt = finalReceipt ?? checkpointReceipt;
        var quantities = new Dictionary<(uint Item, bool Hq), ulong>();
        var invalid = false;
        if (receipt != null)
        {
            try
            {
                using var document = JsonDocument.Parse(receipt, new JsonDocumentOptions { MaxDepth = 32 });
                if (!document.RootElement.TryGetProperty("Items", out var items)
                    || items.ValueKind != JsonValueKind.Array || items.GetArrayLength() > 50)
                    throw new JsonException("Missing item evidence.");
                foreach (var item in items.EnumerateArray())
                {
                    var id = item.GetProperty("ItemId").GetUInt32();
                    var hq = item.GetProperty("HighQuality").GetBoolean();
                    var delivered = item.GetProperty("Delivered").GetUInt64();
                    var matches = requested.Where(line => line.ItemId == id && line.HighQuality == hq).ToArray();
                    if (matches.Length != 1 || delivered > matches[0].Quantity || !quantities.TryAdd((id, hq), delivered))
                        throw new JsonException("Item evidence conflicts with the request.");
                }
            }
            catch (Exception exception) when (exception is JsonException or InvalidOperationException
                or KeyNotFoundException or FormatException or OverflowException)
            {
                invalid = true;
                quantities.Clear();
            }
        }
        return new(requested.Select(item => new OrderDeliveryAmount(item.ItemId, item.HighQuality,
            item.Name, item.Quantity, quantities.TryGetValue((item.ItemId, item.HighQuality), out var amount) ? amount : null)).ToArray(),
            finalReceipt != null, invalid, hasUncertain);
    }
}
