using System.Text.Json;
using System.Text.Json.Nodes;

namespace SimpleBanking;

internal static class Mac261Tests
{
    internal static void Register(Action<string,Action> test)
    {
        using var stream=typeof(Mac261Tests).Assembly.GetManifestResourceStream("SimpleBanking.Rechenfaelle.json")!;
        foreach(var item in JsonNode.Parse(stream)!.AsArray())
            test("Mac 2.6.1 · "+item!["name"],()=>Compare(item));
        test("Rejected credentials never cause a second bank request",()=>{
            var access=new BankReadAccess();
            int calls=0;
            var connection=new BankConnection("test","provider","Bank","","",[1]);
            try
            {
                access.RunAsync(connection,"Balances",new(),()=>Task.FromResult("test"),_=>{
                    calls++;throw new YaxiException("InvalidCredentials","rejected");
                },CancellationToken.None).GetAwaiter().GetResult();
                throw new InvalidOperationException("Rejection lost");
            }
            catch(YaxiException e) when(e.ErrorType=="InvalidCredentials"){}
            if(calls!=1)throw new InvalidOperationException("Repeated credential request");
        });
        test("Invoice status, priority, differing QR and recipient accounts",()=>{
            var fixture=DemoData.Create();
            var text="Rechnungsbetrag 300,00 EUR\nAnzahlung 50,00 EUR\nNoch zu zahlen 250,00 EUR\nIBAN: "+fixture.Accounts[0].Iban;
            if(InvoiceInput.Read(text,"a").Options.Single().Amount!=250||
               InvoiceInput.Read(text+"\nbereits bezahlt","a").Options.Single().Amount!=0||
               !InvoiceInput.Read(text+"\nRücklastschrift","a").AskOpen)throw new InvalidOperationException("Invoice decision");
            try{InvoiceInput.Read("BCD\n002\n1\nSCT\n\nTest\n"+fixture.Accounts[1].Iban+"\nEUR10.00\f"+text,"a");}
            catch(InvalidDataException){return;}
            throw new InvalidOperationException("Conflicting accounts accepted");
        });
        test("Refund reminders stop on merchant credit and exclude unrelated duplicates",()=>{
            var today=new DateOnly(2026,12,23);
            var row=new Entry("1","a",today.AddDays(-16),-70,"EUR","Laden Muster","Test","Shopping",RefundExpected:today.AddDays(-14));
            bool Open(params Entry[] rows)=>AttentionInbox.Analyze(rows,today,new()).Any(item=>item.Key=="refund:1");
            if(!Open(row)||Open(row,row with{Id="2",Amount=70,Date=today,RefundExpected=null}))throw new InvalidOperationException("Refund reminder");
        });
        test("Exact IDs keep their own notes even if the new row comes first",()=>{
            var old=new Entry("old","a",new(2026,12,10),-20,"EUR","Markt","Einkauf","Shopping",Note:"privat",CategoryManual:true);
            var revised=old with{Note="",CategoryManual=false};
            var rows=BookingEnrichment.Reconcile([old],[revised with{Id="other"},revised]);
            if(rows[0].Note!=""||rows[1].Note!="privat"||!rows[1].CategoryManual)throw new InvalidOperationException("Reassigned note");
        });
        test("Bank revisions preserve a personal category despite changed text",()=>{
            var old=new Entry("old","a",new(2026,12,10),-20,"EUR","Markt","Einkauf","Shopping",
                CategoryManual:true,BankRecord:"{\"accountServicerReference\":\"reference0001\"}");
            var revised=old with{Id="new",Merchant="Kartenstelle",Purpose="Neuer Text",Category="Sonstiges",CategoryManual=false};
            var row=BookingEnrichment.Refresh([old],[],[revised],"a",old.Date,old.Date).Entries.Single();
            if(row.Id!="new"||!row.CategoryManual||row.Category!="Shopping")throw new InvalidOperationException("Lost manual category");
        });
        test("Monthly totals exclude pending, savings and transfers between selected accounts",()=>{
            var data=DemoData.Create();
            var row=data.Entries[0] with{Date=DateOnly.FromDateTime(DateTime.Today),Amount=-21.37m};
            data.Entries=[row,row with{Id="p",Pending=true},row with{Id="s",Purpose="Sparplan"},
                row with{Id="t",CounterpartyIban=data.Accounts[1].Iban}];
            decimal Sum(string? account){
                var args=new JsonObject();if(account!=null)args["account_id"]=account;
                return JsonSerializer.SerializeToNode(LocalAutomation.Query(data,"get_monthly_overview",args))![0]!["expenses"]!.GetValue<decimal>();
            }
            if(Sum(null)!=row.Amount||Sum(row.AccountId)!=2*row.Amount)throw new InvalidOperationException("Inconsistent totals");
        });
        test("Separate invoices keep their own recipient and amount",()=>{
            var data=DemoData.Create();
            var one="Empfänger: Firma A\nIBAN: "+data.Accounts[0].Iban+"\nRechnungsbetrag 210,25 EUR";
            var two="Empfänger: Firma B\nIBAN: "+data.Accounts[1].Iban+"\nRechnungsbetrag 90,10 EUR";
            var result=InvoiceInput.Read(one+"\f"+two,"a");
            if(result.Options.Length!=2||result.Options[1].Name!="Firma B"||result.Options[1].Amount!=90.10m)throw new InvalidOperationException("Invoice mix-up");
        });
        test("Reset deletes internal generations only and account removal leaves other accounts untouched",()=>{
            var data=DemoData.Create();
            var account=data.Accounts[0];
            var remaining=AccountCleanup.Without(data,account);
            if(remaining.Accounts.Count!=1||data.Accounts.Count!=2||remaining.Entries.Any(e=>e.AccountId==account.Id)||
                remaining.StandingOrders.ContainsKey(account.Id)||remaining.PaymentTemplates.Any(t=>t.Draft.AccountId==account.Id))
                throw new InvalidOperationException("Incomplete account cleanup");
            string folder=Directory.CreateTempSubdirectory("sb-reset-test-").FullName;
            try
            {
                var store=new EncryptedStore(folder);
                foreach(var suffix in new[]{"",".previous",".tmp",".reset-20261228-100000-"+Guid.NewGuid().ToString("N"),".my-backup"})
                    File.WriteAllText(store.FilePath+suffix,"synthetic");
                store.Reset();
                if(Directory.GetFiles(folder).Length!=1||!File.Exists(store.FilePath+".my-backup"))throw new InvalidOperationException("Incorrect reset scope");
            }
            finally{Directory.Delete(folder,true);}
        });
        test("Unknown assignment formats survive editing other rules",()=>{
            const string sample="""{"Rules":[{"Id":"future","Conditions":"unknown"},{"Id":"one","Enabled":true,"Conditions":[{"Field":"Händler","Operator":"ist","Value":"Test"}]}]}""";
            var data=JsonSerializer.Deserialize<BankData>(sample)!;
            if(data.Rules.Single().Id!="one")throw new InvalidOperationException("Valid rule lost");
            data.Rules.Clear();
            var saved=JsonSerializer.SerializeToNode(data)!["Rules"]!.AsArray();
            if(saved.Count!=1||saved[0]!["Conditions"]!.GetValue<string>()!="unknown")throw new InvalidOperationException("Future rule lost");
        });
        test("A rule scoped to one account cannot change a different account",()=>{
            var row=DemoData.Create().Entries.First();
            var rule=new AssignmentRule("test",true,1,[new("Händler","ist",RecurringCosts.Merchant(row))],"Shopping",Accounts:[row.AccountId]);
            if(!AssignmentRules.Matches(rule,row)||AssignmentRules.Matches(rule,row with{AccountId="other"}))
                throw new InvalidOperationException("Rule scope leaked");
        });
        test("Booking codes and merchant word boundaries",()=>{
            if(BankBookingCode.Fee("GVC:888")||!BankBookingCode.StandingOrder("ISO:PMNT/ICDT/RINP"))throw new InvalidOperationException("Booking codes");
            var row=new Entry("1","a",new(2026,12,1),-10,"EUR","Netflix","Monatsabo","Abos & Digital");
            if(Mmi.Kind(row)=="savings"||Mmi.Kind(row with{Merchant="Depot"})=="savings")throw new InvalidOperationException("Merchant classification");
        });
    }

    static void Compare(JsonNode item)
    {
        var today=item["heute"]!.Deserialize<DateOnly>();
        var expected=item["erwartet"]!;
        var account=new Account("a","Test","","EUR",item["saldo"]!.GetValue<decimal>(),BalanceIsBooked:true);
        var settings=new AccountFinanceSettings{SalaryDay=item["gehaltstag"]!.GetValue<int>(),SalaryDayChosen=true,Buffer=item["puffer"]?.GetValue<decimal>()??0};
        var rows=new List<Entry>();
        void Add(JsonNode row,DateOnly date)=>rows.Add(new(rows.Count.ToString(),"a",date,row["betrag"]!.GetValue<decimal>(),"EUR",
            row["name"]!.GetValue<string>(),row["zweck"]?.GetValue<string>()??"","",row["vorgemerkt"]?.GetValue<bool>()??false));
        foreach(var row in item["buchungen"]!.AsArray())Add(row!,row!["datum"]!.Deserialize<DateOnly>());
        foreach(var series in item["reihen"]?.AsArray()??[])
            for(var day=series!["ab"]!.Deserialize<DateOnly>();day<today;day=day.AddDays(series["alleTage"]!.GetValue<int>()))Add(series,day);
        var summary=RecurringSummary.Calculate(rows,account,settings,today,lastSalary:item["letztesGehalt"]?.Deserialize<DateOnly>());
        var forecast=summary.Forecast!;
        var dates=forecast.Year.Where(e=>e.Amount<0&&!e.Savings&&e.Date<forecast.Horizon).Select(e=>e.Date.ToString("yyyy-MM-dd")).ToArray();
        void Equal(string field,object? actual,object? target)
        {
            if(!Equals(actual,target))throw new InvalidOperationException($"{field} {actual} expected {target}");
        }
        Equal("payday",summary.CycleEnd,expected["gehaltAm"]!.Deserialize<DateOnly>());
        Equal("due",summary.Outstanding,expected["offen"]!.GetValue<decimal>());
        Equal("events",string.Join(",",dates),string.Join(",",expected["termine"]!.Deserialize<string[]>()!));
        Equal("daily",forecast.Budget,expected["proTag"]!.GetValue<decimal>());
        if(expected["vorschau"] is not {} prediction)return;
        string? actual=forecast.Verdict() switch{"Reicht"=>"reicht","Knapp"=>"knapp","Reicht wohl nicht"=>"reichtNicht",_=>null};
        Equal("verdict",actual,prediction["urteil"]?.GetValue<string>());
        if(actual==null)return;
        Equal("living",forecast.Daily,prediction["amTag"]!.GetValue<decimal>());
        Equal("lower",Math.Max(forecast.FixedNeed,forecast.Need-forecast.Daily*7),prediction["grenze"]!.GetValue<decimal>());
        Equal("upper",forecast.Need+forecast.Daily*7,prediction["genug"]!.GetValue<decimal>());
    }
}
