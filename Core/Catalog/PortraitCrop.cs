using System.Text.Json.Nodes;

namespace OCStudio.Core;

// The center is normalized to the oriented source image. Zoom 1 fits its
// shorter edge. The same framing works for different decode resolutions.
internal sealed record PortraitCrop(double X=.5,double Y=.5,double Zoom=1)
{
    public const double MaxZoom=6;
    public void Validate()
    {
        if(!(X is >=0 and <=1 && Y is >=0 and <=1 && Zoom is >=1 and <=MaxZoom))
            throw new ArgumentException("头像裁切范围无效。");
    }
    public PortraitCrop Fit(int width,int height)
    {
        if(width<1||height<1)throw new ArgumentException("头像尺寸无效。");
        var zoom=Math.Clamp(Zoom,1,MaxZoom);
        double radius=Math.Min(width,height)/(2*zoom);
        double dx=radius/width,dy=radius/height;
        return new(Math.Clamp(X,dx,1-dx),Math.Clamp(Y,dy,1-dy),zoom);
    }
    public (int Left,int Top,int Side) Square(int width,int height)
    {
        var crop=Fit(width,height);
        int side=Math.Max(1,(int)Math.Round(Math.Min(width,height)/crop.Zoom));
        return (Math.Clamp((int)Math.Round(width*crop.X-side*.5),0,width-side),
            Math.Clamp((int)Math.Round(height*crop.Y-side*.5),0,height-side),side);
    }
    public static PortraitCrop? From(JsonNode? node)
    {
        if(node==null)return null;
        if(node is not JsonObject data)throw new FormatException("头像裁切记录无效。");
        double Number(string key)=>data[key]?.GetValue<double>()??throw new FormatException("头像裁切记录不完整。");
        var crop=new PortraitCrop(Number("X"),Number("Y"),Number("缩放"));
        crop.Validate();
        return crop;
    }
    public JsonObject ToJson()
    {
        Validate();
        return new(){["X"]=X,["Y"]=Y,["缩放"]=Zoom};
    }
}
