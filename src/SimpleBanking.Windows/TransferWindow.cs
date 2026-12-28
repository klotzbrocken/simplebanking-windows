namespace SimpleBanking;
// TransferSheet.swift: meta row, recipient, amount with piles, purpose, flow card, footer.
internal sealed partial class TransferWindow : Form
{
    public TransferDraft? Draft {get;private set;}
    public bool SendRequested {get;private set;}
    public bool SaveTemplate {get;private set;}
    internal event Action? EmbeddedCompleted;
    readonly FlowLayoutPanel body, actions;
    internal void UseEmbeddedLayout()
    {
        actions.Dock=DockStyle.None;
        actions.BackColor=Color.Transparent;
        actions.Padding=new Padding(0,4,0,6);
        body.Controls.Add(actions);
        actions.MaximumSize=new Size(Math.Max(1,body.Width-body.Padding.Horizontal-SystemInformation.VerticalScrollBarWidth),0);
    }

    static Button NativeButton(string text,Action action)
    {
        var button=new Button{Text=text,AutoSize=true,FlatStyle=FlatStyle.System,
            MinimumSize=new Size(0,30),Padding=new Padding(6,0,6,0),Margin=new Padding(0,0,8,6)};
        button.Click+=(_,_)=>action();
        return button;
    }
    public TransferWindow(Account account,TransferDraft? initial,bool demo=false,MainWindow? owner=null){
        Text=demo?"simplesend · DEMO":"simplesend · Geld senden";ClientSize=new Size(360,688);MinimumSize=new Size(376,560);StartPosition=FormStartPosition.CenterParent;Font=new Font("Segoe UI",13,GraphicsUnit.Pixel);BackColor=Color.FromArgb(248,250,249);AutoScaleMode=AutoScaleMode.Dpi;AutoScaleDimensions=new SizeF(96,96);Icon=AppArtwork.CreateTrayIcon();Disposed+=(_,_)=>Icon?.Dispose();
        body=new FlowLayoutPanel{Name="TransferScrollBody",Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,WrapContents=false,AutoScroll=true,Padding=new Padding(16,10,16,12)};Controls.Add(body);
        var meta=new FlowLayoutPanel{Width=420,AutoSize=true,WrapContents=false};var date=new DateTimePicker{ShowCheckBox=true,Checked=initial?.Date!=null,Value=initial?.Date?.ToDateTime(TimeOnly.MinValue)??DateTime.Today,MinDate=DateTime.Today,Format=DateTimePickerFormat.Short,Width=140};meta.Controls.Add(date);meta.Controls.Add(DashboardWindow.Label((demo?"DEMO · ":"")+account.Name,12,true));body.Controls.Add(meta);
        var timing=DashboardWindow.Label("Ohne Termin: sofort",11);body.Controls.Add(timing);
        var instant=new CheckBox{Text="Echtzeit",AutoSize=true,Checked=initial?.StandardOnly!=true&&initial?.Date==null,AccessibleName="Echtzeit"};body.Controls.Add(instant);
        var execution=NativeButton("Ausführung",()=>{});
        body.Controls.Add(execution);body.Controls.SetChildIndex(execution,0);
        meta.Visible=timing.Visible=instant.Visible=initial?.Date!=null;
        RoundedCard Card(string title){var card=new RoundedCard{Width=420,MinimumSize=new Size(420,0),Padding=new Padding(14),Margin=new Padding(0,0,0,10)};card.Controls.Add(DashboardWindow.Label(title.ToUpperInvariant(),11,true));body.Controls.Add(card);return card;}
        var recipient=Card("Empfänger");var name=new TextBox{Width=386,AccessibleName="Empfängername",PlaceholderText="Empfänger-Name",Text=initial?.Name??"",MaxLength=70};var iban=new TextBox{Width=386,AccessibleName="IBAN",PlaceholderText="IBAN, z.B. DE …",Text=initial?.Iban??""};recipient.Controls.Add(name);recipient.Controls.Add(iban);var ibanState=DashboardWindow.Label("",11);recipient.Controls.Add(ibanState);
        var amountCard=Card("Betrag");var amount=new NumericUpDown{Width=386,AccessibleName="Betrag",Maximum=100000,DecimalPlaces=2,ThousandsSeparator=true,Value=Math.Clamp(initial?.Amount??0,0,100000),Font=new Font("Segoe UI",30,FontStyle.Bold,GraphicsUnit.Pixel)};amountCard.Controls.Add(amount);var balance=DashboardWindow.Label("",12);amountCard.Controls.Add(balance);var piles=new FlowLayoutPanel{AutoSize=true,WrapContents=false};foreach(int value in new[]{10,20,50,100})piles.Controls.Add(NativeButton(value.ToString(),()=>amount.Value=value));amountCard.Controls.Add(piles);
        var purposeCard=Card("Verwendungszweck · optional");var purpose=new TextBox{Width=386,AccessibleName="Verwendungszweck",MaxLength=140,PlaceholderText="z.B. Miete Mai",Text=initial?.Purpose??""};purposeCard.Controls.Add(purpose);

        var imports=new FlowLayoutPanel{Width=420,AutoSize=true};body.Controls.Add(imports);
        body.Controls.SetChildIndex(imports,4);
        void Expand(bool open)
        {
            body.SuspendLayout();
            execution.Text=open?"Ausführung  ▴":"Ausführung  ▾";
            meta.Visible=timing.Visible=instant.Visible=imports.Visible=open;
            body.ResumeLayout(true);
        }
        execution.Click+=(_,_)=>Expand(!meta.Visible);
        Expand(initial?.Date!=null);
        void Fill(TransferDraft parsed){name.Text=parsed.Name;iban.Text=parsed.Iban;amount.Value=Math.Clamp(parsed.Amount,0,amount.Maximum);purpose.Text=parsed.Purpose;}
        if(owner!=null&&initial?.RoundupId==null)AddRecipientSearch(name,owner.QuickSendRecipients,Fill);
        imports.Controls.Add(NativeButton("Zwischenablage",()=>{
            try{if(ReadInvoice(Clipboard.GetText(),account.Id) is {} draft)Fill(draft);}
            catch(InvalidDataException e){MessageBox.Show(this,e.Message);}
        }));
        var scan=NativeButton("PDF / QR-Bild / Foto …",()=>{});imports.Controls.Add(scan);
        CancellationTokenSource? scanRequest=null;var scanState=new Label{AutoSize=true,MaximumSize=new Size(360,0)};body.Controls.Add(scanState);var cancelScan=NativeButton("Erkennung abbrechen",()=>scanRequest?.Cancel());cancelScan.Visible=false;imports.Controls.Add(cancelScan);FormClosed+=(_,_)=>scanRequest?.Cancel();
        async Task Scan(string path){if(scanRequest!=null)return;scanRequest=new CancellationTokenSource(TimeSpan.FromMinutes(3));var token=scanRequest.Token;scan.Enabled=false;cancelScan.Visible=true;try{var progress=new Progress<string>(message=>{if(!IsDisposed)scanState.Text=message;});string text=await Task.Run(()=>DocumentScanner.Read(path,token,progress),token);if(IsDisposed)return;var parsed=ReadInvoice(text,account.Id);if(parsed==null)return;if(parsed.Iban.Length==0&&parsed.Amount==0){MessageBox.Show(this,"Keine Überweisungsdaten erkannt. Bitte manuell eintragen.");return;}Fill(parsed);MessageBox.Show(this,"Bitte Empfänger, IBAN, Betrag und Verwendungszweck anhand der Rechnung prüfen.");}catch(OperationCanceledException){if(!IsDisposed)scanState.Text="Erkennung abgebrochen.";}catch(Exception ex){if(!IsDisposed)MessageBox.Show(this,ex is InvalidDataException?ex.Message:"Dokument konnte nicht gelesen werden: "+ex.GetType().Name);}finally{scanRequest.Dispose();scanRequest=null;if(!IsDisposed){scan.Enabled=true;cancelScan.Visible=false;}}}
        scan.Click+=async(_,_)=>{using var file=new OpenFileDialog{Filter="Rechnung oder QR-Code|*.pdf;*.png;*.jpg;*.jpeg;*.tif;*.tiff;*.bmp;*.gif"};if(file.ShowDialog(this)==DialogResult.OK)await Scan(file.FileName);};AllowDrop=true;DragEnter+=(_,e)=>e.Effect=e.Data?.GetDataPresent(DataFormats.FileDrop)==true?DragDropEffects.Copy:DragDropEffects.None;DragDrop+=async(_,e)=>{if(e.Data?.GetData(DataFormats.FileDrop) is string[] paths&&paths.Length>0)await Scan(paths[0]);};
        body.Controls.Add(DashboardWindow.Label(demo?"DEMO: Keine Zahlung und keine Verbindung zur Bank.":"Rechnung (PDF oder Bild) hier ablegen",11));
        actions=new FlowLayoutPanel{Name="TransferActions",Dock=DockStyle.Bottom,AutoSize=true,Padding=new Padding(14,8,10,6),BackColor=Color.Transparent};Controls.Add(actions);
        void Finish(bool send,bool template){var draft=new TransferDraft(account.Id,name.Text.Trim(),BankingRules.NormalizeIban(iban.Text),amount.Value,purpose.Text.Trim(),date.Checked?DateOnly.FromDateTime(date.Value):null,initial?.RoundupId,StandardOnly:!instant.Checked||date.Checked);string? error=BankingRules.Validate(draft);if(error!=null){MessageBox.Show(this,error);return;}Draft=draft;SendRequested=send;SaveTemplate=template;if(EmbeddedCompleted is {} completed)completed();else DialogResult=DialogResult.OK;}
        actions.Controls.Add(NativeButton("Entwurf speichern",()=>Finish(false,false)));actions.Controls.Add(NativeButton("Als Vorlage speichern",()=>Finish(false,true)));var send=NativeButton(demo?"Demo-Versand prüfen":"Überweisung prüfen",()=>Finish(true,false));actions.Controls.Add(send);
        void FitTransferBody()
        {
            int contentWidth=Math.Max(1,body.Width-body.Padding.Horizontal-SystemInformation.VerticalScrollBarWidth-LogicalToDeviceUnits(8));
            int fieldWidth=Math.Max(1,contentWidth-recipient.Padding.Horizontal-name.Margin.Horizontal);
            body.SuspendLayout();
            name.Width=iban.Width=amount.Width=purpose.Width=fieldWidth;
            balance.MaximumSize=new Size(fieldWidth,0);
            piles.MaximumSize=new Size(fieldWidth,0);
            foreach(Control preset in piles.Controls)
            {
                preset.AutoSize=false;
                preset.Width=Math.Max(1,fieldWidth/4-preset.Margin.Horizontal);
            }
            piles.WrapContents=false;
            foreach(var card in new[]{recipient,amountCard,purposeCard})
            {
                card.MinimumSize=Size.Empty;
                card.MaximumSize=new Size(contentWidth,0);
                card.MinimumSize=new Size(contentWidth,0);
                card.Width=contentWidth;
            }
            foreach(var row in new[]{meta,imports})
            {
                row.MaximumSize=new Size(Math.Max(1,contentWidth-row.Margin.Horizontal),0);
                row.Width=row.MaximumSize.Width;
                foreach(var label in row.Controls.OfType<Label>())label.MaximumSize=new Size(Math.Max(1,row.Width-label.Margin.Horizontal),0);
            }
            meta.WrapContents=true;
            scanState.MaximumSize=new Size(contentWidth,0);
            foreach(var text in body.Controls.OfType<Label>())text.MaximumSize=new Size(contentWidth,0);
            actions.MaximumSize=TopLevel?Size.Empty:new Size(contentWidth,0);
            body.ResumeLayout(true);
        }
        body.SizeChanged+=(_,_)=>FitTransferBody();
        Shown+=(_,_)=>FitTransferBody();
        void Update(){instant.Enabled=!date.Checked;if(date.Checked)instant.Checked=false;bool named=name.Text.Trim().Length>=2,valid=BankingRules.ValidIban(iban.Text);iban.Enabled=named;amountCard.Enabled=named&&valid&&initial?.RoundupId==null;ibanState.Text=iban.Text.Length==0?"":valid?"IBAN gültig":"IBAN noch unvollständig oder ungültig";ibanState.ForeColor=valid?Color.FromArgb(79,138,106):Color.FromArgb(198,90,90);var mood=BalancePresentation.Create(account.BalanceKnown?account.Balance-amount.Value:null,new());amount.ForeColor=mood.Ink;balance.MaximumSize=new Size(Math.Max(1,amount.Width),0);balance.Text=owner?.AfterTransfer(account,amount.Value)??(account.BalanceKnown?"Danach "+UiFormat.Money(account.Balance-amount.Value,"EUR"):"Kontostand nicht verfügbar");send.Enabled=named&&valid&&amount.Value>0;timing.Text=date.Checked?"Ausführung am "+date.Value.ToString("dd.MM.yyyy"):instant.Checked?"Echtzeit mit SEPA-Fallback":"Normale SEPA-Überweisung";}
        name.TextChanged+=(_,_)=>Update();iban.TextChanged+=(_,_)=>Update();amount.ValueChanged+=(_,_)=>Update();date.ValueChanged+=(_,_)=>Update();instant.CheckedChanged+=(_,_)=>Update();Update();
        if(initial?.RoundupId!=null){imports.Enabled=false;AllowDrop=false;name.ReadOnly=true;iban.ReadOnly=true;amountCard.Enabled=false;}
    }
}
