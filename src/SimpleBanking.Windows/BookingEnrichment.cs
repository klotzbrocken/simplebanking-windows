namespace SimpleBanking;

internal static class BookingEnrichment
{
    internal static bool HasLocalData(Entry e)=>e.RefundExpected!=null||e.Read||e.Flagged||e.Note.Length>0||e.Attachments?.Count>0||e.ReminderAt!=null||e.CustomLogo!=null||e.CategoryManual||e.MerchantOverride!=null||e.ToDo!=null||e.Category is not ("" or "Unkategorisiert");
    internal static (List<Entry> Entries,List<Entry> Unmatched) Refresh(IEnumerable<Entry> existing,IEnumerable<Entry> orphaned,IEnumerable<Entry> incoming,string accountId,DateOnly from,DateOnly to) {
        var old=existing.ToList();var priorOrphans=orphaned.ToList();var rows=incoming.ToList();var unmatched=new List<Entry>();
        if(rows.Count==0)return (old,priorOrphans);
        var earliest=rows.Min(e=>e.Date);
        if(earliest>from)from=earliest;
        // Match against the latest complete account state, including future rows.
        var matched=new HashSet<string>();
        var currentVersions=rows.Select(BankBookingVersions.Key).OfType<BankBookingVersions.Identity>().ToHashSet();

        var ids=rows.Select(e=>e.Id).ToHashSet();
        var protectedVersions=old.Where(e=>e.AccountId==accountId&&!ids.Contains(e.Id)
            &&e.BankRecord!=null&&!e.Pending&&(!string.IsNullOrEmpty(e.Note)||e.Flagged||e.Attachments?.Count>0)
            &&BankBookingVersions.Key(e) is {} key&&currentVersions.Contains(key)).ToList();
        // Keep annotated originals visible, but carry an unambiguous personal category to the revised bank record too.
        if(protectedVersions.Count>0)
        {
            var manual=protectedVersions.Where(e=>e.CategoryManual).ToLookup(BankBookingVersions.Key);
            for(int i=0;i<rows.Count;i++)
                if(BankBookingVersions.Key(rows[i]) is {} key && manual[key].Take(2).ToArray() is [var prior])
                    rows[i]=rows[i] with{Category=prior.Category,CategoryManual=true,Suggested=false};
        }
        var protectedIds=protectedVersions.Select(e=>e.Id).ToHashSet();
        rows=Reconcile(old.Concat(priorOrphans).Where(e=>e.AccountId==accountId&&!protectedIds.Contains(e.Id))
            .DistinctBy(e=>e.Id),rows,unmatched,matched);
        var retained=old.Where(e=>e.AccountId!=accountId||(!ids.Contains(e.Id)&&!matched.Contains(e.Id)&&(e.Date<from||e.Date>to))).ToList();
        var superseded=retained.Concat(unmatched).Where(e=>e.AccountId==accountId&&!ids.Contains(e.Id)
            &&BankBookingVersions.Key(e) is {} key&&currentVersions.Contains(key)).Select(e=>e.Id).ToHashSet();
        retained.RemoveAll(e=>e.AccountId==accountId&&superseded.Contains(e.Id));
        retained.AddRange(protectedVersions);
        unmatched.RemoveAll(e=>superseded.Contains(e.Id));
        var retainedIds=retained.Where(e=>e.AccountId==accountId).Select(e=>e.Id).ToHashSet();
        unmatched.RemoveAll(e=>retainedIds.Contains(e.Id));
        retained.AddRange(rows);
        return (retained,priorOrphans.Where(e=>e.AccountId!=accountId).Concat(unmatched).ToList());
    }
    internal static BookingAttachment ReadAttachment(string path){
        var info=new FileInfo(path);if(info.Length>3*1024*1024)throw new InvalidDataException("Maximal 3 MB pro Anhang erlaubt.");
        string extension=Path.GetExtension(path).ToLowerInvariant();if(extension is not (".pdf" or ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp"))throw new InvalidDataException("Bitte eine PDF- oder Bilddatei auswählen.");
        var bytes=File.ReadAllBytes(path);if(extension==".pdf"){if(bytes.Length<5||System.Text.Encoding.ASCII.GetString(bytes,0,5)!="%PDF-")throw new InvalidDataException("Keine gültige PDF-Datei.");}
        else {using var stream=new MemoryStream(bytes);using var image=Image.FromStream(stream);if(image.Width>20000||image.Height>20000)throw new InvalidDataException("Bildabmessungen zu groß.");}
        return new(Guid.NewGuid().ToString("N"),Path.GetFileName(path),bytes);
    }
    internal static Entry Preserve(Entry current,Entry old)=>current with {Category=old.Category,CategoryManual=old.CategoryManual,Note=old.Note,Read=old.Read,Flagged=old.Flagged,Attachments=old.Attachments,ReminderAt=old.ReminderAt,ReminderDone=old.ReminderDone,ToDo=old.ToDo,RefundExpected=old.RefundExpected,Suggested=old.Suggested,AppliedRule=old.AppliedRule,MerchantIdentity=old.MerchantIdentity,CustomLogo=old.CustomLogo,MerchantOverride=old.MerchantOverride};
    // Match each old occurrence at most once. Ambiguous matches are left untouched rather than moving attachments to the wrong booking.
    internal static List<Entry> Reconcile(IEnumerable<Entry> oldEntries,IEnumerable<Entry> incoming,ICollection<Entry>? unmatched=null,ISet<string>? matched=null){
        var prior=oldEntries.ToArray();
        var rows=incoming.ToArray();
        var output=new List<Entry>(rows.Length);
        if(prior.Length==0)return rows.ToList();
        static (string,string,string) Id(Entry e)=>(e.AccountId,e.Currency,e.Id);
        static (string,string,decimal,string) Reference(Entry e)=>(e.AccountId,e.Currency,e.Amount,e.EndToEndId);
        static (string,string,decimal,string,string) Details(Entry e)=>
            (e.AccountId,e.Currency,e.Amount,e.OriginalMerchant??e.Merchant,e.Purpose);
        var indices=Enumerable.Range(0,prior.Length);
        var byId=indices.ToLookup(i=>Id(prior[i]));
        // Reserve stable IDs before attempting any weaker matches in bank order.
        var reserved=rows.Select(Id).ToHashSet();
        var fallback=indices.Where(i=>!reserved.Contains(Id(prior[i]))).ToArray();
        var byReference=fallback.ToLookup(i=>Reference(prior[i]));
        var byDetails=fallback.ToLookup(i=>Details(prior[i]));
        var byVersion=fallback.Where(i=>prior[i].BankRecord!=null)
            .ToLookup(i=>(prior[i].AccountId,BankBookingVersions.Key(prior[i])));
        var consumed=new bool[prior.Length];
        int Unique(IEnumerable<int> candidates)
        {
            int found=-1;
            foreach(int i in candidates)
            {
                if(consumed[i])continue;
                if(found>=0)return -1;
                found=i;
            }
            return found;
        }
        foreach(var current in rows)
        {
            int match=Unique(byId[Id(current)]);
            if(match<0 && BankBookingVersions.Key(current) is {} version)
                match=Unique(byVersion[(current.AccountId,version)]);
            if(match<0 && current.EndToEndId.Length>0 && !current.EndToEndId.Equals("NOTPROVIDED",StringComparison.OrdinalIgnoreCase))
                match=Unique(byReference[Reference(current)]);
            if(match<0)match=Unique(byDetails[Details(current)].Where(i=>prior[i].Date==current.Date||
                prior[i].Pending&&!current.Pending&&Math.Abs(prior[i].Date.DayNumber-current.Date.DayNumber)<=7));
            if(match<0){output.Add(current);continue;}
            consumed[match]=true;
            matched?.Add(prior[match].Id);
            output.Add(Preserve(current,prior[match]));
        }
        if(unmatched!=null)
            foreach(int i in indices)if(!consumed[i]&&HasLocalData(prior[i]))unmatched.Add(prior[i]);
        return output;
    }
}

internal sealed partial class TransactionDetails
{
    void EditReminder(){
        using var dialog=new Form{Text="Erinnerung",ClientSize=new Size(330,126),FormBorderStyle=FormBorderStyle.FixedDialog,StartPosition=FormStartPosition.CenterParent,MaximizeBox=false,MinimizeBox=false,Font=Font};
        var when=new DateTimePicker{Bounds=new Rectangle(16,16,298,28),Format=DateTimePickerFormat.Custom,CustomFormat="dd.MM.yyyy HH:mm",Value=entry.ReminderAt??DateTime.Today.AddDays(1).AddHours(9)};dialog.Controls.Add(when);
        void Commit(DateTime? at,bool done){var changed=entry with{ReminderAt=at,ReminderDone=done};save(changed);entry=changed;dialog.DialogResult=DialogResult.OK;}
        var apply=new Button{Text="Speichern",Bounds=new Rectangle(214,72,100,30)};apply.Click+=(_,_)=>Commit(when.Value,false);dialog.Controls.Add(apply);dialog.AcceptButton=apply;
        if(entry.ReminderAt!=null){var done=new Button{Text=entry.ReminderDone?"Aktivieren":"Erledigt",Bounds=new Rectangle(16,72,92,30)};done.Click+=(_,_)=>Commit(entry.ReminderAt,!entry.ReminderDone);dialog.Controls.Add(done);var remove=new Button{Text="Entfernen",Bounds=new Rectangle(114,72,94,30)};remove.Click+=(_,_)=>Commit(null,false);dialog.Controls.Add(remove);}
        if(reminderStatus!=null){dialog.ClientSize=new(330,158);dialog.Controls.Add(new Label{Text=reminderStatus(),AutoSize=true,MaximumSize=new(298,0),Location=new(16,116),ForeColor=ThemeStyling.Current.Secondary});}
        dialog.ShowDialog(this);
    }
    void AddEnrichmentCards(FlowLayoutPanel content){
        var attachments=new RoundedCard{Width=352,AllowDrop=true};content.Controls.Add(attachments);
        void AddFiles(string[] paths){try{var list=(entry.Attachments??[]).ToList();if(list.Count+paths.Length>3)throw new InvalidDataException("Maximal 3 Anhänge pro Buchung erlaubt.");var newItems=paths.Select(BookingEnrichment.ReadAttachment).ToArray();list.AddRange(newItems);var changed=entry with{Attachments=list};save(changed);entry=changed;Render();}catch(Exception ex) when(ex is IOException or InvalidDataException or ArgumentException or OutOfMemoryException){MessageBox.Show(this,ex.Message,"Anhang nicht hinzugefügt");}}
        void Render(){foreach(Control control in attachments.Controls.Cast<Control>().ToArray())control.Dispose();if(entry.Attachments?.Count>0)attachments.Controls.Add(DashboardWindow.Label($"Anhänge · {entry.Attachments.Count}/3",12,true));
            foreach(var item in entry.Attachments??[]){attachments.Controls.Add(DashboardWindow.Label(item.Name+" · "+(item.Content.Length/1024)+" KB",12));var actions=new FlowLayoutPanel{AutoSize=true,Width=330};actions.Controls.Add(DashboardWindow.ActionButton("Speichern unter …",()=>{using var dialog=new SaveFileDialog{FileName=Path.GetFileName(item.Name),Filter="Datei|*.*"};if(dialog.ShowDialog(this)==DialogResult.OK)File.WriteAllBytes(dialog.FileName,item.Content);}));actions.Controls.Add(DashboardWindow.ActionButton("Entfernen",()=>{var changed=entry with{Attachments=(entry.Attachments??[]).Where(a=>a.Id!=item.Id).ToList()};save(changed);entry=changed;Render();}));attachments.Controls.Add(actions);}
            var add=new FluentButton{Text="Anhang hinzufügen",TextAlign=ContentAlignment.MiddleLeft,Width=320,Height=36,Margin=Padding.Empty,Image=ExportDesign.Icon("attach_20_regular-444")};add.Disposed+=(_,_)=>add.Image?.Dispose();add.Click+=(_,_)=>{using var dialog=new OpenFileDialog{Filter="PDF und Bilder|*.pdf;*.png;*.jpg;*.jpeg;*.gif;*.bmp",Multiselect=true};if(dialog.ShowDialog(this)==DialogResult.OK)AddFiles(dialog.FileNames);};attachments.Controls.Add(add);}
        attachments.DragEnter+=(_,e)=>e.Effect=e.Data?.GetDataPresent(DataFormats.FileDrop)==true?DragDropEffects.Copy:DragDropEffects.None;
        attachments.DragDrop+=(_,e)=>{if(e.Data?.GetData(DataFormats.FileDrop) is string[] paths)AddFiles(paths);};Render();
    }
}
