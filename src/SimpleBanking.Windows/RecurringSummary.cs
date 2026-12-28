using System.Globalization;
namespace SimpleBanking;

internal sealed class AccountFinanceSettings
{
    public bool SalaryDayChosen {get;set;}
    public decimal Buffer {get;set;}
    public decimal SalaryAmount { get; set; }
    public int SalaryTolerance { get; set; } = 3;
    public decimal DispoLimit { get; set; }
    public int SalaryDay { get; set; } = 1;
    public int SalaryPreset { get; set; } = 2;
    public int EffectiveSalaryDay => SalaryPreset switch {0=>1,1=>15,_=>Math.Clamp(SalaryDay,1,31)};
}
internal sealed record RecurringSummary(decimal? Outstanding,decimal? BankFee,DateOnly? CycleEnd,IReadOnlyList<RecurringPayment> Payments,DateOnly? CycleStart=null,bool SalarySeen=false,CashForecast? Forecast=null,int? LearnedDay=null)
{
    internal static readonly RecurringSummary Unknown=new(null,null,null,[]);
    internal static RecurringSummary Calculate(IEnumerable<Entry> entries,Account account,AccountFinanceSettings settings,DateOnly today,IReadOnlyDictionary<string,string>? assignments=null,IReadOnlyList<AssignmentRule>? rules=null,
        StandingOrdersSnapshot? standingOrders=null,IReadOnlyList<Account>? accounts=null,DateOnly? lastSalary=null) {
        var rows=entries.Where(e=>e.AccountId==account.Id&&e.Currency==account.Currency&&e.Date>=today.AddYears(-2)).ToArray();
        var history=rows.Where(e=>!e.Pending&&e.Date<=today).ToList();
        var byId=history.ToLookup(e=>e.Id);
        var orderedRules=AssignmentRules.Sorted(rules??[]).Where(r=>r.Recurring!=null).ToArray();
        if(history.Count==0&&standingOrders==null&&!account.BalanceKnown)return Unknown;
        var payments=RecurringCosts.Analyze(history,account.BankName??account.Name,asOf:today).Select(p=>{
            var series=p.EntryIds.SelectMany(id=>byId[id]).ToArray();
            if(RecurringEvidence.Ended(series,today)||p.Frequency==PaymentFrequency.Quarterly&&series.Length<3)return null;
            string? action=RecurringAssignmentKeys.Find(assignments,account.Id,p.GroupKey)??orderedRules.FirstOrDefault(r=>series.Any(e=>AssignmentRules.Matches(r,e,p.Frequency)))?.Recurring;
            bool own=series.Any(entry=>entry.MerchantSource is "own_account" or "own_external");
            return action=="Ausschließen"?null:action=="Sparen"||(action==null&&own)?p with{Category="savings"}:p;
        }).OfType<RecurringPayment>().ToList();
        DateOnly? salary=history.Where(e=>e.Amount>0 && RecurringCosts.SalaryCredit(e)).Select(e=>(DateOnly?)e.Date).Max();
        var cycle=BankCalendar.SalaryCycle(history,settings,today,lastSalary);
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
                if(matches.Any(e=>RecurringAssignmentKeys.Find(assignments,account.Id,RecurringEvidence.Key(e,RecurringCosts.Merchant(e)))=="Ausschließen"))continue;
                var ids=matches.Select(entry=>entry.Id).ToHashSet();
                var previous=payments.Find(payment=>payment.EntryIds.Any(ids.Contains));
                string key=previous?.GroupKey??order.Recipient+"|"+iban+"|"+order.Amount.ToString(CultureInfo.InvariantCulture);
                var overrideAction=RecurringAssignmentKeys.Find(assignments,account.Id,key);
                if(overrideAction=="Ausschließen")continue;
                if(previous!=null)payments.Remove(previous);
                var recent=matches.Where(entry=>entry.Date>=cycle.Start&&Math.Abs(entry.Date.DayNumber-due.DayNumber)<=7).MaxBy(entry=>entry.Date);
                var frequency=(order.Days,order.Months) switch{
                    (7,_)=>PaymentFrequency.Weekly,(14,_)=>PaymentFrequency.Fortnightly,
                    (_,1)=>PaymentFrequency.Monthly,(_,2)=>PaymentFrequency.Bimonthly,(_,3)=>PaymentFrequency.Quarterly,
                    (_,6)=>PaymentFrequency.HalfYearly,(_,12)=>PaymentFrequency.Yearly,_=>PaymentFrequency.Irregular};
                overrideAction??=orderedRules.FirstOrDefault(r=>matches.Any(e=>AssignmentRules.Matches(r,e,frequency)))?.Recurring;
                if(overrideAction=="Ausschließen")continue;
                string category=ownIbans.Contains(iban)||overrideAction=="Sparen"?"savings":RecurringCosts.Category(order.Recipient);
                payments.Add(new(order.Recipient,key,order.Amount,matches.Length,matches.Select(entry=>(entry.Date.Year,entry.Date.Month)).Distinct().Count(),
                    frequency,recent?.Date??cycle.Start.AddDays(-1),category,1,ids.ToArray(),due,order.Day??order.Start.Day,order.End));
            }
        }
        var fee=payments.FirstOrDefault(p=>p.Category=="bankFees")?.AverageAmount;
        var forecast=CashForecast.Create(account,rows,payments,today,cycle.End,cycle.Missing,settings);
        var outstanding=-forecast.Year.Where(e=>e.Date<forecast.Horizon&&!e.Savings&&e.Amount<0).Sum(e=>e.Amount);
        return new(outstanding,fee,cycle.End,payments,cycle.Start,salary.HasValue,forecast,cycle.Learned);
    }
    internal string Subtitle(int mode,decimal? balance,string currency,DateOnly today,bool unified=false) {
        string Money(decimal value)=>decimal.Round(value,0,MidpointRounding.AwayFromZero).ToString("N0",CultureInfo.GetCultureInfo("de-DE"))+" "+(currency=="EUR"?"€":currency);
        if(unified)mode=0;
        if(Forecast?.End<=today)return "Geldeingang noch nicht da";
        if(mode==3 && BankFee is {} fee)return "Bankgebühren "+Money(fee);
        if(mode is 1 or 2 && balance is {} knownBalance && Outstanding is {} due && CycleEnd is {} end && end>today) {
            decimal available=Forecast?.Free??knownBalance-due;
            if(available<0)return Money(-available)+" überzogen bis "+end.ToString("dd.MM.");
            return mode==2?(Forecast?.Budget is {} budget?UiFormat.Money(budget,currency):Money(decimal.Floor(available/(end.DayNumber-today.DayNumber))))+"/Tag frei":Money(available)+" frei bis "+end.ToString("dd.MM.");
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
