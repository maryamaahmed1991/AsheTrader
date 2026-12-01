namespace AsheTrader.Core;

public sealed record FuelStorageEstimate(uint Carried, uint BagCapacity, ulong RetainerCapacity);
public sealed record FuelRunEstimate(ulong? Purchase, ulong? CreditMaximum, ulong? StorageMaximum,
    int MissingCreditCompanies, int MissingStorageBuyers);

/// <summary>Read-only projection; shared FC balances are consumed once, in queue order.</summary>
public static class FuelRunEstimator
{
    public static FuelRunEstimate Calculate(IReadOnlyList<FuelQueueEntry> entries,
        IReadOnlyList<CharacterProfile> characters, IReadOnlyDictionary<ulong, FuelStorageEstimate> storage,
        uint unitPrice = 100)
    {
        if (unitPrice == 0) throw new ArgumentOutOfRangeException(nameof(unitPrice));
        ulong purchase = 0, creditsMaximum = 0, storageMaximum = 0;
        int missingCredits = 0, missingStorage = 0;
        bool purchaseKnown = true;
        foreach (var company in entries.Where(e => e.Status != FuelQueueEntryStatus.Skipped)
                     .DistinctBy(e => e.CharacterId).GroupBy(e => e.CompanyKey))
        {
            // Prefer the newest observation, including another member of this FC. On tied/unknown
            // observation dates use the smaller balance instead of summing duplicated FC snapshots.
            var credits = characters.Where(c => FuelQueuePlanner.CompanyKey(c) == company.Key && c.FreeCompanyCredits.HasValue)
                .OrderByDescending(c => c.FreeCompanyCreditsObservedAt).ThenBy(c => c.FreeCompanyCredits)
                .Select(c => (ulong?)c.FreeCompanyCredits).FirstOrDefault();
            if (!credits.HasValue) { missingCredits++; purchaseKnown = false; }
            var reserve = company.Min(e => e.CreditReserve);
            if (credits.HasValue) creditsMaximum += (credits.Value > reserve ? credits.Value - reserve : 0) / unitPrice;
            foreach (var buyer in company)
            {
                var affordable = credits.HasValue ? (credits.Value > buyer.CreditReserve ? credits.Value - buyer.CreditReserve : 0) / unitPrice : (ulong?)null;
                if (!storage.TryGetValue(buyer.CharacterId, out var inventory))
                {
                    missingStorage++;
                    if (affordable != 0) { purchaseKnown = false; credits = null; }
                    continue;
                }
                var capacity = inventory.BagCapacity + (buyer.DepositToRetainers ? inventory.RetainerCapacity : 0);
                storageMaximum += capacity;
                if (!affordable.HasValue) continue;
                var target = FuelQueueDecisions.InitialTarget(buyer, inventory.Carried);
                var quantity = Math.Min(affordable.Value, Math.Min(capacity, target.HasValue ? target.Value : ulong.MaxValue));
                purchase += quantity;
                credits -= quantity * unitPrice;
            }
        }
        return new(purchaseKnown ? purchase : null, missingCredits == 0 ? creditsMaximum : null,
            missingStorage == 0 ? storageMaximum : null, missingCredits, missingStorage);
    }
}
