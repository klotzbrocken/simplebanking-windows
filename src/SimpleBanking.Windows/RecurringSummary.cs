using System.Globalization;
namespace SimpleBanking;

internal sealed class AccountFinanceSettings
{
    public decimal SalaryAmount { get; set; }
    public int SalaryTolerance { get; set; } = 3;
    public decimal DispoLimit { get; set; }
    public int SalaryDay { get; set; } = 1;
    public int SalaryPreset { get; set; } = 2;
    public int EffectiveSalaryDay => SalaryPreset switch {0=>1,1=>15,_=>Math.Clamp(SalaryDay,1,31)};
}
internal sealed record RecurringSummary(decimal? Outstanding,decimal? BankFee,DateOnly? CycleEnd,IReadOnlyList<RecurringPayment> Payments,DateOnly? CycleStart=null,bool SalarySeen=false)
{
    internal static readonly RecurringSummary Unknown=new(null,null,null,[]);
    internal static RecurringSummary Calculate(IEnumerable<Entry> entries,Account account,AccountFinanceSettings settings,DateOnly today,IReadOnlyDictionary<string,string>? assignments=null,IReadOnlyList<AssignmentRule>? rules=null,
        StandingOrdersSnapshot? standingOrders=null,IReadOnlyList<Account>? accounts=null) {
        var history=entries.Where(e=>!e.Pending && e.AccountId==account.Id && e.Currency==account.Currency && e.Date>=today.AddYears(-2) && e.Date<=today).ToList();
        if(history.Count==0&&standingOrders==null)return Unknown;
        var payments=RecurringCosts.Analyze(history,account.BankName??account.Name).Select(p=>{
            var series=history.Where(entry=>p.EntryIds.Contains(entry.Id)).ToArray();
            if(RecurringEvidence.Ended(series,today))return null;
            string? action=RecurringAssignmentKeys.Find(assignments,account.Id,p.GroupKey)??AssignmentRules.Sorted(rules??[]).FirstOrDefault(r=>r.Recurring!=null&&series.Any(e=>AssignmentRules.Matches(r,e,p.Frequency)))?.Recurring;
            bool own=series.Any(entry=>entry.MerchantSource is "own_account" or "own_external");
            return action=="Ausschließen"?null:action=="Sparen"||(action==null&&own)?p with{Category="savings"}:p;
        }).OfType<RecurringPayment>().ToList();
        DateOnly? salary=history.Where(e=>e.Amount>0 && RecurringCosts.SalaryCredit(e)).Select(e=>(DateOnly?)e.Date).Max();
        var cycle=RecurringCosts.Cycle(settings.EffectiveSalaryDay,today,salary);
        if(standingOrders!=null)
        {
            var ownIbans=(accounts??[]).Select(item=>BankingRules.NormalizeIban(item.Iban)).Where(iban=>iban.Length>0).ToHashSet();
            foreach(var order in standingOrders.Orders.Where(item=>item.Currency==account.Currency))
            {
                if(order.Next(cycle.Start) is not {} due)continue;
                string iban=BankingRules.NormalizeIban(order.Iban??"");
                string name=AssignmentRules.Normalize(order.Recipient);
                bool Same(Entry entry)=>entry.Amount<0&&Math.Abs(-entry.Amount-order.Amount)<=.01m&&
                    (iban.Length>0?BankingRules.NormalizeIban(entry.CounterpartyIban)==iban:
                     AssignmentRules.Normalize(entry.BankCounterpartyName??entry.Merchant)==name);
                var matches=history.Where(Same).ToArray();
                var ids=matches.Select(entry=>entry.Id).ToHashSet();
                var previous=payments.Find(payment=>payment.EntryIds.Any(ids.Contains));
                string key=previous?.GroupKey??order.Recipient+"|"+iban+"|"+order.Amount.ToString(CultureInfo.InvariantCulture);
                if(RecurringAssignmentKeys.Find(assignments,account.Id,key)=="Ausschließen")continue;
                if(previous!=null)payments.Remove(previous);
                var recent=matches.Where(entry=>entry.Date>=cycle.Start&&Math.Abs(entry.Date.DayNumber-due.DayNumber)<=7).MaxBy(entry=>entry.Date);
                var frequency=order.Months switch{1=>PaymentFrequency.Monthly,3=>PaymentFrequency.Quarterly,12=>PaymentFrequency.Yearly,_=>PaymentFrequency.Irregular};
                string category=ownIbans.Contains(iban)||RecurringAssignmentKeys.Find(assignments,account.Id,key)=="Sparen"?"savings":RecurringCosts.Category(order.Recipient);
                payments.Add(new(order.Recipient,key,order.Amount,matches.Length,matches.Select(entry=>(entry.Date.Year,entry.Date.Month)).Distinct().Count(),
                    frequency,recent?.Date??cycle.Start.AddDays(-1),category,1,ids.ToArray(),due));
            }
        }
        var fee=payments.FirstOrDefault(p=>p.Category=="bankFees")?.AverageAmount;
        return new(RecurringCosts.LeftToPay(payments,cycle.Start,cycle.End),fee,cycle.End,payments,cycle.Start,salary.HasValue);
    }
    internal string Subtitle(int mode,decimal? balance,string currency,DateOnly today,bool unified=false) {
        string Money(decimal value)=>decimal.Round(value,0,MidpointRounding.AwayFromZero).ToString("N0",CultureInfo.GetCultureInfo("de-DE"))+" "+(currency=="EUR"?"€":currency);
        if(unified)mode=0;
        if(mode==3 && BankFee is {} fee)return "Bankgebühren "+Money(fee);
        if(mode is 1 or 2 && balance is {} knownBalance && Outstanding is {} due && CycleEnd is {} end && end>today) {
            decimal available=knownBalance-due;
            if(available<0)return Money(-available)+" überzogen bis "+end.ToString("dd.MM.");
            return mode==2?Money(available/(end.DayNumber-today.DayNumber))+"/Tag verfügbar":Money(available)+" bis "+end.ToString("dd.MM.");
        }
        return Outstanding is {} value ? value>.5m?"Fixkosten offen: "+Money(value):"Alle Fixkosten gebucht" : "";
    }
}

internal sealed partial class MainWindow
{
    internal RecurringSummary CalculateRecurring(IEnumerable<Entry> entries,Account account,DateOnly today)=>
        RecurringSummary.Calculate(entries,account,Preferences.FinanceFor(account.Id),today,data.RecurringAssignments,data.Rules,
            data.StandingOrders.GetValueOrDefault(account.Id),data.Accounts);
}
