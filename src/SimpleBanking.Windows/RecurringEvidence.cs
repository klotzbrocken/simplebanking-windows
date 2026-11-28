using System.Text.RegularExpressions;

namespace SimpleBanking;

internal sealed record RecurringPriceChange(decimal Previous,decimal Current,DateOnly Since);

internal static partial class RecurringEvidence
{
    [GeneratedRegex(@"\b(?:kundennr\.?|kdnr\.?|vertragsnr\.?|vertrag|police)\s*[:#.]?\s*([a-z0-9-]*\d{6}[a-z0-9-]*)\b",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)]
    private static partial Regex ContractPattern();

    [GeneratedRegex(@"\b(?=[a-z0-9-]*[a-z])(?=[a-z0-9-]*\d{6})[a-z0-9-]{7,}\b",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)]
    private static partial Regex BareContractPattern();

    [GeneratedRegex(@"\b(?:monatlich|monthly)\b",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)]
    private static partial Regex MonthlyPattern();

    internal static string Mandate(Entry entry)
    {
        static string Key(string value)=>string.Concat(value.Where(char.IsLetterOrDigit)).ToUpperInvariant();
        return Key(entry.MandateId);
    }

    internal static string Key(Entry entry,string merchant)
    {
        string iban=BankingRules.NormalizeIban(entry.CounterpartyIban);
        if(iban.Length>0&&(Mmi.Kind(entry)=="transfer"||entry.MerchantSource is "own_external" or "own_external_expense"))return merchant+"|"+iban;
        if(entry.BankCounterpartyName is {} party&&RecurringCosts.IsPaymentProcessor(party)&&!RecurringCosts.IsPaymentProcessor(merchant))
            return merchant+"|agg";
        string mandate=Mandate(entry);
        if(mandate.Length>0)
        {
            string creditor=string.Concat(entry.CreditorId.Where(char.IsLetterOrDigit)).ToUpperInvariant();
            return merchant+"|MREF:"+creditor+":"+mandate;
        }
        var contract=ContractPattern().Match(entry.Purpose+" "+entry.AdditionalInformation);
        if(contract.Success)return merchant+"|"+contract.Groups[1].Value.ToUpperInvariant();
        return RecurringCosts.Category(merchant)!="other"||iban.Length==0?merchant:merchant+"|"+iban[^Math.Min(8,iban.Length)..];
    }

    internal static bool ExplicitlyMonthly(Entry entry)=>MonthlyPattern().IsMatch(entry.Purpose);

    internal static bool Ended(DateOnly last,PaymentFrequency frequency,DateOnly today)
    {
        int days=frequency switch {PaymentFrequency.Monthly=>62,PaymentFrequency.Quarterly=>183,PaymentFrequency.Yearly=>731,_=>0};
        return days>0&&today.DayNumber-last.DayNumber>days;
    }

    internal static bool Ended(IReadOnlyList<Entry> entries,DateOnly today)
    {
        if(entries.Count<2)return false;
        var gaps=Gaps(entries);
        double interval=gaps.Length==0?31:gaps.Average();
        return today.DayNumber-entries.Max(entry=>entry.Date).DayNumber>Math.Max(62,2*interval);
    }

    internal static bool Monthly(IReadOnlyList<int> gaps)
    {
        static bool Fits(IEnumerable<int> values)
        {
            int total=0,hits=0,single=0;
            foreach(int gap in values)
            {
                total++;
                if(Math.Abs(gap-30.44)<=5){hits++;single++;}
                else if(Math.Abs(gap-60.88)<=5||Math.Abs(gap-91.32)<=5)hits++;
            }
            return total>=2&&hits*4>=total*3&&single*2>=total;
        }
        return Fits(gaps)||(gaps.Count>=4&&Fits(gaps.TakeLast(4)));
    }

    static int[] Gaps(IEnumerable<Entry> rows)
    {
        var dates=rows.Select(entry=>entry.Date).Distinct().Order().ToArray();
        return dates.Zip(dates.Skip(1),(a,b)=>b.DayNumber-a.DayNumber).ToArray();
    }

    static string MandateGroup(Entry entry)
    {
        string mandate=Mandate(entry);
        string creditor=string.Concat(entry.CreditorId.Where(char.IsLetterOrDigit)).ToUpperInvariant();
        return mandate.Length>0?creditor+":"+mandate:"";
    }

    static IEnumerable<(string Key,Entry[] Rows)> GroupContracts(IEnumerable<Entry> source,Func<Entry,string> key)
    {
        var groups=source.GroupBy(key).ToDictionary(group=>group.Key,group=>group.OrderBy(entry=>entry.Date).ToArray());
        var withMandate=groups.Keys.Where(name=>name.Contains("|MREF:",StringComparison.Ordinal))
            .GroupBy(name=>name.Split('|')[0]).ToDictionary(group=>group.Key,group=>group.Take(2).ToArray());
        foreach(string plain in groups.Keys.Where(name=>!name.Contains("|MREF:",StringComparison.Ordinal)).ToArray())
        {
            if(plain.EndsWith("|agg",StringComparison.Ordinal)||RecurringCosts.IsPaymentProcessor(plain))continue;
            string merchant=plain.Split('|')[0];
            if(!withMandate.TryGetValue(merchant,out var enriched)||enriched.Length!=1||!groups[plain].All(entry=>Mandate(entry).Length==0))continue;
            groups[enriched[0]]=groups[enriched[0]].Concat(groups[plain]).OrderBy(entry=>entry.Date).ToArray();
            groups.Remove(plain);
        }
        var confirmed=groups.Where(pair=>!pair.Key.EndsWith("|agg",StringComparison.Ordinal)&&!RecurringCosts.IsPaymentProcessor(pair.Key))
            .Select(pair=>(pair.Key,Mandates:pair.Value.Select(MandateGroup).Where(value=>value.Length>0).Distinct().Take(2).ToArray()))
            .Where(pair=>pair.Mandates.Length==1)
            .GroupBy(pair=>(Mandate:pair.Mandates[0],Name:FirstWord(pair.Key))).ToArray();
        foreach(var same in confirmed.Where(group=>group.Key.Name.Length>0&&group.Count()>1))
        {
            var ordered=same.Select(pair=>pair.Key).OrderByDescending(name=>groups[name].Length).ThenBy(name=>name,StringComparer.Ordinal).ToArray();
            groups[ordered[0]]=ordered.SelectMany(name=>groups[name]).OrderBy(entry=>entry.Date).ToArray();
            foreach(string alternative in ordered.Skip(1))groups.Remove(alternative);
        }
        foreach(var group in groups)
        {
            var contracts=group.Value.Select(entry=>BareContractPattern().Match(entry.Purpose)).ToArray();
            if(group.Value.Length>=4&&contracts.All(match=>match.Success))
            {
                var confirmedContracts=group.Value.Zip(contracts,(entry,match)=>(entry,Code:match.Value.ToUpperInvariant()))
                    .GroupBy(item=>item.Code).ToArray();
                if(confirmedContracts.Length>1&&confirmedContracts.All(items=>items.Count()>=2))
                {
                    foreach(var items in confirmedContracts)yield return (group.Key+"|"+items.Key,items.Select(item=>item.entry).ToArray());
                    continue;
                }
            }
            yield return (group.Key,group.Value);
        }
    }

    static string FirstWord(string key)
    {
        var word=string.Concat(key.ToLowerInvariant().TrimStart().TakeWhile(char.IsLetter));
        return word.Replace("ä","ae").Replace("ö","oe").Replace("ü","ue").Replace("ß","ss");
    }

    internal static IEnumerable<(string Key,Entry[] Rows)> Series(IEnumerable<Entry> source,Func<Entry,string> key)
    {
        foreach(var group in GroupContracts(source,key))
        {
            var rows=group.Rows;
            bool overlaps=rows.GroupBy(entry=>(entry.Date.Year,entry.Date.Month)).Any(month=>month.Count()>1);
            if(!overlaps||(!group.Key.EndsWith("|agg",StringComparison.Ordinal)&&
                rows.Select(MandateGroup).Where(value=>value.Length>0).Distinct().Take(2).Count()==1))
            {
                yield return group;
                continue;
            }
            var available=rows.ToHashSet();
            var cores=new List<(decimal Amount,List<Entry> Rows)>();
            var prices=rows.GroupBy(entry=>entry.Amount).Select(price=>(price.Key,Dates:price.GroupBy(entry=>entry.Date).ToArray(),Gaps:Gaps(price))).ToArray();
            bool hasEstablishedSeries=prices.Any(price=>Monthly(price.Gaps));
            foreach(var price in prices.OrderBy(item=>item.Key))
            {
                var dates=price.Dates;
                int[] gaps=price.Gaps;
                if(!Monthly(gaps)&&(hasEstablishedSeries||gaps.Length!=1||gaps[0] is <25 or >35))continue;
                int multiplicity=dates.GroupBy(day=>day.Count()).OrderByDescending(count=>count.Count()).ThenBy(count=>count.Key).First().Key;
                for(int index=0;index<multiplicity;index++)
                {
                    var core=dates.Where(day=>day.Count()>index).Select(day=>day.ElementAt(index)).ToList();
                    if(core.Count<2)continue;
                    available.ExceptWith(core);
                    cores.Add((price.Key,core));
                }
            }
            if(cores.Count==0){yield return group;continue;}
            for(int index=0;index<cores.Count;index++)
            {
                var core=cores[index];
                Extend(core.Rows,available,-1);
                Extend(core.Rows,available,1);
                string suffix=Math.Abs(core.Amount).ToString("0.00",System.Globalization.CultureInfo.InvariantCulture);
                if(cores.Count(other=>other.Amount==core.Amount)>1)suffix+="-"+(cores.Take(index).Count(other=>other.Amount==core.Amount)+1);
                yield return (cores.Count==1?group.Key:group.Key+"|"+suffix,core.Rows.OrderBy(entry=>entry.Date).ToArray());
            }
        }
    }

    static void Extend(List<Entry> core,HashSet<Entry> available,int direction)
    {
        static bool InWindow(Entry entry,Entry anchor,int step)=>Math.Abs(entry.Date.DayNumber-anchor.Date.DayNumber-step*30.44)<=7;
        while(true)
        {
            var anchor=direction<0?core.MinBy(entry=>entry.Date)!:core.MaxBy(entry=>entry.Date)!;
            decimal basis=Math.Abs(anchor.Amount);
            var next=available.Where(entry=>InWindow(entry,anchor,direction))
                .Where(entry=>direction<0?Math.Abs(entry.Amount-anchor.Amount)<basis*.20m:
                    entry.Amount==anchor.Amount||(Math.Abs(entry.Amount)>=basis*.5m&&Math.Abs(entry.Amount)<=basis*2&&
                    available.Any(later=>later.Amount==entry.Amount&&InWindow(later,entry,1))))
                .OrderBy(entry=>Math.Abs(entry.Amount-anchor.Amount)).ThenBy(entry=>entry.Date).ThenBy(entry=>entry.Id,StringComparer.Ordinal).FirstOrDefault();
            if(next==null)return;
            available.Remove(next);
            core.Add(next);
        }
    }

    internal static decimal CurrentPrice(IReadOnlyList<Entry> rows)
    {
        decimal latest=-rows[^1].Amount;
        if(rows.Count>=3&&-rows[^2].Amount!=latest&&-rows[^2].Amount==-rows[^3].Amount)return -rows[^2].Amount;
        return latest;
    }

    internal static RecurringPriceChange? PriceChange(IReadOnlyList<Entry> rows)
    {
        if(rows.Count<3)return null;
        decimal current=decimal.Round(-rows[^1].Amount,2);
        int start=rows.Count-1;
        while(start>0&&decimal.Round(-rows[start-1].Amount,2)==current)start--;
        if(start==0||rows.Count-start<2)return null;
        decimal previous=decimal.Round(-rows[start-1].Amount,2);
        return previous>0&&Math.Abs(current-previous)/previous>=.01m?new(previous,current,rows[start].Date):null;
    }
}
