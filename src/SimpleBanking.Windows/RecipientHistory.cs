namespace SimpleBanking;
internal sealed record RecipientCandidate(string Name,string Iban,decimal Amount,string Purpose,int Frequency,DateOnly LastDate)
{
    public override string ToString()=>Name+" · "+(BankArtwork.InstitutionName(Iban)??"Bank")+" · "+Iban;
    internal TransferDraft Draft(string accountId)=>new(accountId,Name,Iban,Amount,Purpose);
}
internal static class RecipientHistory
{
    internal static RecipientCandidate[] Candidates(IEnumerable<Entry> entries,string accountId,string? sourceIban=null)=>entries
        .Where(e=>e.AccountId==accountId&&e.Currency=="EUR"&&!e.Pending&&e.Amount<0&&BankingRules.ValidIban(e.CounterpartyIban)&&BankingRules.NormalizeIban(e.CounterpartyIban)!=sourceIban)
        .Select(e=>new{Entry=e,Name=(e.BankCounterpartyName??e.OriginalMerchant??e.Merchant).Trim(),Iban=BankingRules.NormalizeIban(e.CounterpartyIban)})
        .Where(x=>x.Name.Length>=2&&x.Name!="Unbekannt")
        .GroupBy(x=>x.Iban)
        .OrderByDescending(g=>g.Count(x=>!Mmi.IsDirectDebit(x.Entry)&&!RecurringCosts.StandingOrder(x.Entry)))
        .ThenByDescending(g=>g.Count()).ThenByDescending(g=>g.Max(x=>x.Entry.Date))
        .Select(g=>{var recent=g.OrderByDescending(x=>x.Entry.Date).First();var mode=g.GroupBy(x=>-x.Entry.Amount).OrderByDescending(v=>v.Count()).ThenByDescending(v=>v.Max(x=>x.Entry.Date)).First().Key;return new RecipientCandidate(recent.Name,g.Key,mode,recent.Entry.Purpose,g.Count(),recent.Entry.Date);})
        .Take(100).ToArray();
}
