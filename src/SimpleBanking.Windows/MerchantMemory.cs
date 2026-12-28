namespace SimpleBanking;

internal static class MerchantMemory
{
    internal static string? Key(Entry e)
    {
        string merchant=e.MerchantIdentity??e.Merchant;
        if(e.MerchantSource is "own_account" or "own_external"||RecurringCosts.IsPaymentProcessor(merchant)||
           string.IsNullOrWhiteSpace(merchant)||merchant is "Unbekannt" or "Kartenzahlung" or "Bargeldabhebung")return null;
        return e.AccountId+"/"+AssignmentRules.Normalize(merchant);
    }

    internal static string? Wero(Entry e)
    {
        foreach(var (label,text) in new[]{("Buchungsart",e.BankTransactionCode),("Zweckcode",e.PurposeCode),("Verwendungszweck",e.Purpose),
            ("Buchungstext",e.AdditionalInformation),("Empfänger",e.BankCounterpartyName??""),("End-to-End-ID",e.EndToEndId)})
            if(BankingRules.WordMatch(text.ToLowerInvariant(),"wero"))return label;
        return null;
    }
}

internal sealed partial class MainWindow
{
    internal void RememberCategory(Entry entry,string? category,bool all)
    {
        if(!Unlocked)return;
        string? key=MerchantMemory.Key(entry);
        var previous=data.Entries;
        var memory=data.LearnedCategories;
        data.LearnedCategories=new(memory);
        if(all&&key!=null)
        {
            if(category==null)data.LearnedCategories.Remove(key);
            else data.LearnedCategories[key]=category;
        }
        try
        {
            data.Entries=previous.Select(e=>{
                bool selected=e.AccountId==entry.AccountId&&e.Id==entry.Id;
                if(!selected&&(!all||key==null||MerchantMemory.Key(e)!=key||e.CategoryManual))return e;
                return e with{Category=category??AutomaticCategories.Classify(e),CategoryManual=category!=null&&(!all||key==null),Suggested=false};
            }).ToList();
            ApplyMerchantRules();Save();Populate();
        }
        catch{data.LearnedCategories=memory;data.Entries=previous;Populate();throw;}
    }

    internal void ShowLearnedMerchants(bool classify)
    {
        if(!RequireUnlocked())return;
        using var form=new Form{Text=classify?"Händler einordnen":"Gemerkte Händler",ClientSize=new Size(530,520),StartPosition=FormStartPosition.CenterParent,Font=Font};
        var list=new FlowLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(16),FlowDirection=FlowDirection.TopDown,AutoScroll=true,WrapContents=false};
        form.Controls.Add(list);
        var groups=AnalysisSnapshot().Entries.Where(e=>MerchantMemory.Key(e)!=null&&!e.Pending)
            .GroupBy(e=>MerchantMemory.Key(e)!).Where(g=>classify?
                !data.SkippedMerchants.Contains(g.Key)&&!data.LearnedCategories.ContainsKey(g.Key)&&g.Any(e=>e.Suggested||NeedsAutomaticCategory(e)):
                data.LearnedCategories.ContainsKey(g.Key)).OrderByDescending(g=>g.Count()).Take(classify?10:int.MaxValue).ToArray();
        if(groups.Length==0)list.Controls.Add(DashboardWindow.Label(classify?"Zurzeit sind keine Händler offen.":"Noch keine Händler gemerkt."));
        foreach(var group in groups)
        {
            var entry=group.First();
            var card=new RoundedCard{Width=460,Padding=new Padding(12)};
            card.Controls.Add(DashboardWindow.Label(entry.Merchant+" · "+group.Count()+" Buchungen",14,true));
            void Done(){card.Hide();if(!list.Controls.Cast<Control>().Any(c=>c.Visible))form.Close();}
            if(!classify)
            {
                card.Controls.Add(DashboardWindow.Label(CategoryLabel(data.LearnedCategories[group.Key])));
                card.Controls.Add(DashboardWindow.ActionButton("Zurück zur Automatik",()=>{RememberCategory(entry,null,true);Done();}));
            }
            else
            {
                var picks=new[]{entry.Category,"Essen & Alltag","Shopping","Freizeit"}.Where(c=>c is not ("Sonstiges" or "Unkategorisiert" or "")).Distinct().Take(3);
                foreach(var category in picks)
                    card.Controls.Add(DashboardWindow.ActionButton(CategoryLabel(category),()=>{RememberCategory(entry,category,true);Done();}));
                card.Controls.Add(DashboardWindow.ActionButton("Weiß ich nicht",()=>{data.SkippedMerchants.Add(group.Key);Save();Done();}));
            }
            list.Controls.Add(card);
        }
        form.ShowDialog(this);
    }

    void ApplyCategoryPreferences()
    {
        var rules=AssignmentRules.Sorted(data.Rules).Where(r=>r.Category!=null&&!data.ArchivedCategories.Contains(r.Category)).ToArray();
        var index=rules.Length==0?null:data.Entries.Select((entry,i)=>(entry,i)).ToLookup(x=>(x.entry.AccountId,x.entry.Id),x=>x.i);
        var applied=new HashSet<int>();
        foreach(var rule in rules)
            foreach(var e in MatchRule(rule,data.Entries).ToArray())
                foreach(int i in index![(e.AccountId,e.Id)])
                    if(!e.CategoryManual&&applied.Add(i))
                        data.Entries[i]=e with{Category=rule.Category!,Suggested=false,AppliedRule=rule.Id};
        for(int i=0;i<data.Entries.Count;i++)
        {
            var e=data.Entries[i];
            if(e.CategoryManual||applied.Contains(i))continue;
            if(e.AppliedRule!=null)e=e with{Category=AutomaticCategories.Classify(e),AppliedRule=null};
            if(MerchantMemory.Key(e) is {} key)
            {
                if(data.LearnedCategories.TryGetValue(key,out var learned))e=e with{Category=learned,Suggested=false};
                else if(data.SuggestedCategories.TryGetValue(key,out var guess)&&(NeedsAutomaticCategory(e)||e.Suggested))e=e with{Category=guess,Suggested=true};
            }
            data.Entries[i]=e;
        }
    }
}
