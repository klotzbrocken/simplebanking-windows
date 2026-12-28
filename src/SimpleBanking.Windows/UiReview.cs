namespace SimpleBanking;
internal static class UiReview
{
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint="SendMessageW")]
    static extern IntPtr SendMessage(IntPtr window,uint message,IntPtr command,IntPtr parameter);
    internal static int Render(string folder)
    {
        Directory.CreateDirectory(folder);
        void Capture(Form form, string name) {
            form.Show(); if(form is not ThemePreview)ThemeStyling.Apply(form);form.PerformLayout(); Application.DoEvents();
            foreach(var card in Descendants(form).OfType<BalanceCard>())card.StopRipple();
            using var bitmap = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
            var floating=form.Controls.Find("TransactionCommands",true).SingleOrDefault();
            if(floating?.Parent is { Dock:DockStyle.None } overlay && floating.Visible)
            {
                using var layer=new Bitmap(floating.Width,floating.Height);
                floating.DrawToBitmap(layer,new Rectangle(Point.Empty,layer.Size));
                using var graphics=Graphics.FromImage(bitmap);
                var location=form.PointToScreen(Point.Empty)-new Size(form.Left,form.Top)+new Size(overlay.Left,overlay.Top);
                if(floating.Region is {} region)
                {
                    using var clip=region.Clone();
                    clip.Translate(location.X,location.Y);
                    graphics.SetClip(clip,System.Drawing.Drawing2D.CombineMode.Intersect);
                }
                graphics.DrawImageUnscaled(layer,location);
            }
            // DrawToBitmap paints sibling controls in reverse order. Include visible
            // top-level suggestions above the underlying page, as on screen.
            foreach(var list in form.Controls.OfType<ListBox>().Where(c=>c.Visible&&c.AccessibleName is "Suchtreffer" or "Bisherige Empfänger"))
            {
                using var layer=new Bitmap(list.Width,list.Height);
                list.DrawToBitmap(layer,new Rectangle(Point.Empty,layer.Size));
                using var graphics=Graphics.FromImage(bitmap);
                graphics.DrawImageUnscaled(layer,list.PointToScreen(Point.Empty)-new Size(form.Left,form.Top));
            }
            bitmap.Save(Path.Combine(folder, name + ".png")); form.Hide();
        }
        using(var dialog=new UnlockDialog(false,(p,enroll)=>p=="correct"?null:"Falsches Master-Passwort.",()=>"Windows Hello abgebrochen.")) {
            dialog.Show();Application.DoEvents();
            var input=(TextBox)dialog.Controls.Find("UnlockPassword",true).Single();var submit=(Button)dialog.Controls.Find("SubmitUnlock",true).Single();var error=(Label)dialog.Controls.Find("UnlockError",true).Single();
            submit.PerformClick();if(!error.Text.StartsWith("Bitte gib"))throw new InvalidOperationException("Empty password lacks inline validation.");
            input.Text="wrong";submit.PerformClick();if(dialog.DialogResult==DialogResult.OK||error.Text.Length==0)throw new InvalidOperationException("Wrong password dismissed dialog.");
            Capture(dialog,"unlock-error");dialog.Show();
            ((Button)dialog.Controls.Find("RevealPassword",true).Single()).PerformClick();if(input.UseSystemPasswordChar)throw new InvalidOperationException("Password reveal failed.");
            input.Text="correct";submit.PerformClick();if(dialog.DialogResult!=DialogResult.OK)throw new InvalidOperationException("Correct password failed.");
        }
        using(var dialog=new UnlockDialog(true,(p,enroll)=>null,()=>"Windows Hello abgebrochen.")){Capture(dialog,"unlock-hello");}
        var vaultFolder = Path.Combine(Path.GetTempPath(), "simplebanking-unlock-" + Guid.NewGuid().ToString("N"));
        try {
            new EncryptedStore(vaultFolder).Save(DemoData.Create(), "Synthetic-unlock-password");
            using var helloKeys=new SelfTests.HelloFixtureKeys();
            using var locked = new MainWindow(false, vaultFolder,helloKeys);
            locked.Show(); Application.DoEvents();
            var action = locked.Controls.Find("UnlockButton", true).Single();
            if (!locked.IsLocked || !action.Visible || !action.Enabled || action.Text != "Entsperren") throw new InvalidOperationException("Unlock action is not accessible.");
            int prompts=0;
            using(var cancelPrompt=new System.Windows.Forms.Timer{Interval=30}) {
                cancelPrompt.Tick+=(_,_)=>{foreach(var form in Application.OpenForms.Cast<Form>().Where(f=>f is UnlockDialog).ToArray()){prompts++;form.DialogResult=DialogResult.Cancel;}};
                cancelPrompt.Start();locked.OpenMainWindow();locked.OpenMainWindow();
                Application.DoEvents();cancelPrompt.Stop();
            }
            if(prompts!=1||!locked.IsLocked)throw new InvalidOperationException("Automatic unlock prompt was missing or duplicated.");
            Capture(locked, "locked-main");
            using var lockedFlyout = new BalanceFlyout(locked); lockedFlyout.RefreshCards();
            Capture(lockedFlyout, "locked-flyout");
            try { locked.UnlockVault("wrong-password"); throw new InvalidOperationException("Wrong password accepted."); }
            catch (System.Security.Cryptography.CryptographicException) { }
            if (!locked.IsLocked || locked.FlyoutAccounts().Count != 0) throw new InvalidOperationException("Failed unlock exposed data.");
            locked.UnlockVault("Synthetic-unlock-password");
            if (locked.IsLocked || locked.FlyoutAccounts().Count == 0) throw new InvalidOperationException("Unlock failed.");
            var helloFixture=new HelloVault(vaultFolder,helloKeys);helloFixture.Enable("Synthetic-unlock-password",IntPtr.Zero);
            locked.Lock();locked.OpenMainWindow();Application.DoEvents();
            if(locked.IsLocked||helloKeys.Prompts!=2)throw new InvalidOperationException("Configured Hello did not unlock automatically.");
            locked.Preferences.LastTab=4;using(var helloSettings=new SettingsWindow(locked)){Capture(helloSettings,"settings-hello-enabled");}
            helloKeys.AfterUnwrap=locked.Lock;locked.Lock();locked.OpenMainWindow();Application.DoEvents();
            if(!locked.IsLocked)throw new InvalidOperationException("A lock during Hello was overridden by a late grant.");
            helloKeys.AfterUnwrap=null;
            helloKeys.Cancel=true;locked.Lock();
            using(var passwordFallback=new System.Windows.Forms.Timer{Interval=40}) {
                bool shown=false;passwordFallback.Tick+=(_,_)=>{var prompt=Application.OpenForms.Cast<Form>().FirstOrDefault(f=>f is UnlockDialog);if(prompt!=null){shown=true;prompt.DialogResult=DialogResult.Cancel;}};
                passwordFallback.Start();locked.OpenMainWindow();Application.DoEvents();passwordFallback.Stop();
                if(!shown||!locked.IsLocked)throw new InvalidOperationException("Canceled Hello did not offer a locked password fallback.");
            }
            helloKeys.Cancel=false;helloFixture.Disable();locked.UnlockVault("Synthetic-unlock-password");
            lockedFlyout.SetPinned(true);lockedFlyout.Show();
            using var ownedSettings=new SettingsWindow(locked);ownedSettings.Show(locked);
            using var ownedDetails=new TransactionDetails(DemoData.Create().Entries[0],false,_=>throw new IOException("Synthetic failure"));ownedDetails.Show(locked);Descendants(ownedDetails).OfType<TextBox>().Single(c=>c.Name=="BookingNote").Text="Unsaved fixture";
            locked.Lock();if(!ownedDetails.IsDisposed)throw new InvalidOperationException("Lock left booking details visible after failed save."); if(!ownedSettings.IsDisposed)throw new InvalidOperationException("Lock retained an account settings window."); locked.Show(); Application.DoEvents();
            if (!locked.IsLocked || !action.Visible || locked.FlyoutAccounts().Count != 0) throw new InvalidOperationException("Relock failed.");
            if(!lockedFlyout.Visible||!lockedFlyout.IsPinned||Descendants(lockedFlyout).OfType<BalanceCard>().Single().RippleRunning)throw new InvalidOperationException("Locked widget retained an animation or disappeared.");
            Capture(lockedFlyout,"locked-widget");lockedFlyout.SetPinned(false);
            locked.UnlockVault("Synthetic-unlock-password");
            locked.Show();locked.ToggleWindowWidth();Application.DoEvents();
            var caption=locked.OwnedForms.Single(form=>form.Name=="WindowTitleActions");
            if(caption.IsDisposed||!caption.Visible)
                throw new InvalidOperationException("The sidebar caption button did not survive lock and unlock.");
        } finally { Directory.Delete(vaultFolder, true); }
        var reportData=DemoData.Create(); MonthlyReport.Write(Path.Combine(folder,"simple.report-demo.pdf"),reportData.Accounts[0],reportData.Entries,reportData.Entries.Max(e=>e.Date));
        using(var demoExit=new MainWindow(true))
        {
            int transitions=0;
            demoExit.LiveSetupRequested+=()=>transitions++;
            demoExit.ExitDemoMode();
            if(transitions!=1||!demoExit.IsDemo)
                throw new InvalidOperationException("The standalone demo did not request the regular instance.");
        }
        using var main = new MainWindow(true);
        ThemeLibrary.Import(main.Preferences,new(new(){["id"]="fixture",["name"]="Mein Theme",["accent"]="#245B99"},new()));
        ThemeLibrary.Import(main.Preferences,new(new(){["id"]="fixture",["name"]="Mein Theme",["accent"]="#287B51"},new()));
        main.Preferences.LastTab=3;
        using(var themeSettings=new SettingsWindow(main)){
            Capture(themeSettings,"theme-library-settings");
            using var timer=new System.Windows.Forms.Timer{Interval=80};bool reviewed=false;
            timer.Tick+=(_,_)=>{var dialog=Application.OpenForms.Cast<Form>().FirstOrDefault(f=>f.Text=="Eigene Themes");if(dialog==null)return;timer.Stop();Capture(dialog,"theme-library-manager");dialog.Show();var list=Descendants(dialog).OfType<ListBox>().Single();if(list.Items.Count!=2)throw new InvalidOperationException("Theme collection lost an import.");list.SelectedIndex=0;Descendants(dialog).OfType<Button>().Single(b=>b.Text=="Verwenden").PerformClick();reviewed=true;};timer.Start();
            typeof(SettingsWindow).GetMethod("ManageThemes",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.Invoke(themeSettings,null);if(!reviewed)throw new InvalidOperationException("Theme manager review missing.");
        }
        main.Preferences.ImportedThemes.Clear();main.Preferences.ThemeId="default";main.Preferences.LastTab=0;main.ApplyPreferences();
        using(var todo=new MainWindow.TodoSettingsWindow(main)){
            Capture(todo,"microsoft-todo-demo");todo.Show();
            if(Descendants(todo).OfType<Button>().Single(b=>b.Text=="Mit Microsoft verbinden").Enabled)throw new InvalidOperationException("Demo allowed Microsoft sign-in.");todo.Hide();
        }
        if (main.CurrentBalance != 3284.52m) throw new InvalidOperationException("Initial account selection is missing.");
        main.SelectAllAccounts();
        if (main.CurrentBalance != main.FlyoutAccounts().Sum(a => a.Balance)) throw new InvalidOperationException("Unified account selection failed.");
        main.SelectFlyoutAccount(0);
        if (main.AllAccountsSelected || main.CurrentBalance != 3284.52m) throw new InvalidOperationException("Returning to a single account failed.");
        Capture(main, "transactions");
        main.Show();Application.DoEvents();
        Descendants(main).OfType<HeaderIcon>().Single(c=>c.AccessibleName=="Suchen").PerformClick();
        var pills=Descendants(main).OfType<FilterPill>().ToArray();pills.Single(p=>p.Text=="Vorgemerkt").PerformClick();pills.Single(p=>p.Text=="Ausgaben").PerformClick();
        if(pills.Count(p=>p.Selected)!=2)throw new InvalidOperationException("Filter selection is not combinable.");Capture(main,"transactions-filter");
        main.Show();pills.Single(p=>p.Text=="Alle").PerformClick();if(pills.Count(p=>p.Selected)!=1)throw new InvalidOperationException("All did not reset filters.");Descendants(main).OfType<HeaderIcon>().Single(c=>c.AccessibleName=="Suchen").PerformClick();

        using(var chatTimer=new System.Windows.Forms.Timer{Interval=80}) {
            bool reviewed=false;
            chatTimer.Tick+=async(_,_)=>{
                var chat=Application.OpenForms.Cast<Form>().FirstOrDefault(f=>f.Text.StartsWith("AI-Assistent ·"));if(chat==null)return;chatTimer.Stop();
                var input=Descendants(chat).OfType<TextBox>().Single(t=>!t.ReadOnly);
                var send=Descendants(chat).OfType<Button>().Single(b=>b.Text=="Fragen");
                input.Text="Wie hoch sind meine Ausgaben?";send.PerformClick();
                for(int n=0;!send.Enabled&&n<200;n++)await Task.Delay(25);
                input.Text="Und meine Einnahmen?";send.PerformClick();
                for(int n=0;!send.Enabled&&n<200;n++)await Task.Delay(25);
                var transcript=Descendants(chat).OfType<TextBox>().Single(t=>t.ReadOnly).Text;
                if(!transcript.Contains("Wie hoch")||!transcript.Contains("Und meine")||!transcript.Contains("Lokale Demo-Auswertung"))throw new InvalidOperationException("Demo conversation lost its history.");
                using var bitmap=new Bitmap(chat.Width,chat.Height);chat.DrawToBitmap(bitmap,new Rectangle(Point.Empty,chat.Size));bitmap.Save(Path.Combine(folder,"ai-conversation-demo.png"));reviewed=true;chat.Close();
            };
            chatTimer.Start();main.OpenAiChat();if(!reviewed)throw new InvalidOperationException("AI conversation review missing.");
        }
        bool categories = main.Preferences.ShowCategories;
        main.Preferences.ShowCategories = true; main.ApplyPreferences(); Capture(main,"transactions-categories");
        main.Show();Application.DoEvents();
        if(main.FormBorderStyle!=FormBorderStyle.FixedSingle||!main.MaximizeBox||main.Controls.Find("WindowTitleBar",true).Length!=0)throw new InvalidOperationException("Native fixed title bar was not restored.");
        SendMessage(main.Handle,0x0112,(IntPtr)0xF030,IntPtr.Zero);
        var wideFrame=main.Size-main.ClientSize;
        var area=Screen.FromControl(main).WorkingArea;
        var wide=WindowPlacement.MainClient(true,main.DeviceDpi,wideFrame,area);
        if(main.ClientSize!=wide||main.FormBorderStyle!=FormBorderStyle.Sizable)
            throw new InvalidOperationException($"Resizable wide preset geometry failed: {main.ClientSize}, expected {wide}.");
        Capture(main,"transactions-wide");
        main.Show();main.CycleCardView(false);
        if(main.CardView(false)!=1)throw new InvalidOperationException("Balance card did not switch to monthly totals.");
        Capture(main,"balance-card-months");
        main.Show();main.CycleCardView(false);
        if(main.CardView(false)!=2)throw new InvalidOperationException("Balance card did not switch to the payment timeline.");
        Capture(main,"balance-card-payment-timeline");
        main.Show();main.CycleCardView(false);
        main.Show();main.ToggleTransactionSidebar();Capture(main,"transactions-sidebar");
        main.Show();
        Descendants(main).OfType<Button>().Single(button=>button.Text=="Terminüberweisung").PerformClick();
        var embedded=Descendants(main).OfType<TransferWindow>().Single();
        if(embedded.TopLevel||!Descendants(embedded).OfType<DateTimePicker>().Single().Checked)
            throw new InvalidOperationException("Embedded scheduled transfer did not open with a date.");
        var transferBody=embedded.Controls.Find("TransferScrollBody",true).OfType<FlowLayoutPanel>().Single();
        var transferActions=embedded.Controls.Find("TransferActions",true).Single();
        if(!transferBody.AutoScroll||transferActions.Parent!=transferBody||transferBody.Dock!=DockStyle.Fill||
           transferBody.Controls.OfType<RoundedCard>().Any(card=>card.Width<transferBody.Width-65))
            throw new InvalidOperationException("The embedded transfer did not use the full scroll pane with inline actions.");
        Capture(main,"transactions-sidebar-transfer");
        main.Show();
        Descendants(main).OfType<Button>().Single(button=>button.Text=="Alle Kategorien").PerformClick();
        if(!embedded.IsDisposed)throw new InvalidOperationException("Closing the embedded transfer left its form alive.");
        main.Show();
        bool standingOrdersChecked=false;
        using(var standingOrdersTimer=new System.Windows.Forms.Timer{Interval=100})
        {
            standingOrdersTimer.Tick+=(_,_) =>
            {
                if(main.OwnedForms.SingleOrDefault(form=>form.Text.StartsWith("Daueraufträge ·",StringComparison.Ordinal)) is not {} dialog)return;
                standingOrdersTimer.Stop();
                var grid=Descendants(dialog).OfType<DataGridView>().Single();
                var fetch=Descendants(dialog).OfType<Button>().Single(button=>button.Text=="Bei der Bank abrufen");
                standingOrdersChecked=grid.Rows.Cast<DataGridViewRow>().Any(row=>Equals(row.Cells[0].Value,"Vermietung · Demo"))&&!fetch.Enabled;
                using var bitmap=new Bitmap(dialog.Width,dialog.Height);
                dialog.DrawToBitmap(bitmap,new Rectangle(Point.Empty,dialog.Size));
                bitmap.Save(Path.Combine(folder,"standing-orders-demo.png"));
                dialog.Close();
            };
            standingOrdersTimer.Start();
            main.OpenStandingOrders();
        }
        if(!standingOrdersChecked)throw new InvalidOperationException("The cached demo standing order did not render with live fetch disabled.");
        main.Show();main.ToggleTransactionSidebar();main.ToggleWindowWidth();
        if(main.ClientSize!=WindowPlacement.MainClient(false,main.DeviceDpi,main.Size-main.ClientSize,area))
            throw new InvalidOperationException("Narrow preset failed.");
        main.ClientSize = new Size(360,688); main.Preferences.ShowCategories = categories; main.ApplyPreferences();
        using var rowFixture = new Form { ClientSize = new Size(348,160), Text = "Buchungszustände" };
        var fixtureList = new TransactionList { Dock = DockStyle.Fill }; rowFixture.Controls.Add(fixtureList);
        var fixtureEntry = DemoData.Create().Entries[0] with { Pending = true, Note = "Beispielnotiz", Category = "Essen & Alltag" };
        fixtureList.Populate([fixtureEntry],false,true); fixtureList.SelectEntry(fixtureEntry);
        Capture(rowFixture,"transaction-pending-selected");
        rowFixture.Show();Application.DoEvents();
        var history=Enumerable.Range(0,100000).Select(i=>fixtureEntry with {Id="history-"+i,Date=DateOnly.FromDateTime(DateTime.Today).AddDays(-i/20)}).ToArray();
        fixtureList.Populate(history,false,true);
        if(fixtureList.TotalEntries!=100000||fixtureList.RealizedCount>30)throw new InvalidOperationException("History allocated offscreen controls.");
        if(fixtureList.ScrollbarShown)throw new InvalidOperationException("Scrollbar visible before scrolling.");
        var viewport=Descendants(fixtureList).OfType<Panel>().Single();
        typeof(Control).GetMethod("OnMouseWheel",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.Invoke(viewport,[new MouseEventArgs(MouseButtons.None,0,10,10,-120)]);
        if(fixtureList.ScrollOffset==0)throw new InvalidOperationException("Mouse wheel did not scroll the virtual list.");
        fixtureList.ScrollTo(1500000);Application.DoEvents();
        if(!fixtureList.ScrollbarShown)throw new InvalidOperationException("Scrolling did not reveal the scrollbar.");
        var idleScroll=System.Diagnostics.Stopwatch.StartNew();while(idleScroll.ElapsedMilliseconds<1300){Application.DoEvents();System.Threading.Thread.Sleep(10);}
        if(fixtureList.ScrollbarShown)throw new InvalidOperationException("Scrollbar remained after scrolling ended.");
        if(fixtureList.ScrollOffset<1000000||fixtureList.RealizedCount>30||fixtureList.RealizedCount==0)throw new InvalidOperationException("Virtual history scrolling failed.");
        int historyOffset=fixtureList.ScrollOffset;fixtureList.Populate(history,false,true);
        if(fixtureList.ScrollOffset!=historyOffset)throw new InvalidOperationException("Refreshing history lost scroll position.");
        Capture(rowFixture,"history-100000");
        fixtureList.Populate([fixtureEntry],false,true);
        using var flyout = new BalanceFlyout(main); flyout.RefreshCards(); Capture(flyout, "flyout");
        flyout.Location=new Point(90,100);flyout.Show();
        var pin=Descendants(flyout).OfType<Button>().Single(b=>b.AccessibleName=="Im Vordergrund halten");pin.PerformClick();
        typeof(Form).GetMethod("OnDeactivate",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.Invoke(flyout,[EventArgs.Empty]);
        if(!flyout.Visible||!flyout.IsPinned||!flyout.TopMost||!main.Preferences.WidgetEnabled)throw new InvalidOperationException("Pinned widget disappeared after focus loss.");
        flyout.SetWidgetHover(false);var widgetCard=Descendants(flyout).OfType<BalanceCard>().Single();
        if(!widgetCard.PrivacyHidden||main.BalancesHidden)throw new InvalidOperationException("Widget privacy affected the main window or failed.");
        using(var privateImage=widgetCard.CreateSurface())privateImage.Save(Path.Combine(folder,"widget-private.png"));
        flyout.SetWidgetHover(true);if(widgetCard.PrivacyHidden)throw new InvalidOperationException("Hover did not reveal widget balance.");
        using(var revealedImage=widgetCard.CreateSurface())revealedImage.Save(Path.Combine(folder,"widget-revealed.png"));
        if(!Descendants(flyout).OfType<Button>().Single(b=>b.AccessibleName=="Widget schließen").Visible)throw new InvalidOperationException("Widget close action missing.");
        Capture(flyout,"desktop-widget");
        using(var restoredWidget=new BalanceFlyout(main)){restoredWidget.RestoreWidget();if(!restoredWidget.IsPinned||restoredWidget.Location!=new Point(90,100))throw new InvalidOperationException("Widget position did not restore.");restoredWidget.Hide();}
        flyout.Show();pin.PerformClick();if(flyout.IsPinned||!flyout.Visible)throw new InvalidOperationException("Unpin must release the pin without closing the active flyout.");flyout.Hide();
        flyout.SetPinned(true);flyout.Show();Descendants(flyout).OfType<Button>().Single(b=>b.AccessibleName=="Widget schließen").PerformClick();
        if(flyout.Visible||flyout.IsPinned||main.Preferences.WidgetEnabled)throw new InvalidOperationException("Widget close did not clear its persistent state.");
        flyout.ToggleQuickSend();Capture(flyout,"quick-send");flyout.Show();
        flyout.SetPinned(true);var workArea=Screen.FromControl(flyout).WorkingArea;flyout.Location=new Point(workArea.Right-flyout.Width,workArea.Bottom-178);flyout.RefreshCards();
        if(!workArea.Contains(flyout.Bounds))throw new InvalidOperationException("Expanded widget escaped the work area.");
        flyout.Location=new Point(30000,30000);flyout.FitWidgetToDisplay();
        if(!Screen.AllScreens.Any(s=>s.WorkingArea.Contains(flyout.Bounds)))throw new InvalidOperationException("Disconnected-monitor widget did not return to a visible display.");
        flyout.SetPinned(false);
        var quick=Descendants(flyout).OfType<QuickSendPanel>().Single();
        Descendants(quick).OfType<Button>().Single(b=>b.AccessibleName=="Vorlage Gemeinsames Essen").PerformClick();
        if(!Descendants(quick).OfType<Button>().Single(b=>b.Text=="Prüfen").Enabled)throw new InvalidOperationException("Quick Send favorite did not fill a valid draft.");
        Capture(flyout,"quick-send-filled");flyout.Show();Application.DoEvents();
        var fixtureData=(BankData)typeof(MainWindow).GetField("data",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(main)!;
        int paymentCount=fixtureData.Payments.Count;
        Descendants(quick).OfType<Button>().Single(b=>b.Text=="Prüfen").PerformClick();
        if(fixtureData.Payments.Count!=paymentCount||!quick.Controls.Find("QuickSendReview",true).Any())throw new InvalidOperationException("Review must freeze the draft without sending.");
        Capture(flyout,"quick-send-review");flyout.Show();Application.DoEvents();
        Descendants(quick).OfType<Button>().Single(b=>b.Text=="Zurück").PerformClick();
        if(quick.Controls.Find("QuickSendReview",true).Any()||!Descendants(quick).OfType<Button>().Single(b=>b.Text=="Prüfen").Enabled)throw new InvalidOperationException("Back lost the draft.");
        Descendants(quick).OfType<Button>().Single(b=>b.Text=="Prüfen").PerformClick();main.SelectFlyoutAccount(1);
        if(quick.Controls.Find("QuickSendReview",true).Any()||fixtureData.Payments.Count!=paymentCount)throw new InvalidOperationException("Changing the source account retained a payment confirmation.");
        main.SelectFlyoutAccount(0);Descendants(quick).OfType<Button>().First(b=>b.AccessibleName?.StartsWith("Vorlage ")==true).PerformClick();
        Descendants(quick).OfType<Button>().Single(b=>b.Text=="Prüfen").PerformClick();
        Descendants(quick).OfType<Button>().Single(b=>b.Text=="Demo simulieren").PerformClick();Application.DoEvents();
        if(fixtureData.Payments.Count!=paymentCount+1||!fixtureData.Payments.Last().Demo||quick.Busy)throw new InvalidOperationException("Inline demo must record exactly one simulated payment.");
        var editedDraft = fixtureData.Payments.Last().Draft with { Purpose = "Audit fixture" };
        var originalDraft = editedDraft with { Purpose = "Saved draft" };
        fixtureData.Drafts.Add(originalDraft);
        var bankBusyField = typeof(MainWindow).GetField("bankBusy", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        string blocked;
        try {
            blocked = main.SubmitPayment(editedDraft, false, loadedDraft: originalDraft, confirm: () => {
                bankBusyField.SetValue(main, true);
                return true;
            }).GetAwaiter().GetResult();
        } finally {
            bankBusyField.SetValue(main, false);
        }
        if (!blocked.StartsWith("Nicht gesendet") || fixtureData.Payments.Count != paymentCount + 1 || !fixtureData.Drafts.Any(draft => ReferenceEquals(draft, originalDraft)))
            throw new InvalidOperationException("A bank operation starting during confirmation must prevent sending and keep the draft.");
        main.SubmitPayment(editedDraft, true, loadedDraft: originalDraft).GetAwaiter().GetResult();
        if (fixtureData.Payments.Count != paymentCount + 2 || fixtureData.Drafts.Any(draft => ReferenceEquals(draft, originalDraft)))
            throw new InvalidOperationException("Successful simulated send must remove the original draft, even if it was edited.");
        Capture(flyout,"quick-send-result");main.SelectFlyoutAccount(1);
        if(Descendants(quick).OfType<TextBox>().Any(t=>t.AccessibleName is "Empfänger" or "IBAN" or "Verwendungszweck"&&t.Text.Length>0))throw new InvalidOperationException("Quick Send retained another account's recipient.");
        main.SelectAllAccounts();if(Descendants(flyout).OfType<QuickSendPanel>().Any())throw new InvalidOperationException("Quick Send remains available without a single source account.");main.SelectFlyoutAccount(0);
        main.Show();Application.DoEvents();
        var commands=main.Controls.Find("TransactionCommands",true).Single();
        foreach(string action in new[]{"Suchen","Dashboard","Attention Inbox","Weitere Aktionen","Geld senden"})
        {
            var command=Descendants(commands).Single(c=>c.AccessibleName==action);
            if(!command.Visible||command.Right>commands.ClientSize.Width)
                throw new InvalidOperationException("Command unavailable at compact width: "+action);
        }
        var titleActions=main.OwnedForms.Single(form=>form.Name=="WindowTitleActions");
        var sidebarCommand=Descendants(titleActions).OfType<Button>().Single(b=>b.AccessibleName=="Seitenleiste");
        var compactList=Descendants(main).OfType<TransactionList>().Single();
        if(sidebarCommand.Visible || Descendants(commands).Any(c=>c.AccessibleName=="Seitenleiste"))
            throw new InvalidOperationException("Sidebar toggle leaked into the compact layout.");
        if(commands.Parent is not {} floatingHost || floatingHost.Dock!=DockStyle.None ||
           !compactList.Bounds.Contains(floatingHost.Bounds))
            throw new InvalidOperationException("The compact command bar is outside the transaction list.");
        var searchCommand=Descendants(commands).OfType<Button>().Single(b=>b.AccessibleName=="Suchen");
        searchCommand.PerformClick();
        var searchInput=Descendants(main).OfType<TextBox>().Single(b=>b.AccessibleName=="Umsätze durchsuchen");
        if(!searchInput.Visible||searchInput.Width<main.ClientSize.Width*.75||
           !Descendants(main).OfType<Button>().Any(b=>b.Visible&&b.Text.StartsWith("Händler: ")))
            throw new InvalidOperationException("The search field or its initial suggestions are missing.");
        Capture(main,"transactions-search-compact");
        main.Show();searchCommand.PerformClick();
        compactList.ScrollTo(int.MaxValue);
        var lastRow=Descendants(compactList).OfType<BookingRow>().Where(row=>row.Top>=0).MaxBy(row=>row.Bottom);
        if(lastRow==null||lastRow.RectangleToScreen(lastRow.ClientRectangle).Bottom>
           floatingHost.RectangleToScreen(floatingHost.ClientRectangle).Top)
            throw new InvalidOperationException("The last transaction is covered by the floating bar.");
        compactList.ScrollTo(0);
        Capture(main,"commands-compact");
        main.ToggleWindowWidth();main.Show();Application.DoEvents();
        if(!commands.Visible || commands.Parent?.Dock!=DockStyle.Right || commands.Height<=commands.Width ||
           !commands.Parent.ClientRectangle.Contains(commands.Bounds))
            throw new InvalidOperationException("Wide command bar did not align vertically on the right.");
        Descendants(commands).OfType<Button>().Single(b=>b.AccessibleName=="Dashboard").PerformClick();
        var openedDashboard=main.OwnedForms.OfType<DashboardWindow>().Single();
        Descendants(openedDashboard).OfType<TabControl>().Single().SelectedIndex=6;
        if(!Descendants(openedDashboard).OfType<ListView>().Any(list=>list.Items.Count>0))
            throw new InvalidOperationException("The dashboard did not list demo direct debits.");
        openedDashboard.Close();
        if(Screen.FromControl(main).WorkingArea.Width>=main.Width+100)
        {
            var preset=main.ClientSize;
            main.ClientSize=new Size(preset.Width+100,preset.Height);
            Application.DoEvents();
            if(main.ClientSize.Width<=preset.Width||!commands.Visible||commands.Parent?.Dock!=DockStyle.Right)
                throw new InvalidOperationException("Resizing the wide window broke its command bar.");
            main.ClientSize=preset;
        }
        Application.DoEvents();
        if(compactList.Bounds.IntersectsWith(floatingHost.Bounds)||floatingHost.Right>main.ClientSize.Width)
            throw new InvalidOperationException("Wide command bar overlaps the transaction list.");
        Capture(main,"commands-wide");
        main.Show();
        sidebarCommand.PerformClick();
        if(!main.Controls.Find("DockedSidebar",true).Any(panel=>panel.Visible))
            throw new InvalidOperationException("Sidebar did not open on demand.");
        var sidebar=main.Controls.Find("DockedSidebar",true).Single();
        foreach(var (section,entry) in new[]{("Konten","Alle Konten"),("Kategorien","Alle Kategorien"),("Auswertungen","Finanzstatus")})
        {
            var heading=Descendants(sidebar).OfType<Button>().Single(button=>button.AccessibleName==section);
            var row=Descendants(sidebar).OfType<Button>().First(button=>button.Text.StartsWith(entry,StringComparison.Ordinal));
            heading.PerformClick();
            if(row.Visible)throw new InvalidOperationException("Sidebar section did not collapse: "+section);
            heading.PerformClick();
            if(!row.Visible)throw new InvalidOperationException("Sidebar section did not expand: "+section);
        }
        Descendants(sidebar).OfType<Button>().Single(button=>button.Text=="Mobilität").PerformClick();
        var selectedCategory=Descendants(sidebar).OfType<Button>().Single(button=>button.Text=="Mobilität");
        if(selectedCategory.AccessibleDescription!="Ausgewählt")
            throw new InvalidOperationException("The selected category has no selection state.");
        Capture(main,"commands-maximized-sidebar");
        main.Show();
        SendMessage(main.Handle,0x0112,(IntPtr)0xF030,IntPtr.Zero);
        if(main.IsWideWindow||main.WindowState!=FormWindowState.Normal||sidebarCommand.Visible||
           commands.Parent?.Dock!=DockStyle.None)
            throw new InvalidOperationException("The second caption click did not restore the compact view.");
                using(var panelCard=new BalanceCard(main,false){Size=new Size(348,140)})
        using(var trayCard=new BalanceCard(main,true){Size=new Size(348,140)}) {
            int panelMode=main.Preferences.PanelSubtitleStyle,flyoutMode=main.Preferences.FlyoutSubtitleStyle;
            main.Preferences.PanelSubtitleStyle=main.Preferences.FlyoutSubtitleStyle=0;
            using var panelBitmap=panelCard.CreateSurface();using var trayBitmap=trayCard.CreateSurface();
            using var mood=new Bitmap(348,620);using(var graphics=Graphics.FromImage(mood))main.PaintMood(graphics,new Rectangle(0,0,348,620));
            if(mood.GetPixel(347,610).ToArgb()==main.Theme.Surface.ToArgb())throw new InvalidOperationException("Money Mood does not extend through the entire window.");
            foreach(float t in new[]{0f,.2f,.5f,1f,1.5f}) {using var frame=Ripple.Render(panelBitmap,new PointF(190,65),t);frame.Save(Path.Combine(folder,"ripple-"+t.ToString("0.0",System.Globalization.CultureInfo.InvariantCulture)+".png"));}
            main.Preferences.PanelSubtitleStyle=panelMode;main.Preferences.FlyoutSubtitleStyle=flyoutMode;
        }
        main.Show();Application.DoEvents();
        var animatedCard=Descendants(main).OfType<BalanceCard>().Single();animatedCard.StartRipple();
        if(!animatedCard.RippleRunning)throw new InvalidOperationException("Ripple did not start.");
        var elapsed=System.Diagnostics.Stopwatch.StartNew();while(elapsed.ElapsedMilliseconds<1800){Application.DoEvents();System.Threading.Thread.Sleep(10);}
        if(animatedCard.RippleRunning)throw new InvalidOperationException("Ripple timer stays active at idle.");main.Hide();
        using(var gallery=new Form{ClientSize=new Size(680,480),Text="Mitgelieferte Icons"}) {
            var grid=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoScroll=true};gallery.Controls.Add(grid);
            foreach(var id in new[]{"sparkasse","volksbank","deutsche-bank","commerzbank","postbank","ing","dkb","bunq","n26","c24"}) {
                var logo=BankArtwork.LoadLogo(new Account("x",id,"","EUR",0,LogoId:id),40)??throw new InvalidOperationException("Missing bank logo: "+id);
                var item=new PictureBox{Image=logo,Size=new Size(52,52),SizeMode=PictureBoxSizeMode.CenterImage};item.Disposed+=(_,_)=>logo.Dispose();grid.Controls.Add(item);
            }
            foreach(var symbol in new[]{"settings","refresh","search","filter","categories","all","more","copy","close","subtitle","metrics","daily","bankfees"})grid.Controls.Add(new HeaderIcon(symbol,symbol,()=>{}));
            Capture(gallery,"icons");
        }
        main.Hide();flyout.Show();Application.DoEvents();
        var doubleCard=Descendants(flyout).OfType<BalanceCard>().Single();
        typeof(Control).GetMethod("OnDoubleClick",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.Invoke(doubleCard,[EventArgs.Empty]);
        if(!main.Visible||flyout.Visible)throw new InvalidOperationException("Flyout double-click did not open transactions.");main.Hide();
        int oldMode=main.Preferences.FlyoutSubtitleStyle;
        foreach(int mode in new[]{1,2}) { main.Preferences.FlyoutSubtitleStyle=mode;flyout.RefreshCards();Capture(flyout,"flyout-subtitle-"+mode); }
        main.Preferences.FlyoutSubtitleStyle=oldMode;
        foreach(string themeId in new[]{"sunrise","gameboy","btx"}){main.Preferences.ThemeId=themeId;main.ApplyPreferences();Capture(main,"theme-"+themeId);flyout.RefreshCards();Capture(flyout,"theme-flyout-"+themeId);if(themeId=="btx"){flyout.Show();Descendants(flyout).OfType<BalanceCard>().Single().StartRipple();if(Descendants(flyout).OfType<BalanceCard>().Single().RippleRunning)throw new InvalidOperationException("BTX started a disabled ripple.");flyout.Hide();}}
        main.Preferences.ThemeId="default";main.Preferences.DarkAppearance=true;main.ApplyPreferences();Capture(main,"theme-dark");main.Preferences.DarkAppearance=false;main.ApplyPreferences();
        using(var dashboard=new DashboardWindow(main)) {
            for(int tab=0;tab<8;tab++){dashboard.ShowTab(tab);Capture(dashboard,"dashboard-"+tab);}dashboard.ShowSubscriptionMode("Statistik");Capture(dashboard,"subscriptions-statistics");dashboard.ShowSubscriptionMode("Kalender");Capture(dashboard,"subscriptions-calendar");
        }
        using(var assistant=new RuleAssistant(main,main.AnalysisSnapshot()))Capture(assistant,"rule-assistant");
        void Modal(Action open,string title,string filename){using var timer=new System.Windows.Forms.Timer{Interval=100};bool captured=false;timer.Tick+=(_,_)=>{var form=Application.OpenForms.Cast<Form>().FirstOrDefault(f=>f.Text==title);if(form==null)return;timer.Stop();Capture(form,filename);captured=true;form.Close();};timer.Start();open();timer.Stop();if(!captured)throw new InvalidOperationException("Modal review not captured: "+title);}
        Modal(main.OpenAttentionInbox,"Was muss ich tun?","attention-inbox");
        Modal(main.OpenDirectDebits,"Lastschriften","lastschriften");
        Modal(main.OpenPayments,"simplesend · Demo-Journal","payment-journal");
        Modal(main.OpenPaymentTemplates,"simplesend · Vorlagen","payment-templates");
        using(var merchantEditor=new MerchantRuleEditor(new("review",true,100,"Empfänger","Enthält","rewe","Mein Supermarkt"),DemoData.Create().Entries))Capture(merchantEditor,"merchant-rule-editor");
        Modal(main.OpenMerchantRules,"Händler-Regeln","merchant-rules");
        Modal(main.OpenRoundups,"Aufrunden","roundups");
        Modal(main.OpenAiChat,"AI-Assistent · DEMO","ai-demo");
        using(var updater=new UpdateWindow(true)){Capture(updater,"p2-updater");updater.Show();Descendants(updater).OfType<Button>().Single(b=>b.Text=="Nach Updates suchen").PerformClick();Capture(updater,"p2-updater-demo");}
        using(var clientEditor=new AutomationClientEditor(fixtureData.Accounts))Capture(clientEditor,"p2-mcp-client-editor");
        var automation=AutomationAccess.Create("Demo-Assistent",["accounts","drafts"],[fixtureData.Accounts[0].Id],90);fixtureData.AutomationClients.Add(automation.Client);
        Modal(main.ManageAutomationClients,"CLI / MCP · Clients","p2-mcp-clients");
        main.Preferences.AutomationEnabled=true;int oldDrafts=fixtureData.Drafts.Count,oldPayments=fixtureData.Payments.Count;
        var draftArgs=new System.Text.Json.Nodes.JsonObject{["account_id"]=fixtureData.Accounts[0].Id,["recipient"]="Demo-Empfänger",["iban"]=DemoData.Iban(1),["amount"]=12.34m,["purpose"]="Synthetischer MCP-Test",["request_id"]="review"};
        var request=new System.Text.Json.Nodes.JsonObject{["name"]="prepare_transfer",["token"]=automation.Token,["arguments"]=draftArgs};
        main.DispatchAutomation(request);main.DispatchAutomation(request);
        if(fixtureData.AutomationDrafts.Count!=1||fixtureData.Drafts.Count!=oldDrafts||fixtureData.Payments.Count!=oldPayments)throw new InvalidOperationException("MCP request executed a payment or created duplicate drafts.");
        main.Preferences.AutomationEnabled=false;bool denied=false;try{main.DispatchAutomation(request);}catch(InvalidOperationException){denied=true;}if(!denied)throw new InvalidOperationException("Disabled automation accepted a request.");
        using(var reviewTimer=new System.Windows.Forms.Timer{Interval=80}){
            reviewTimer.Tick+=(_,_)=>{
                var list=Application.OpenForms.Cast<Form>().FirstOrDefault(f=>f.Text=="MCP · Überweisungsentwürfe prüfen");if(list==null)return;reviewTimer.Stop();
                Capture(list,"p2-mcp-drafts");list.Show();
                using var approveTimer=new System.Windows.Forms.Timer{Interval=80};approveTimer.Tick+=(_,_)=>{
                    var preview=Application.OpenForms.Cast<Form>().FirstOrDefault(f=>f.Text=="Entwurf von Demo-Assistent");if(preview==null)return;approveTimer.Stop();Capture(preview,"p2-mcp-draft-approval");preview.Show();Descendants(preview).OfType<Button>().Single(b=>b.Text=="Als Entwurf freigeben").PerformClick();
                };approveTimer.Start();Descendants(list).OfType<Button>().Single(b=>b.Text=="Ausgewählten Entwurf prüfen").PerformClick();list.Close();
            };reviewTimer.Start();main.ReviewAutomationDrafts();
        }
        if(fixtureData.Drafts.Count!=oldDrafts+1||fixtureData.Payments.Count!=oldPayments||fixtureData.AutomationDrafts.Single().State!="Als Entwurf freigegeben")throw new InvalidOperationException("Explicit MCP draft approval failed or executed a payment.");
        using(var templateEditor=new PaymentTemplateEditor(DemoData.Create().Accounts[0].Id,DemoData.Create().PaymentTemplates[0],0)){Capture(templateEditor,"template-editor");templateEditor.Show();Descendants(templateEditor).OfType<TextBox>().Single(t=>t.AccessibleName=="Symbol").Text="🏠";Descendants(templateEditor).OfType<Button>().Single(t=>t.Text=="Speichern").PerformClick();if(templateEditor.Result?.Symbol!="🏠"||templateEditor.Result.Draft.AccountId!=DemoData.Create().Accounts[0].Id)throw new InvalidOperationException("Template edit lost symbol or source account.");}
        using(var transfer=new TransferWindow(DemoData.Create().Accounts[0],DemoData.Create().PaymentTemplates[0].Draft,true)){
            Capture(transfer,"transfer-demo");transfer.Show();Descendants(transfer).OfType<Button>().Single(b=>b.Text=="Demo-Versand prüfen").PerformClick();if(!transfer.SendRequested||transfer.Draft?.Amount!=25)throw new InvalidOperationException("Demo transfer review did not preserve draft.");transfer.Hide();
        }
        using(var transfer=new TransferWindow(DemoData.Create().Accounts[0],DemoData.Create().PaymentTemplates[0].Draft,true)){
            transfer.Show();var instant=Descendants(transfer).OfType<CheckBox>().Single(c=>c.AccessibleName=="Echtzeit");
            ThemeStyling.Apply(transfer);
            var compactSize=transfer.ClientSize;
            Descendants(transfer).OfType<Button>().Single(b=>b.Text.StartsWith("Ausführung")).PerformClick();
            Application.DoEvents();
            if(!instant.Visible||transfer.ClientSize!=compactSize||Descendants(transfer).OfType<FlowLayoutPanel>().Single(c=>c.Name=="TransferScrollBody").HorizontalScroll.Visible)
                throw new InvalidOperationException("Expanded transfer settings do not fit the compact window.");
            instant.Checked=true;Capture(transfer,"transfer-instant");
            var date=Descendants(transfer).OfType<DateTimePicker>().Single();date.Checked=true;date.Value=DateTime.Today.AddDays(1);Application.DoEvents();
            if(instant.Enabled||instant.Checked)throw new InvalidOperationException("Scheduled transfer retained instant-only mode.");
            transfer.Close();
        }
        string selectedTheme=main.Preferences.ThemeId;using var settings = new SettingsWindow(main); Capture(settings, "settings");
        settings.ShowReviewTab(3); Capture(settings,"settings-behavior");if(main.Preferences.ThemeId!=selectedTheme)throw new InvalidOperationException("Opening settings changed the selected theme.");
        settings.ShowReviewTab(1); Capture(settings,"settings-accounts");
        for(int tab=0;tab<8;tab++){settings.ShowReviewTab(tab);Capture(settings,"settings-tab-"+tab);}
        settings.Show();
        var lookup=Descendants(settings).OfType<TextBox>().Single(c=>c.AccessibleName=="Einstellungen suchen");
        lookup.Focus();
        lookup.Text="Kontowetter";
        Application.DoEvents();
        var hits=Descendants(settings).OfType<ListBox>().Single(c=>c.AccessibleName=="Suchtreffer");
        if(!hits.Visible||!hits.Items.Cast<string>().Any(s=>s.Contains("Kontowetter"))||main.Preferences.ThemeId!=selectedTheme)
            throw new InvalidOperationException("Settings search failed or changed the theme.");
        Capture(settings,"settings-search");
        lookup.Clear();
        using var setup = new BankSetupWindow(new(false), true); Capture(setup, "welcome");
        setup.Show(); setup.VerifyNavigation(); setup.Hide();
        setup.Show(); setup.VerifyApproval(Capture); setup.Hide();
        setup.ShowReviewStep(1); Capture(setup, "master-password");
        setup.ShowReviewStep(3); Capture(setup, "credentials");
        using var bank = new BankSetupWindow(new(false)); Capture(bank, "bank-search");
        setup.RenderStep(1);setup.Show();Application.DoEvents();
        if(Descendants(setup).OfType<TextBox>().Any(field=>field.Height!=field.PreferredHeight))
            throw new InvalidOperationException("Setup inputs are not using their native height.");
        Capture(setup,"setup-native-inputs");
        setup.RenderStep(7);setup.Show();Application.DoEvents();
        var setupButtons=Descendants(setup).OfType<Button>().ToArray();
        var setupBack=setupButtons.Single(button=>button.Text=="Zurück");
        var setupNext=setupButtons.Single(button=>button.Text=="Weiter");
        var diagnosticsButton=setupButtons.Single(button=>button.Text=="Diagnose kopieren");
        if(diagnosticsButton.Visible||!setupBack.Visible||setupBack.Right>=setupNext.Left)
            throw new InvalidOperationException("The setup overview footer actions are out of order.");
        Capture(setup,"setup-overview");
        setup.RenderStep(8);setup.Show();Application.DoEvents();
        if(!setupNext.Visible||setupBack.Visible||diagnosticsButton.Visible||setupNext.Text!="Los geht's!")
            throw new InvalidOperationException("The last setup page must show only its finish action.");
        Capture(setup,"setup-finish");
        var original = DemoData.Create().Entries[0]; Entry? saved = null;
        using var details = new TransactionDetails(original, false, e => saved = e, (e,bytes)=>e with{MerchantLogo=bytes,CustomLogo=null}); Capture(details, "booking-details");
        static IEnumerable<Control> Descendants(Control root) => root.Controls.Cast<Control>().SelectMany(c => new[] { c }.Concat(Descendants(c)));
        details.Show();
        var datePanel=details.Controls.Find("BookingDates",true).Single();var valueDate=details.Controls.Find("ValueDate",true).Single();if(!valueDate.Visible||valueDate.Right>datePanel.Width)throw new InvalidOperationException("Value date is clipped.");
        var reminderButton=Descendants(details).OfType<Button>().Single(b=>b.AccessibleName=="Erinnerung bearbeiten");
        using(var reminderTimer=new System.Windows.Forms.Timer{Interval=30}){
            reminderTimer.Tick+=(_,_)=>{var dialog=Application.OpenForms.Cast<Form>().FirstOrDefault(f=>f.Text=="Erinnerung");if(dialog==null)return;reminderTimer.Stop();Descendants(dialog).OfType<DateTimePicker>().Single().Value=DateTime.Today.AddDays(2).AddHours(10);Capture(dialog,"booking-reminder");dialog.Show();Descendants(dialog).OfType<Button>().Single(b=>b.Text=="Speichern").PerformClick();};
            reminderTimer.Start();reminderButton.PerformClick();
        }
        if(saved?.ReminderAt!=DateTime.Today.AddDays(2).AddHours(10))throw new InvalidOperationException("Reminder icon did not save selected date.");
        if(!Descendants(details).OfType<Button>().Any(b=>b.AccessibleName=="Händlerlogo ändern")||Descendants(details).Any(c=>c.Text=="Bild auswählen …"))throw new InvalidOperationException("Logo action must live on the amount artwork.");
        var category = Descendants(details).OfType<ComboBox>().Single(c=>c.Name!="LogoScope"); if(category.SelectedItem is not KeyValuePair<string,string> current||current.Key!=original.Category)
            throw new InvalidOperationException("The selected category does not match the booking.");
        if(scrolledRight(details))throw new InvalidOperationException("Booking details overflow horizontally.");
        static bool scrolledRight(TransactionDetails form)=>form.Controls.OfType<FlowLayoutPanel>().Single().HorizontalScroll.Visible;
        category.SelectedItem=category.Items.Cast<KeyValuePair<string,string>>().Single(pair=>pair.Key=="Shopping");
        if (saved?.Category != "Shopping" || saved.Id != original.Id || saved.AccountId != original.AccountId) throw new InvalidOperationException("Detail category save changed the wrong booking.");
        var note = Descendants(details).OfType<TextBox>().Single(c => c.Name=="BookingNote"); note.Text = "Synthetische Prüfnotiz";
        var scroller = details.Controls.OfType<FlowLayoutPanel>().Single(); scroller.ScrollControlIntoView(note.Parent!); Application.DoEvents(); if(!details.FlushNote())throw new InvalidOperationException("Note flush failed.");
        if (saved?.Note != note.Text || saved.Category != "Shopping") throw new InvalidOperationException("Detail note save lost the category.");
        scroller.AutoScrollPosition = new Point(0,scroller.VerticalScroll.Maximum);
        Capture(details,"booking-details-note");
        bool failNote=true;Entry? recoveredNote=null;
        using(var failingDetails=new TransactionDetails(original,false,e=>{if(failNote)throw new IOException("Synthetic storage failure");recoveredNote=e;})) {
            failingDetails.Show();var input=Descendants(failingDetails).OfType<TextBox>().Single(c=>c.Name=="BookingNote");input.Text="Notiz trotz Speicherfehler erhalten";
            if(failingDetails.FlushNote())throw new InvalidOperationException("Failed note write reported success.");
            failingDetails.Close();if(failingDetails.IsDisposed||input.Text!="Notiz trotz Speicherfehler erhalten")throw new InvalidOperationException("Failed close lost the note draft.");
            Capture(failingDetails,"booking-note-save-error");failingDetails.Show();failNote=false;failingDetails.Close();
            if(recoveredNote?.Note!="Notiz trotz Speicherfehler erhalten")throw new InvalidOperationException("Note retry lost its draft.");
        }
        using(var empty=new Form{ClientSize=new Size(360,260)}){var list=new TransactionList{Dock=DockStyle.Fill};empty.Controls.Add(list);list.Populate([],false,true);Capture(empty,"transactions-empty");if(!Descendants(empty).Any(c=>c is EmptyBookings))throw new InvalidOperationException("Missing empty state.");}
        using(var enriched=new TransactionDetails(DemoData.Create().Entries.Single(e=>e.Id=="demo-reminder"),false,_=>{})){enriched.Show();var scroll=enriched.Controls.OfType<FlowLayoutPanel>().Single();scroll.AutoScrollPosition=new Point(0,scroll.VerticalScroll.Maximum);Capture(enriched,"booking-attachments");}
        using(var wallpaper=new Bitmap(24,24)){
            using(var graphics=Graphics.FromImage(wallpaper)){graphics.Clear(Color.FromArgb(235,244,255));using var pen=new Pen(Color.FromArgb(212,228,246));graphics.DrawLine(pen,0,0,24,24);}
            using var bytes=new MemoryStream();wallpaper.Save(bytes,System.Drawing.Imaging.ImageFormat.Png);
            var values=ThemeFiles.Read("id=preview\nname=Windows Blau\naccent=#2468A0\npositive=#236548\ncardLight=#EBF4FF\ncardDark=#203040\ninkLight=#17334A\ninkDark=#EAF3FA\nwallpaper=paper.png\nwallpaperDark=dark.png\n");
            using(var graphics=Graphics.FromImage(wallpaper))graphics.Clear(Color.FromArgb(32,48,64));using var darkBytes=new MemoryStream();wallpaper.Save(darkBytes,System.Drawing.Imaging.ImageFormat.Png);
            var package=new ThemePackage(values,new(){["paper.png"]=bytes.ToArray(),["dark.png"]=darkBytes.ToArray()});package.Write(Path.Combine(folder,"sample-theme.zip"));
            string selected=main.Preferences.ThemeId;using(var preview=new ThemePreview(package))Capture(preview,"theme-import-preview");if(main.Preferences.ThemeId!=selected)throw new InvalidOperationException("Preview changed the active theme.");
            using var themed=new MainWindow(true);themed.Preferences.ThemeId="custom";themed.Preferences.CustomTheme=package.Values;themed.Preferences.CustomThemeImages=package.Images;themed.ApplyPreferences();Capture(themed,"theme-package-transactions");
            themed.Preferences.ThemeId="default";themed.ApplyPreferences();Capture(themed,"theme-package-reset");
        }
        foreach(var themeId in new[]{"default","btx"}){
            main.Preferences.ThemeId=themeId;main.Preferences.DarkAppearance=true;main.ApplyPreferences();
            using var themedSettings=new SettingsWindow(main);themedSettings.ShowReviewTab(3);Capture(themedSettings,"p1-settings-"+themeId);
            using var themedDashboard=new DashboardWindow(main);themedDashboard.ShowFixedCosts();Capture(themedDashboard,"p1-fixed-"+themeId);themedDashboard.ShowTab(3);Capture(themedDashboard,"p1-age-"+themeId);themedDashboard.ShowTab(0);Capture(themedDashboard,"p1-mmi-"+themeId);
            using var rules=new RuleAssistant(main,main.AnalysisSnapshot());Capture(rules,"p1-rules-"+themeId);
            using var themedDetails=new TransactionDetails(DemoData.Create().Entries[0],false,_=>{});Capture(themedDetails,"p1-details-"+themeId);
        }
        main.Preferences.ThemeId="btx";main.Preferences.BtxCrtEnabled=true;main.ApplyPreferences();main.Show();ThemeStyling.Refresh();Application.DoEvents();
        var crt=main.OwnedForms.OfType<BtxCrtOverlay>().Single();if(!crt.Visible)throw new InvalidOperationException("BTX overlay did not open.");
        main.Hide();Application.DoEvents();if(crt.Visible)throw new InvalidOperationException("BTX overlay remained visible after hiding its owner.");
        main.Show();Application.DoEvents();if(!crt.Visible)throw new InvalidOperationException("BTX overlay did not follow its owner.");
        main.Preferences.ThemeId="default";main.Preferences.BtxCrtEnabled=false;main.Preferences.DarkAppearance=false;main.ApplyPreferences();
        if(!crt.IsDisposed)throw new InvalidOperationException("BTX overlay survived switching themes.");main.Hide();
        return 0;
    }
}
