using System.Text.RegularExpressions;
namespace SimpleBanking;
public sealed record MerchantUserRule(string Id,bool Enabled,int Priority,string Scope,string MatchType,string Pattern,string Merchant);
internal static class UserMerchantRules
{
    internal static bool Matches(MerchantUserRule rule,Entry entry){
        if(!rule.Enabled||rule.Pattern.Trim().Length==0||!ValidTarget(rule.Merchant))return false;
        string name=entry.OriginalMerchant??entry.BankCounterpartyName??entry.Merchant;
        if(rule.Scope=="Empfänger"&&(RecurringCosts.IsPaymentProcessor(name)||name.Contains("Kartenzahlung",StringComparison.OrdinalIgnoreCase)))return false;
        string text=rule.Scope switch{"Empfänger"=>name,"Verwendungszweck"=>entry.Purpose+" "+entry.AdditionalInformation,"End-to-End-ID"=>entry.EndToEndId,_=>name+" "+entry.Purpose+" "+entry.AdditionalInformation+" "+entry.EndToEndId};
        try{return rule.MatchType switch{"Regex"=>Regex.IsMatch(text,rule.Pattern,RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100)),"Ist"=>AssignmentRules.Normalize(text)==AssignmentRules.Normalize(rule.Pattern),_=>AssignmentRules.Normalize(text).Contains(AssignmentRules.Normalize(rule.Pattern))};}catch(RegexMatchTimeoutException){return false;}catch(ArgumentException){return false;}
    }
    internal static bool ValidTarget(string name) =>
        !string.IsNullOrWhiteSpace(name) && !name.Trim().Equals("Unbekannt",StringComparison.OrdinalIgnoreCase);

    internal static void Upsert(List<MerchantUserRule> rules, MerchantUserRule rule)
    {
        rules.RemoveAll(existing => existing.Id == rule.Id ||
            (existing.Scope == rule.Scope && existing.MatchType == rule.MatchType &&
             (rule.MatchType == "Regex"
                ? existing.Pattern == rule.Pattern
                : AssignmentRules.Normalize(existing.Pattern) == AssignmentRules.Normalize(rule.Pattern))));
        rules.Add(rule);
    }
    internal static Entry Apply(Entry entry,IEnumerable<MerchantUserRule> rules){string original=entry.OriginalMerchant??entry.Merchant;if(!string.IsNullOrWhiteSpace(entry.MerchantOverride))return entry with{OriginalMerchant=original,Merchant=entry.MerchantOverride,MerchantSource="tx_override",MerchantConfidence=1};var rule=rules.OrderBy(r=>r.Priority).FirstOrDefault(r=>Matches(r,entry));return entry with{OriginalMerchant=original,Merchant=rule?.Merchant??original,MerchantSource=rule==null?null:"user_rule",MerchantConfidence=rule==null?null:.99};}
}
internal sealed partial class MainWindow
{
    internal void SaveMerchantRuleFromEntry(Entry entry){
        if(!RequireUnlocked())return;
        var suggestion=MerchantRuleSuggestion.From(entry);
        using var editor=new MerchantRuleEditor(new(Guid.NewGuid().ToString("N"),true,100,suggestion.Scope,"Enthält",suggestion.Pattern,entry.Merchant),data.Entries);
        if(editor.ShowDialog(this)!=DialogResult.OK||editor.Result is not {} rule)return;
        var previous=data.Entries.ToList();
        var previousRules=data.MerchantRules.ToList();
        try{UserMerchantRules.Upsert(data.MerchantRules,rule);ApplyMerchantRules();Save();Populate();}
        catch{data.MerchantRules=previousRules;data.Entries=previous;Populate();throw;}
    }
    void ApplyMerchantRules()
    {
        var accounts=data.Accounts.ToDictionary(a=>a.Id);
        var ordered=data.MerchantRules.Where(r=>r.Enabled&&UserMerchantRules.ValidTarget(r.Merchant)).OrderBy(r=>r.Priority).ToArray();
        for(int i=0;i<data.Entries.Count;i++)
        {
            var entry=data.Entries[i];
            var source=entry with{Merchant=entry.OriginalMerchant??entry.Merchant,MerchantIdentity=null};
            var identity=MerchantResolver.ResolveDetailed(source,accounts.GetValueOrDefault(entry.AccountId),data.Accounts);
            var resolved=source with{OriginalMerchant=source.Merchant,Merchant=identity.Name,MerchantSource=identity.Source,MerchantConfidence=identity.Confidence};
            var rule=ordered.FirstOrDefault(r=>UserMerchantRules.Matches(r,source));
            if(rule!=null)resolved=resolved with{Merchant=rule.Merchant,MerchantSource="user_rule",MerchantConfidence=1};
            if(!resolved.CategoryManual&&resolved.Category is "" or "Unkategorisiert")resolved=resolved with{Category=AutomaticCategories.Classify(resolved)};
            string? remembered=MerchantMemory.Key(resolved) is {} key?data.LearnedNames.GetValueOrDefault(key):null;
            if((entry.MerchantOverride??remembered) is {} display)
                resolved=resolved with{MerchantIdentity=resolved.Merchant,Merchant=display,MerchantSource="tx_override",MerchantConfidence=1};
            data.Entries[i]=MerchantLogoStore.Apply(resolved,data.MerchantLogos);
        }
        ApplyCategoryPreferences();
    }
    void RenameMerchant(Entry entry)
    {
        if(!RequireUnlocked())return;
        var name=Prompt("Händlername ändern","Neuer Anzeigename",value:entry.Merchant);
        if(string.IsNullOrWhiteSpace(name)||name.Trim().Length>120)return;
        string? key=MerchantMemory.Key(entry);
        if(key==null){SetMerchantOverride(entry,name.Trim());return;}
        int count=data.Entries.Count(e=>MerchantMemory.Key(e)==key);
        var choice=MessageBox.Show(this,$"Für alle {count} passenden Buchungen dieses Kontos und künftige Buchungen verwenden?\nMit „Nein“ nur diese Buchung ändern.","Händlername",MessageBoxButtons.YesNoCancel);
        if(choice==DialogResult.No)SetMerchantOverride(entry,name.Trim());
        if(choice!=DialogResult.Yes)return;
        var before=new Dictionary<string,string>(data.LearnedNames);
        data.LearnedNames[key]=name.Trim();
        try{SetMerchantOverride(entry,null);}catch{data.LearnedNames=before;Populate();throw;}
    }
    void SetMerchantOverride(Entry entry,string? name){if(!RequireUnlocked())return;int index=data.Entries.FindIndex(e=>e.Id==entry.Id&&e.AccountId==entry.AccountId);if(index<0)return;var previous=data.Entries.ToList();try{data.Entries[index]=data.Entries[index] with{MerchantOverride=name};ApplyMerchantRules();Save();Populate();}catch{data.Entries=previous;Populate();throw;}}
    internal void OpenMerchantRules(){
        if(!RequireUnlocked())return;using var window=new Form{Text="Händler-Regeln",ClientSize=new Size(720,480),StartPosition=FormStartPosition.CenterParent,Font=Font};var table=DashboardWindow.Table(["Aktiv","Bedingung","Händler","Priorität"]);
        void Reload(){table.Rows.Clear();foreach(var r in data.MerchantRules.OrderBy(r=>r.Priority)){int row=table.Rows.Add(r.Enabled?"Ja":"Nein",r.Scope+" "+r.MatchType+" "+r.Pattern,r.Merchant,r.Priority);table.Rows[row].Tag=r;}}
        void Commit(Action change){var previousRules=data.MerchantRules.ToList();var previousEntries=data.Entries.ToList();try{change();ApplyMerchantRules();Save();Populate();Reload();}catch{data.MerchantRules=previousRules;data.Entries=previousEntries;Populate();Reload();throw;}}
        void Edit(MerchantUserRule? old){using var editor=new MerchantRuleEditor(old,data.Entries);if(editor.ShowDialog(window)!=DialogResult.OK||editor.Result is not {} rule)return;Commit(()=>UserMerchantRules.Upsert(data.MerchantRules,rule));}
        table.CellDoubleClick+=(_,e)=>{if(e.RowIndex>=0&&table.Rows[e.RowIndex].Tag is MerchantUserRule rule)Edit(rule);};
        var actions=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true};actions.Controls.Add(DashboardWindow.ActionButton("Neue Regel",()=>Edit(null)));actions.Controls.Add(DashboardWindow.ActionButton("Bearbeiten",()=>{if(table.CurrentRow?.Tag is MerchantUserRule r)Edit(r);}));actions.Controls.Add(DashboardWindow.ActionButton("Aktivieren / Deaktivieren",()=>{if(table.CurrentRow?.Tag is MerchantUserRule r){int i=data.MerchantRules.IndexOf(r);Commit(()=>data.MerchantRules[i]=r with{Enabled=!r.Enabled});}}));actions.Controls.Add(DashboardWindow.ActionButton("Löschen",()=>{if(table.CurrentRow?.Tag is MerchantUserRule r){Commit(()=>data.MerchantRules.Remove(r));}}));var done=DashboardWindow.ActionButton("Fertig",window.Close);actions.Controls.Add(done);window.CancelButton=done;
        window.Controls.Add(table);window.Controls.Add(actions);Reload();window.ShowDialog(this);
    }
}
