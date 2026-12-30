namespace OCStudio;

// All measurements are effective pixels inside NavigationView, never display pixels.
internal readonly record struct AdaptiveLayout(double Width,double Height,double Scale=1)
{
    public double Inset=>Width<540?12:Width<790?16:Width<1500?24:32;
    public double Inner=>Math.Max(1,Width-2*Inset);
    public bool Short=>Height<530;
    public bool Small=>Inner<765*Scale;
    public bool Narrow=>Inner<540*Scale;
    public bool SplitFilters(bool details,bool selecting)=>!selecting&&Inner<(details?610:430)*Scale;
    public double DetailsHeight=>Math.Clamp(Math.Min(Height*.22,Height-310),48,184);
    public static double DialogWidth(double width,double preferred)=>Math.Clamp(width-112,220,preferred);
    public static double PanelWidth(double width,bool layers)=>Math.Min(Math.Max(1,width-24),
        layers?Math.Clamp(width*.29,280,342):Math.Clamp(width*.30,318,368));
    public enum Kind { People,Providers,Artwork,Templates,Sheets }
    public readonly record struct Tiles(int Columns,double Width,double Height);
    // ItemWidth and ItemHeight include the container's outside margins.
    public static Tiles Grid(double width,Kind kind,double raster,double scale=1)
    {
        const int gap=12;
        double available=Math.Max(1,width-10);
        double min=kind switch{Kind.People=>298,Kind.Providers=>318,Kind.Sheets=>double.PositiveInfinity,_=>244};
        int columns=Math.Max(1,(int)(available/(min*Math.Min(scale,1.3)+gap)));
        double slot=Math.Max(1,Math.Floor(available/columns*raster)/raster);
        double tile=Math.Max(1,slot-gap);
        double height=kind switch
        {
            Kind.People=>Math.Clamp(tile*.50,124,216)+52+Math.Ceiling(83*scale),
            Kind.Providers=>Math.Clamp(tile*.36,116,168)+18+Math.Ceiling(78*scale),
            Kind.Sheets=>Math.Clamp(tile*.37,165,360)+66*scale,
            Kind.Templates=>Math.Clamp(tile*.76,148,310)+66*scale,
            _=>Math.Clamp(tile*.60,140,290)+66*scale
        };
        return new(columns,slot,Math.Ceiling(height)+gap);
    }
}
