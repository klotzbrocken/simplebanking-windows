using System.Drawing.Drawing2D;
namespace SimpleBanking;
internal sealed class CalendarDay : Button
{
    readonly int day;
    readonly string amount;
    readonly List<Image?> logos=[];
    readonly string[] names;
    readonly ToolTip tip=new();
    internal CalendarDay(int day,Entry[] entries,string currency,Action open){
        this.day=day;amount=entries.Length==0?"":UiFormat.Money(-entries.Sum(e=>e.Amount),currency);
        var merchants=entries.DistinctBy(e=>e.Merchant).ToArray();names=merchants.Select(e=>e.Merchant).ToArray();
        foreach(var entry in merchants.Take(3))logos.Add(MerchantArtwork.Load(entry));
        AccessibleName=day+" · "+amount+" · "+string.Join(", ",names);tip.SetToolTip(this,AccessibleName);FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;Margin=new Padding(3);Click+=(_,_)=>open();
        SetStyle(ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.AllPaintingInWmPaint,true);
    }
    protected override void OnPaint(PaintEventArgs e){
        var theme=ThemeStyling.Current;var g=e.Graphics;g.Clear(BackColor);g.SmoothingMode=SmoothingMode.AntiAlias;float scale=DeviceDpi/96f;
        int inset=(int)Math.Ceiling(4*scale);
        int lineHeight=(int)Math.Ceiling(16*scale);
        using var font=theme.Font(12*scale);
        TextRenderer.DrawText(g,day.ToString(),font,new Point(inset,inset),theme.Ink);
        int numberWidth=(int)Math.Ceiling(24*scale);
        int available=Width-numberWidth-inset;
        int size=Math.Min((int)Math.Ceiling(22*scale),Height-2*inset);
        int gap=inset;
        int count=size>0?Math.Min(logos.Count,Math.Max(0,(available+gap)/(size+gap))):0;
        int y=(Height-size)/2;
        for(int i=0;i<count;i++){
            int x=Width-inset-(count-i)*size-(count-i-1)*gap;
            var bounds=new Rectangle(x,y,size,size);
            if(!theme.GlyphControls)BtxMosaic.Draw(g,bounds,"Sonstiges");
            else if(theme.MerchantLogos&&logos[i] is {} logo)ArtworkDrawing.Draw(g,logo,bounds);
            else{
                using var brush=new SolidBrush(theme.Panel);g.FillEllipse(brush,bounds);
                TextRenderer.DrawText(g,names[i].Length>0?names[i][..1]:"?",font,bounds,theme.Ink,
                    TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding);
            }
        }
        var amountSize=TextRenderer.MeasureText(amount,font,Size.Empty,TextFormatFlags.NoPadding|TextFormatFlags.SingleLine);
        int amountWidth=count==0?Width-2*inset:available-count*(size+gap)+numberWidth-inset;
        if(Height>=2*(lineHeight+inset)&&amountSize.Width<=amountWidth)
            TextRenderer.DrawText(g,amount,font,new Rectangle(inset,Height-inset-lineHeight,amountWidth,lineHeight),
                theme.Negative,TextFormatFlags.SingleLine|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding);
        if(Focused)ControlPaint.DrawFocusRectangle(g,ClientRectangle);
    }
    protected override void Dispose(bool disposing){if(disposing){foreach(var logo in logos)logo?.Dispose();tip.Dispose();}base.Dispose(disposing);}
}
