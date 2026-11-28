namespace SimpleBanking;

internal static class BookingCategories
{
    internal static readonly string[] BuiltIn =
    [
        "Einkommen","Essen & Alltag","Abos & Digital","Shopping","Versicherungen","Mobilität",
        "Wohnen & Kredit","Sonstiges","Gastronomie","Sparen","Freizeit","Gehalt","Gesundheit","Umbuchungen"
    ];

    internal static string EffectiveKey(BankData data,string key) =>
        data.ArchivedCategories.Contains(key) ? "Unkategorisiert" : key;

    internal static string Display(BankData data,string key)
    {
        key=EffectiveKey(data,key);
        return data.CategoryNames.GetValueOrDefault(key) ?? (key=="Mobilitaet" ? "Mobilität" : key);
    }

    internal static IEnumerable<string> Keys(BankData data) => BuiltIn.Concat(data.CategoryNames.Keys).Distinct()
        .Where(key=>!data.ArchivedCategories.Contains(key));

    static readonly Dictionary<string,Color> Palette = new()
    {
        ["Stahlblau"]=Color.SteelBlue,["Petrol"]=Color.Teal,["Schieferblau"]=Color.SlateBlue,
        ["Magenta"]=Color.MediumVioletRed,["Cyan"]=Color.DarkCyan,["Violett"]=Color.MediumPurple,
        ["Grau"]=Color.DimGray,["Pflaume"]=Color.DarkMagenta,["Königsblau"]=Color.RoyalBlue
    };
    internal static IEnumerable<string> ColorNames => Palette.Keys;

    internal static Color Tint(string key,string? name=null)
    {
        if(name!=null&&Palette.TryGetValue(name,out var chosen))return chosen;
        uint hash=0;
        foreach (char character in key) hash=unchecked(hash*31+character);
        return Palette.Values.ElementAt((int)(hash%(uint)Palette.Count));
    }
}

internal sealed partial class MainWindow
{
    internal IReadOnlyDictionary<string,string> CategoryChoices() =>
        BookingCategories.Keys(data).ToDictionary(key=>key,key=>BookingCategories.Display(data,key));

    internal string CategoryLabel(string key) => BookingCategories.Display(data,key);
    Color CategoryTint(string key) => BookingCategories.Tint(key,data.CategoryColors.GetValueOrDefault(key));
    string? CategorySymbol(string key) => data.CategorySymbols.GetValueOrDefault(BookingCategories.EffectiveKey(data,key));

    internal void ManageCategories()
    {
        if (!RequireUnlocked()) return;
        int epoch=Volatile.Read(ref securityEpoch);
        using var window = new Form {Text="Kategorien",ClientSize=new Size(580,420),StartPosition=FormStartPosition.CenterParent,Font=Font};
        using var list = new ListBox {Dock=DockStyle.Fill,DisplayMember="Value"};
        void Reload() => list.DataSource=CategoryChoices().OrderBy(pair=>pair.Value).ToList();
        void Edit(string? key)
        {
            var name=Prompt(key==null?"Neue Kategorie":"Kategorie umbenennen","Name der Kategorie",value:key==null?"":CategoryLabel(key))?.Trim();
            if (name==null || !Unlocked || epoch!=Volatile.Read(ref securityEpoch)) return;
            string normalized=AssignmentRules.Normalize(name);
            if (name.Length is <1 or >40 || normalized==AssignmentRules.Normalize("Unkategorisiert") ||
                CategoryChoices().Any(pair=>pair.Key!=key&&AssignmentRules.Normalize(pair.Value)==normalized))
            {
                MessageBox.Show(window,"Bitte einen eindeutigen Namen mit 1 bis 40 Zeichen eingeben.");
                return;
            }
            var saved=data.CategoryNames;
            var archived=data.ArchivedCategories;
            key??=archived.FirstOrDefault(id=>AssignmentRules.Normalize(saved[id])==normalized)??"custom/"+Guid.NewGuid().ToString("N");
            data.CategoryNames=new(saved) { [key]=name };
            data.ArchivedCategories=new(archived);
            data.ArchivedCategories.Remove(key);
            try { Save(); }
            catch { data.CategoryNames=saved; data.ArchivedCategories=archived; throw; }
            Reload();
            RefreshEntries();
        }
        var actions=new FlowLayoutPanel {Dock=DockStyle.Bottom,AutoSize=true};
        actions.Controls.Add(DashboardWindow.ActionButton("Neue Kategorie",()=>Edit(null)));
        actions.Controls.Add(DashboardWindow.ActionButton("Umbenennen",()=>
        {
            if (list.SelectedItem is KeyValuePair<string,string> pair) Edit(pair.Key);
        }));
        var remove=DashboardWindow.ActionButton("Löschen",()=>
        {
            if(list.SelectedItem is not KeyValuePair<string,string> pair||!pair.Key.StartsWith("custom/",StringComparison.Ordinal))return;
            if(MessageBox.Show(window,"„"+pair.Value+"“ aus der Auswahl entfernen? Beim erneuten Anlegen mit demselben Namen erscheinen die Zuordnungen wieder.","Kategorie löschen",MessageBoxButtons.OKCancel)!=DialogResult.OK||
                !Unlocked||epoch!=Volatile.Read(ref securityEpoch))return;
            data.ArchivedCategories.Add(pair.Key);
            try {Save();}
            catch {data.ArchivedCategories.Remove(pair.Key);throw;}
            if(sidebarCategory==pair.Key)sidebarCategory=null;
            Reload();
            RefreshEntries();
        });
        actions.Controls.Add(remove);
        actions.Controls.Add(DashboardWindow.ActionButton("Symbol …",()=>
        {
            if(list.SelectedItem is not KeyValuePair<string,string> pair)return;
            var symbol=Prompt("Kategoriesymbol","Ein Zeichen oder Emoji. Leer setzt das Standardsymbol zurück.",value:CategorySymbol(pair.Key)??"")?.Trim();
            if(symbol==null||!Unlocked||epoch!=Volatile.Read(ref securityEpoch))return;
            if(symbol.Length>32||new System.Globalization.StringInfo(symbol).LengthInTextElements>1||symbol.Any(char.IsControl))
            {
                MessageBox.Show(window,"Bitte ein einzelnes Zeichen oder Emoji eingeben.");
                return;
            }
            var saved=data.CategorySymbols;
            data.CategorySymbols=new(saved);
            if(symbol.Length==0)data.CategorySymbols.Remove(pair.Key);else data.CategorySymbols[pair.Key]=symbol;
            try {Save();}
            catch {data.CategorySymbols=saved;throw;}
            RefreshEntries();
        }));
        var color=new ComboBox {DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="Kategoriefarbe",Width=115};
        color.Items.AddRange(BookingCategories.ColorNames.Prepend("Automatisch").ToArray());
        list.SelectedValueChanged+=(_,_) =>
        {
            remove.Enabled=list.SelectedItem is KeyValuePair<string,string> selection&&selection.Key.StartsWith("custom/",StringComparison.Ordinal);
            if(list.SelectedItem is KeyValuePair<string,string> pair)
                color.SelectedItem=data.CategoryColors.GetValueOrDefault(pair.Key)??"Automatisch";
        };
        color.SelectionChangeCommitted+=(_,_) =>
        {
            if(!Unlocked||epoch!=Volatile.Read(ref securityEpoch)||list.SelectedItem is not KeyValuePair<string,string> pair)return;
            var saved=data.CategoryColors;
            data.CategoryColors=new(saved);
            if(color.SelectedIndex==0)data.CategoryColors.Remove(pair.Key);
            else data.CategoryColors[pair.Key]=color.Text;
            try {Save();}
            catch {data.CategoryColors=saved;throw;}
            RefreshEntries();
        };
        actions.Controls.Add(color);
        window.Controls.Add(list);
        window.Controls.Add(actions);
        Reload();
        window.ShowDialog(this);
    }
}
