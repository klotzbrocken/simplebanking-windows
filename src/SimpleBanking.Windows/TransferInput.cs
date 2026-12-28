using System.Text.RegularExpressions;

namespace SimpleBanking;

internal sealed record InvoiceInput(TransferDraft[] Options,string? Warning,bool AskOpen)
{
    internal static InvoiceInput Read(string raw,string accountId)
    {
        var segments=raw.Replace("\r\n","\n").Split('\f');
        var codes=segments.Select(text=>BankingRules.ParseGiroCode(text,accountId)).OfType<TransferDraft>().Distinct().ToArray();
        var text=string.Join("\n",segments.Where(s=>!s.StartsWith("BCD\n")));
        var draft=DocumentScanner.Parse(text,accountId);
        var pages=segments.Where(s=>!s.StartsWith("BCD\n")).Select(s=>DocumentScanner.Parse(s,accountId))
            .Where(d=>d.Iban.Length>0&&d.Amount>0).Distinct().ToArray();
        var ibans=DocumentScanner.AccountNumbers(text).Distinct().ToArray();
        if(codes.Any(c=>ibans.Length>0&&!ibans.Contains(c.Iban)))
            throw new InvalidDataException("Zahlungscode und Rechnung nennen unterschiedliche Konten. Bitte direkt beim Empfänger prüfen.");
        bool Has(string pattern)=>Regex.IsMatch(text,pattern,RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        bool declined=Has(@"rücklastschrift|lastschrift.{0,50}(abgelehnt|fehlgeschlagen|zurückgegeben|zurückgebucht)");
        string? warning=declined?null:Has(@"gutschrift|erstattungsbetrag|credit note")?"Gutschrift":
            Has(@"bereits (bezahlt|beglichen)|zahlung erhalten|[Bb]etrag.{0,20}bezahlt|paid in full")?"Bereits bezahlt":
            Has(@"(zu zahlen|offener betrag|restbetrag)\s*:?\s*(EUR|€)?\s*0[,.]00")?"Nichts mehr offen":
            Has(@"lastschrift|automatisch.{0,20}(eingezogen|abgebucht)|direct debit")?"Einzug per Lastschrift":null;
        var options=codes.Length>0?codes:pages.Length>1?pages:
            ibans.Length>0?ibans.Select(iban=>draft with{Iban=iban}).ToArray():[draft];
        if(!declined&&warning==null&&(options.All(o=>o.Amount<=0)||
            (codes.Length==1&&draft.Amount>0&&codes[0].Amount!=draft.Amount)))
            warning="Zahlungsbetrag unklar";
        if(options.All(o=>o.Iban.Length==0&&o.Name.Length==0))
            throw new InvalidDataException("Kein eindeutiger Empfänger erkannt. Bitte manuell eingeben.");
        if(warning!=null)options=options.Select(d=>d with{Amount=0,Purpose=""}).ToArray();
        return new(options,warning,declined);
    }
}

internal sealed partial class TransferWindow
{
    void AddRecipientSearch(TextBox field,RecipientCandidate[] recipients,Action<TransferDraft> fill)
    {
        bool filling=false;
        var choices=new ListBox{Visible=false,IntegralHeight=false,HorizontalScrollbar=true,AccessibleName="Bisherige Empfänger"};
        Controls.Add(choices);choices.BringToFront();
        void Choose()
        {
            if(choices.SelectedItem is not RecipientCandidate selected)return;
            filling=true;
            try { choices.Hide();fill(selected.Draft("")); }
            finally { filling=false; }
        }
        field.TextChanged+=(_,_)=>{
            if(filling||!field.Focused)return;
            var query=field.Text.Trim();
            choices.Items.Clear();
            if(query.Length>0)choices.Items.AddRange(recipients.Where(c=>c.Name.Contains(query,StringComparison.CurrentCultureIgnoreCase)||c.Iban.Contains(query,StringComparison.OrdinalIgnoreCase)).Take(8).ToArray());
            if(choices.Items.Count==0){choices.Hide();return;}
            var anchor=PointToClient(field.PointToScreen(new Point(0,field.Height)));
            choices.SetBounds(anchor.X,anchor.Y,Math.Min(ClientSize.Width-anchor.X-8,field.Width+20),Math.Min(165,choices.Items.Count*choices.ItemHeight+24));
            choices.SelectedIndex=0;
            choices.Show();choices.BringToFront();
        };
        field.KeyDown+=(_,e)=>{
            if(!choices.Visible)return;
            switch(e.KeyCode)
            {
                case Keys.Up: case Keys.Down:
                    choices.SelectedIndex=Math.Clamp(choices.SelectedIndex+(e.KeyCode==Keys.Down?1:-1),0,choices.Items.Count-1);break;
                case Keys.Enter: Choose();break;
                case Keys.Escape: choices.Hide();break;
                default:return;
            }
            e.SuppressKeyPress=true;
        };
        choices.Click+=(_,_)=>Choose();
        field.Leave+=(_,_)=>BeginInvoke((Action)(()=>{if(!choices.Focused)choices.Hide();}));
        choices.Leave+=(_,_)=>choices.Hide();
        body.Scroll+=(_,_)=>choices.Hide();
    }

    TransferDraft? ReadInvoice(string text,string accountId)
    {
        var invoice=InvoiceInput.Read(text,accountId);
        var draft=invoice.Options[0];
        if(invoice.Options.Length>1)
        {
            using var dialog=new Form{Text="Zahlungsauftrag wählen",ClientSize=new Size(520,260),StartPosition=FormStartPosition.CenterParent};
            var list=new ListBox{Dock=DockStyle.Fill,HorizontalScrollbar=true};
            foreach(var option in invoice.Options)list.Items.Add($"{option.Name}   {option.Iban}   {UiFormat.Money(option.Amount,"EUR")}");
            var ok=new Button{Text="Übernehmen",Dock=DockStyle.Bottom,Height=36,Enabled=false,DialogResult=DialogResult.OK};
            list.SelectedIndexChanged+=(_,_)=>ok.Enabled=list.SelectedIndex>=0;
            dialog.Controls.Add(list);dialog.Controls.Add(ok);dialog.AcceptButton=ok;
            if(dialog.ShowDialog(this)!=DialogResult.OK)return null;
            draft=invoice.Options[list.SelectedIndex];
        }
        if(invoice.AskOpen&&MessageBox.Show(this,"Die Lastschrift wurde abgelehnt. Ist der Betrag noch offen?","Rechnung prüfen",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return null;
        if(invoice.Warning is {} warning&&MessageBox.Show(this,warning+". Nur den Empfänger übernehmen?","Rechnung prüfen",MessageBoxButtons.YesNo,MessageBoxIcon.Information,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return null;
        return draft;
    }
}
