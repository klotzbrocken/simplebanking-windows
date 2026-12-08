using System.Text.Json;

namespace SimpleBanking;

internal static class BankBookingVersions
{
    internal sealed record Identity(string Reference, decimal Amount, string Currency, DateOnly BookingDate, DateOnly? ValueDate);

    internal static Identity? Key(Entry entry)
    {
        if (entry.Pending || entry.BankRecord is not { } raw) return null;
        try
        {
            using var document = JsonDocument.Parse(raw);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("accountServicerReference", out var value) ||
                value.ValueKind != JsonValueKind.String) return null;
            var reference = value.GetString()?.Trim();
            if (reference is not { Length: >= 8 } || reference.Equals("NOTPROVIDED", StringComparison.OrdinalIgnoreCase))
                return null;
            return new(reference, entry.Amount, entry.Currency, entry.Date, entry.ValueDate);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
