namespace SimpleBanking;

// Classification precedes display renaming and date filters. A recurring group may
// depend on older postings and a bank booking ID is only unique within its account.
internal sealed class MonthlyFlows
{
    readonly HashSet<string> ownIbans;
    readonly HashSet<(string Account,string Id)> savings=[];
    readonly HashSet<(string Account,string Id)> fixedPayments=[];
    readonly bool unified;

    internal MonthlyFlows(IEnumerable<Account> accounts, bool unified,
        IEnumerable<(string Id,RecurringSummary Summary)> summaries)
    {
        this.unified=unified;
        ownIbans=accounts.Select(a=>BankingRules.NormalizeIban(a.Iban)).Where(iban=>iban.Length>0).ToHashSet();
        foreach(var (account,summary) in summaries)
            foreach(var payment in summary.Payments)
                foreach(var id in payment.EntryIds)
                    (payment.Category=="savings"?savings:fixedPayments).Add((account,id));
    }

    internal bool IsFixed(Entry entry)=>fixedPayments.Contains((entry.AccountId,entry.Id));

    internal bool Includes(Entry entry)
    {
        if(entry.Pending)return false;
        bool own=!Mmi.IsDirectDebit(entry)&&(entry.MerchantSource=="own_account"||
            ownIbans.Contains(BankingRules.NormalizeIban(entry.CounterpartyIban)));
        if(own)return !unified;
        string kind=Mmi.Kind(entry);
        if(unified&&kind=="transfer")return false;
        return entry.Amount>=0||kind!="savings"&&!savings.Contains((entry.AccountId,entry.Id));
    }

    internal static MonthlyFlows For(BankData data,AppPreferences preferences,string? selected,DateOnly today)
    {
        var rows=data.Entries.ToLookup(e=>e.AccountId);
        return new(data.Accounts,selected==null,data.Accounts.Where(a=>selected==null||a.Id==selected)
            .Select(a=>(a.Id,RecurringSummary.Calculate(rows[a.Id],a,preferences.FinanceFor(a.Id),today,
                data.RecurringAssignments,data.Rules,data.StandingOrders.GetValueOrDefault(a.Id),data.Accounts))));
    }
}

internal sealed partial class MainWindow
{
    internal MonthlyFlows MonthClassification()=>new(data.Accounts,AllAccountsSelected,
        recurringCache.Select(pair=>(pair.Key,pair.Value)));
}
