namespace SimpleBanking;

internal sealed partial class SettingsWindow
{
    void AddSettingsSearch(TableLayoutPanel tabs)
    {
        tabs.Padding=new Padding(12,10,12,12);
        tabs.RowCount++;
        tabs.RowStyles.Insert(0,new RowStyle(SizeType.Absolute,42));
        for(int i=tabButtons.Count-1;i>=0;i--)tabs.SetRow(tabButtons[i],i+1);
        var search=new TextBox{Dock=DockStyle.Fill,PlaceholderText="Einstellungen suchen",AccessibleName="Einstellungen suchen"};
        tabs.Controls.Add(search,0,0);
        var matches=new ListBox{HorizontalScrollbar=true,IntegralHeight=false,Visible=false,AccessibleName="Suchtreffer"};
        Controls.Add(matches);
        var index=new List<(string Title,int Tab)>();
        var indexed=new HashSet<(string,int)>();
        static IEnumerable<Control> Descend(Control control)
        {
            foreach(Control item in control.Controls)
            {
                yield return item;
                foreach(var child in Descend(item))yield return child;
            }
        }
        void BuildIndex()
        {
            int active=prefs.LastTab;
            body.SuspendLayout();
            try
            {
                for(int i=0;i<names.Length;i++)
                {
                    ShowTab(i);
                    foreach(var control in Descend(body))
                    {
                        if(control is not (Label or ButtonBase)||control.Text.Length is 0 or >130||control.Text.Contains('\n'))continue;
                        if(indexed.Add((control.Text,i)))index.Add((control.Text,i));
                    }
                }
            }
            finally{ShowTab(active);body.ResumeLayout(true);}
        }
        var results=new List<(string Title,int Tab)>();
        search.TextChanged+=(_,_)=>{
            string term=search.Text.Trim();
            matches.Hide();
            if(term.Length==0)return;
            if(index.Count==0)BuildIndex();
            results=index.Where(item=>item.Title.Contains(term,StringComparison.CurrentCultureIgnoreCase)).ToList();
            matches.Items.Clear();
            foreach(var item in results)matches.Items.Add(names[item.Tab]+"  ·  "+item.Title);
            if(results.Count==0)matches.Items.Add("Keine Treffer");
            matches.SelectedIndex=0;
            var at=PointToClient(search.PointToScreen(new Point(0,search.Height)));
            matches.SetBounds(at.X,at.Y,Math.Min(420,ClientSize.Width-at.X-12),Math.Min(260,matches.Items.Count*matches.ItemHeight+24));
            matches.Show();matches.BringToFront();
        };
        void Jump()
        {
            if(matches.SelectedIndex<0||matches.SelectedIndex>=results.Count)return;
            var item=results[matches.SelectedIndex];
            search.Clear();ShowTab(item.Tab);
            var target=Descend(body).FirstOrDefault(c=>c.Text==item.Title);
            if(target==null)return;
            body.ScrollControlIntoView(target);
            var original=target.BackColor;
            target.BackColor=ThemePalette.Blend(ThemeStyling.Current.Accent,ThemeStyling.Current.Surface,.24);
            var timer=new System.Windows.Forms.Timer{Interval=1400};
            timer.Tick+=(_,_)=>{timer.Dispose();if(!target.IsDisposed)target.BackColor=original;};
            timer.Start();
        }
        matches.Click+=(_,_)=>Jump();
        search.KeyDown+=(_,e)=>{
            if(!matches.Visible)return;
            if(e.KeyCode==Keys.Enter)Jump();
            else if(e.KeyCode==Keys.Escape)search.Clear();
            else if(e.KeyCode is Keys.Up or Keys.Down)matches.SelectedIndex=Math.Clamp(matches.SelectedIndex+(e.KeyCode==Keys.Down?1:-1),0,matches.Items.Count-1);
            else return;
            e.SuppressKeyPress=true;
        };
        search.Leave+=(_,_)=>BeginInvoke((Action)(()=>{if(!matches.Focused)matches.Hide();}));
        matches.Leave+=(_,_)=>matches.Hide();
    }
}
