namespace SimpleBanking;

internal static class AccountCleanup
{
    internal static BankData Without(BankData source,Account account)
    {
        string id=account.Id;
        bool Belongs(string key)=>key.StartsWith(id+"/",StringComparison.Ordinal);
        bool OwnSource(TransferDraft draft)=>draft.AccountId==id;
        Dictionary<string,T> Keep<T>(Dictionary<string,T> values)=>values
            .Where(item=>!Belongs(item.Key)).ToDictionary();
        // Copy only the affected collections. A failed vault write leaves the in-memory state intact.
        var next=source.CopyForRemoval();
        next.Rules=source.Rules.Select(rule=>rule.Accounts==null?rule:rule with {
            Accounts=rule.Accounts.Where(a=>a!=id).ToHashSet()
        }).Where(rule=>rule.Accounts is not {Count:0}).ToList();
        next.Accounts=source.Accounts.Where(a=>a.Id!=id).ToList();
        next.Entries=source.Entries.Where(e=>e.AccountId!=id).ToList();
        next.UnmatchedEnrichments=source.UnmatchedEnrichments.Where(e=>e.AccountId!=id).ToList();
        next.Drafts=source.Drafts.Where(d=>!OwnSource(d)).ToList();
        next.Payments=source.Payments.Where(p=>!OwnSource(p.Draft)).ToList();
        next.PaymentTemplates=source.PaymentTemplates.Where(p=>!OwnSource(p.Draft)).ToList();
        next.AutomationDrafts=source.AutomationDrafts.Where(p=>!OwnSource(p.Draft)).ToList();
        next.Roundups=source.Roundups.Where(r=>r.AccountId!=id).ToList();
        next.DirectDebitStates=new(source.DirectDebitStates);
        next.DirectDebitStates.Remove(id);
        next.ReviewedDirectDebitCreditors=source.ReviewedDirectDebitCreditors.Intersect(
            next.Entries.Where(DirectDebitWatch.IsDebit).Select(DirectDebitWatch.Creditor).OfType<string>()).ToHashSet();
        next.StandingOrderAttempts=new(source.StandingOrderAttempts);
        next.StandingOrderAttempts.Remove(id);
        next.StandingOrders=new(source.StandingOrders);
        next.StandingOrders.Remove(id);
        next.NotifiedKeys=source.NotifiedKeys.Where(k=>!Belongs(k)).ToHashSet();
        next.SkippedMerchants=source.SkippedMerchants.Where(k=>!Belongs(k)).ToHashSet();
        next.AttentionReadUntil=Keep(source.AttentionReadUntil);
        next.RecurringAssignments=Keep(source.RecurringAssignments);
        next.LearnedNames=Keep(source.LearnedNames);
        next.LearnedCategories=Keep(source.LearnedCategories);
        next.SuggestedCategories=Keep(source.SuggestedCategories);
        next.MerchantLogos=source.MerchantLogos.Where(p=>!p.Key.StartsWith(id.Length+":"+id,StringComparison.Ordinal)).ToDictionary();
        if(account.ConnectionId is {} connection && !next.Accounts.Any(a=>a.ConnectionId==connection))
        {
            next.Connections=source.Connections.Where(c=>c.Id!=connection).ToList();
            next.OfferedTanMethods=new(source.OfferedTanMethods);
            next.PreferredTanMethods=new(source.PreferredTanMethods);
            next.OfferedTanMethods.Remove(connection);
            next.PreferredTanMethods.Remove(connection);
        }
        return next;
    }
}

internal sealed partial class MainWindow
{
    internal bool RemoveLocalAccount(Form dialog,Account account)
    {
        if(!Unlocked||bankBusy||!data.Accounts.Any(a=>a.Id==account.Id))return false;
        string message=account.Name+" lokal entfernen? Die zugehörigen Umsätze, Entwürfe, Vorlagen, das Zahlungsjournal dieses Kontos und automatische Sicherungen werden gelöscht. Das Bankkonto bleibt bestehen.";
        if(MessageBox.Show(dialog,message,"Konto entfernen",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return false;
        if(!Unlocked||bankBusy)return false;
        var next=AccountCleanup.Without(data,account);
        try
        {
            if(!demo)store.Save(next,password!);
            Interlocked.Increment(ref securityEpoch);
            aiCategoryCancellation?.Cancel();
            todoCancellation?.Cancel();
            bankReadAccess.Clear();
            data=next;
            if(dashboardWindow is {IsDisposed:false})dashboardWindow.Close();
            Preferences.AccountFinance.Remove(account.Id);
            seriesEntries=null;
            sidebarCategory=null;
            Populate();
            if(!demo)store.ClearInternalCopies();
            Preferences.Save();
            return true;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            bool removed=ReferenceEquals(data,next);
            MessageBox.Show(dialog,removed?"Konto entfernt. Automatische Sicherungen oder Einstellungen konnten nicht vollständig bereinigt werden.":"Das Konto konnte nicht entfernt werden.");
            return removed;
        }
    }

    internal void ResetLocalData()
    {
        if(demo||bankBusy||IsDisposed)return;
        try
        {
            Hello.Disable();
            Preferences.AccountFinance.Clear();
            Preferences.Save();
            store.Reset();
            Lock();
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            MessageBox.Show(this,"Die lokalen Bankdaten konnten nicht vollständig zurückgesetzt werden. Bitte prüfe die Zugriffsrechte.");
            return;
        }
        RunFirstSetup();
    }
}
