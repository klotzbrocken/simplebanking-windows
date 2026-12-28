namespace SimpleBanking;

internal static class BankCalendar
{
    internal static bool IsOpen(DateOnly date)
    {
        if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ||
            (date.Month,date.Day) is (1,1) or (5,1) or (12,25) or (12,26)) return false;
        // Gregorian Easter. TARGET also closes on Good Friday and Easter Monday.
        int year=date.Year, a=year%19, b=year/100, c=year%100;
        int h=(19*a+b-b/4-(b-(b+8)/25+1)/3+15)%30;
        int l=(32+2*(b%4)+2*(c/4)-h-c%4)%7;
        int p=h+l-7*((a+11*h+22*l)/451)+114;
        var easter=new DateOnly(year,p/31,p%31+1);
        return date!=easter.AddDays(-2)&&date!=easter.AddDays(1);
    }

    internal static DateOnly OpenDay(DateOnly date,int direction=1)
    {
        while(!IsOpen(date)) date=date.AddDays(direction);
        return date;
    }

    internal static DateOnly InMonth(DateOnly month,int day) =>
        new(month.Year,month.Month,Math.Min(day,DateTime.DaysInMonth(month.Year,month.Month)));

    internal static bool WeekendBookings(IEnumerable<Entry> rows)
    {
        int count=0, weekend=0;
        foreach(var row in rows.Where(row=>!row.Pending))
        {
            count++;
            if(row.Date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) weekend++;
        }
        return count>0 && weekend*20>=count;
    }

    internal static (DateOnly Start, DateOnly End, bool Missing, int? Learned) SalaryCycle(
        IEnumerable<Entry> rows, AccountFinanceSettings settings, DateOnly today, DateOnly? lastSalary=null)
    {
        var salaries=rows.Where(e=>!e.Pending&&e.Date<=today&&e.Amount>0&&RecurringCosts.SalaryCredit(e))
            .GroupBy(e=>(e.Date.Year,e.Date.Month)).Select(g=>g.MaxBy(e=>e.Amount)!.Date)
            .OrderDescending().Take(6).ToArray();
        if(lastSalary.HasValue)salaries=[lastSalary.Value];
        int day=settings.EffectiveSalaryDay;
        int? learned=null;
        if(salaries.Length>=3 && salaries[0]>today.AddDays(-62))
        {
            int observed=salaries.Max(d=>d.Day);
            if((!settings.SalaryDayChosen&&settings.SalaryDay==1&&settings.SalaryPreset==2) || Math.Abs(observed-day)<=5) day=(learned=observed).Value;
        }
        DateOnly Payday(int offset)=>OpenDay(InMonth(today.AddMonths(offset),day),-1);
        var dates=Enumerable.Range(-2,6).Select(Payday).ToArray();
        int index=Array.FindLastIndex(dates,d=>d<=today);
        var start=dates[index];
        var end=dates[index+1];
        if(salaries.Length>0)
        {
            var last=salaries[0];
            if(last>=end.AddDays(-Math.Max(5,settings.SalaryTolerance)))
                return (last,dates[index+2],false,learned);
            if(last>=start.AddDays(-Math.Max(5,settings.SalaryTolerance))) start=last;
            else if(last>=start.AddDays(-45) && today<=start.AddDays(5))
                return (last,start,true,learned);
        }
        return (start,end,false,learned);
    }

    internal static bool FutureTransfer(Entry row,DateOnly today) =>
        row.Pending && row.Amount<0 && row.Date>today && OpenDay(row.Date.AddDays(-1),-1)>today &&
        (row.BankTransactionCode.Contains("ESCT") || row.BankTransactionCode.Contains("SCT") ||
         row.Purpose.Contains("Terminüberweisung",StringComparison.OrdinalIgnoreCase) ||
         row.AdditionalInformation.Contains("Terminüberweisung",StringComparison.OrdinalIgnoreCase));

    internal static IEnumerable<DateOnly> DueDates(RecurringPayment payment,DateOnly from,DateOnly until,bool weekends)
    {
        if(payment.Frequency==PaymentFrequency.Irregular && payment.ContractDue==null) yield break;
        var anchor=payment.ContractDue??payment.LastDate;
        int day=payment.BillingDay??anchor.Day;
        for(int i=payment.ContractDue.HasValue?0:1;i<1100;i++)
        {
            var nominal=payment.Frequency switch
            {
                PaymentFrequency.Weekly=>anchor.AddDays(7*i),
                PaymentFrequency.Fortnightly=>anchor.AddDays(14*i),
                PaymentFrequency.Irregular=>anchor,
                _=>InMonth(anchor.AddMonths(i*Months(payment.Frequency)),day)
            };
            var due=weekends?nominal:OpenDay(nominal);
            if(due>=until || payment.End is {} end && nominal>end) yield break;
            if(due>=from&&due>payment.LastDate) yield return due;
            if(payment.Frequency==PaymentFrequency.Irregular) yield break;
        }
    }

    internal static int BillingDay(IEnumerable<DateOnly> dates)
    {
        var recent=dates.Order().TakeLast(3).ToArray();
        int last=recent[^1].Day;
        var options=recent.Select(date=>{
            var candidates=new List<DateOnly>{date};
            while(!IsOpen(date.AddDays(-1))) {date=date.AddDays(-1);candidates.Add(date);}
            return candidates;
        }).ToArray();
        return options.SelectMany(group=>group.Select(d=>d.Day)).Distinct()
            .Where(day=>Math.Min(Math.Abs(day-last),31-Math.Abs(day-last))<=4)
            .OrderByDescending(day=>options.Count(group=>group.Any(d=>InMonth(d,day)==d)))
            .ThenByDescending(day=>day==last).ThenByDescending(day=>day).First();
    }

    internal static int Months(PaymentFrequency f)=>f switch
    {
        PaymentFrequency.Bimonthly=>2, PaymentFrequency.Quarterly=>3, PaymentFrequency.HalfYearly=>6,
        PaymentFrequency.Yearly=>12, _=>1
    };
    internal static decimal Monthly(decimal amount,PaymentFrequency f)=>f switch
    {
        PaymentFrequency.Weekly=>amount*52/12, PaymentFrequency.Fortnightly=>amount*26/12,
        PaymentFrequency.Irregular=>0, _=>amount/Months(f)
    };
}

internal sealed record CashEvent(DateOnly Date,string Name,decimal Amount,bool Savings=false,RecurringPayment? Contract=null);
internal sealed record ForecastDay(DateOnly Date,decimal Balance,CashEvent[] Events);
internal sealed record CashForecast(decimal Start,DateOnly Today,DateOnly End,decimal Daily,decimal Fixed,
    decimal Income,decimal Need,decimal FixedNeed,ForecastDay[] Days,CashEvent[] Year,Entry[] Exceptions,string? Reason,decimal Buffer)
{
    internal DateOnly Horizon=>End>Today?End:Today.AddDays(1);
    internal decimal Free=>Start-Fixed<0?Start-Fixed:Math.Max(0,Start-Fixed-Buffer);
    internal decimal Budget=>End>Today?decimal.Floor(Math.Max(0,Free)*100/(End.DayNumber-Today.DayNumber))/100:0;
    internal string? Verdict(decimal cost=0)=>Reason!=null?null:
        Start-Buffer-cost<Math.Max(FixedNeed,Need-7*Daily)?"Reicht wohl nicht":Start-Buffer-cost<Need+7*Daily?"Knapp":"Reicht";
    internal static decimal Median(IEnumerable<decimal> values)
    {
        var sorted=values.Order().ToArray();
        return sorted.Length==0?0:sorted[(sorted.Length-1)/2];
    }

    internal static (decimal Amount,Entry[] Exceptions) LivingCosts(Entry[] expenses,int days,DateOnly today)
    {
        days=Math.Min(180,days);
        if(days<14)return (0,[]);
        var rows=expenses.Where(e=>e.Date<today&&e.Date>=today.AddDays(-days)).ToArray();
        var merchants=rows.ToLookup(e=>e.Merchant);
        var ignored=new HashSet<Entry>();
        int window=Math.Min(days,30);
        while(true)
        {
            var sums=new decimal[days+1];
            foreach(var e in rows) if(!ignored.Contains(e))sums[today.DayNumber-e.Date.DayNumber]-=e.Amount;
            for(int i=1;i<=days;i++)sums[i]+=sums[i-1];
            var monthly=Median(Enumerable.Range(window,days-window+1).Select(i=>sums[i]-sums[i-window]));
            var daily=decimal.Round(monthly/window,0,MidpointRounding.AwayFromZero);
            int capacity=Math.Max(1,days/30)-ignored.Count;
            var extra=rows.Where(e=>-e.Amount>daily*7&&!ignored.Contains(e))
                .OrderBy(e=>e.Amount).ThenByDescending(e=>e.Date)
                .Where(e=>merchants[e.Merchant].Where(other=>other.Amount*2<=e.Amount)
                    .Select(other=>(other.Date.Year,other.Date.Month)).Distinct().Take(Math.Max(2,days/60)).Count()<Math.Max(2,days/60))
                .Take(capacity).ToArray();
            if(extra.Length==0)return (daily,ignored.OrderByDescending(e=>e.Date).ToArray());
            ignored.UnionWith(extra);
        }
    }

    internal static CashForecast Create(Account account,Entry[] rows,List<RecurringPayment> payments,
        DateOnly today,DateOnly end,bool missing,AccountFinanceSettings settings)
    {
        var booked=rows.Where(e=>!e.Pending&&e.Date<=today).ToArray();
        bool weekends=BankCalendar.WeekendBookings(booked);
        int history=today.DayNumber-(account.HistoryFrom??booked.Select(e=>(DateOnly?)e.Date).Min()??today).DayNumber;
        var events=new List<CashEvent>();
        var pending=rows.Where(e=>e.Pending&&e.Amount<0).ToList();
        var recurringIds=new HashSet<string>();
        var byId=booked.ToLookup(e=>e.Id);
        foreach(var payment in payments.Where(p=>p.Confidence>=.6&&p.Frequency!=PaymentFrequency.Irregular||p.ContractDue!=null))
        {
            recurringIds.UnionWith(payment.EntryIds);
            var prior=payment.EntryIds.SelectMany(id=>byId[id]).MaxBy(e=>e.Date);
            int tolerance=BankCalendar.Months(payment.Frequency)>=3?15:5;
            foreach(var due in BankCalendar.DueDates(payment,today.AddDays(-tolerance),today.AddYears(1).AddDays(1),weekends))
            {
                var same=pending.Find(e=>Math.Abs(e.Date.DayNumber-due.DayNumber)<=7 &&
                    (RecurringCosts.Merchant(e)==payment.Merchant || prior!=null && prior.MandateId.Length>0&&prior.MandateId==e.MandateId));
                if(same!=null)
                {
                    pending.Remove(same);
                    if(!account.BalanceIsBooked&&!BankCalendar.FutureTransfer(same,today))continue;
                }
                events.Add(new(due,payment.Merchant,same?.Amount??-payment.AverageAmount,payment.Category=="savings",payment));
            }
        }
        foreach(var e in pending.Where(e=>account.BalanceIsBooked||BankCalendar.FutureTransfer(e,today)))
            events.Add(new(e.Date>today?e.Date:today,e.Merchant,e.Amount));
        foreach(var group in booked.Where(e=>e.Amount>0&&Mmi.Kind(e)!="transfer").GroupBy(e=>e.Merchant))
        {
            var credits=group.OrderByDescending(e=>e.Date).Take(6).ToArray();
            if(credits.Length<3||credits[0].Date<today.AddDays(-62)||
               !credits.Take(3).Zip(credits.Skip(1).Take(2),(a,b)=>a.Date.DayNumber-b.Date.DayNumber).All(n=>n is >=25 and <=35))continue;
            bool salary=RecurringCosts.SalaryCredit(credits[0]);
            if(!salary&&(credits.Max(e=>e.Date.Day)-credits.Min(e=>e.Date.Day)>6||credits.Max(e=>e.Amount)>1.2m*credits.Min(e=>e.Amount)))continue;
            for(int i=1;i<=12;i++)
            {
                var date=salary&&i==1?end:BankCalendar.OpenDay(BankCalendar.InMonth(credits[0].Date.AddMonths(i),credits.Max(e=>e.Date.Day)),-1);
                if(date>today&&date<=today.AddYears(1))events.Add(new(date,group.Key,Median(credits.Select(e=>e.Amount))));
            }
        }
        var expenses=booked.Where(e=>e.Amount<0&&!recurringIds.Contains(e.Id)&&Mmi.Kind(e) is not ("savings" or "transfer")).ToArray();
        var (daily,exceptions)=LivingCosts(expenses,history,today);
        string? reason=!account.BalanceKnown?"Kontostand fehlt":account.CreditIncluded&&settings.DispoLimit<=0?"Dispo im Kontostand unbekannt":
            missing?"Geldeingang noch nicht da":history<90?$"Noch {90-history} Tage Umsatzhistorie nötig":null;
        var start=account.Balance-(account.CreditIncluded?settings.DispoLimit:0);
        var schedule=events.OrderBy(e=>e.Date).ToArray();
        var lookup=schedule.ToLookup(e=>e.Date<today?today:e.Date);
        var days=new List<ForecastDay>();
        decimal net=0,need=0,fixedNeed=0;
        for(int i=0;i<Math.Max(30,end.DayNumber-today.DayNumber);i++)
        {
            var date=today.AddDays(i);
            var items=lookup[date].ToArray();
            net+=items.Sum(e=>e.Amount);
            decimal delta=net-(i+1)*daily;
            if(date<end){need=Math.Max(need,-delta);fixedNeed=Math.Max(fixedNeed,-net);}
            days.Add(new(date,start+delta,items));
        }
        return new(start,today,end,daily,-schedule.Where(e=>(e.Date<end||end<=today&&e.Date<=today)&&e.Amount<0).Sum(e=>e.Amount),
            schedule.Where(e=>e.Date<end&&e.Amount>0).Sum(e=>e.Amount),need,fixedNeed,days.ToArray(),schedule,exceptions,reason,settings.Buffer);
    }
}
