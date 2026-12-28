namespace SimpleBanking;

public sealed record DirectDebitState(HashSet<string> Creditors, List<string> Seen);
internal sealed record DirectDebitAlert(Entry Entry, bool NewCreditor);

internal static class DirectDebitWatch
{
    internal static bool Returnable(Entry e)=>IsDebit(e)&&!e.Pending&&!(e.BankTransactionCode+" "+e.AdditionalInformation).Contains("B2B",StringComparison.OrdinalIgnoreCase)&&!e.BankTransactionCode.Contains("CARD",StringComparison.OrdinalIgnoreCase);
    internal static bool IsDebit(Entry entry)
    {
        if (entry.Amount >= 0) return false;
        string text = (entry.BankTransactionCode + " " + entry.AdditionalInformation).ToUpperInvariant();
        if (new[] { "GVC:106", "CGDD", "KARTE", "BARGELD" }.Any(text.Contains)) return false;
        return entry.PurposeCode == "DBIT" || !string.IsNullOrWhiteSpace(entry.CreditorId) ||
            !string.IsNullOrWhiteSpace(entry.MandateId) ||
            new[] { "RDDT", "GVC:104", "GVC:105", "LASTSCHRIFT" }.Any(text.Contains);
    }

    internal static string? Creditor(Entry entry)
    {
        if (BankingRules.NormalizeIban(entry.CreditorId) is { Length: > 0 } id) return "id:" + id;
        if (BankingRules.NormalizeIban(entry.CounterpartyIban) is { Length: > 0 } iban) return "iban:" + iban;
        var name = BankingRules.NormalizeIban(entry.BankCounterpartyName ?? entry.OriginalMerchant ?? entry.Merchant);
        return name.Length > 0 ? "name:" + name : null;
    }

    static string Fingerprint(Entry entry) => BankBookingVersions.Key(entry) is { } key
        ? System.Text.Json.JsonSerializer.Serialize(key)
        : entry.Id;

    internal static (DirectDebitState State, List<DirectDebitAlert> Alerts) Check(
        IEnumerable<Entry> entries, DirectDebitState? previous, bool vigilant, DateOnly today)
    {
        var known = previous == null ? new HashSet<string>() : new(previous.Creditors);
        var history = previous == null ? new List<string>() : new(previous.Seen);
        var seen = history.ToHashSet();
        List<DirectDebitAlert> alerts = [];
        foreach (var entry in entries.Where(e => !e.Pending && IsDebit(e)).OrderBy(e => e.Date))
        {
            string fingerprint = Fingerprint(entry);
            if (!seen.Add(fingerprint)) continue;
            history.Add(fingerprint);
            bool isNew = Creditor(entry) is not { } creditor || known.Add(creditor);
            if (previous != null && (isNew || vigilant) && entry.Date >= today.AddDays(-14) && entry.Date <= today)
                alerts.Add(new(entry, isNew));
        }
        if (history.Count > 2000) history.RemoveRange(0, history.Count - 2000);
        return (new(known, history), alerts);
    }
}

internal sealed partial class MainWindow
{
    internal event Action<IReadOnlyList<DirectDebitAlert>>? DirectDebitsDetected;

    internal void OpenDirectDebits()
    {
        if (!RequireUnlocked()) return;

        using var dialog = new Form
        {
            Text = "Lastschriften", ClientSize = new(700, 500),
            StartPosition = FormStartPosition.CenterParent, MinimizeBox = false
        };
        dialog.Controls.Add(CreateDirectDebitPanel(AnalysisSnapshot()));
        ThemeStyling.Apply(dialog);
        dialog.ShowDialog(this);
    }

    internal Control CreateDirectDebitPanel(AnalysisSnapshot snapshot)
    {
        var panel=new Panel { Dock=DockStyle.Fill };
        var options = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new(10) };
        var enabled = new CheckBox { Text = "Lastschrift-Wächter", AutoSize = true, Checked = data.DirectDebitWatchEnabled };
        var vigilant = new CheckBox
        {
            Text = "Wachsam nach einem Datenleck (6 Monate)", AutoSize = true,
            Checked = data.DirectDebitVigilantUntil > DateTimeOffset.UtcNow
        };
        enabled.CheckedChanged += (_, _) => { data.DirectDebitWatchEnabled = enabled.Checked; Save(); };
        vigilant.CheckedChanged += (_, _) =>
        {
            data.DirectDebitVigilantUntil = vigilant.Checked ? DateTimeOffset.UtcNow.AddMonths(6) : null;
            Save();
        };
        options.Controls.Add(enabled);
        options.Controls.Add(vigilant);

        var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, CheckBoxes = true };
        list.Columns.Add("Bekannt", 76);
        list.Columns.Add("Gläubiger", 200);
        list.Columns.Add("Gläubiger-ID", 160);
        list.Columns.Add("Anzahl", 60);
        list.Columns.Add("Letzte Abbuchung", 136);
        list.Columns.Add("Rückgabe bis", 110);
        var groups = snapshot.Entries.Where(e => !e.Pending && DirectDebitWatch.IsDebit(e))
            .GroupBy(e => DirectDebitWatch.Creditor(e) ?? "")
            .Select(g => (g.Key, Count: g.Count(), Last: g.OrderByDescending(e => e.Date).First()))
            .OrderByDescending(g => g.Last.Date);
        foreach (var group in groups)
        {
            string[] columns = ["", group.Last.Merchant, group.Last.CreditorId, group.Count.ToString(),
                group.Last.Date.ToString("dd.MM.yyyy"),DirectDebitWatch.Returnable(group.Last)?group.Last.Date.AddDays(56).ToString("dd.MM.yyyy"):"—"];
            list.Items.Add(new ListViewItem(columns) { Tag = (group.Key, group.Last),
                Checked = data.ReviewedDirectDebitCreditors.Contains(group.Key) });
        }
        list.ItemChecked += (_, args) =>
        {
            if (args.Item.Tag is not ValueTuple<string, Entry> item) return;
            if (args.Item.Checked) data.ReviewedDirectDebitCreditors.Add(item.Item1);
            else data.ReviewedDirectDebitCreditors.Remove(item.Item1);
            Save();
        };
        list.ItemActivate += (_, _) =>
        {
            if (list.SelectedItems.Count == 1 && list.SelectedItems[0].Tag is ValueTuple<string, Entry> item)
                OpenEntryDetail(item.Item2);
        };
        panel.Controls.Add(list);
        panel.Controls.Add(options);
        return panel;
    }
}
