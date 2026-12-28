using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
namespace SimpleBanking;

public sealed record RuleCondition(string Field,string Operator,string Value,bool Or=false);
public sealed record AssignmentRule(string Id,bool Enabled,int Priority,List<RuleCondition> Conditions,string? Category,string? Recurring=null,HashSet<string>? Accounts=null);
internal static class AssignmentRules
{
    internal static string Normalize(string value)=>string.Concat(value.Normalize(NormalizationForm.FormD).Where(c=>CharUnicodeInfo.GetUnicodeCategory(c)!=UnicodeCategory.NonSpacingMark)).ToLowerInvariant().Trim();
    internal static bool Matches(AssignmentRule rule,Entry e,PaymentFrequency? cadence=null) {
        if(rule.Accounts!=null&&!rule.Accounts.Contains(e.AccountId))return false;
        bool Test(RuleCondition c) {
            if(c.Field=="Betrag") {
                if(!decimal.TryParse(c.Value.Replace(',','.'),NumberStyles.Number,CultureInfo.InvariantCulture,out var n))return false;
                return c.Operator switch {"="=>Math.Abs(Math.Abs(e.Amount)-n)<.005m,">"=>Math.Abs(e.Amount)>n,"<"=>Math.Abs(e.Amount)<n,_=>false};
            }
            if(c.Field=="Intervall")return cadence!=null && c.Value==Subscriptions.Frequency(cadence.Value);
            string text=c.Field switch {"Händler"=>RecurringCosts.Merchant(e),"Empfänger"=>e.Amount<0?e.BankCounterpartyName??e.Merchant:"","Absender"=>e.Amount>0?e.BankCounterpartyName??e.Merchant:"","Zweck"=>e.Purpose+" "+e.AdditionalInformation,"E2E-ID"=>e.EndToEndId,"Buchungsart"=>e.Amount<0?"Zahlung":"Eingang",_=>e.Merchant+" "+e.Purpose+" "+e.AdditionalInformation+" "+e.EndToEndId};
            text=Normalize(text);string target=Normalize(c.Value);if(target.Length==0)return false;
            return c.Operator switch {"enthält"=>text.Contains(target),"enthält nicht"=>!text.Contains(target),"ist"=>text==target,"ist nicht"=>text!=target,_=>false};
        }
        if(rule.Conditions.Count==0)return false;bool result=Test(rule.Conditions[0]);
        foreach(var c in rule.Conditions.Skip(1))result=c.Or?result|Test(c):result&Test(c);return result;
    }
    internal static IEnumerable<AssignmentRule> Sorted(IEnumerable<AssignmentRule> rules)=>rules.Where(r=>r is {Enabled:true,Conditions.Count:>0}&&r.Conditions.All(c=>c?.Field!=null&&c.Operator!=null&&c.Value!=null)).OrderBy(r=>r.Priority);
    internal static string Summary(AssignmentRule rule)=>"Wenn "+string.Join(" ",rule.Conditions.Select((c,i)=>(i==0?"":c.Or?"ODER ":"UND ")+c.Field+" "+c.Operator+" „"+c.Value+"“"))+" → "+string.Join(" + ",new[]{rule.Category,rule.Recurring}.Where(s=>!string.IsNullOrEmpty(s)));
}
internal sealed record Subscription(string Id,string Name,decimal Average,decimal LastAmount,DateOnly LastDate,PaymentFrequency Cadence,int Confidence,string Category,string Tab,IReadOnlyList<Entry> Entries,string? CancellationUrl=null,string? SourceAccountId=null,RecurringPriceChange? PriceChange=null) {
    internal decimal Monthly=>BankCalendar.Monthly(Average,Cadence);
    internal string AccountId=>SourceAccountId??Entries[0].AccountId;
}
internal static class Subscriptions
{
    internal sealed record Cancellation(string[] Keywords,string Name,string Url,string? Note);
    static readonly Cancellation[] cancellation=Load();
    static Cancellation[] Load(){using var stream=typeof(Subscriptions).Assembly.GetManifestResourceStream("SimpleBanking.Cancellation.json")!;return System.Text.Json.JsonSerializer.Deserialize<Cancellation[]>(stream)!;}
    internal static string Frequency(PaymentFrequency frequency)=>frequency switch{PaymentFrequency.Weekly=>"Wöchentlich",PaymentFrequency.Fortnightly=>"Alle zwei Wochen",PaymentFrequency.Bimonthly=>"Zweimonatlich",PaymentFrequency.HalfYearly=>"Halbjährlich",PaymentFrequency.Monthly=>"Monatlich",PaymentFrequency.Quarterly=>"Vierteljährlich",PaymentFrequency.Yearly=>"Jährlich",_=>"Unregelmäßig"};
    internal static List<Subscription> ForAccount(IEnumerable<Entry> source,Account account,RecurringSummary summary,
        IReadOnlyList<AssignmentRule>? rules=null,IReadOnlyDictionary<string,string>? assignments=null)
    {
        var rows=source.Where(entry=>entry.AccountId==account.Id&&entry.Currency==account.Currency).ToArray();
        var items=Detect(rows,account.BankName??account.Name,rules,assignments);
        foreach(var contract in summary.Payments.Where(payment=>payment.ContractDue.HasValue))
        {
            var ids=contract.EntryIds.ToHashSet();
            var previous=items.Find(item=>item.Id==contract.GroupKey||item.Entries.Any(entry=>ids.Contains(entry.Id)));
            if(previous!=null)items.Remove(previous);
            var history=rows.Where(entry=>ids.Contains(entry.Id)).Concat(previous?.Entries??[]).DistinctBy(entry=>entry.Id).OrderBy(entry=>entry.Date).ToArray();
            string tab=RecurringAssignmentKeys.Find(assignments,account.Id,contract.GroupKey)??(contract.Category=="savings"?"Sparen":"Verbindlichkeiten");
            items.Add(new(contract.GroupKey,contract.Merchant,contract.AverageAmount,contract.AverageAmount,
                history.LastOrDefault()?.Date??contract.LastDate,contract.Frequency,99,contract.Category,tab,history,previous?.CancellationUrl,account.Id));
        }
        var today=DateOnly.FromDateTime(DateTime.Today);
        return items.Where(item=>item.SourceAccountId!=null||!(item.Entries.Count>=2?
            RecurringEvidence.Ended(item.Entries,today):RecurringEvidence.Ended(item.LastDate,item.Cadence,today)))
            .OrderByDescending(item=>item.Average).ToList();
    }
    internal static List<Subscription> Detect(IEnumerable<Entry> source,string? bankName=null,IReadOnlyList<AssignmentRule>? rules=null,IReadOnlyDictionary<string,string>? assignments=null) {
        var list=source.Where(e=>!e.Pending&&e.Date<=DateOnly.FromDateTime(DateTime.Today)&&e.Amount<0&&
            (e.MerchantSource is "own_account" or "own_external" or "own_external_expense"||!new[]{"erstattung","retoure","umbuchung","übertrag auf konto"}.Any(e.Purpose.ToLowerInvariant().Contains))).ToList();
        string Group(Entry e){
            if(RecurringCosts.BankFee(e,bankName))return "Bankgebühren";
            return RecurringEvidence.Key(e,RecurringCosts.Merchant(e));
        }
        var result=new List<Subscription>();
        foreach(var group in RecurringEvidence.Series(list,Group)) {
            var rows=group.Rows;bool standing=rows.Any(RecurringCosts.StandingOrder);if(rows.Length<2&&!standing)continue;
            string name=group.Key.Split('|')[0],lower=name.ToLowerInvariant(),category=RecurringCosts.Category(name);
            if(RecurringCosts.IsPaymentProcessor(name)&&!rows.Any(entry=>entry.MerchantSource is "own_account" or "own_external" or "own_external_expense"))continue;
            decimal avg=rows.Average(e=>-e.Amount),dev=rows.Max(e=>Math.Abs(-e.Amount-avg)),variance=dev/avg;
            var gaps=rows.Zip(rows.Skip(1)).Select(p=>p.Second.Date.DayNumber-p.First.Date.DayNumber).ToArray();
            if(category=="bankFees" && (rows.Length<2||dev>=.01m||gaps.Any(d=>d<20||d>100)))continue;
            decimal limit=category=="finance"?5000:category is "insurance" or "utilities"?2000:new[]{"wohnungsbau","mietverwaltung","hausverwaltung"}.Any(lower.Contains)?3000:600;
            bool mandate=rows.All(e=>RecurringEvidence.Mandate(e).Length>0);
            bool explicitMonthly=rows.Any(RecurringEvidence.ExplicitlyMonthly);
            if(standing||explicitMonthly||mandate||(rows.Length>=3&&variance<=.05m))limit=Math.Max(limit,5000);if(avg>limit)continue;
            bool amountOK=variance<=(category is "telecom" or "transport" or "finance" or "insurance" or "utilities"?.30m:.15m)||dev<=2;
            double interval=gaps.Length>0?gaps.Average():0;
            bool monthly=RecurringEvidence.Monthly(gaps)||gaps.Length==1&&interval is >=25 and <=35||explicitMonthly;
            var cancel=cancellation.FirstOrDefault(c=>c.Keywords.Any(keyword=>RecurringCosts.Word(name+" "+rows[0].Purpose,keyword)));
            bool similar=rows.Select(e=>e.Purpose.ToLowerInvariant().Split(' ',StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()).Where(s=>!string.IsNullOrEmpty(s)).Distinct().Count()<=2;
            int score=3+(rows.Length>=3?3:0)+(monthly?3:0)+(amountOK?2:-3)+(similar?2:0)+(cancel!=null||category is "streaming" or "software" or "membership" or "telecom" or "finance" or "insurance" or "utilities"?2:0)+(rows.Max(e=>e.Date.Day)-rows.Min(e=>e.Date.Day)<=5?1:0)+(!monthly&&gaps.Length>0?-2:0)+(standing?3:0);
            if(mandate&&monthly)score=Math.Max(score,10);
            if(score<7)continue;
            string tab=category switch {"finance"=>"Sparen","bankFees" or "insurance" or "utilities"=>"Verbindlichkeiten","telecom" or "transport"=>"Verträge","membership" when new[]{"mcfit","clever fit","cleverfit","urban sports","fitx","fitness first","kieser","yoga","pilates","holmes place","john reed","sportstudio","fitnessclub","crossfit","anytime fitness"}.Any(lower.Contains)=>"Verträge",_=>new[]{"versicherung","krankenkasse","aok","barmer","debeka","stadtwerke","eon ","rwe","vattenfall","enpal","wohnungsbau","mietverwaltung","hausverwaltung","mietvertrag","kreditrate","kreditabrechnung","miete"}.Any(lower.Contains)?"Verbindlichkeiten":"Abos"};
            var cadence=monthly?PaymentFrequency.Monthly:interval is >=85 and <=100?PaymentFrequency.Quarterly:
                interval is >=350 and <=380?PaymentFrequency.Yearly:PaymentFrequency.Irregular;
            string? action=RecurringAssignmentKeys.Find(assignments,rows[0].AccountId,group.Key)??AssignmentRules.Sorted(rules??[]).FirstOrDefault(r=>r.Recurring!=null&&rows.Any(e=>AssignmentRules.Matches(r,e,cadence)))?.Recurring;
            if(action=="Ausschließen")continue;
            if(Regex.IsMatch(name+" "+rows[^1].Purpose,@"\b(kreditrate|darlehensrate|tilgung|dkv|alteos|r(?:ü|ue)ckzahlung.*kredit)\b",RegexOptions.IgnoreCase))tab="Verbindlichkeiten";
            if(rows.Any(entry=>entry.MerchantSource is "own_account" or "own_external"))tab="Sparen";
            if(Regex.IsMatch(rows[^1].Purpose,@"unterhalt(?!ung)",RegexOptions.IgnoreCase))tab="Verbindlichkeiten";
            if(rows.Any(entry=>entry.MerchantSource=="own_external_expense"))tab="Verbindlichkeiten";
            if(action!=null){tab=action;score=Math.Max(score,10);}
            var price=RecurringEvidence.CurrentPrice(rows);
            result.Add(new(group.Key,cancel?.Name??name,rows.Length>=4&&rows[^1].Amount==rows[^2].Amount?price:avg,
                price,rows[^1].Date,cadence,score,category,tab,rows,tab is "Abos" or "Verträge"?cancel?.Url:null,
                PriceChange:RecurringEvidence.PriceChange(rows)));
        }
        return result.OrderByDescending(s=>s.Average).ToList();
    }
}
internal sealed record Mmi(decimal Income,decimal Expenses,decimal Savings,decimal Balance,decimal Months) {
    internal double SavingsRate=>Income>0?Math.Clamp((double)((Income-Expenses)/Income),-1,1):0;
    internal double Buffer=>Expenses>0?Math.Max(0,(double)(Balance/(Expenses/Math.Max(1,Months)))):Balance>0?double.PositiveInfinity:0;
    internal double Score {get{double[] x=[0,.25,.5,1,3,6],y=[0,.15,.30,.55,.85,1];double b=Buffer>=6?1:0;for(int i=1;i<x.Length;i++)if(Buffer<=x[i]){b=y[i-1]+(Buffer-x[i-1])/(x[i]-x[i-1])*(y[i]-y[i-1]);break;}return Math.Min(1,b+Math.Max(0,SavingsRate)*.15);}}
    internal string Rating=>Expenses<=0||Months<.9m?"Zu wenig Daten":Score<.15?"Kritisch":Score<.30?"Angeschlagen":Score<.55?"Solide":Score<.85?"Gesund":"Exzellent";
    internal static string Kind(Entry e) {
        string text=(e.Purpose+" "+e.AdditionalInformation+" "+(e.Amount<0?e.BankCounterpartyName??e.Merchant:"")).ToLowerInvariant();
        if(e.MerchantSource=="own_external")return "savings";
        if(e.MerchantSource=="own_external_expense")return "expense";
        if(!IsDirectDebit(e)&&(e.MerchantSource=="own_account"||e.PurposeCode=="XBND"||text.Contains("umbuchung")||text.Contains("übertrag")))return "transfer";
        if(e.Amount>0)return new[]{"erstattung","rücküberweisung","rückbuchung","refund","storno","cashback","korrektur","retoure"}.Any(text.Contains)?"refund":"income";
        return new[]{"sparplan","etf","wertpapierdepot","vorsorge","riester","rürup","fondssparplan","invest","tagesgeld","festgeld","wertpapier"}.Any(word=>BankingRules.WordMatch(text,word))?"savings":"expense";
    }
    internal static bool IsDirectDebit(Entry e)=>e.PurposeCode=="DBIT"||
        e.BankTransactionCode.Contains("/RDDT",StringComparison.Ordinal)||e.BankTransactionCode.Contains("/ESDD",StringComparison.Ordinal)||
        e.BankTransactionCode.Contains("DDT",StringComparison.OrdinalIgnoreCase)||
        e.AdditionalInformation.Contains("LASTSCHRIFT",StringComparison.OrdinalIgnoreCase)||
        e.AdditionalInformation.Contains("EINZUG",StringComparison.OrdinalIgnoreCase);
    internal static Mmi Calculate(IEnumerable<Entry> entries,decimal balance,int period,DateOnly today,IEnumerable<Subscription> subscriptions,bool includeSavings=true) {
        var tagged=subscriptions.Where(s=>s.Tab=="Sparen").SelectMany(s=>s.Entries).Select(e=>e.AccountId+"/"+e.Id).ToHashSet();
        var cutoff=period==0?today.AddMonths(-1):period==1?today.AddMonths(-3):new DateOnly(today.Year,1,1);
        var rows=entries.Where(e=>!e.Pending&&e.Date>=cutoff&&e.Date<=today).ToList();bool Tagged(Entry e)=>tagged.Contains(e.AccountId+"/"+e.Id);
        decimal span=rows.Count==0?0:Math.Min(period==0?1:period==1?3:today.Month,(today.DayNumber-rows.Min(e=>e.Date.DayNumber)+1)/30.4375m);
        return new(rows.Where(e=>Kind(e)=="income").Sum(e=>e.Amount),rows.Where(e=>Kind(e)=="expense"&&!Tagged(e)).Sum(e=>Math.Abs(e.Amount)),includeSavings?rows.Where(e=>Kind(e)=="savings"||(Kind(e)=="expense"&&Tagged(e))).Sum(e=>Math.Abs(e.Amount)):0,balance,span);
    }
}
internal sealed record MoneyAgeResult(double? Days,int Samples,int Total,int Uncovered,double? Previous,double? Minimum=null,double? Maximum=null) {
    internal string Band=>Days is not {} d?"Noch keine Daten":d<15?"Eingang zu Ausgang":d<30?"Solide, aber eng":d<60?"Du hast Puffer":"Du lebst einen Monat voraus";
    internal static MoneyAgeResult Calculate(IEnumerable<Entry> entries,int size=10) {
        var funds=new LinkedList<(DateOnly Date,decimal Amount)>();var ages=new List<double>();int total=0,uncovered=0;
        foreach(var e in entries.Where(e=>!e.Pending&&e.Date<=DateOnly.FromDateTime(DateTime.Today)).OrderBy(e=>e.Date)) {
            if(e.Amount>0){funds.AddLast((e.Date,e.Amount));continue;}if(e.Amount==0)continue;
            total++;decimal remaining=-e.Amount,weighted=0,consumed=0;
            while(remaining>0&&funds.First is {} first){decimal take=Math.Min(first.Value.Amount,remaining);weighted+=take*Math.Max(0,e.Date.DayNumber-first.Value.Date.DayNumber);consumed+=take;remaining-=take;if(take==first.Value.Amount)funds.RemoveFirst();else first.Value=(first.Value.Date,first.Value.Amount-take);}
            if(consumed>0)ages.Add((double)(weighted/consumed));if(remaining>0)uncovered++;
        }
        var window=ages.TakeLast(Math.Max(1,size)).ToArray();var previous=ages.Take(ages.Count-window.Length).TakeLast(Math.Max(1,size)).ToArray();
        return new(window.Length>0?window.Average():null,window.Length,total,uncovered,previous.Length>0?previous.Average():null,window.Length>0?window.Min():null,window.Length>0?window.Max():null);
    }
}
